using System.Net;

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
        var response = await Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        
        var content = await response.Content.ReadAsStringAsync();
        Assert.Equal("Unhealthy", content);
    }
}
