using DotNetEnv;
using Microsoft.EntityFrameworkCore;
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

builder.Services.AddOpenApi();

var app = builder.Build();
app.MapOpenApi();
app.MapProntoPagoApi();
app.Run();
