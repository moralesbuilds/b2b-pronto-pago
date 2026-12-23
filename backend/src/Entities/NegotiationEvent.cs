namespace ProntoPago.Backend.Entities;

/// <summary>
/// RN-20: bitacora de lo que le ocurre a una negociacion (cambios de estado e intentos de pago).
/// Solo se agregan registros; nunca se editan ni se borran.
/// </summary>
public class NegotiationEvent
{
    public long Id { get; set; }

    public long NegotiationId { get; set; }

    public NegotiationEventType EventType { get; set; }

    /// <summary>
    /// Estado anterior. Nulo en el evento de creacion (la negociacion no existia).
    /// </summary>
    public NegotiationStatus? FromStatus { get; set; }

    public NegotiationStatus ToStatus { get; set; }

    public required string Actor { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>
    /// RN-20: identificador de correlacion de la solicitud o proceso que produjo el evento (traza W3C de la solicitud HTTP).
    /// </summary>
    public required string CorrelationId { get; set; }
}

public enum NegotiationEventType
{
    STATUS_CHANGED,
    PAYMENT_ATTEMPTED,
    PAYMENT_TRANSIENT_ERROR,
    PAYMENT_RESULT_UNKNOWN,
    PAYMENT_STATUS_CHECKED,
}
