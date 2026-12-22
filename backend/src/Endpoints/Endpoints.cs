namespace ProntoPago.Backend.Endpoints;

public static class Endpoints
{
    public static void MapProntoPagoApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", () => "OkDokie").WithName("HealthCheck");
    }
}