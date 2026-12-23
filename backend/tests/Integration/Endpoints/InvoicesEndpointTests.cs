using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-01 / RN-08 / RN-19: GET /invoices con el reloj fijado en lunes 2026-03-02 10:00 (UTC-5),
/// por lo que la fecha valor es 2026-03-02.
/// </summary>
public class InvoicesEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private record TokenResponse(string Token);
    private record ErrorResponse(string Code, string Message);
    private record Reason(string Code, string Message);
    private record Item(long Id, string Invoice, decimal Amount, DateOnly DueDate, string Status, int TermDays,
        bool Eligible, List<Reason> IneligibilityReasons);
    private record InvoiceList(DateOnly ValueDate, List<Item> Items);

    private static readonly DateTimeOffset BusinessNow = new(2026, 3, 2, 10, 0, 0, TimeSpan.FromHours(-5));

    /// <summary>
    /// Facturas del proveedor S-001: (codigo, monto, vencimiento, estado, motivos esperados, plazo esperado).
    /// </summary>
    private static readonly (string Code, decimal Amount, DateOnly Due, InvoiceStatus Status, string[] Reasons, int Term)[] Supplier1Invoices =
    [
        ("T-101", 1000.00m, new(2026, 4, 1), InvoiceStatus.AVAILABLE, [], 30),
        ("T-102", 1000.00m, new(2026, 3, 12), InvoiceStatus.AVAILABLE, [], 10),
        ("T-103", 1000.00m, new(2026, 3, 11), InvoiceStatus.AVAILABLE, ["TERM_TOO_SHORT"], 9),
        ("T-104", 1000.00m, new(2026, 6, 30), InvoiceStatus.AVAILABLE, [], 120),
        ("T-105", 1000.00m, new(2026, 7, 1), InvoiceStatus.AVAILABLE, ["TERM_TOO_LONG"], 121),
        ("T-106", 99.99m, new(2026, 4, 1), InvoiceStatus.AVAILABLE, ["AMOUNT_TOO_LOW"], 30),
        ("T-107", 100.00m, new(2026, 4, 1), InvoiceStatus.AVAILABLE, [], 30),
        ("T-108", 1000.00m, new(2026, 4, 1), InvoiceStatus.NEGOTIATED, ["NOT_AVAILABLE"], 30),
        ("T-109", 50.00m, new(2026, 3, 5), InvoiceStatus.BLOCKED, ["NOT_AVAILABLE", "TERM_TOO_SHORT", "AMOUNT_TOO_LOW"], 3),
        // En una negociacion CONFIRMED (activa).
        ("T-110", 1000.00m, new(2026, 4, 1), InvoiceStatus.AVAILABLE, ["IN_ACTIVE_NEGOTIATION"], 30),
        // En una negociacion QUOTED (activa).
        ("T-111", 1000.00m, new(2026, 4, 1), InvoiceStatus.AVAILABLE, ["IN_ACTIVE_NEGOTIATION"], 30),
        // En una negociacion QUOTED cuya cotizacion ya vencio (RN-10): no la retiene.
        ("T-112", 1000.00m, new(2026, 4, 1), InvoiceStatus.AVAILABLE, [], 30),
    ];

    private static readonly string[] Supplier2Codes = ["T-201", "T-202"];

    public override async Task InitializeAsync()
    {
        // Parte de una base limpia: la migracion de datos semilla carga facturas que alterarian los resultados.
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var supplier1 = await db.Users.SingleAsync(u => u.Provider == "S-001");
        var supplier2 = await db.Users.SingleAsync(u => u.Provider == "S-002");

        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = 50000m });

        var invoices = Supplier1Invoices
            .Select(i => new Invoice
            {
                Payer = "P-001", SupplierId = supplier1.Id, Code = i.Code, Amount = i.Amount, DueDate = i.Due, Status = i.Status,
            })
            .Concat(Supplier2Codes.Select(code => new Invoice
            {
                Payer = "P-001", SupplierId = supplier2.Id, Code = code, Amount = 5000m, DueDate = new(2026, 4, 1),
                Status = InvoiceStatus.AVAILABLE,
            }))
            .ToList();
        db.Invoices.AddRange(invoices);
        await db.SaveChangesAsync();

        AddNegotiation(db, supplier1.Id, invoices.Single(i => i.Code == "T-110"), NegotiationStatus.CONFIRMED);
        AddNegotiation(db, supplier1.Id, invoices.Single(i => i.Code == "T-111"), NegotiationStatus.QUOTED);
        AddNegotiation(db, supplier1.Id, invoices.Single(i => i.Code == "T-112"), NegotiationStatus.QUOTED,
            quotedAt: BusinessNow.AddHours(-1));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ListInvoices_AsSupplier_ReturnsOwnInvoicesWithEligibility()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await Client.GetAsync("/invoices");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<InvoiceList>();
        Assert.NotNull(result);
        Assert.Equal(new DateOnly(2026, 3, 2), result.ValueDate);
        Assert.Equal(Supplier1Invoices.Select(i => i.Code).Order(), result.Items.Select(i => i.Invoice).Order());

        foreach (var expected in Supplier1Invoices)
        {
            var item = result.Items.Single(i => i.Invoice == expected.Code);
            Assert.Equal(expected.Amount, item.Amount);
            Assert.Equal(expected.Due, item.DueDate);
            Assert.Equal(expected.Status.ToString(), item.Status);
            Assert.Equal(expected.Term, item.TermDays);
            Assert.Equal(expected.Reasons.Length == 0, item.Eligible);
            Assert.Equal(expected.Reasons, item.IneligibilityReasons.Select(r => r.Code));
            Assert.All(item.IneligibilityReasons, r => Assert.False(string.IsNullOrWhiteSpace(r.Message)));
        }
    }

    [Fact]
    public async Task ListInvoices_AsSupplier_ReturnsIneligibleInvoiceWithEveryReason()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await Client.GetAsync("/invoices");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<InvoiceList>();
        Assert.NotNull(result);

        // T-109: BLOCKED, 50,00 y vence 2026-03-05 (3 dias desde la fecha valor 2026-03-02).
        var item = Assert.Single(result.Items, i => i.Invoice == "T-109");
        Assert.False(item.Eligible);
        Assert.Equal("BLOCKED", item.Status);
        Assert.Equal(50.00m, item.Amount);
        Assert.Equal(3, item.TermDays);
        Assert.Collection(item.IneligibilityReasons,
            r => Assert.Equal(new Reason("NOT_AVAILABLE", "La factura no esta disponible (estado BLOCKED)."), r),
            r => Assert.Equal(new Reason("TERM_TOO_SHORT", "El plazo es de 3 dias; el minimo es 10."), r),
            r =>
            {
                Assert.Equal("AMOUNT_TOO_LOW", r.Code);
                Assert.False(string.IsNullOrWhiteSpace(r.Message));
            });
    }

    [Fact]
    public async Task ListInvoices_AsAnotherSupplier_DoesNotReturnOtherSuppliersInvoices()
    {
        await SignInAsync("proveedor2@demo.test");

        var response = await Client.GetAsync("/invoices");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<InvoiceList>();
        Assert.NotNull(result);
        Assert.Equal(Supplier2Codes, result.Items.Select(i => i.Invoice).Order());
        Assert.DoesNotContain(result.Items, i => Supplier1Invoices.Any(s => s.Code == i.Invoice));
    }

    [Fact]
    public async Task ListInvoices_AsOperator_ReturnsForbidden()
    {
        await SignInAsync("operador@demo.test");

        var response = await Client.GetAsync("/invoices");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.NotNull(result);
        Assert.Equal("UnauthorizedUser", result.Code);
        Assert.Equal("No puede acceder a esta funcionalidad como Operador", result.Message);
    }

    private async Task SignInAsync(string username)
    {
        var response = await Client.PostAsJsonAsync("/signin", new { username });
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.Token);
    }

    private static void AddNegotiation(AppDbContext db, long supplierId, Invoice invoice, NegotiationStatus status,
        DateTimeOffset? quotedAt = null)
    {
        var quoted = quotedAt ?? BusinessNow;
        var negotiation = new Negotiation
        {
            Payer = invoice.Payer,
            SupplierId = supplierId,
            ValueDate = new DateOnly(2026, 3, 2),
            TotalAmount = invoice.Amount,
            TotalDiscount = 10m,
            TotalCommission = 5m,
            TotalNet = invoice.Amount - 15m,
            QuotedAt = quoted.ToUniversalTime(),
            ExpiresAt = quoted.AddMinutes(15).ToUniversalTime(),
            Invoices =
            [
                new NegotiationInvoice
                {
                    InvoiceId = invoice.Id, Amount = invoice.Amount, TermDays = 30, AnnualRate = 0.12m,
                    Discount = 10m, Commission = 5m, Net = invoice.Amount - 15m,
                },
            ],
        };

        // Status solo cambia por la maquina de estados (RN-13).
        if (status == NegotiationStatus.CONFIRMED)
            negotiation.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER, BusinessNow.ToUniversalTime(), "test");

        db.Negotiations.Add(negotiation);
    }
}
