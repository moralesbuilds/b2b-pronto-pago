using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Auth;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;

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

    private static IResult InvalidCredentials() =>
        Results.Json(new ErrorResponse("InvalidCredentials", "Credenciales invalidas"),
            statusCode: StatusCodes.Status401Unauthorized);
}
