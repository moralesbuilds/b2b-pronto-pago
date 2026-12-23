using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-02 / RN-01 a RN-10 / RN-18 / RN-19 / RN-20: POST /quote_invoices con el reloj del negocio arrancando en
/// lunes 2026-03-02 10:00 (UTC-5), por lo que la fecha valor es 2026-03-02.
/// </summary>
public class QuoteInvoicesEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Path = "/quote_invoices";

    private record TokenResponse(string Token);
    private record ErrorResponse(string Code, string Message);
    private record Reason(string Code, string Message);
    private record Totals(decimal Amount, decimal Discount, decimal Commission, decimal Net);
    private record Item(string Invoice, decimal? Amount, DateOnly? DueDate, int? TermDays, decimal? AnnualRate,
        decimal? Discount, decimal? Commission, decimal? Net, List<Reason>? Errors);
    private record QuoteResponse(string Result, List<Item> Invoices, long? NegotiationId, DateOnly? ValueDate,
        DateTimeOffset? ExpiresAt, Totals? Totals, DateTimeOffset? QuotedAt);

    private static readonly DateTimeOffset BusinessStart = new(2026, 3, 2, 10, 0, 0, TimeSpan.FromHours(-5));

    private long _supplier1Id;

    public override async Task InitializeAsync()
    {
        // Parte de una base limpia: la migracion de datos semilla carga facturas que alterarian los resultados.
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        _supplier1Id = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;
        var supplier2Id = (await db.Users.SingleAsync(u => u.Provider == "S-002")).Id;

        db.Payers.AddRange(new Payer { Code = "P-001", LimitQuota = 50000m }, new Payer { Code = "P-002", LimitQuota = 50000m });
        db.Invoices.AddRange(
            NewInvoice("Q-101", 1000.00m, new(2026, 4, 1), _supplier1Id),             // 30 dias
            NewInvoice("Q-102", 1006.00m, new(2026, 4, 1), _supplier1Id),             // 30 dias, descuento 7,545 -> 7,55
            NewInvoice("Q-103", 12000.00m, new(2026, 6, 10), _supplier1Id),           // 100 dias
            NewInvoice("Q-104", 1000.00m, new(2026, 3, 11), _supplier1Id),            // 9 dias: TERM_TOO_SHORT
            NewInvoice("Q-105", 1000.00m, new(2026, 4, 1), _supplier1Id, InvoiceStatus.NEGOTIATED),
            NewInvoice("Q-106", 1000.00m, new(2026, 4, 1), _supplier1Id, payer: "P-002"),
            NewInvoice("Q-201", 5000.00m, new(2026, 4, 1), supplier2Id));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Quote_ValidBatch_Returns201WithDetailTotalsAndStoresQuotedNegotiation()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await PostAsync(Guid.NewGuid(), "Q-101", "Q-102", "Q-103");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();
        Assert.NotNull(quote);
        Assert.Equal("ok", quote.Result);
        Assert.Equal(new DateOnly(2026, 3, 2), quote.ValueDate);
        Assert.Collection(quote.Invoices,
            i => Assert.Equal(new Item("Q-101", 1000.00m, new(2026, 4, 1), 30, 0.09m, 7.50m, 5.00m, 987.50m, null), i),
            i => Assert.Equal(new Item("Q-102", 1006.00m, new(2026, 4, 1), 30, 0.09m, 7.55m, 5.03m, 993.42m, null), i),
            i => Assert.Equal(new Item("Q-103", 12000.00m, new(2026, 6, 10), 100, 0.135m, 450.00m, 60.00m, 11490.00m, null), i));
        // RN-01: los totales suman los valores ya redondeados.
        Assert.Equal(new Totals(14006.00m, 465.05m, 70.03m, 13470.92m), quote.Totals);

        // RN-10: el reloj avanza en tiempo real desde las 10:00, asi que vence 15 minutos despues de "ahora".
        Assert.NotNull(quote.ExpiresAt);
        Assert.Equal(TimeSpan.FromHours(-5), quote.ExpiresAt.Value.Offset);
        Assert.InRange(quote.ExpiresAt.Value, BusinessStart.AddMinutes(15), BusinessStart.AddMinutes(20));
        // La hora de la cotizacion viene en hora del negocio para que el cliente calcule la vigencia restante.
        Assert.NotNull(quote.QuotedAt);
        Assert.Equal(TimeSpan.FromHours(-5), quote.QuotedAt.Value.Offset);
        Assert.Equal(Negotiation.QuoteValidity, quote.ExpiresAt.Value - quote.QuotedAt.Value);

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var negotiation = await db.Negotiations.AsNoTracking()
            .Include(n => n.Invoices).ThenInclude(ni => ni.Invoice)
            .Include(n => n.Events)
            .SingleAsync();
        Assert.Equal(quote.NegotiationId, negotiation.Id);
        Assert.Equal(NegotiationStatus.QUOTED, negotiation.Status);
        Assert.Equal(_supplier1Id, negotiation.SupplierId);
        Assert.Equal("P-001", negotiation.Payer);
        Assert.Equal(new DateOnly(2026, 3, 2), negotiation.ValueDate);
        Assert.Equal((14006.00m, 465.05m, 70.03m, 13470.92m),
            (negotiation.TotalAmount, negotiation.TotalDiscount, negotiation.TotalCommission, negotiation.TotalNet));
        // La base guarda microsegundos; .NET, decimas de microsegundo.
        Assert.True((quote.ExpiresAt.Value - negotiation.ExpiresAt).Duration() < TimeSpan.FromMilliseconds(1));
        Assert.Equal(Negotiation.QuoteValidity, negotiation.ExpiresAt - negotiation.QuotedAt);
        Assert.Equal(["Q-101", "Q-102", "Q-103"], negotiation.Invoices.Select(ni => ni.Invoice.Code).Order());
        var line = negotiation.Invoices.Single(ni => ni.Invoice.Code == "Q-102");
        Assert.Equal((1006.00m, 30, 0.09m, 7.55m, 5.03m, 993.42m),
            (line.Amount, line.TermDays, line.AnnualRate, line.Discount, line.Commission, line.Net));

        // RN-20: el nacimiento en QUOTED queda registrado con actor y correlacion.
        var evt = Assert.Single(negotiation.Events);
        Assert.Equal(NegotiationEventType.STATUS_CHANGED, evt.EventType);
        Assert.Null(evt.FromStatus);
        Assert.Equal(NegotiationStatus.QUOTED, evt.ToStatus);
        Assert.Equal(nameof(NegotiationActor.SUPPLIER), evt.Actor);
        Assert.False(string.IsNullOrWhiteSpace(evt.CorrelationId));

        // RN-10: cotizar no reserva nada.
        Assert.All(await db.Invoices.Where(i => new[] { "Q-101", "Q-102", "Q-103" }.Contains(i.Code)).ToListAsync(),
            i => Assert.Equal(InvoiceStatus.AVAILABLE, i.Status));
        Assert.Equal(0m, (await db.Payers.SingleAsync(p => p.Code == "P-001")).ReservedQuota);
    }

    [Fact]
    public async Task Quote_BatchWithIneligibleInvoices_Returns422ExplainingEachInvoiceAndStoresNothing()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await PostAsync(Guid.NewGuid(), "Q-101", "Q-104", "Q-105", "Q-201", "X-999");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();
        Assert.NotNull(quote);
        Assert.Equal("failed", quote.Result);
        Assert.Null(quote.NegotiationId);
        Assert.Null(quote.Totals);
        Assert.Null(quote.ExpiresAt);
        Assert.Null(quote.QuotedAt);
        Assert.Collection(quote.Invoices,
            i =>
            {
                Assert.Equal("Q-101", i.Invoice);
                Assert.Equal(987.50m, i.Net);
                Assert.Null(i.Errors);
            },
            i => AssertFailed(i, "Q-104", "TERM_TOO_SHORT"),
            i => AssertFailed(i, "Q-105", "NOT_AVAILABLE"),
            // Una factura ajena responde igual que una inexistente.
            i => AssertFailed(i, "Q-201", "INVOICE_NOT_FOUND"),
            i => AssertFailed(i, "X-999", "INVOICE_NOT_FOUND"));

        await AssertNoNegotiationsAsync();
    }

    [Fact]
    public async Task Quote_RepeatedInvoice_Returns422DuplicateInvoice()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await PostAsync(Guid.NewGuid(), "Q-101", "Q-102", "Q-101");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();
        Assert.NotNull(quote);
        Assert.Equal(["Q-101", "Q-102"], quote.Invoices.Select(i => i.Invoice));
        AssertFailed(quote.Invoices[0], "Q-101", "DUPLICATE_INVOICE");
        Assert.Null(quote.Invoices[1].Errors);
        await AssertNoNegotiationsAsync();
    }

    [Fact]
    public async Task Quote_InvoicesFromDifferentPayers_Returns422PayerMismatch()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await PostAsync(Guid.NewGuid(), "Q-101", "Q-106");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();
        Assert.NotNull(quote);
        Assert.Null(quote.Invoices[0].Errors);
        AssertFailed(quote.Invoices[1], "Q-106", "PAYER_MISMATCH");
        await AssertNoNegotiationsAsync();
    }

    [Fact]
    public async Task Quote_InvoiceInAnActiveQuote_Returns422InActiveNegotiation()
    {
        await SignInAsync("proveedor1@demo.test");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(Guid.NewGuid(), "Q-101")).StatusCode);

        var response = await PostAsync(Guid.NewGuid(), "Q-101", "Q-102");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();
        Assert.NotNull(quote);
        AssertFailed(quote.Invoices[0], "Q-101", "IN_ACTIVE_NEGOTIATION");
    }

    [Fact]
    public async Task Quote_InvoiceInAnExpiredQuote_CanBeQuotedAgain()
    {
        await SignInAsync("proveedor1@demo.test");
        await AddExpiredQuoteAsync("Q-101");

        var response = await PostAsync(Guid.NewGuid(), "Q-101");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Quote_SameKeyRepeated_ReturnsSameResponseWithoutCreatingAnotherNegotiation()
    {
        await SignInAsync("proveedor1@demo.test");
        var key = Guid.NewGuid();

        var first = await PostAsync(key, "Q-101");
        var second = await PostAsync(key, "Q-101");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Negotiations.CountAsync());
        Assert.Equal(1, await db.NegotiationEvents.CountAsync());
    }

    [Fact]
    public async Task Quote_ConcurrentQuotesOfTheSameInvoice_OnlyOneSucceeds()
    {
        await SignInAsync("proveedor1@demo.test");

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(Guid.NewGuid(), "Q-101", "Q-102")));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode));

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Negotiations.CountAsync());
    }

    [Fact]
    public async Task Quote_WithoutIdempotencyKey_Returns400()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await Client.PostAsJsonAsync(Path, new { invoices = new[] { "Q-101" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("MissingIdempotencyKey", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertNoNegotiationsAsync();
    }

    [Fact]
    public async Task Quote_AsOperator_Returns403()
    {
        await SignInAsync("operador@demo.test");

        var response = await PostAsync(Guid.NewGuid(), "Q-101");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("UnauthorizedUser", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
    }

    [Fact]
    public async Task Quote_WithoutToken_Returns401()
    {
        var response = await PostAsync(Guid.NewGuid(), "Q-101");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Quote_BatchSizeOutOfRange_Returns400(int count)
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await PostAsync(Guid.NewGuid(), Enumerable.Range(1, count).Select(i => $"X-{i:000}").ToArray());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidBatchSize", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "invoices": ["Q-101", ""] }""")]
    [InlineData("no es json")]
    public async Task Quote_InvalidBody_Returns400(string body)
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

    private static Invoice NewInvoice(string code, decimal amount, DateOnly due, long supplierId,
        InvoiceStatus status = InvoiceStatus.AVAILABLE, string payer = "P-001") =>
        new() { Payer = payer, SupplierId = supplierId, Code = code, Amount = amount, DueDate = due, Status = status };

    private static void AssertFailed(Item item, string code, string errorCode)
    {
        Assert.Equal(code, item.Invoice);
        Assert.Null(item.Net);
        Assert.NotNull(item.Errors);
        Assert.Contains(item.Errors, e => e.Code == errorCode && !string.IsNullOrWhiteSpace(e.Message));
    }

    private async Task<HttpResponseMessage> PostAsync(Guid key, params string[] invoices)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = JsonContent.Create(new { invoices }) };
        request.Headers.Add("Idempotency-Key", key.ToString());
        return await Client.SendAsync(request);
    }

    private async Task SignInAsync(string username)
    {
        var response = await Client.PostAsJsonAsync("/signin", new { username });
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.Token);
    }

    private async Task AssertNoNegotiationsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.Negotiations.CountAsync());
        Assert.Equal(0, await db.NegotiationEvents.CountAsync());
    }

    /// <summary>
    /// Cotizacion que sigue en QUOTED (nadie la paso a EXPIRED) pero cuya vigencia ya paso.
    /// </summary>
    private async Task AddExpiredQuoteAsync(string invoiceCode)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var invoice = await db.Invoices.SingleAsync(i => i.Code == invoiceCode);
        var quotedAt = BusinessStart.AddHours(-1).ToUniversalTime();

        db.Negotiations.Add(new Negotiation
        {
            Payer = invoice.Payer, SupplierId = invoice.SupplierId, ValueDate = new DateOnly(2026, 3, 2),
            TotalAmount = invoice.Amount, TotalDiscount = 10m, TotalCommission = 5m, TotalNet = invoice.Amount - 15m,
            QuotedAt = quotedAt, ExpiresAt = quotedAt + Negotiation.QuoteValidity,
            Invoices =
            [
                new NegotiationInvoice
                {
                    InvoiceId = invoice.Id, Amount = invoice.Amount, TermDays = 30, AnnualRate = 0.09m,
                    Discount = 10m, Commission = 5m, Net = invoice.Amount - 15m,
                },
            ],
        });
        await db.SaveChangesAsync();
    }
}
