using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-04 / RN-19 / RN-20: GET /negotiations/{id} con el reloj del negocio arrancando en lunes 2026-03-02 10:00 (UTC-5).
/// </summary>
public class NegotiationDetailEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private record TokenResponse(string Token);
    private record ErrorResponse(string Code, string Message);
    private record InvoiceDetail(string Invoice, decimal Amount, DateOnly DueDate, int TermDays, decimal AnnualRate,
        decimal Discount, decimal Commission, decimal Net);
    private record EventDetail(long Id, string EventType, string? FromStatus, string ToStatus, string Actor,
        DateTimeOffset OccurredAt, string CorrelationId);
    private record Detail(long Id, string Status, string Payer, DateOnly ValueDate, decimal TotalAmount,
        decimal TotalDiscount, decimal TotalCommission, decimal TotalNet, DateTimeOffset QuotedAt,
        DateTimeOffset ExpiresAt, List<InvoiceDetail> Invoices, List<EventDetail> Events);

    private static readonly DateTimeOffset BusinessStart = new(2026, 3, 2, 10, 0, 0, TimeSpan.FromHours(-5));

    private long _confirmada;  // proveedor 1: QUOTED -> CONFIRMED, con 2 facturas
    private long _vencida;     // proveedor 1: QUOTED vencida (se muestra EXPIRED)
    private long _ajena;       // proveedor 2

    public override async Task InitializeAsync()
    {
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var supplier1Id = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;
        var supplier2Id = (await db.Users.SingleAsync(u => u.Provider == "S-002")).Id;
        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = 50000m });
        var invoice1 = NewInvoice(supplier1Id, "F-00001", 1000m, new DateOnly(2026, 4, 1));
        var invoice2 = NewInvoice(supplier1Id, "F-00002", 2000m, new DateOnly(2026, 5, 1));
        var invoice3 = NewInvoice(supplier1Id, "F-00003", 500m, new DateOnly(2026, 4, 15));
        var invoice4 = NewInvoice(supplier2Id, "F-00004", 9000m, new DateOnly(2026, 4, 1));
        db.Invoices.AddRange(invoice1, invoice2, invoice3, invoice4);
        await db.SaveChangesAsync();

        var quotedAt = BusinessStart.AddMinutes(-1);
        var confirmada = NewNegotiation(supplier1Id, quotedAt, BusinessStart.AddHours(12));
        confirmada.Invoices.Add(NewLine(invoice1, 30, 0.125m, 10.42m, 5m));
        confirmada.Invoices.Add(NewLine(invoice2, 60, 0.13m, 43.33m, 10m));
        confirmada.TotalAmount = 3000m;
        confirmada.TotalDiscount = 53.75m;
        confirmada.TotalCommission = 15m;
        confirmada.TotalNet = 2931.25m;
        confirmada.RecordQuoted(NegotiationActor.SUPPLIER, quotedAt.ToUniversalTime(), "corr-quote");
        confirmada.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER,
            quotedAt.AddSeconds(30).ToUniversalTime(), "corr-confirm"); // Npgsql solo acepta offset 0

        var vencida = NewNegotiation(supplier1Id, BusinessStart.AddHours(-2), BusinessStart.AddHours(-2).AddMinutes(15));
        vencida.Invoices.Add(NewLine(invoice3, 44, 0.125m, 7.64m, 2.5m));
        vencida.TotalAmount = 500m;
        vencida.TotalDiscount = 7.64m;
        vencida.TotalCommission = 2.5m;
        vencida.TotalNet = 489.86m;
        vencida.RecordQuoted(NegotiationActor.SUPPLIER, BusinessStart.AddHours(-2).ToUniversalTime(), "corr-old");

        var ajena = NewNegotiation(supplier2Id, quotedAt, BusinessStart.AddHours(12));
        ajena.Invoices.Add(NewLine(invoice4, 30, 0.125m, 93.75m, 45m));
        ajena.TotalAmount = 9000m;
        ajena.TotalDiscount = 93.75m;
        ajena.TotalCommission = 45m;
        ajena.TotalNet = 8861.25m;
        ajena.RecordQuoted(NegotiationActor.SUPPLIER, quotedAt.ToUniversalTime(), "corr-other");

        db.Negotiations.AddRange(confirmada, vencida, ajena);
        await db.SaveChangesAsync();

        (_confirmada, _vencida, _ajena) = (confirmada.Id, vencida.Id, ajena.Id);
    }

    [Fact]
    public async Task Get_OwnNegotiation_ReturnsDetailWithStoredAmountsAndTimelineNewestFirst()
    {
        await SignInAsync("proveedor1@demo.test");

        var detail = await GetDetailAsync(_confirmada);

        Assert.Equal(_confirmada, detail.Id);
        Assert.Equal("CONFIRMED", detail.Status);
        Assert.Equal("P-001", detail.Payer);
        Assert.Equal(new DateOnly(2026, 3, 2), detail.ValueDate);
        Assert.Equal((3000m, 53.75m, 15m, 2931.25m),
            (detail.TotalAmount, detail.TotalDiscount, detail.TotalCommission, detail.TotalNet));
        Assert.Equal(BusinessStart.AddMinutes(-1), detail.QuotedAt);
        Assert.Equal(TimeSpan.FromHours(-5), detail.QuotedAt.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), detail.ExpiresAt.Offset);

        // Montos y tasas guardados al cotizar, sin recalcular.
        Assert.Equal(
        [
            new InvoiceDetail("F-00001", 1000m, new DateOnly(2026, 4, 1), 30, 0.125m, 10.42m, 5m, 984.58m),
            new InvoiceDetail("F-00002", 2000m, new DateOnly(2026, 5, 1), 60, 0.13m, 43.33m, 10m, 1946.67m),
        ], detail.Invoices);

        // RN-20: del mas reciente al mas antiguo (Id descendente), con quien, cuando, estados y correlacion.
        Assert.Equal(2, detail.Events.Count);
        Assert.True(detail.Events[0].Id > detail.Events[1].Id);

        var confirm = detail.Events[0];
        Assert.Equal(("STATUS_CHANGED", "QUOTED", "CONFIRMED", "SUPPLIER", "corr-confirm"),
            (confirm.EventType, confirm.FromStatus, confirm.ToStatus, confirm.Actor, confirm.CorrelationId));
        Assert.Equal(BusinessStart.AddSeconds(-30), confirm.OccurredAt);
        Assert.Equal(TimeSpan.FromHours(-5), confirm.OccurredAt.Offset);

        var created = detail.Events[1];
        Assert.Null(created.FromStatus);
        Assert.Equal(("QUOTED", "corr-quote"), (created.ToStatus, created.CorrelationId));
    }

    [Fact]
    public async Task Get_ExpiredQuote_IsShownAsExpiredWithoutAddingEvents()
    {
        await SignInAsync("proveedor1@demo.test");

        var detail = await GetDetailAsync(_vencida);

        // RN-10: solo cambia el estado mostrado; la bitacora tiene unicamente la creacion.
        Assert.Equal("EXPIRED", detail.Status);
        var evt = Assert.Single(detail.Events);
        Assert.Equal("QUOTED", evt.ToStatus);
    }

    [Fact]
    public async Task Get_OtherSuppliersNegotiation_Returns404SameAsNonexistent()
    {
        await SignInAsync("proveedor1@demo.test");

        var foreign = await Client.GetAsync($"/negotiations/{_ajena}");
        var missing = await Client.GetAsync($"/negotiations/{_ajena + 1000}");

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        // Misma respuesta en ambos casos: no revela que la negociacion existe.
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
        var error = await foreign.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("NegotiationNotFound", error?.Code);
    }

    [Fact]
    public async Task Get_Operator_CanSeeAnySuppliersNegotiation()
    {
        await SignInAsync("operador@demo.test");

        var own = await GetDetailAsync(_confirmada);
        var other = await GetDetailAsync(_ajena);

        Assert.Equal(_confirmada, own.Id);
        Assert.Equal(_ajena, other.Id);
        Assert.Equal(8861.25m, other.TotalNet);
    }

    [Fact]
    public async Task Get_Operator_NonexistentNegotiation_Returns404()
    {
        await SignInAsync("operador@demo.test");

        var response = await Client.GetAsync($"/negotiations/{_ajena + 1000}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_NonNumericId_Returns404()
    {
        await SignInAsync("proveedor1@demo.test");

        // La restriccion {negotiationId:long} no enlaza la ruta.
        var response = await Client.GetAsync("/negotiations/abc");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_WithoutToken_Returns401()
    {
        var response = await Client.GetAsync($"/negotiations/{_confirmada}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static Invoice NewInvoice(long supplierId, string code, decimal amount, DateOnly dueDate) =>
        new()
        {
            Payer = "P-001", SupplierId = supplierId, Code = code, Amount = amount, DueDate = dueDate,
            Status = InvoiceStatus.AVAILABLE,
        };

    private static NegotiationInvoice NewLine(Invoice invoice, int termDays, decimal rate, decimal discount,
        decimal commission) =>
        new()
        {
            Invoice = invoice, Amount = invoice.Amount, TermDays = termDays, AnnualRate = rate, Discount = discount,
            Commission = commission, Net = invoice.Amount - discount - commission,
        };

    private static Negotiation NewNegotiation(long supplierId, DateTimeOffset quotedAt, DateTimeOffset expiresAt) =>
        new()
        {
            Payer = "P-001", SupplierId = supplierId, ValueDate = new DateOnly(2026, 3, 2),
            QuotedAt = quotedAt.ToUniversalTime(), ExpiresAt = expiresAt.ToUniversalTime(),
        };

    private async Task<Detail> GetDetailAsync(long id)
    {
        var response = await Client.GetAsync($"/negotiations/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<Detail>();
        Assert.NotNull(detail);
        return detail;
    }

    private async Task SignInAsync(string username)
    {
        var response = await Client.PostAsJsonAsync("/signin", new { username });
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.Token);
    }
}
