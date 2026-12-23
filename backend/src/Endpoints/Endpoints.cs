using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using ProntoPago.Backend.Auth;
using ProntoPago.Backend.Services;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Endpoints;

public static class Endpoints
{
    /// <summary>
    /// Tiempo maximo que se espera la conexion con la base de datos antes de declarar el servicio no saludable.
    /// </summary>
    private static readonly TimeSpan HealthCheckTimeout = TimeSpan.FromSeconds(3);

    public static void MapProntoPagoApi(this IEndpointRouteBuilder app)
    {
        // RN-19: /health esta exenta de autenticacion.
        app.MapGet("/health", HealthCheckAsync).WithName("HealthCheck").AllowAnonymous();

        // RF-F1: ingreso simple solo con el nombre de usuario (sin contrasena, es un demo).
        app.MapPost("/signin", SignInAsync).WithName("SignIn").AllowAnonymous();

        // RF-01: facturas del proveedor autenticado con su elegibilidad (RN-08).
        app.MapGet("/invoices", ListInvoicesAsync).WithName("ListInvoices").RequireAuthorization();

        // RF-02: cotizar un lote de facturas. Es una escritura: exige Idempotency-Key (RN-18).
        app.MapPost("/quote_invoices", QuoteInvoicesAsync).WithName("QuoteInvoices").RequireAuthorization();
    }

    /// <summary>
    /// Saludable (200 "OK") si el backend logra conectarse con la base de datos;
    /// no saludable (503 "Unhealthy") si no puede o si se agota el tiempo de espera.
    /// </summary>
    private static async Task<IResult> HealthCheckAsync(AppDbContext db, ILogger<AppDbContext> logger, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HealthCheckTimeout);

        try
        {
            if (await db.Database.CanConnectAsync(timeout.Token))
                return Results.Text("OK");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Health check: fallo la conexion con la base de datos");
        }

        return Results.Text("Unhealthy", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// 200 con un token JWT firmado si el usuario existe; 401 "InvalidCredentials" si no existe,
    /// si el nombre esta en blanco o si el cuerpo esta vacio o no es JSON valido.
    /// </summary>
    private static async Task<IResult> SignInAsync(HttpRequest request, AppDbContext db, TokenService tokens, CancellationToken ct)
    {
        // El cuerpo se lee a mano para responder 401 (y no 400/415) cuando falta o no es JSON valido.
        SignInRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<SignInRequest>(ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            body = null;
        }

        var username = body?.Username?.Trim();
        if (string.IsNullOrEmpty(username))
            return InvalidCredentials();

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Username == username, ct);
        if (user is null)
            return InvalidCredentials();

        return Results.Ok(new SignInResponse(tokens.CreateToken(user)));
    }

    /// <summary>
    /// 200 con las facturas del proveedor autenticado, la fecha valor (RN-02), el plazo (RN-03) y la elegibilidad (RN-08).
    /// 403 "UnauthorizedUser" si quien consulta no es un proveedor. Sin token valido el middleware responde 401.
    /// </summary>
    private static async Task<IResult> ListInvoicesAsync(
        ClaimsPrincipal principal, AppDbContext db, IBusinessClock clock, BusinessCalendar calendar, CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var now = clock.Now;
        var valueDate = calendar.ValueDateFor(DateOnly.FromDateTime(now.DateTime));

        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId)
            .OrderBy(i => i.Id)
            .ToListAsync(ct);

        // Facturas retenidas por una negociacion activa del proveedor; una cotizacion vencida ya no las retiene.
        var inActiveNegotiation = (await db.Negotiations.AsNoTracking()
            .Where(n => n.SupplierId == supplierId)
            .Where(Negotiation.HoldsInvoicesAt(now))
            .SelectMany(n => n.Invoices.Select(ni => ni.InvoiceId))
            .ToListAsync(ct))
            .ToHashSet();

