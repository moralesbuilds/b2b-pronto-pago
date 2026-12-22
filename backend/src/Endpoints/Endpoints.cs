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
        // RN-19: /health esta exenta de autenticacion. La autenticacion aun no esta implementada;
        // cuando se agregue, esta ruta debe seguir siendo anonima (AllowAnonymous).
        app.MapGet("/health", HealthCheckAsync).WithName("HealthCheck");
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
}
