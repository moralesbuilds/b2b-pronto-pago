using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ProntoPago.Backend.Auth;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Unit.Auth;

public class TokenServiceTests
{
    private const string Secret = "clave-de-pruebas-unitarias-de-al-menos-32-bytes";
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly JwtOptions Options = new()
    {
        Secret = Secret,
        Issuer = "https://demo.test",
        Audience = "test-audience",
        Lifetime = TimeSpan.FromMinutes(30),
    };

    private static readonly User Supplier = new()
    {
        Id = 1,
        Provider = "S-001",
        Name = "Proveedor Andino Demo S.A.",
        Username = "proveedor1@demo.test",
        Role = UserRole.SUPPLIER,
    };

    private static readonly User Operator = new()
    {
        Id = 3,
        Provider = null,
        Name = "Operador del banco",
        Username = "operador@demo.test",
        Role = UserRole.OPERATOR,
    };

    private readonly JsonWebTokenHandler _handler = new();

    private static TokenService CreateService(JwtOptions? options = null) =>
        new(Microsoft.Extensions.Options.Options.Create(options ?? Options), new FixedTimeProvider(Now));

    private JsonWebToken CreateAndRead(User user) =>
        _handler.ReadJsonWebToken(CreateService().CreateToken(user));

    private static TokenValidationParameters ValidationParameters(string secret) => new()
    {
        ValidIssuer = Options.Issuer,
        ValidAudience = Options.Audience,
        IssuerSigningKey = TokenService.CreateSigningKey(secret),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        // El reloj del servicio esta fijo en el pasado; la vigencia se prueba aparte
        ValidateLifetime = false,
    };

    [Fact]
    public void CreateToken_ForSupplier_IncludesIdentityRoleAndSupplierClaims()
    {
        var token = CreateAndRead(Supplier);

        Assert.Equal("proveedor1@demo.test", token.Subject);
        Assert.Equal("Proveedor Andino Demo S.A.", token.GetClaim(JwtRegisteredClaimNames.Name).Value);
        Assert.Equal("SUPPLIER", token.GetClaim(AppClaims.Role).Value);
        Assert.Equal("S-001", token.GetClaim(AppClaims.SupplierId).Value);
    }

    [Fact]
    public void CreateToken_ForOperator_OmitsSupplierClaim()
    {
        var token = CreateAndRead(Operator);

        Assert.Equal("operador@demo.test", token.Subject);
        Assert.Equal("OPERATOR", token.GetClaim(AppClaims.Role).Value);
        Assert.False(token.TryGetClaim(AppClaims.SupplierId, out _));
    }

    [Fact]
    public void CreateToken_UsesConfiguredIssuerAndAudience()
    {
        var token = CreateAndRead(Supplier);

        Assert.Equal("https://demo.test", token.Issuer);
        Assert.Equal(["test-audience"], token.Audiences);
    }

    [Fact]
    public void CreateToken_SetsTimesFromTimeProviderAndConfiguredLifetime()
    {
        var token = CreateAndRead(Supplier);

        Assert.Equal(Now.UtcDateTime, token.IssuedAt);
        Assert.Equal(Now.UtcDateTime, token.ValidFrom);
        Assert.Equal(Now.UtcDateTime.AddMinutes(30), token.ValidTo);
    }

    [Fact]
    public void CreateToken_WithDefaultLifetime_ExpiresInOneHour()
    {
        var options = new JwtOptions { Secret = Secret, Issuer = Options.Issuer, Audience = Options.Audience };
        var token = _handler.ReadJsonWebToken(CreateService(options).CreateToken(Supplier));

        Assert.Equal(Now.UtcDateTime.AddHours(1), token.ValidTo);
    }

    [Fact]
    public void CreateToken_GeneratesUniqueTokenIdEachTime()
    {
        var service = CreateService();

        var first = _handler.ReadJsonWebToken(service.CreateToken(Supplier));
        var second = _handler.ReadJsonWebToken(service.CreateToken(Supplier));

        Assert.True(Guid.TryParse(first.Id, out _));
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task CreateToken_IsSignedWithHs256AndValidatesWithSameSecret()
    {
        var jwt = CreateService().CreateToken(Supplier);

        var result = await _handler.ValidateTokenAsync(jwt, ValidationParameters(Secret));

        Assert.True(result.IsValid, result.Exception?.Message);
        Assert.Equal(SecurityAlgorithms.HmacSha256, _handler.ReadJsonWebToken(jwt).Alg);
    }

    [Fact]
    public async Task CreateToken_FailsValidationWithDifferentSecret()
    {
        var jwt = CreateService().CreateToken(Supplier);

        var result = await _handler.ValidateTokenAsync(jwt, ValidationParameters("otra-clave-distinta-de-al-menos-32-bytes!!"));

        Assert.False(result.IsValid);
        Assert.IsType<SecurityTokenInvalidSignatureException>(result.Exception, exactMatch: false);
    }

    [Theory]
    [InlineData("1234567890123456789012345678901", false)] // 31 bytes
    [InlineData("12345678901234567890123456789012", true)] // 32 bytes
    [InlineData("ññññññññññññññññ", true)]                 // 16 caracteres, 32 bytes en UTF-8
    public void HasValidSecret_RequiresAtLeast32Bytes(string secret, bool expected)
    {
        Assert.Equal(expected, new JwtOptions { Secret = secret }.HasValidSecret());
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
