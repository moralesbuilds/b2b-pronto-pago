using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-06 / RN-12 a RN-14 / RN-18 a RN-20: POST /negotiations/{id}/cancel. La negociacion se cotiza y confirma por la
/// API; el proceso de desembolso no corre en estas pruebas, asi que queda en CONFIRMED con su mensaje pendiente.
/// </summary>
public class CancelNegotiationEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Supplier = "proveedor1@demo.test";
    private const string OtherSupplier = "proveedor2@demo.test";
    private const string Operator = "operador@demo.test";

    private record ErrorResponse(string Code, string Message);
    private record QuoteResponse(string Result, long? NegotiationId);
    private record ActionResponse(long NegotiationId, string Status, decimal? ReleasedAmount);
    private record DetailResponse(long Id, string Status, IReadOnlyList<string> AllowedActions);

    public override async Task InitializeAsync()
    {
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var supplierId = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;

        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = 50000m });
        // Vencen a 30 dias de la fecha valor 2026-03-02.
        db.Invoices.AddRange(
            new Invoice { Payer = "P-001", SupplierId = supplierId, Code = "C-101", Amount = 1000.00m, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE },
            new Invoice { Payer = "P-001", SupplierId = supplierId, Code = "C-102", Amount = 1006.00m, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Cancel_Confirmed_Returns200ReleasesQuotaAndInvoicesAndDiscardsDisbursement()
    {
        var negotiationId = await ConfirmedNegotiationAsync();

        var response = await CancelAsync(negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new ActionResponse(negotiationId, "CANCELLED", 2006.00m),
            await response.Content.ReadFromJsonAsync<ActionResponse>());

        await WithDbAsync(async db =>
        {
            Assert.Equal(NegotiationStatus.CANCELLED,
                (await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId)).Status);

            // RN-20: el cambio de estado queda registrado con el proveedor y la correlacion.
            var evt = await db.NegotiationEvents.AsNoTracking()
                .SingleAsync(e => e.NegotiationId == negotiationId && e.ToStatus == NegotiationStatus.CANCELLED);
            Assert.Equal((NegotiationEventType.STATUS_CHANGED, NegotiationStatus.CONFIRMED, nameof(NegotiationActor.SUPPLIER)),
                (evt.EventType, evt.FromStatus, evt.Actor));
            Assert.False(string.IsNullOrWhiteSpace(evt.CorrelationId));

            // RN-14: se libera todo.
            var payer = await db.Payers.AsNoTracking().SingleAsync();
            Assert.Equal((0m, 0m), (payer.ReservedQuota, payer.UsedQuota));
            Assert.All(await db.Invoices.AsNoTracking().ToListAsync(), i => Assert.Equal(InvoiceStatus.AVAILABLE, i.Status));

            // RN-12 / RN-20: RELEASE por la suma del valor de las facturas, con la misma correlacion que el evento.
            var release = await db.QuotaMovements.AsNoTracking().SingleAsync(m => m.MovementType == QuotaMovementType.RELEASE);
            Assert.Equal(("P-001", negotiationId, 2006.00m, nameof(NegotiationActor.SUPPLIER), evt.CorrelationId),
                (release.Payer, release.NegotiationId, release.Amount, release.Actor, release.CorrelationId));

            // El desembolso programado queda descartado.
            var message = await db.OutboxMessages.AsNoTracking().SingleAsync();
            Assert.NotNull(message.ProcessedAt);
            Assert.Null(message.LockedUntil);
        });

        // Las facturas liberadas se pueden volver a cotizar.
        Assert.True(await QuoteAsync() > negotiationId);
    }

    [Fact]
    public async Task SameKeyRepeated_ReturnsSameResponseWithoutNewEffects()
    {
        var negotiationId = await ConfirmedNegotiationAsync();
        var key = Guid.NewGuid();

        var first = await CancelAsync(negotiationId, key);
        var second = await CancelAsync(negotiationId, key);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());
        await WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.NegotiationEvents.CountAsync(e => e.ToStatus == NegotiationStatus.CANCELLED));
            Assert.Equal(1, await db.QuotaMovements.CountAsync(m => m.MovementType == QuotaMovementType.RELEASE));
        });
    }

    [Fact]
    public async Task SameKeyOnOtherNegotiation_Returns422WithoutEffects()
    {
        var first = await ConfirmedNegotiationAsync(["C-101"]);
        var second = await ConfirmedNegotiationAsync(["C-102"]);
        var key = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(first, key)).StatusCode);
        var reused = await CancelAsync(second, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal("IdempotencyKeyReused", (await reused.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(second, NegotiationStatus.CONFIRMED);
    }

    [Fact]
    public async Task MissingKey_Returns400WithoutEffects()
    {
        var negotiationId = await ConfirmedNegotiationAsync();

        var response = await CancelAsync(negotiationId, key: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("MissingIdempotencyKey", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.CONFIRMED);
    }

    [Theory]
    [InlineData(NegotiationStatus.DISBURSING)]
    [InlineData(NegotiationStatus.DISBURSED)]
    [InlineData(NegotiationStatus.DISBURSEMENT_FAILED)]
    public async Task DisbursementAlreadyStarted_Returns409WithoutEffects(NegotiationStatus status)
    {
        var negotiationId = await ConfirmedNegotiationAsync();
        await WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE "Negotiations" SET "Status" = {status.ToString()} WHERE "Id" = {negotiationId}"""));

        var response = await CancelAsync(negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("InvalidTransition", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, status);
        await AssertReservationKeptAsync();
    }

    [Fact]
    public async Task Quoted_Returns409WithoutEffects()
    {
        await SignInAsync(Supplier);
        var negotiationId = await QuoteAsync();

        var response = await CancelAsync(negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
    }

    [Fact]
    public async Task CancelTwiceWithDifferentKeys_SecondReturns409()
    {
        var negotiationId = await ConfirmedNegotiationAsync();

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(negotiationId, Guid.NewGuid())).StatusCode);
        var second = await CancelAsync(negotiationId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        await WithDbAsync(async db =>
            Assert.Equal(1, await db.QuotaMovements.CountAsync(m => m.MovementType == QuotaMovementType.RELEASE)));
    }

    [Fact]
    public async Task ParallelCancels_OnlyOneWins()
    {
        var negotiationId = await ConfirmedNegotiationAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CancelAsync(negotiationId, Guid.NewGuid())));

        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        await WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.NegotiationEvents.CountAsync(e => e.ToStatus == NegotiationStatus.CANCELLED));
            Assert.Equal(0m, (await db.Payers.AsNoTracking().SingleAsync()).ReservedQuota);
        });
    }

    [Fact]
    public async Task OtherSuppliersAndUnknownNegotiation_ReturnSame404()
    {
        var negotiationId = await ConfirmedNegotiationAsync();
        await SignInAsync(OtherSupplier);

        var foreign = await CancelAsync(negotiationId, Guid.NewGuid());
        var missing = await CancelAsync(999_999, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await foreign.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
        await AssertStatusAsync(negotiationId, NegotiationStatus.CONFIRMED);
    }

    [Fact]
    public async Task Operator_Returns403WhetherOrNotTheNegotiationExists()
    {
        var negotiationId = await ConfirmedNegotiationAsync();
        await SignInAsync(Operator);

        var existing = await CancelAsync(negotiationId, Guid.NewGuid());
        var missing = await CancelAsync(999_999, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, existing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(await existing.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
        await AssertStatusAsync(negotiationId, NegotiationStatus.CONFIRMED);
    }

    [Fact]
    public async Task WithoutToken_Returns401()
    {
        var response = await CancelAsync(1, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Detail_AllowedActions_CancelOnlyForTheSupplierWhileConfirmed()
    {
        var negotiationId = await ConfirmedNegotiationAsync();

        Assert.Equal(["CANCEL"], (await DetailAsync(negotiationId)).AllowedActions);

        await SignInAsync(Operator);
        Assert.Empty((await DetailAsync(negotiationId)).AllowedActions);

        await SignInAsync(Supplier);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(negotiationId, Guid.NewGuid())).StatusCode);
        var detail = await DetailAsync(negotiationId);
        Assert.Equal("CANCELLED", detail.Status);
        Assert.Empty(detail.AllowedActions);
    }

    /// <summary>Cotiza y confirma como proveedor. Deja la sesion como proveedor.</summary>
    private async Task<long> ConfirmedNegotiationAsync(string[]? invoices = null)
    {
        await SignInAsync(Supplier);
        var negotiationId = await QuoteAsync(invoices);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/confirm_quote") { Content = JsonContent.Create(new { negotiationId }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Accepted, (await Client.SendAsync(request)).StatusCode);

        return negotiationId;
    }

    private async Task<long> QuoteAsync(string[]? invoices = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/quote_invoices")
        {
            Content = JsonContent.Create(new { invoices = invoices ?? ["C-101", "C-102"] }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!.NegotiationId!.Value;
    }

    private async Task<HttpResponseMessage> CancelAsync(long negotiationId, Guid? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/negotiations/{negotiationId}/cancel");
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key.ToString());
        return await Client.SendAsync(request);
    }

    private async Task<DetailResponse> DetailAsync(long negotiationId)
    {
        var response = await Client.GetAsync($"/negotiations/{negotiationId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DetailResponse>())!;
    }

    private async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = Factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task AssertStatusAsync(long negotiationId, NegotiationStatus expected) =>
        WithDbAsync(async db => Assert.Equal(expected,
            (await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId)).Status));

    private Task AssertReservationKeptAsync() =>
        WithDbAsync(async db =>
        {
            Assert.Equal(2006.00m, (await db.Payers.AsNoTracking().SingleAsync()).ReservedQuota);
            Assert.All(await db.Invoices.AsNoTracking().ToListAsync(), i => Assert.Equal(InvoiceStatus.NEGOTIATED, i.Status));
            Assert.Empty(await db.QuotaMovements.Where(m => m.MovementType == QuotaMovementType.RELEASE).ToListAsync());
        });
}
