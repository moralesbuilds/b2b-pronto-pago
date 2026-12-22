namespace ProntoPago.Backend.Tests.Integration;

[CollectionDefinition(nameof(IntegrationTestCollection))]
public class IntegrationTestCollection : ICollectionFixture<ProntoPagoWebApplicationFactory>;
