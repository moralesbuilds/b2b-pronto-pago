namespace ProntoPago.Backend.Entities;

public class Negotiation
{
    public long Id { get; set; }

    /// <summary>
    /// Codigo del pagador cuyas facturas se negocian (FK Payers.Payer).
    /// </summary>
    public required string Payer { get; set; }

    /// <summary>
    /// Usuario proveedor que negocia (FK Users.Id).
    /// </summary>
    public long SupplierId { get; set; }

    /// <summary>
    /// Solo cambia mediante <see cref="TransitionTo"/> (RN-13). Toda negociacion nace en QUOTED.
    /// </summary>
    public NegotiationStatus Status { get; private set; } = NegotiationStatus.QUOTED;

    public DateOnly ValueDate { get; set; }

    public decimal TotalAmount { get; set; }

    public decimal TotalDiscount { get; set; }

    public decimal TotalCommission { get; set; }

    public decimal TotalNet { get; set; }

    public DateTimeOffset QuotedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public List<NegotiationInvoice> Invoices { get; set; } = [];

    public List<NegotiationEvent> Events { get; set; } = [];

    /// <summary>
    /// Estados en los que una negociacion esta activa y retiene sus facturas (RN-08). Supuesto: el enunciado no
    /// define "negociacion activa"; los estados finales no retienen sus facturas.
    /// </summary>
    public static readonly NegotiationStatus[] ActiveStatuses =
    [
        NegotiationStatus.QUOTED,
        NegotiationStatus.CONFIRMED,
        NegotiationStatus.DISBURSING,
        NegotiationStatus.DISBURSEMENT_FAILED,
    ];

    /// <summary>
    /// Verdadero si la negociacion esta en uno de los <see cref="ActiveStatuses"/>. No se guarda en la base;
    /// en consultas de EF usar <c>Negotiation.ActiveStatuses.Contains(n.Status)</c>.
    /// </summary>
    public bool IsActive => ActiveStatuses.Contains(Status);

    /// <summary>
    /// Cambia el estado si <see cref="NegotiationStateMachine"/> lo permite y registra el evento STATUS_CHANGED.
    /// Si no esta permitido lanza la excepcion sin modificar la negociacion.
    /// </summary>
    /// <exception cref="InvalidNegotiationTransitionException">La transicion o el actor no estan permitidos.</exception>
    public void TransitionTo(NegotiationStatus to, NegotiationActor actor, DateTimeOffset occurredAt)
    {
        var from = Status;
        NegotiationStateMachine.EnsureCanTransition(from, to, actor);

        Status = to;
        Events.Add(new NegotiationEvent
        {
            NegotiationId = Id,
            EventType = NegotiationEventType.STATUS_CHANGED,
            FromStatus = from,
            ToStatus = to,
            Actor = actor.ToString(),
            OccurredAt = occurredAt,
        });
    }
}

public enum NegotiationStatus
{
    QUOTED,
    CONFIRMED,
    DISBURSING,
    DISBURSED,
    DISBURSEMENT_FAILED,
    CANCELLED,
    CLOSED,
    EXPIRED,
}
