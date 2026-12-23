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
