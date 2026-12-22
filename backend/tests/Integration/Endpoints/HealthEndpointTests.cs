using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProntoPago.Backend.Data;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

public class HealthEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    [Fact]
    public async Task HealthCheck_WithDatabase_ReturnsOk()
    {
        var response = await Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        
        var content = await response.Content.ReadAsStringAsync();
        Assert.Equal("OK", content);
    }
    
    [Fact]
    public async Task HealthCheck_WithoutDatabase_ReturnsUnhealthy()
    {
        // Se apunta el DbContext a un puerto cerrado para simular que la base de datos no esta disponible
        await using var unhealthyFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.AddDbContext<AppDbContext>(options =>
                    options.UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=1"));
            }));
        using var client = unhealthyFactory.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        
        var content = await response.Content.ReadAsStringAsync();
        Assert.Equal("Unhealthy", content);
    }
}
