using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-07 / RN-01 / RN-12 / RN-19: GET /available_quota.
/// </summary>
public class AvailableQuotaEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Path = "/available_quota";

    private record ErrorResponse(string Code, string Message);
    private record QuotaResponse(string PayerId, string Limit, string Reserved, string Used, string Available);

    public override async Task InitializeAsync()
    {
        // Parte de una base limpia: la migracion de datos semilla carga pagadores y facturas.
        await Factory.ResetDatabaseAsync();
    }

    private async Task SeedPayerAsync(decimal limit, decimal reserved = 0m, decimal used = 0m)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = limit, ReservedQuota = reserved, UsedQuota = used });
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("proveedor1@demo.test")]
    [InlineData("operador@demo.test")]
    public async Task Get_AnyRole_ReturnsPayerTotalsAsTwoDecimalStrings(string username)
    {
        await SeedPayerAsync(limit: 50000m, reserved: 2006.5m, used: 1000m);
        await SignInAsync(username);

        var response = await Client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // RN-01: los montos son texto con 2 decimales exactos, no numeros JSON.
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.String, json.RootElement.GetProperty("available").ValueKind);

        var quota = await response.Content.ReadFromJsonAsync<QuotaResponse>();
        Assert.Equal(new QuotaResponse("P-001", "50000.00", "2006.50", "1000.00", "46993.50"), quota);
    }

    [Fact]
    public async Task Get_AfterConfirmingAQuote_ReflectsTheReservation()
    {
        await SeedPayerAsync(limit: 50000m);

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var supplierId = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;
            db.Invoices.Add(new Invoice
            {
                Code = "Q-101", Payer = "P-001", SupplierId = supplierId, Amount = 1006.00m,
                DueDate = new DateOnly(2026, 4, 1), Status = InvoiceStatus.AVAILABLE,
            });
            await db.SaveChangesAsync();
        }

        await SignInAsync("proveedor1@demo.test");
        var quote = await PostAsync("/quote_invoices", new { invoices = new[] { "Q-101" } });
        var negotiationId = (await quote.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("negotiationId").GetInt64();
        var confirm = await PostAsync("/confirm_quote", new { negotiationId });
        Assert.Equal(HttpStatusCode.Accepted, confirm.StatusCode);

        var quota = await Client.GetFromJsonAsync<QuotaResponse>(Path);

        // RN-12: se reserva el valor de la factura (no el neto).
        Assert.Equal(new QuotaResponse("P-001", "50000.00", "1006.00", "0.00", "48994.00"), quota);
    }

    [Fact]
    public async Task Get_QuotaFullyUsed_ReturnsZeroAvailable()
    {
        await SeedPayerAsync(limit: 1000m, reserved: 400m, used: 600m);
        await SignInAsync("operador@demo.test");

        var quota = await Client.GetFromJsonAsync<QuotaResponse>(Path);

        Assert.Equal("0.00", quota!.Available);
    }

    [Fact]
    public async Task Get_NoPayer_Returns404()
    {
        await SignInAsync("operador@demo.test");

        var response = await Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("PayerNotFound", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
    }

    [Fact]
    public async Task Get_WithoutToken_Returns401()
    {
        await SeedPayerAsync(limit: 50000m);

        var response = await Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<HttpResponseMessage> PostAsync(string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await Client.SendAsync(request);
    }
}
