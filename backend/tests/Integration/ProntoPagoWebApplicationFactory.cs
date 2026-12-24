using System.Data.Common;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using ProntoPago.Backend.Data;
using Respawn;
using Testcontainers.PostgreSql;

namespace ProntoPago.Backend.Tests.Integration;

public class ProntoPagoWebApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _dbContainer = new PostgreSqlBuilder("postgres:18.7-alpine")
        .WithDatabase("prontopago")
        .Build();

    private DbConnection _dbConnection = default!;
    private Respawner _respawner = default!;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // UseSetting se aplica antes de que corra Program.cs, que lee la cadena de conexion antes de builder.Build().
        // ConfigureAppConfiguration se aplica recien en Build(): solo sirve para valores que se leen despues
        // (opciones y app.Configuration). En CI no hay .env, asi que la cadena tiene que venir de aqui.
        builder.UseSetting("ConnectionStrings:Default", _dbContainer.GetConnectionString());
        builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = "clave-de-pruebas-de-integracion-de-al-menos-32-bytes",
            ["Jwt:Issuer"] = "https://demo.test",
            ["Jwt:Audience"] = "test-audience",
            // Las migraciones se aplican en InitializeAsync; si el host migrara al iniciar,
            // las pruebas que apuntan a una base de datos inexistente fallarian antes de ejecutarse.
            ["Database:MigrateOnStartup"] = "false",
            // Reloj del negocio de los ejemplos del enunciado: lunes 2026-03-02 10:00 (UTC-5).
            ["Business:StartTime"] = "2026-03-02T10:00:00-05:00",
            ["Business:UtcOffset"] = "-05:00",
            ["Business:Holidays"] = "2026-03-09,2026-05-01",
            // El worker de desembolsos no corre solo: las pruebas que lo necesitan ejecutan DisbursementProcessor a
            // mano con una tesoreria simulada; asi los mensajes del outbox quedan pendientes en las demas pruebas.
            ["Disbursement:Enabled"] = "false",
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(_dbContainer.GetConnectionString()));
        });
    }

    public async Task InitializeAsync()
    {
        // Inicia el contenedor de docker
        await _dbContainer.StartAsync();

        // Inicia el web host y ejecuta las migraciones de EF Core
        using var scope = Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await dbContext.Database.MigrateAsync();
        
        // Abre una conexion persistente para Respawn para reestablecer las tablas rapidamente
        _dbConnection = new NpgsqlConnection(_dbContainer.GetConnectionString());
        await _dbConnection.OpenAsync();
        
        _respawner = await Respawner.CreateAsync(_dbConnection, new RespawnerOptions()
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = ["public"],
            TablesToIgnore = ["__EfMigrationsHistory", "Users"],
        });
    }

    public async Task ResetDatabaseAsync()
    {
        await _respawner.ResetAsync(_dbConnection);
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _dbConnection.DisposeAsync();
        await _dbContainer.DisposeAsync();
    }
}
