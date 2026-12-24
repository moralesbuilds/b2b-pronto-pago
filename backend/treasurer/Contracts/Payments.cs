namespace Treasurer.Contracts;

public record PayRequest(string? Reference, decimal Amount);

public record PayResponse(string Reference, string Status, long PaymentId, decimal Amount, DateTimeOffset PaidAt);

/// <summary>
/// Estado de un pago por referencia. Executions cuenta los pagos realmente ejecutados con esa referencia:
/// un valor mayor que 1 indica un pago doble.
/// </summary>
public record PaymentStatusResponse(string Reference, string Status, int Executions, decimal TotalPaid, DateTimeOffset? LastPaidAt);

/// <summary>
/// Una solicitud POST /pay recibida: referencia, monto, modo con que se atendio y resultado.
/// </summary>
public record PaymentEventResponse(long Id, string Reference, decimal Amount, string Mode, string Outcome, DateTimeOffset ReceivedAt);

public record PaymentEventListResponse(int Total, IReadOnlyList<PaymentEventResponse> Events);

public record ErrorResponse(string Code, string Message);
