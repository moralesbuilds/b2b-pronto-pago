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
        if (principal.FindFirstValue(AppClaims.Role) != nameof(UserRole.SUPPLIER))
            return Results.Json(new ErrorResponse("UnauthorizedUser", "No puede acceder a esta funcionalidad como Operador"),
                statusCode: StatusCodes.Status403Forbidden);

        // RN-19: el proveedor se toma del token, nunca de la solicitud.
        var providerCode = principal.FindFirstValue(AppClaims.SupplierId);
        var supplierId = await db.Users.AsNoTracking()
            .Where(u => u.Provider == providerCode && u.Role == UserRole.SUPPLIER)
            .Select(u => (long?)u.Id)
            .SingleOrDefaultAsync(ct);
        if (supplierId is null)
            return Results.Json(new ErrorResponse("UnauthorizedUser", "El usuario no esta asociado a un proveedor"),
                statusCode: StatusCodes.Status403Forbidden);

        var valueDate = calendar.ValueDateFor(clock.Today);

        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId)
            .OrderBy(i => i.Id)
            .ToListAsync(ct);

        // Facturas retenidas por una negociacion activa del proveedor (equivale a Negotiation.IsActive, traducido a SQL).
        var inActiveNegotiation = (await db.NegotiationInvoices.AsNoTracking()
            .Where(ni => ni.Negotiation.SupplierId == supplierId
                         && Negotiation.ActiveStatuses.Contains(ni.Negotiation.Status))
            .Select(ni => ni.InvoiceId)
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

    private static IResult InvalidCredentials() =>
        Results.Json(new ErrorResponse("InvalidCredentials", "Credenciales invalidas"),
            statusCode: StatusCodes.Status401Unauthorized);
}
