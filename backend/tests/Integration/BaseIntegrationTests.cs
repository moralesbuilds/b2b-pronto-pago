using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace ProntoPago.Backend.Tests.Integration;

[Collection(nameof(IntegrationTestCollection))]
public abstract class BaseIntegrationTests(ProntoPagoWebApplicationFactory factory) : IAsyncLifetime
{
    protected record TokenResponse(string Token);

    private readonly Func<Task> _resetDatabase = factory.ResetDatabaseAsync;
    protected readonly ProntoPagoWebApplicationFactory Factory = factory;
    protected readonly HttpClient Client = factory.CreateClient();

    public virtual Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _resetDatabase();
    }

    protected async Task SignInAsync(string username)
    {
        var response = await Client.PostAsJsonAsync("/signin", new { username });
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.Token);
    }
}