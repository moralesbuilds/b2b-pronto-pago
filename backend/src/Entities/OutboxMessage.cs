namespace ProntoPago.Backend.Entities;

/// <summary>
/// Mensaje pendiente para un proceso en segundo plano (patron outbox). Se guarda en la misma transaccion que el
/// cambio que lo origina, de modo que confirmar una negociacion y programar su desembolso ocurren juntos o no ocurren.
/// </summary>
public class OutboxMessage
{
    public long Id { get; set; }

    public OutboxMessageType MessageType { get; set; }

    public long NegotiationId { get; set; }

    /// <summary>
    /// RN-20: correlacion de la solicitud que produjo el mensaje; el proceso que lo atiende la propaga a sus eventos.
    /// </summary>
    public required string CorrelationId { get; set; }

    /// <summary>
    /// Intentos de procesamiento realizados. La base lo inicia en 0.
    /// </summary>
    public int Attempts { get; set; }

    /// <summary>
    /// Desde cuando se puede (re)intentar. La base lo inicia con now().
    /// </summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>
    /// Hasta cuando el mensaje esta tomado por un proceso. Nulo si nadie lo tiene tomado.
    /// </summary>
    public string? LockedUntil { get; set; }

    public string? LastError { get; set; }

    /// <summary>
    /// La base lo inicia con now().
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Cuando se termino de procesar. Nulo mientras este pendiente.
    /// </summary>
    public DateTimeOffset? ProcessedAt { get; set; }
}

public enum OutboxMessageType
{
    DISBURSE_NEGOTIATION,
}
