namespace ProntoPago.Backend.Contracts;

public record SignInRequest(string? Username);

public record SignInResponse(string Token);
