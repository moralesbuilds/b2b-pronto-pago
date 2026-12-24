namespace ProntoPago.Backend.Entities;

/// <summary>
/// Quien ejecuta una transicion de estado de una negociacion.
/// </summary>
public enum NegotiationActor
{
    SUPPLIER,
    SYSTEM,
    OPERATOR,
}

/// <summary>
/// Accion que un usuario puede pedir sobre una negociacion (<c>allowedActions</c> del detalle).
/// </summary>
public enum NegotiationAction
{
    CONFIRM,
    CANCEL,
    RETRY,
    CLOSE,
}

/// <summary>
/// RN-13: unica fuente de verdad de las transiciones permitidas de una negociacion y del actor que puede ejecutarlas.
/// </summary>
public static class NegotiationStateMachine
{
    private static readonly Dictionary<(NegotiationStatus From, NegotiationStatus To), NegotiationActor> Transitions = new()
    {
        [(NegotiationStatus.QUOTED, NegotiationStatus.CONFIRMED)] = NegotiationActor.SUPPLIER,
        [(NegotiationStatus.QUOTED, NegotiationStatus.EXPIRED)] = NegotiationActor.SYSTEM,
        [(NegotiationStatus.CONFIRMED, NegotiationStatus.DISBURSING)] = NegotiationActor.SYSTEM,
        [(NegotiationStatus.CONFIRMED, NegotiationStatus.CANCELLED)] = NegotiationActor.SUPPLIER,
        // Tesoreria confirma el pago
        [(NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSED)] = NegotiationActor.SYSTEM,
        // Reintentos agotados o rechazo definitivo
        [(NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSEMENT_FAILED)] = NegotiationActor.SYSTEM,
        [(NegotiationStatus.DISBURSEMENT_FAILED, NegotiationStatus.DISBURSING)] = NegotiationActor.OPERATOR,
        [(NegotiationStatus.DISBURSEMENT_FAILED, NegotiationStatus.CLOSED)] = NegotiationActor.OPERATOR,
    };

    /// <summary>
    /// Transicion que ejecuta cada accion que un usuario puede pedir desde la interfaz. Las del sistema no son acciones.
    /// </summary>
    private static readonly (NegotiationAction Action, NegotiationStatus From, NegotiationStatus To)[] Actions =
    [
        (NegotiationAction.CONFIRM, NegotiationStatus.QUOTED, NegotiationStatus.CONFIRMED),
        (NegotiationAction.CANCEL, NegotiationStatus.CONFIRMED, NegotiationStatus.CANCELLED),
        (NegotiationAction.RETRY, NegotiationStatus.DISBURSEMENT_FAILED, NegotiationStatus.DISBURSING),
        (NegotiationAction.CLOSE, NegotiationStatus.DISBURSEMENT_FAILED, NegotiationStatus.CLOSED),
    ];

    public static bool CanTransition(NegotiationStatus from, NegotiationStatus to, NegotiationActor actor) =>
        Transitions.TryGetValue((from, to), out var allowedActor) && allowedActor == actor;

    /// <summary>
    /// RN-13 / RN-19: acciones que <paramref name="actor"/> puede pedir sobre una negociacion en
    /// <paramref name="status"/>. Se le pasa el estado mostrado (RN-10): una cotizacion vencida no admite CONFIRM.
    /// El frontend solo muestra los botones; cada endpoint vuelve a validar la transicion.
    /// </summary>
    public static IReadOnlyList<NegotiationAction> AllowedActions(NegotiationStatus status, NegotiationActor actor) =>
        [.. Actions.Where(a => a.From == status && CanTransition(a.From, a.To, actor)).Select(a => a.Action)];

    /// <exception cref="InvalidNegotiationTransitionException">La transicion o el actor no estan permitidos.</exception>
    public static void EnsureCanTransition(NegotiationStatus from, NegotiationStatus to, NegotiationActor actor)
    {
        if (!CanTransition(from, to, actor))
        {
            throw new InvalidNegotiationTransitionException(from, to, actor);
        }
    }
}

public class InvalidNegotiationTransitionException(NegotiationStatus from, NegotiationStatus to, NegotiationActor actor)
    : InvalidOperationException($"La negociacion no puede pasar de {from} a {to} por el actor {actor}.")
{
    public NegotiationStatus From { get; } = from;

    public NegotiationStatus To { get; } = to;

    public NegotiationActor Actor { get; } = actor;
}
