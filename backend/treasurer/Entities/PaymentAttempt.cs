namespace Treasurer.Entities;

public enum AttemptOutcome
{
    /// <summary>Pago ejecutado y confirmado al cliente.</summary>
    PAID,

    /// <summary>Error temporal; no se ejecuto el pago.</summary>
    TRANSIENT_ERROR,

    /// <summary>Pago ejecutado, pero la respuesta no se envio al cliente.</summary>
    PAID_WITHOUT_RESPONSE,

    /// <summary>Pago rechazado de forma definitiva.</summary>
    REJECTED,
}

/// <summary>
/// Registro de actividad: una fila por cada solicitud POST /pay recibida.
/// </summary>
public class PaymentAttempt
{
    public long Id { get; set; }
    public required string Reference { get; set; }
    public decimal Amount { get; set; }
    public TreasurerMode Mode { get; set; }
    public AttemptOutcome Outcome { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}
