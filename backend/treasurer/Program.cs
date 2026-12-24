using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Treasurer;
using Treasurer.Data;
using Treasurer.Endpoints;

// Tesoreria simulada: un proceso aparte con su propio almacen SQLite, como si fuera un sistema externo.
var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Treasurer")
                       ?? throw new InvalidOperationException("Falta ConnectionStrings:Treasurer");
builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connectionString));

// Treasurer__Mode (OK, TRANSIENT_ERROR, TIMEOUT_AFTER_SUCCESS, PERMANENT_REJECTION), Treasurer__TransientFailures,
// Treasurer__TimeoutDelaySeconds. Un modo invalido falla al enlazar la configuracion al iniciar.
builder.Services.AddOptions<TreasurerOptions>()
    .BindConfiguration(TreasurerOptions.SectionName)
    .Validate(o => Enum.IsDefined(o.Mode), "Treasurer:Mode no es un modo valido")
    .Validate(o => o.TransientFailures >= 0, "Treasurer:TransientFailures no puede ser negativo")
    .Validate(o => o.TimeoutDelaySeconds >= 0, "Treasurer:TimeoutDelaySeconds no puede ser negativo")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();

var app = builder.Build();

// Almacen simple sin migraciones: se crea el esquema si la base no existe.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var dataSource = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
    var directory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
    if (!string.IsNullOrEmpty(directory))
        Directory.CreateDirectory(directory);
    await db.Database.EnsureCreatedAsync();
}

app.Logger.LogInformation("Tesoreria simulada en modo {Mode}",
    app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TreasurerOptions>>().Value.Mode);

app.MapOpenApi();
app.MapTreasurerApi();
app.Run();
