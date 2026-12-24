namespace Treasurer.Contracts;

public record PayRequest(string? Reference, decimal Amount);

public record PayResponse(string Reference, string Status, long PaymentId, decimal Amount, DateTimeOffset PaidAt);

/// <summary>
/// Estado de un pago por referencia. Executions cuenta los pagos realmente ejecutados con esa referencia:
/// un valor mayor que 1 indica un pago doble.
/// </summary>
public record PaymentStatusResponse(string Reference, string Status, int Executions, decimal TotalPaid, DateTimeOffset? LastPaidAt);

public record ErrorResponse(string Code, string Message);
