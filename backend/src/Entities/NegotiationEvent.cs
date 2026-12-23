namespace ProntoPago.Backend.Entities;

/// <summary>
/// Bitacora de lo que le ocurre a una negociacion: cambios de estado e intentos de pago.
/// </summary>
public class NegotiationEvent
{
    public long Id { get; set; }

    public long NegotiationId { get; set; }

    public NegotiationEventType EventType { get; set; }

    public NegotiationStatus FromStatus { get; set; }

    public NegotiationStatus ToStatus { get; set; }

    public required string Actor { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

public enum NegotiationEventType
{
    STATUS_CHANGED,
    PAYMENT_ATTEMPTED,
    PAYMENT_TRANSIENT_ERROR,
    PAYMENT_RESULT_UNKNOWN,
    PAYMENT_STATUS_CHECKED,
}
