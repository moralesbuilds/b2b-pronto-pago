using System.Linq.Expressions;

namespace ProntoPago.Backend.Entities;

public class Negotiation
{
    /// <summary>
    /// RN-10: vigencia maxima de una cotizacion (tambien vence antes si cambia el dia habil).
    /// </summary>
    public static readonly TimeSpan QuoteValidity = TimeSpan.FromMinutes(15);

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

    /// <summary>
    /// RN-15: referencia de pago ante tesoreria. Una por negociacion: se asigna con
    /// <see cref="EnsureDisbursementReference"/> antes del primer POST /pay y nunca cambia, ni en reintentos del
    /// proceso ni cuando un operador reintenta el desembolso. Nula hasta que empieza el desembolso.
    /// </summary>
    public string? DisbursementReference { get; private set; }

    public List<NegotiationInvoice> Invoices { get; set; } = [];

    public List<NegotiationEvent> Events { get; set; } = [];

    /// <summary>
    /// Verdadero si la negociacion esta en uno de los <see cref="ActiveStatuses"/>. No se guarda en la base;
    /// en consultas de EF usar <c>Negotiation.ActiveStatuses.Contains(n.Status)</c>.
    /// </summary>
    public bool IsActive => ActiveStatuses.Contains(Status);

    /// <summary>
    /// RN-08 / RN-10: la negociacion retiene sus facturas en <paramref name="now"/>. Es activa y, si sigue en QUOTED,
    /// su cotizacion no ha vencido: una cotizacion vencida libera sus facturas aunque nadie la haya pasado a EXPIRED.
    /// Traducible a SQL.
    /// </summary>
    public static Expression<Func<Negotiation, bool>> HoldsInvoicesAt(DateTimeOffset now)
    {
        // Npgsql solo acepta DateTimeOffset con desfase 0 para columnas timestamptz.
        var utcNow = now.ToUniversalTime();
        return n => ActiveStatuses.Contains(n.Status)
                    && !(n.Status == NegotiationStatus.QUOTED && n.ExpiresAt <= utcNow);
    }

    /// <summary>
    /// RN-10: estado que se muestra en <paramref name="now"/>. Una cotizacion QUOTED cuya vigencia ya paso se muestra
    /// como EXPIRED aunque nadie la haya pasado a ese estado; con el mismo criterio que <see cref="HoldsInvoicesAt"/>
    /// (vence en el instante <see cref="ExpiresAt"/>). No cambia el estado guardado.
    /// </summary>
    public static NegotiationStatus DisplayStatusAt(NegotiationStatus status, DateTimeOffset expiresAt, DateTimeOffset now) =>
        status == NegotiationStatus.QUOTED && expiresAt <= now ? NegotiationStatus.EXPIRED : status;

    /// <summary>
    /// RF-08: negociaciones cuyo estado mostrado (<see cref="DisplayStatusAt"/>) en <paramref name="now"/> es
    /// <paramref name="status"/>. Es la misma regla escrita como expresion para que el filtro se haga en la base y
    /// la paginacion cuente solo lo filtrado: una QUOTED vencida entra en EXPIRED y no en QUOTED.
    /// </summary>
    public static Expression<Func<Negotiation, bool>> HasDisplayStatusAt(NegotiationStatus status, DateTimeOffset now)
    {
        // Npgsql solo acepta DateTimeOffset con desfase 0 para columnas timestamptz.
        var utcNow = now.ToUniversalTime();
        return status switch
        {
            NegotiationStatus.QUOTED => n => n.Status == NegotiationStatus.QUOTED && n.ExpiresAt > utcNow,
            NegotiationStatus.EXPIRED => n => n.Status == NegotiationStatus.EXPIRED
                                              || (n.Status == NegotiationStatus.QUOTED && n.ExpiresAt <= utcNow),
            _ => n => n.Status == status,
        };
    }

    /// <summary>
    /// RN-20: registra el nacimiento de la negociacion en QUOTED (evento STATUS_CHANGED sin estado anterior).
    /// Se llama una sola vez, al crear la cotizacion.
    /// </summary>
    public void RecordQuoted(NegotiationActor actor, DateTimeOffset occurredAt, string correlationId)
    {
        if (Status != NegotiationStatus.QUOTED || Events.Count > 0)
            throw new InvalidOperationException("Solo una negociacion nueva en QUOTED registra su creacion.");

        Events.Add(new NegotiationEvent
        {
            NegotiationId = Id,
            EventType = NegotiationEventType.STATUS_CHANGED,
            FromStatus = null,
            ToStatus = NegotiationStatus.QUOTED,
            Actor = actor.ToString(),
            OccurredAt = occurredAt,
            CorrelationId = correlationId,
        });
    }

    /// <summary>
    /// RN-15: devuelve la referencia de pago y, si aun no tiene, la crea. El sufijo aleatorio evita chocar con pagos
    /// de otra base (p. ej. si se reinicia la base del negocio pero no el almacen de tesoreria).
    /// </summary>
    public string EnsureDisbursementReference()
    {
        DisbursementReference ??= $"NEG-{Id}-{Guid.NewGuid():N}";
        return DisbursementReference;
    }

    /// <summary>
    /// RN-20: registra un evento del desembolso que no cambia el estado (intento de pago, error temporal, resultado
    /// desconocido o consulta del estado en tesoreria). Solo en DISBURSING.
    /// </summary>
    public void RecordPaymentEvent(NegotiationEventType eventType, NegotiationActor actor, DateTimeOffset occurredAt,
        string correlationId)
    {
        if (eventType == NegotiationEventType.STATUS_CHANGED)
            throw new ArgumentException("Un cambio de estado se registra con TransitionTo.", nameof(eventType));
        if (Status != NegotiationStatus.DISBURSING)
            throw new InvalidOperationException($"Los eventos de pago solo se registran en DISBURSING (estado: {Status}).");

        Events.Add(new NegotiationEvent
        {
            NegotiationId = Id,
            EventType = eventType,
            FromStatus = Status,
            ToStatus = Status,
            Actor = actor.ToString(),
            OccurredAt = occurredAt,
            CorrelationId = correlationId,
        });
    }

    /// <summary>
    /// Cambia el estado si <see cref="NegotiationStateMachine"/> lo permite y registra el evento STATUS_CHANGED (RN-20).
    /// Si no esta permitido lanza la excepcion sin modificar la negociacion.
    /// </summary>
    /// <exception cref="InvalidNegotiationTransitionException">La transicion o el actor no estan permitidos.</exception>
    public void TransitionTo(NegotiationStatus to, NegotiationActor actor, DateTimeOffset occurredAt, string correlationId)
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
            CorrelationId = correlationId,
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
