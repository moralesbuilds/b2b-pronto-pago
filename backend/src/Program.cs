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
using ProntoPago.Backend.Workers;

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
builder.Services.AddScoped<DisbursementRecoveryService>();
builder.Services.AddScoped<CancelNegotiationService>();

// RF-10: desembolso asincrono (Disbursement__*). Se valida al iniciar.
builder.Services.AddOptions<DisbursementOptions>()
    .BindConfiguration(DisbursementOptions.SectionName)
    .Validate(o => Uri.TryCreate(o.TreasurerUrl, UriKind.Absolute, out _), "Disbursement:TreasurerUrl debe ser una URL absoluta")
    .Validate(o => o.MaxAttempts >= 1, "Disbursement:MaxAttempts debe ser al menos 1")
    .Validate(o => o.BatchSize >= 1, "Disbursement:BatchSize debe ser al menos 1")
    .Validate(o => o.RequestTimeout > TimeSpan.Zero, "Disbursement:RequestTimeout debe ser mayor que 0")
    .Validate(o => o.RetryBaseDelay >= TimeSpan.Zero && o.StatusCheckDelay >= TimeSpan.Zero && o.RetryBackoffFactor >= 1,
        "Disbursement: las esperas no pueden ser negativas y RetryBackoffFactor debe ser al menos 1")
    .Validate(o => o.IsLockLongEnough(), "Disbursement:LockDuration debe ser mayor que 3 veces RequestTimeout")
    .ValidateOnStart();
builder.Services.AddHttpClient<ITreasurerClient, TreasurerClient>((sp, http) =>
{
    var disbursement = sp.GetRequiredService<IOptions<DisbursementOptions>>().Value;
    // La barra final hace que "pay" se resuelva como {TreasurerUrl}/pay.
    http.BaseAddress = new Uri(disbursement.TreasurerUrl.TrimEnd('/') + "/");
    http.Timeout = disbursement.RequestTimeout;
});
builder.Services.AddScoped<DisbursementProcessor>();
builder.Services.AddHostedService<DisbursementWorker>();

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
