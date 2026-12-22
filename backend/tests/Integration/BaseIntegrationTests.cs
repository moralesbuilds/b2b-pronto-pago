using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Data;

namespace ProntoPago.Backend.Tests.Integration;

[Collection(nameof(IntegrationTestCollection))]
public abstract class BaseIntegrationTests(ProntoPagoWebApplicationFactory factory) : IAsyncLifetime
{
    private readonly Func<Task> _resetDatabase = factory.ResetDatabaseAsync;
    protected readonly HttpClient Client = factory.CreateClient();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _resetDatabase();
    }
}