        var items = invoices.Select(invoice =>
        {
            var result = InvoiceEligibility.Evaluate(invoice, valueDate, inActiveNegotiation.Contains(invoice.Id));
            return new InvoiceItem(invoice.Id, invoice.Code, invoice.Amount, invoice.DueDate, invoice.Status.ToString(),
                result.TermDays, result.Eligible, result.Reasons);
        }).ToList();

        return Results.Ok(new InvoiceListResponse(valueDate, items));
    }

    /// <summary>
    /// RF-02: cotiza un lote de facturas del proveedor autenticado.
    /// <list type="bullet">
    /// <item>201 "ok": todas las facturas son validas; se guarda la negociacion en QUOTED con su evento (RN-20).</item>
    /// <item>422 "failed": alguna factura falla; se explica cada una y no se guarda nada (RN-09).</item>
    /// <item>400 "InvalidRequest" / "InvalidBatchSize": cuerpo invalido o lote fuera de 1 a 50 facturas.</item>
    /// <item>400 / 422 de <see cref="IdempotencyService"/>: falta la Idempotency-Key o se reuso en otra ruta.</item>
    /// <item>403 "UnauthorizedUser": quien cotiza no es un proveedor. Sin token valido el middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> QuoteInvoicesAsync(
        HttpRequest request, ClaimsPrincipal principal, AppDbContext db, IdempotencyService idempotency, QuoteService quotes,
        CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        QuoteInvoicesRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<QuoteInvoicesRequest>(ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            body = null;
        }

        if (body?.Invoices is null || body.Invoices.Any(string.IsNullOrWhiteSpace))
            return Results.BadRequest(new ErrorResponse("InvalidRequest",
                "El cuerpo debe ser { \"invoices\": [\"<codigo de factura>\", ...] } sin codigos vacios"));

        if (body.Invoices.Count is 0 or > QuoteService.MaxInvoicesPerBatch)
            return Results.BadRequest(new ErrorResponse("InvalidBatchSize",
                $"El lote debe tener de 1 a {QuoteService.MaxInvoicesPerBatch} facturas"));

        var codes = body.Invoices.Select(code => code!.Trim()).ToList();
        // RN-20: la traza W3C de la solicitud (respeta la cabecera traceparent) une el evento con los logs.
        var correlationId = Activity.Current?.TraceId.ToHexString() ?? request.HttpContext.TraceIdentifier;

        return await idempotency.ExecuteAsync(request, supplierId,
            token => quotes.QuoteAsync(supplierId, codes, correlationId, token), ct);
    }

    /// <summary>
    /// RN-19: el proveedor se toma del token, nunca de la solicitud. Devuelve su Users.Id, o un 403 si quien
    /// llama no es un proveedor o su codigo no corresponde a un usuario proveedor.
    /// </summary>
    private static async Task<(long SupplierId, IResult? Forbidden)> ResolveSupplierAsync(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (principal.FindFirstValue(AppClaims.Role) != nameof(UserRole.SUPPLIER))
            return (0, Results.Json(new ErrorResponse("UnauthorizedUser", "No puede acceder a esta funcionalidad como Operador"),
                statusCode: StatusCodes.Status403Forbidden));

        var providerCode = principal.FindFirstValue(AppClaims.SupplierId);
        var supplierId = await db.Users.AsNoTracking()
            .Where(u => u.Provider == providerCode && u.Role == UserRole.SUPPLIER)
            .Select(u => (long?)u.Id)
            .SingleOrDefaultAsync(ct);

        return supplierId is { } id
            ? (id, null)
            : (0, Results.Json(new ErrorResponse("UnauthorizedUser", "El usuario no esta asociado a un proveedor"),
                statusCode: StatusCodes.Status403Forbidden));
    }

    private static IResult InvalidCredentials() =>
        Results.Json(new ErrorResponse("InvalidCredentials", "Credenciales invalidas"),
            statusCode: StatusCodes.Status401Unauthorized);
}
