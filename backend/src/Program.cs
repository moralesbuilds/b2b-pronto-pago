using DotNetEnv;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ProntoPago.Backend.Auth;
using ProntoPago.Backend.Services;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Endpoints;

// Permite detectar archivos .env en directorio raiz o en el directorio actual
Env.TraversePath().Load();

var builder = WebApplication.CreateBuilder(args);

// Configurar db context
var connectionString = builder.Configuration.GetConnectionString("Default")
                        ?? throw new InvalidOperationException("Falta ConnectionString:Default");
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Configurar JWT (Jwt__Secret, Jwt__Issuer, Jwt__Audience). Se valida al iniciar.
builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.SectionName)
    .ValidateDataAnnotations()
    .Validate(o => o.HasValidSecret(), $"Jwt:Secret debe tener al menos {JwtOptions.MinSecretBytes} bytes")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TokenService>();

// Reloj y calendario del negocio (Business__StartTime, Business__UtcOffset, Business__Holidays). Se valida al iniciar.
builder.Services.AddOptions<BusinessOptions>()
    .BindConfiguration(BusinessOptions.SectionName)
    .Validate(o => o.TryParseHolidays(out _), "Business:Holidays debe ser una lista de fechas yyyy-MM-dd separadas por coma")
    .ValidateOnStart();
// Singleton: el reloj arranca una sola vez al iniciar el backend; con scoped cada solicitud volveria a StartTime.
builder.Services.AddSingleton<IBusinessClock, BusinessClock>();
builder.Services.AddScoped(sp => new BusinessCalendar(sp.GetRequiredService<IOptions<BusinessOptions>>().Value.ParseHolidays()));

// RN-18: toda escritura pasa por el servicio de idempotencia (cabecera Idempotency-Key).
builder.Services.AddScoped<IdempotencyService>();
builder.Services.AddScoped<QuoteService>();
builder.Services.AddScoped<ConfirmQuoteService>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
    {
        // Conserva los nombres de los claims tal como van en el token ("sub", "role", "supplier_id")
        bearer.MapInboundClaims = false;
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Value.Issuer,
            ValidAudience = jwt.Value.Audience,
            IssuerSigningKey = TokenService.CreateSigningKey(jwt.Value.Secret),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = "sub",
            RoleClaimType = AppClaims.Role,
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
// RN-19: toda ruta exige un JWT válido salvo las marcadas con AllowAnonymous (/health, /signin).
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddOpenApi();

var app = builder.Build();

// Correr las migraciones antes de iniciar el backend. Se puede desactivar con Database__MigrateOnStartup=false
// (las pruebas de integracion lo hacen: migran el contenedor por su cuenta y algunas simulan una base de datos caida).
if (app.Configuration.GetValue("Database:MigrateOnStartup", defaultValue: true))
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await dbContext.Database.MigrateAsync();
}

// Fuerza a inicializar el reloj al arrancar el proceso, no con la primera solicitud
app.Services.GetRequiredService<IBusinessClock>();

app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi().AllowAnonymous();
app.MapProntoPagoApi();
app.Run();
