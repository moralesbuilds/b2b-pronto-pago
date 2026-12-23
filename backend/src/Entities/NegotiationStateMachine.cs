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

    public static bool CanTransition(NegotiationStatus from, NegotiationStatus to, NegotiationActor actor) =>
        Transitions.TryGetValue((from, to), out var allowedActor) && allowedActor == actor;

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
