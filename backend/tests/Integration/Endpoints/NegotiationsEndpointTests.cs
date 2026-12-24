using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

/// <summary>
/// RF-05 / RN-10 / RN-19: GET /negotiations con el reloj del negocio arrancando en lunes 2026-03-02 10:00 (UTC-5).
/// </summary>
public class NegotiationsEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Path = "/negotiations";

    private record ErrorResponse(string Code, string Message);
    private record Item(long Id, string Supplier, string Status, DateOnly ValueDate, decimal TotalAmount, decimal TotalDiscount,
        decimal TotalCommission, decimal TotalNet, DateTimeOffset QuotedAt, DateTimeOffset ExpiresAt);
    private record ListResponse(int Page, int PageSize, int TotalItems, int TotalPages, List<Item> Items);

    private const string Supplier1Name = "Proveedor Andino Demo S.A.";
    private const string Supplier2Name = "Distribuciones Litoral Demo Cía. Ltda.";

    private static readonly DateTimeOffset BusinessStart = new(2026, 3, 2, 10, 0, 0, TimeSpan.FromHours(-5));

    // Negociaciones del proveedor 1, de la ultima creada a la primera (orden esperado de la lista: Id descendente).
    private long _vigente;       // QUOTED, vence en 12 horas
    private long _empateMayor;   // QUOTED vencida; mismo QuotedAt que _empateMenor pero Id mayor
    private long _empateMenor;   // QUOTED vencida
    private long _confirmada;    // CONFIRMED con ExpiresAt pasado: no se muestra como EXPIRED
    private long _ajena;         // del proveedor 2

    public override async Task InitializeAsync()
    {
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var supplier1Id = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;
        var supplier2Id = (await db.Users.SingleAsync(u => u.Provider == "S-002")).Id;
        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = 50000m });
        await db.SaveChangesAsync();

        var confirmada = NewNegotiation(supplier1Id, BusinessStart.AddHours(-3), 4000m);
        confirmada.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER,
            BusinessStart.AddHours(-3).AddMinutes(5).ToUniversalTime(), "test"); // Npgsql solo acepta offset 0
        var empateMenor = NewNegotiation(supplier1Id, BusinessStart.AddHours(-2), 3000m);
        db.Negotiations.AddRange(confirmada, empateMenor);
        await db.SaveChangesAsync();

        // Se guarda despues para que su Id sea mayor con el mismo QuotedAt.
        var empateMayor = NewNegotiation(supplier1Id, BusinessStart.AddHours(-2), 2000m);
        var vigente = NewNegotiation(supplier1Id, BusinessStart.AddMinutes(-1), 1000m, expiresAt: BusinessStart.AddHours(12));
        var ajena = NewNegotiation(supplier2Id, BusinessStart.AddMinutes(-1), 9000m, expiresAt: BusinessStart.AddHours(12));
        db.Negotiations.AddRange(empateMayor, vigente, ajena);
        await db.SaveChangesAsync();

        (_vigente, _empateMayor, _empateMenor, _confirmada, _ajena) =
            (vigente.Id, empateMayor.Id, empateMenor.Id, confirmada.Id, ajena.Id);
    }

    [Fact]
    public async Task List_Supplier_ReturnsOnlyOwnNegotiationsNewestFirstWithAllFields()
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await Client.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var list = await response.Content.ReadFromJsonAsync<ListResponse>();
        Assert.NotNull(list);
        Assert.Equal((1, 20, 4, 1), (list.Page, list.PageSize, list.TotalItems, list.TotalPages));
        // Id descendente (orden de creacion). Nunca aparece la negociacion del proveedor 2.
        Assert.Equal([_vigente, _empateMayor, _empateMenor, _confirmada], list.Items.Select(i => i.Id));
        Assert.DoesNotContain(list.Items, i => i.Id == _ajena);

        var first = list.Items[0];
        Assert.Equal(new Item(_vigente, Supplier1Name, "QUOTED", new DateOnly(2026, 3, 2), 1000m, 10m, 5m, 985m,
            BusinessStart.AddMinutes(-1), BusinessStart.AddHours(12)), first);
        // Las horas vienen en hora del negocio, como en POST /quote_invoices.
        Assert.Equal(TimeSpan.FromHours(-5), first.QuotedAt.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), first.ExpiresAt.Offset);
    }

    [Fact]
    public async Task List_NegotiationCreatedAfterClockRewind_IsListedFirst()
    {
        // Al reiniciar el backend el reloj del negocio vuelve a Business__StartTime: una cotizacion nueva puede tener
        // un QuotedAt anterior al de las que ya existen. La lista sigue el orden de creacion, no QuotedAt.
        long nueva;
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var supplier1Id = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;
            var negotiation = NewNegotiation(supplier1Id, BusinessStart.AddHours(-5), 500m);
            db.Negotiations.Add(negotiation);
            await db.SaveChangesAsync();
            nueva = negotiation.Id;
        }

        await SignInAsync("proveedor1@demo.test");

        var list = await GetListAsync(Path);

        Assert.Equal([nueva, _vigente, _empateMayor, _empateMenor, _confirmada], list.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task List_OtherSupplier_DoesNotSeeNegotiationsOfSupplier1()
    {
        await SignInAsync("proveedor2@demo.test");

        var list = await GetListAsync(Path);

        var item = Assert.Single(list.Items);
        Assert.Equal(_ajena, item.Id);
        Assert.Equal(9000m, item.TotalAmount);
        Assert.Equal(1, list.TotalItems);
    }

    [Fact]
    public async Task List_ExpiredQuote_IsShownAsExpiredWithoutChangingStoredStatus()
    {
        await SignInAsync("proveedor1@demo.test");

        var statuses = (await GetListAsync(Path)).Items.ToDictionary(i => i.Id, i => i.Status);

        // RN-10: las cotizaciones vencidas se muestran EXPIRED; la vigente sigue QUOTED y la confirmada no cambia.
        Assert.Equal("QUOTED", statuses[_vigente]);
        Assert.Equal("EXPIRED", statuses[_empateMayor]);
        Assert.Equal("EXPIRED", statuses[_empateMenor]);
        Assert.Equal("CONFIRMED", statuses[_confirmada]);

        // Solo cambia lo que se muestra: en la base siguen en QUOTED.
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(NegotiationStatus.QUOTED, (await db.Negotiations.SingleAsync(n => n.Id == _empateMayor)).Status);
    }

    [Fact]
    public async Task List_WithPageAndPageSize_ReturnsRequestedPage()
    {
        await SignInAsync("proveedor1@demo.test");

        var page1 = await GetListAsync($"{Path}?page=1&pageSize=2");
        var page2 = await GetListAsync($"{Path}?page=2&pageSize=2");
        var page3 = await GetListAsync($"{Path}?page=3&pageSize=2");

        Assert.Equal((1, 2, 4, 2), (page1.Page, page1.PageSize, page1.TotalItems, page1.TotalPages));
        Assert.Equal([_vigente, _empateMayor], page1.Items.Select(i => i.Id));
        Assert.Equal([_empateMenor, _confirmada], page2.Items.Select(i => i.Id));
        // Una pagina despues de la ultima viene vacia, con los totales.
        Assert.Empty(page3.Items);
        Assert.Equal((3, 4, 2), (page3.Page, page3.TotalItems, page3.TotalPages));
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=-1")]
    [InlineData("page=abc")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("pageSize=1.5")]
    public async Task List_InvalidPagination_Returns400(string query)
    {
        await SignInAsync("proveedor1@demo.test");

        var response = await Client.GetAsync($"{Path}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("InvalidPagination", error?.Code);
    }

    [Fact]
    public async Task List_MaxPageSize_IsAccepted()
    {
        await SignInAsync("proveedor1@demo.test");

        var list = await GetListAsync($"{Path}?pageSize=100");

        Assert.Equal(100, list.PageSize);
        Assert.Equal(4, list.Items.Count);
    }

    [Fact]
    public async Task List_Operator_ReturnsNegotiationsOfAllSuppliersWithSupplierName()
    {
        await SignInAsync("operador@demo.test");

        var list = await GetListAsync(Path);

        // RN-19: el operador ve las de todos los proveedores, con el mismo orden que el proveedor.
        Assert.Equal(5, list.TotalItems);
        Assert.Equal([_ajena, _vigente, _empateMayor, _empateMenor, _confirmada], list.Items.Select(i => i.Id));
        Assert.Equal(Supplier2Name, list.Items[0].Supplier);
        Assert.All(list.Items.Skip(1), i => Assert.Equal(Supplier1Name, i.Supplier));
    }

    [Fact]
    public async Task List_Supplier_FilterByStatus_UsesDisplayedStatusAndOnlyOwnNegotiations()
    {
        await SignInAsync("proveedor1@demo.test");

        var expired = await GetListAsync($"{Path}?status=EXPIRED");
        var quoted = await GetListAsync($"{Path}?status=QUOTED");

        // RN-10: las QUOTED vencidas entran en EXPIRED y no en QUOTED; totalItems cuenta solo lo filtrado.
        Assert.Equal([_empateMayor, _empateMenor], expired.Items.Select(i => i.Id));
        Assert.Equal(2, expired.TotalItems);
        // RN-19: la QUOTED vigente del proveedor 2 no aparece.
        Assert.Equal([_vigente], quoted.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task List_Operator_FilterByStatus_PaginatesAfterFiltering()
    {
        await SignInAsync("operador@demo.test");

        var page2 = await GetListAsync($"{Path}?status=QUOTED&page=2&pageSize=1");

        // Solo las dos QUOTED vigentes (una por proveedor); las vencidas no cuentan.
        Assert.Equal((2, 2), (page2.TotalItems, page2.TotalPages));
        Assert.Equal(new[] { (_vigente, Supplier1Name) }, page2.Items.Select(i => (i.Id, i.Supplier)));
    }

    [Fact]
    public async Task List_InvalidStatus_Returns400()
    {
        await SignInAsync("operador@demo.test");

        var response = await Client.GetAsync($"{Path}?status=quoted");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.Equal("InvalidStatus", error?.Code);
    }

    [Fact]
    public async Task List_WithoutToken_Returns401()
    {
        var response = await Client.GetAsync(Path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// Cotizacion de 1 factura sin lineas: la lista no las lee. Por defecto vence a los 15 minutos de cotizarse.
    /// </summary>
    private static Negotiation NewNegotiation(long supplierId, DateTimeOffset quotedAt, decimal amount,
        DateTimeOffset? expiresAt = null) =>
        new()
        {
            Payer = "P-001", SupplierId = supplierId, ValueDate = new DateOnly(2026, 3, 2),
            TotalAmount = amount, TotalDiscount = 10m, TotalCommission = 5m, TotalNet = amount - 15m,
            QuotedAt = quotedAt.ToUniversalTime(),
            ExpiresAt = (expiresAt ?? quotedAt + Negotiation.QuoteValidity).ToUniversalTime(),
        };

    private async Task<ListResponse> GetListAsync(string url)
    {
        var response = await Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = await response.Content.ReadFromJsonAsync<ListResponse>();
        Assert.NotNull(list);
        return list;
    }
}
