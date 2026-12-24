namespace ProntoPago.Backend.Entities;

/// <summary>
/// RN-20: bitacora de los movimientos del cupo de un pagador. Solo se agregan registros; nunca se editan ni se borran.
/// </summary>
public class QuotaMovement
{
    public long Id { get; set; }

    /// <summary>
    /// Codigo del pagador cuyo cupo se mueve (FK Payers.Payer).
    /// </summary>
    public required string Payer { get; set; }

    public long NegotiationId { get; set; }

    public QuotaMovementType MovementType { get; set; }

    /// <summary>
    /// Monto movido, siempre positivo; la direccion la da <see cref="MovementType"/>.
    /// </summary>
    public decimal Amount { get; set; }

    public required string Actor { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>
    /// RN-20: identificador de correlacion de la solicitud o proceso que produjo el movimiento.
    /// </summary>
    public required string CorrelationId { get; set; }
}

public enum QuotaMovementType
{
    /// <summary>
    /// Disponible a reservado: al confirmar una negociacion (RN-11, RN-12).
    /// </summary>
    RESERVE,

    /// <summary>
    /// Reservado a disponible: al cancelar o cerrar sin desembolsar.
    /// </summary>
    RELEASE,

    /// <summary>
    /// Reservado a utilizado: al desembolsar.
    /// </summary>
    CONSUME,
}
