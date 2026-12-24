using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-09 / RN-13 / RN-14 / RN-18 a RN-20: POST /negotiations/{id}/retry y POST /negotiations/{id}/close. La
/// negociacion se cotiza y confirma por la API y se lleva a DISBURSEMENT_FAILED con SQL (simula el desembolso fallido;
/// el flujo completo con el proceso de desembolso esta en DisbursementProcessorTests).
/// </summary>
public class DisbursementRecoveryEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Supplier = "proveedor1@demo.test";
    private const string Operator = "operador@demo.test";

    private record ErrorResponse(string Code, string Message);
    private record QuoteResponse(string Result, long? NegotiationId);
    private record ActionResponse(long NegotiationId, string Status, decimal? ReleasedAmount);

    public override async Task InitializeAsync()
    {
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var supplierId = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;

        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = 50000m });
        // Vencen a 30 dias de la fecha valor 2026-03-02.
        db.Invoices.AddRange(
            new Invoice { Payer = "P-001", SupplierId = supplierId, Code = "R-101", Amount = 1000.00m, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE },
            new Invoice { Payer = "P-001", SupplierId = supplierId, Code = "R-102", Amount = 1006.00m, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Retry_FailedDisbursement_Returns202MovesToDisbursingAndQueuesNewMessage()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        var response = await PostAsync("retry", negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ActionResponse>();
        Assert.Equal(new ActionResponse(negotiationId, "DISBURSING", null), body);

        await WithDbAsync(async db =>
        {
            var negotiation = await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId);
            Assert.Equal(NegotiationStatus.DISBURSING, negotiation.Status);
            Assert.Equal("NEG-REF", negotiation.DisbursementReference); // RN-15: la referencia no cambia

            // RN-20: el cambio de estado queda registrado con el operador y la correlacion.
            var evt = await db.NegotiationEvents.AsNoTracking()
                .SingleAsync(e => e.NegotiationId == negotiationId && e.FromStatus == NegotiationStatus.DISBURSEMENT_FAILED);
            Assert.Equal((NegotiationEventType.STATUS_CHANGED, NegotiationStatus.DISBURSING, nameof(NegotiationActor.OPERATOR)),
                (evt.EventType, evt.ToStatus, evt.Actor));
            Assert.False(string.IsNullOrWhiteSpace(evt.CorrelationId));

            // Mensaje nuevo con un ciclo nuevo de intentos (RN-16); el anterior sigue procesado.
            var message = await db.OutboxMessages.AsNoTracking().Where(m => m.ProcessedAt == null).SingleAsync();
            Assert.Equal((negotiationId, 0, evt.CorrelationId), (message.NegotiationId, message.Attempts, message.CorrelationId));
            Assert.Equal(2, await db.OutboxMessages.CountAsync());
        });

        // RN-14: el cupo y las facturas siguen reservados; no hay movimiento de cupo nuevo.
        await AssertReservationKeptAsync();
    }

    [Fact]
    public async Task Close_FailedDisbursement_Returns200ReleasesQuotaAndInvoices()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        var response = await PostAsync("close", negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new ActionResponse(negotiationId, "CLOSED", 2006.00m),
            await response.Content.ReadFromJsonAsync<ActionResponse>());

        await WithDbAsync(async db =>
        {
            Assert.Equal(NegotiationStatus.CLOSED,
                (await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId)).Status);

            var evt = await db.NegotiationEvents.AsNoTracking()
                .SingleAsync(e => e.NegotiationId == negotiationId && e.ToStatus == NegotiationStatus.CLOSED);
            Assert.Equal((NegotiationStatus.DISBURSEMENT_FAILED, nameof(NegotiationActor.OPERATOR)), (evt.FromStatus, evt.Actor));

            // RN-14: se libera todo.
            var payer = await db.Payers.AsNoTracking().SingleAsync();
            Assert.Equal((0m, 0m), (payer.ReservedQuota, payer.UsedQuota));
            Assert.All(await db.Invoices.AsNoTracking().ToListAsync(), i => Assert.Equal(InvoiceStatus.AVAILABLE, i.Status));

            // RN-20: movimiento RELEASE con la misma correlacion que el evento.
            var release = await db.QuotaMovements.AsNoTracking().SingleAsync(m => m.MovementType == QuotaMovementType.RELEASE);
            Assert.Equal(("P-001", negotiationId, 2006.00m, nameof(NegotiationActor.OPERATOR), evt.CorrelationId),
                (release.Payer, release.NegotiationId, release.Amount, release.Actor, release.CorrelationId));

            Assert.Empty(await db.OutboxMessages.Where(m => m.ProcessedAt == null).ToListAsync());
        });

        // Las facturas liberadas se pueden volver a cotizar.
        await SignInAsync(Supplier);
        Assert.True(await QuoteAsync() > negotiationId);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("close")]
    public async Task SameKeyRepeated_ReturnsSameResponseWithoutNewEffects(string action)
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);
        var key = Guid.NewGuid();

        var first = await PostAsync(action, negotiationId, key);
        var second = await PostAsync(action, negotiationId, key);

        Assert.True(first.IsSuccessStatusCode);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());
        await WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.NegotiationEvents.CountAsync(e => e.FromStatus == NegotiationStatus.DISBURSEMENT_FAILED));
            Assert.Equal(action == "retry" ? 2 : 1, await db.OutboxMessages.CountAsync());
            Assert.Equal(action == "close" ? 1 : 0,
                await db.QuotaMovements.CountAsync(m => m.MovementType == QuotaMovementType.RELEASE));
        });
    }

    [Fact]
    public async Task SameKeyOnOtherAction_Returns422WithoutEffects()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);
        var key = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync("retry", negotiationId, key)).StatusCode);
        var reused = await PostAsync("close", negotiationId, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal("IdempotencyKeyReused", (await reused.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSING);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("close")]
    public async Task MissingKey_Returns400WithoutEffects(string action)
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        var response = await PostAsync(action, negotiationId, key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("MissingIdempotencyKey", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("close")]
    public async Task NotInDisbursementFailed_Returns409WithoutEffects(string action)
    {
        await SignInAsync(Supplier);
        var negotiationId = await QuoteAsync();
        await ConfirmAsync(negotiationId);
        await SignInAsync(Operator);

        var response = await PostAsync(action, negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("InvalidTransition", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.CONFIRMED);
        await WithDbAsync(async db =>
        {
            Assert.Single(await db.OutboxMessages.ToListAsync());
            Assert.Empty(await db.NegotiationEvents.Where(e => e.Actor == nameof(NegotiationActor.OPERATOR)).ToListAsync());
        });
    }

    [Fact]
    public async Task CloseThenRetry_Returns409()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        Assert.Equal(HttpStatusCode.OK, (await PostAsync("close", negotiationId, Guid.NewGuid())).StatusCode);
        var retry = await PostAsync("retry", negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        await AssertStatusAsync(negotiationId, NegotiationStatus.CLOSED);
    }

    [Fact]
    public async Task ParallelRetryAndClose_OnlyOneWins()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        var responses = await Task.WhenAll(
            PostAsync("retry", negotiationId, Guid.NewGuid()),
            PostAsync("close", negotiationId, Guid.NewGuid()),
            PostAsync("retry", negotiationId, Guid.NewGuid()),
            PostAsync("close", negotiationId, Guid.NewGuid()));

        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        await WithDbAsync(async db =>
            Assert.Equal(1, await db.NegotiationEvents.CountAsync(e => e.FromStatus == NegotiationStatus.DISBURSEMENT_FAILED)));
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("close")]
    public async Task UnknownNegotiation_Returns404(string action)
    {
        await SignInAsync(Operator);

        var response = await PostAsync(action, 999_999, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("NegotiationNotFound", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("close")]
    public async Task Supplier_Returns403WhetherOrNotTheNegotiationExists(string action)
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Supplier);

        var existing = await PostAsync(action, negotiationId, Guid.NewGuid());
        var missing = await PostAsync(action, 999_999, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, existing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(await existing.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
    }

    [Fact]
    public async Task WithoutToken_Returns401()
    {
        var response = await PostAsync("retry", 1, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Retry_InvalidTreasurerMode_Returns400WithoutEffects()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        var response = await PostAsync("retry", negotiationId, Guid.NewGuid(), treasurerMode: "BROKEN");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidTreasurerMode", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
    }

    [Fact]
    public async Task Retry_StoresTreasurerModeInTheNewMessage()
    {
        var negotiationId = await FailedNegotiationAsync();
        await SignInAsync(Operator);

        var response = await PostAsync("retry", negotiationId, Guid.NewGuid(), treasurerMode: "OK");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await WithDbAsync(async db =>
            Assert.Equal("OK", (await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.ProcessedAt == null)).TreasurerMode));
    }

    /// <summary>
    /// Cotiza y confirma como proveedor y simula un desembolso fallido: estado DISBURSEMENT_FAILED con referencia de
    /// pago y el mensaje del outbox procesado. Deja la sesion sin cambiar (proveedor).
    /// </summary>
    private async Task<long> FailedNegotiationAsync()
    {
        await SignInAsync(Supplier);
        var negotiationId = await QuoteAsync();
        await ConfirmAsync(negotiationId);

        await WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Negotiations" SET "Status" = 'DISBURSEMENT_FAILED', "DisbursementReference" = 'NEG-REF'
                WHERE "Id" = {negotiationId}
                """);
            await db.OutboxMessages.ExecuteUpdateAsync(s => s
                .SetProperty(m => m.ProcessedAt, DateTimeOffset.UtcNow)
                .SetProperty(m => m.Attempts, 3));
        });

        return negotiationId;
    }

    private async Task<long> QuoteAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/quote_invoices")
        {
            Content = JsonContent.Create(new { invoices = new[] { "R-101", "R-102" } }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!.NegotiationId!.Value;
    }

    private async Task ConfirmAsync(long negotiationId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/confirm_quote") { Content = JsonContent.Create(new { negotiationId }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Accepted, (await Client.SendAsync(request)).StatusCode);
    }

    private async Task<HttpResponseMessage> PostAsync(string action, long negotiationId, Guid? key, string? treasurerMode = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/negotiations/{negotiationId}/{action}");
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key.ToString());
        if (treasurerMode is not null)
            request.Headers.Add("X-TREASURER-MODE", treasurerMode);
        return await Client.SendAsync(request);
    }

    private async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = Factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task AssertStatusAsync(long negotiationId, NegotiationStatus expected) =>
        WithDbAsync(async db => Assert.Equal(expected,
            (await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId)).Status));

    /// <summary>RN-14: en DISBURSING y DISBURSEMENT_FAILED el cupo y las facturas siguen reservados.</summary>
    private Task AssertReservationKeptAsync() =>
        WithDbAsync(async db =>
        {
            var payer = await db.Payers.AsNoTracking().SingleAsync();
            Assert.Equal((2006.00m, 0m), (payer.ReservedQuota, payer.UsedQuota));
            Assert.All(await db.Invoices.AsNoTracking().ToListAsync(), i => Assert.Equal(InvoiceStatus.NEGOTIATED, i.Status));
            Assert.Empty(await db.QuotaMovements.Where(m => m.MovementType != QuotaMovementType.RESERVE).ToListAsync());
        });
}
