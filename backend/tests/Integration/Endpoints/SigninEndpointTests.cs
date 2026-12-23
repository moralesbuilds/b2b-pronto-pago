using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;

namespace ProntoPago.Backend.Tests.Integration.Endpoints;

public class SignInEndpointTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private record TokenResponse(string Token);
    private record ErrorResponse(string Code, string Message);
    
    [Fact]
    public async Task SignIn_WithValidCredentials_ReturnsOk()
    {
        var response = await Client.PostAsJsonAsync("/signin", new
        {
            username = "proveedor1@demo.test"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        
        var result = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotNull(result);
        Assert.NotEmpty(result.Token);

        var handler = new JwtSecurityTokenHandler();
        JwtSecurityToken token = handler.ReadJwtToken(result.Token);
        Assert.Equal("https://demo.test", token.Issuer);
        Assert.Contains("test-audience", token.Audiences);
        Assert.True(token.ValidTo > DateTime.UtcNow);
        
        Assert.Contains(token.Claims, c => c.Type == JwtRegisteredClaimNames.Sub && c.Value == "proveedor1@demo.test");
        Assert.Contains(token.Claims, c => c.Type == "role" && c.Value == "SUPPLIER");
        Assert.Contains(token.Claims, c => c.Type == "supplier_id" && c.Value == "S-001");
    }

    [Fact]
    public async Task SignIn_WithInvalidCredentials_ReturnsUnauthorized()
    {
        var response = await Client.PostAsJsonAsync("/signin", new
        {
            username = "proveedor1@demo.simulado"
        });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        
        var result = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.NotNull(result);
        Assert.Equal("InvalidCredentials", result.Code);
        Assert.Equal("Credenciales invalidas", result.Message);
    }

    [Theory]
    [InlineData("""{ "username": "" }""")]
    [InlineData("""{ "username": "   " }""")]
    [InlineData("""{}""")]
    [InlineData("")]
    [InlineData("no es json")]
    public async Task SignIn_WithBlankOrMissingBody_ReturnsUnauthorized(string body)
    {
        var response = await Client.PostAsync("/signin",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<ErrorResponse>();
        Assert.NotNull(result);
        Assert.Equal("InvalidCredentials", result.Code);
    }

    [Fact]
    public async Task SignIn_WithoutContentType_ReturnsUnauthorized()
    {
        var response = await Client.PostAsync("/signin", content: null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}