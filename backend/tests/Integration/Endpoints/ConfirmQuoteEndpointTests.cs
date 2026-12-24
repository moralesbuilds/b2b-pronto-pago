using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-03 / RN-08 a RN-14 / RN-18 a RN-20: POST /confirm_quote con el reloj del negocio arrancando en
/// lunes 2026-03-02 10:00 (UTC-5). Las cotizaciones se crean con POST /quote_invoices.
/// </summary>
public class ConfirmQuoteEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Path = "/confirm_quote";

    private record ErrorResponse(string Code, string Message);
    private record Reason(string Code, string Message);
    private record Totals(decimal Amount, decimal Discount, decimal Commission, decimal Net);
    private record Item(string Invoice, decimal? Amount, decimal? Net, List<Reason>? Errors);
    private record QuoteResponse(string Result, long? NegotiationId);
    private record ConfirmResponse(string Result, long NegotiationId, List<Item> Invoices, string? Status, string? Payer,
        DateOnly? ValueDate, Totals? Totals, decimal? ReservedAmount, DateTimeOffset? ConfirmedAt);

    private long _supplier1Id;

    public override async Task InitializeAsync()
    {
        // Parte de una base limpia: la migracion de datos semilla carga facturas que alterarian los resultados.
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        _supplier1Id = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;
        var supplier2Id = (await db.Users.SingleAsync(u => u.Provider == "S-002")).Id;

        db.Payers.AddRange(
            new Payer { Code = "P-001", LimitQuota = 50000m },
            new Payer { Code = "P-002", LimitQuota = 1500m });
        db.Invoices.AddRange(
            NewInvoice("C-101", 1000.00m, _supplier1Id),
            NewInvoice("C-102", 1006.00m, _supplier1Id),
            NewInvoice("C-103", 2000.00m, _supplier1Id),
            NewInvoice("C-301", 1000.00m, _supplier1Id, "P-002"),
            NewInvoice("C-302", 1000.00m, _supplier1Id, "P-002"),
            NewInvoice("C-303", 1000.00m, _supplier1Id, "P-002"),
            NewInvoice("C-304", 1000.00m, _supplier1Id, "P-002"),
            NewInvoice("C-201", 5000.00m, supplier2Id));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Confirm_ValidQuote_Returns202ReservesQuotaAndInvoicesAndQueuesDisbursement()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101", "C-102");

        var response = await ConfirmAsync(Guid.NewGuid(), negotiationId);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        var confirm = await response.Content.ReadFromJsonAsync<ConfirmResponse>();
        Assert.NotNull(confirm);
        Assert.Equal("ok", confirm.Result);
        Assert.Equal(negotiationId, confirm.NegotiationId);
        Assert.Equal("CONFIRMED", confirm.Status);
        Assert.Equal("P-001", confirm.Payer);
        Assert.Equal(new DateOnly(2026, 3, 2), confirm.ValueDate);
        // RN-11: usa los valores de la cotizacion.
        Assert.Equal(new Totals(2006.00m, 15.05m, 10.03m, 1980.92m), confirm.Totals);
        // RN-12: se reserva la suma del valor de las facturas, no del neto.
        Assert.Equal(2006.00m, confirm.ReservedAmount);
        Assert.NotNull(confirm.ConfirmedAt);
        Assert.Equal(TimeSpan.FromHours(-5), confirm.ConfirmedAt.Value.Offset);
        Assert.Equal(["C-101", "C-102"], confirm.Invoices.Select(i => i.Invoice));
        Assert.All(confirm.Invoices, i => Assert.Null(i.Errors));

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var negotiation = await db.Negotiations.AsNoTracking().Include(n => n.Events).SingleAsync(n => n.Id == negotiationId);
        Assert.Equal(NegotiationStatus.CONFIRMED, negotiation.Status);

        // RN-20: el cambio de estado queda registrado con actor y correlacion.
        var evt = Assert.Single(negotiation.Events, e => e.FromStatus == NegotiationStatus.QUOTED);
        Assert.Equal(NegotiationEventType.STATUS_CHANGED, evt.EventType);
        Assert.Equal(NegotiationStatus.CONFIRMED, evt.ToStatus);
        Assert.Equal(nameof(NegotiationActor.SUPPLIER), evt.Actor);
        Assert.False(string.IsNullOrWhiteSpace(evt.CorrelationId));

        // RN-14: facturas y cupo reservados.
        Assert.All(await db.Invoices.Where(i => i.Code == "C-101" || i.Code == "C-102").ToListAsync(),
            i => Assert.Equal(InvoiceStatus.NEGOTIATED, i.Status));
        var payer = await db.Payers.SingleAsync(p => p.Code == "P-001");
        Assert.Equal((2006.00m, 0m), (payer.ReservedQuota, payer.UsedQuota));

        // RN-20: el movimiento de cupo queda registrado con la misma correlacion.
        var movement = Assert.Single(await db.QuotaMovements.ToListAsync());
        Assert.Equal(("P-001", negotiationId, QuotaMovementType.RESERVE, 2006.00m, nameof(NegotiationActor.SUPPLIER), evt.CorrelationId),
            (movement.Payer, movement.NegotiationId, movement.MovementType, movement.Amount, movement.Actor, movement.CorrelationId));

        // RF-03: el desembolso queda programado, no se ejecuta.
        var message = Assert.Single(await db.OutboxMessages.ToListAsync());
        Assert.Equal((OutboxMessageType.DISBURSE_NEGOTIATION, negotiationId, evt.CorrelationId, 0),
            (message.MessageType, message.NegotiationId, message.CorrelationId, message.Attempts));
        Assert.Null(message.LockedUntil);
        Assert.Null(message.LastError);
        Assert.Null(message.ProcessedAt);
    }

    [Fact]
    public async Task Confirm_SameKeyRepeated_ReturnsSameResponseWithoutNewEffects()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101");
        var key = Guid.NewGuid();

        var first = await ConfirmAsync(key, negotiationId);
        var second = await ConfirmAsync(key, negotiationId);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());
        await AssertReservedAsync("P-001", 1000.00m, movements: 1, outboxMessages: 1);
    }

    [Fact]
    public async Task Confirm_SameKeyInParallel_ConfirmsOnce()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101");
        var key = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ConfirmAsync(key, negotiationId)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Accepted, r.StatusCode));
        Assert.Single((await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()))).Distinct());
        await AssertReservedAsync("P-001", 1000.00m, movements: 1, outboxMessages: 1);
    }

    [Fact]
    public async Task Confirm_SameKeyWithAnotherNegotiation_Returns422IdempotencyKeyReused()
    {
        await SignInAsync("proveedor1@demo.test");
        var firstId = await QuoteAsync("C-101");
        var secondId = await QuoteAsync("C-102");
        var key = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Accepted, (await ConfirmAsync(key, firstId)).StatusCode);
        var response = await ConfirmAsync(key, secondId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("IdempotencyKeyReused", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(secondId, NegotiationStatus.QUOTED);
        await AssertReservedAsync("P-001", 1000.00m, movements: 1, outboxMessages: 1);
    }

    [Fact]
    public async Task Confirm_WithoutIdempotencyKey_Returns400()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101");

        var response = await Client.PostAsJsonAsync(Path, new { negotiationId });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("MissingIdempotencyKey", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
    }

    [Fact]
    public async Task Confirm_AlreadyConfirmed_Returns409WithoutChanges()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101");
        Assert.Equal(HttpStatusCode.Accepted, (await ConfirmAsync(Guid.NewGuid(), negotiationId)).StatusCode);

        var response = await ConfirmAsync(Guid.NewGuid(), negotiationId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("InvalidTransition", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertReservedAsync("P-001", 1000.00m, movements: 1, outboxMessages: 1);
    }

    [Fact]
    public async Task Confirm_SameQuoteInParallelWithDifferentKeys_OnlyOneSucceeds()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101", "C-102");

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ConfirmAsync(Guid.NewGuid(), negotiationId)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Accepted),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await AssertReservedAsync("P-001", 2006.00m, movements: 1, outboxMessages: 1);
    }

    [Fact]
    public async Task Confirm_ExpiredQuote_Returns409QuoteExpired()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101");
        await WithDbAsync(db => db.Negotiations.Where(n => n.Id == negotiationId)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ExpiresAt, DateTimeOffset.UtcNow.AddYears(-1))));

        var response = await ConfirmAsync(Guid.NewGuid(), negotiationId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("QuoteExpired", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
        await AssertReservedAsync("P-001", 0m, movements: 0, outboxMessages: 0);
    }

    [Fact]
    public async Task Confirm_InvoiceNoLongerEligible_Returns422ExplainingEachInvoiceAndReservesNothing()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101", "C-102");
        await WithDbAsync(db => db.Invoices.Where(i => i.Code == "C-102")
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, InvoiceStatus.BLOCKED)));

        var response = await ConfirmAsync(Guid.NewGuid(), negotiationId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var confirm = await response.Content.ReadFromJsonAsync<ConfirmResponse>();
        Assert.NotNull(confirm);
        Assert.Equal("failed", confirm.Result);
        Assert.Null(confirm.Status);
        Assert.Null(confirm.ReservedAmount);
        Assert.Collection(confirm.Invoices,
            i =>
            {
                Assert.Equal("C-101", i.Invoice);
                Assert.Null(i.Errors);
            },
            i =>
            {
                Assert.Equal("C-102", i.Invoice);
                Assert.NotNull(i.Errors);
                Assert.Contains(i.Errors, e => e.Code == "NOT_AVAILABLE");
            });

        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
        await AssertReservedAsync("P-001", 0m, movements: 0, outboxMessages: 0);
        await WithDbAsync(async db => Assert.Equal(InvoiceStatus.AVAILABLE,
            (await db.Invoices.SingleAsync(i => i.Code == "C-101")).Status));
    }

    [Fact]
    public async Task Confirm_InsufficientQuota_Returns422WithoutChanges()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-301", "C-302");   // 2000,00 contra un cupo de 1500,00

        var response = await ConfirmAsync(Guid.NewGuid(), negotiationId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("InsufficientQuota", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
        await AssertReservedAsync("P-002", 0m, movements: 0, outboxMessages: 0);
    }

    [Fact]
    public async Task Confirm_ConcurrentConfirmationsExceedingQuota_NeverReserveMoreThanTheLimit()
    {
        await SignInAsync("proveedor1@demo.test");
        // Cuatro cotizaciones de 1000,00 contra un cupo de 1500,00: solo cabe una.
        var ids = new List<long>();
        foreach (var code in new[] { "C-301", "C-302", "C-303", "C-304" })
            ids.Add(await QuoteAsync(code));

        var responses = await Task.WhenAll(ids.Select(id => ConfirmAsync(Guid.NewGuid(), id)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Accepted);
        foreach (var rejected in responses.Where(r => r.StatusCode != HttpStatusCode.Accepted))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            Assert.Equal("InsufficientQuota", (await rejected.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        }

        await AssertReservedAsync("P-002", 1000.00m, movements: 1, outboxMessages: 1);
    }

    [Fact]
    public async Task Confirm_AnotherSuppliersQuoteAndNonexistentQuote_ReturnTheSame404()
    {
        await SignInAsync("proveedor2@demo.test");
        var foreignId = await QuoteAsync("C-201");
        await SignInAsync("proveedor1@demo.test");

        var foreign = await ConfirmAsync(Guid.NewGuid(), foreignId);
        var missing = await ConfirmAsync(Guid.NewGuid(), foreignId + 1000);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
        Assert.Equal("NegotiationNotFound", (await foreign.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(foreignId, NegotiationStatus.QUOTED);
    }

    [Fact]
    public async Task Confirm_AsOperator_Returns403()
    {
        await SignInAsync("proveedor1@demo.test");
        var negotiationId = await QuoteAsync("C-101");
        await SignInAsync("operador@demo.test");

        var response = await ConfirmAsync(Guid.NewGuid(), negotiationId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("UnauthorizedUser", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
    }

    [Fact]
    public async Task Confirm_WithoutToken_Returns401()
    {
        var response = await ConfirmAsync(Guid.NewGuid(), 1);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "negotiationId": 0 }""")]
    [InlineData("""{ "negotiationId": "abc" }""")]
    [InlineData("no es json")]
    public async Task Confirm_InvalidBody_Returns400(string body)
    {
        await SignInAsync("proveedor1@demo.test");

        using var request = new HttpRequestMessage(HttpMethod.Post, Path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidRequest", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
    }

    private static Invoice NewInvoice(string code, decimal amount, long supplierId, string payer = "P-001") =>
        // Vence a 30 dias de la fecha valor 2026-03-02.
        new() { Payer = payer, SupplierId = supplierId, Code = code, Amount = amount, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE };

    private async Task<long> QuoteAsync(params string[] invoices)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/quote_invoices") { Content = JsonContent.Create(new { invoices }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!.NegotiationId!.Value;
    }

    private async Task<HttpResponseMessage> ConfirmAsync(Guid key, long negotiationId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = JsonContent.Create(new { negotiationId }) };
        request.Headers.Add("Idempotency-Key", key.ToString());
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

    /// <summary>
    /// RN-12: cupo reservado del pagador, nunca sobre el limite, y cuantos movimientos y mensajes de desembolso hay.
    /// </summary>
    private Task AssertReservedAsync(string payerCode, decimal reserved, int movements, int outboxMessages) =>
        WithDbAsync(async db =>
        {
            var payer = await db.Payers.AsNoTracking().SingleAsync(p => p.Code == payerCode);
            Assert.Equal(reserved, payer.ReservedQuota);
            Assert.True(payer.ReservedQuota + payer.UsedQuota <= payer.LimitQuota);
            Assert.Equal(movements, await db.QuotaMovements.CountAsync());
            Assert.Equal(outboxMessages, await db.OutboxMessages.CountAsync());
        });
}
