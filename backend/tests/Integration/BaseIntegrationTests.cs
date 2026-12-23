namespace ProntoPago.Backend.Tests.Integration;

[Collection(nameof(IntegrationTestCollection))]
public abstract class BaseIntegrationTests(ProntoPagoWebApplicationFactory factory) : IAsyncLifetime
{
    private readonly Func<Task> _resetDatabase = factory.ResetDatabaseAsync;
    protected readonly ProntoPagoWebApplicationFactory Factory = factory;
    protected readonly HttpClient Client = factory.CreateClient();

    public virtual Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _resetDatabase();
    }
}