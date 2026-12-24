using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Unit.Entities;

/// <summary>
/// RN-13: una negociacion solo puede pasar por las transiciones de la tabla, y solo
/// cuando las ejecuta el actor indicado. Cualquier otra combinacion se rechaza sin cambiar nada.
/// </summary>
public class NegotiationsTests
{
    /// <summary>
    /// Tabla de RN-13: (desde, hacia, actor).
    /// </summary>
    private static readonly (NegotiationStatus From, NegotiationStatus To, NegotiationActor Actor)[] AllowedTransitions =
    [
        (NegotiationStatus.QUOTED, NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER),
        (NegotiationStatus.QUOTED, NegotiationStatus.EXPIRED, NegotiationActor.SYSTEM),
        (NegotiationStatus.CONFIRMED, NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM),
        (NegotiationStatus.CONFIRMED, NegotiationStatus.CANCELLED, NegotiationActor.SUPPLIER),
        (NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSED, NegotiationActor.SYSTEM),
        (NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.SYSTEM),
        (NegotiationStatus.DISBURSEMENT_FAILED, NegotiationStatus.DISBURSING, NegotiationActor.OPERATOR),
        (NegotiationStatus.DISBURSEMENT_FAILED, NegotiationStatus.CLOSED, NegotiationActor.OPERATOR),
    ];

    public static TheoryData<NegotiationStatus, NegotiationStatus, NegotiationActor> Allowed()
    {
        var data = new TheoryData<NegotiationStatus, NegotiationStatus, NegotiationActor>();
        foreach (var (from, to, actor) in AllowedTransitions)
        {
            data.Add(from, to, actor);
        }
        return data;
    }

    /// <summary>
    /// Producto cartesiano estado x estado x actor menos las transiciones permitidas:
    /// incluye transiciones a si mismo, desde estados terminales y transiciones validas con el actor equivocado.
    /// </summary>
    public static TheoryData<NegotiationStatus, NegotiationStatus, NegotiationActor> NotAllowed()
    {
        var data = new TheoryData<NegotiationStatus, NegotiationStatus, NegotiationActor>();
        foreach (var from in Enum.GetValues<NegotiationStatus>())
        foreach (var to in Enum.GetValues<NegotiationStatus>())
        foreach (var actor in Enum.GetValues<NegotiationActor>())
        {
            if (!AllowedTransitions.Contains((from, to, actor)))
            {
                data.Add(from, to, actor);
            }
        }
        return data;
    }

    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 5, 0, TimeSpan.Zero);
    private const string CorrelationId = "corr-test";

    /// <summary>
    /// Camino valido desde QUOTED hasta cada estado. Como <see cref="Negotiation.Status"/> no se puede
    /// asignar desde fuera, la unica forma de llegar a un estado es recorrer transiciones permitidas.
    /// </summary>
    private static readonly Dictionary<NegotiationStatus, (NegotiationStatus To, NegotiationActor Actor)[]> PathFromQuoted = new()
    {
        [NegotiationStatus.QUOTED] = [],
        [NegotiationStatus.CONFIRMED] = [(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER)],
        [NegotiationStatus.EXPIRED] = [(NegotiationStatus.EXPIRED, NegotiationActor.SYSTEM)],
        [NegotiationStatus.CANCELLED] =
        [
            (NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER),
            (NegotiationStatus.CANCELLED, NegotiationActor.SUPPLIER),
        ],
        [NegotiationStatus.DISBURSING] =
        [
            (NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER),
            (NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM),
        ],
        [NegotiationStatus.DISBURSED] =
        [
            (NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER),
            (NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM),
            (NegotiationStatus.DISBURSED, NegotiationActor.SYSTEM),
        ],
        [NegotiationStatus.DISBURSEMENT_FAILED] =
        [
            (NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER),
            (NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM),
            (NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.SYSTEM),
        ],
        [NegotiationStatus.CLOSED] =
        [
            (NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER),
            (NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM),
            (NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.SYSTEM),
            (NegotiationStatus.CLOSED, NegotiationActor.OPERATOR),
        ],
    };

    private static Negotiation CreateNegotiation() => new()
    {
        Id = 1,
        Payer = "P-001",
        SupplierId = 1,
        ValueDate = new DateOnly(2026, 1, 15),
        TotalAmount = 1_000_000m,
        TotalDiscount = 10_000m,
        TotalCommission = 1_000m,
        TotalNet = 989_000m,
        QuotedAt = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero),
        ExpiresAt = new DateTimeOffset(2026, 1, 15, 12, 15, 0, TimeSpan.Zero),
    };

    private static Negotiation CreateNegotiationIn(NegotiationStatus status)
    {
        var negotiation = CreateNegotiation();
        foreach (var (to, actor) in PathFromQuoted[status])
        {
            negotiation.TransitionTo(to, actor, Now, CorrelationId);
        }
        return negotiation;
    }

    /// <summary>
    /// RN-08 (supuesto): solo QUOTED, CONFIRMED, DISBURSING y DISBURSEMENT_FAILED son negociaciones activas.
    /// </summary>
    [Theory]
    [InlineData(NegotiationStatus.QUOTED, true)]
    [InlineData(NegotiationStatus.CONFIRMED, true)]
    [InlineData(NegotiationStatus.DISBURSING, true)]
    [InlineData(NegotiationStatus.DISBURSEMENT_FAILED, true)]
    [InlineData(NegotiationStatus.DISBURSED, false)]
    [InlineData(NegotiationStatus.CANCELLED, false)]
    [InlineData(NegotiationStatus.CLOSED, false)]
    [InlineData(NegotiationStatus.EXPIRED, false)]
    public void IsActive_OnlyForNonFinalStatuses(NegotiationStatus status, bool expected)
    {
        Assert.Equal(expected, CreateNegotiationIn(status).IsActive);
    }

    [Fact]
    public void NewNegotiation_StartsQuotedWithoutEvents()
    {
        var negotiation = CreateNegotiation();

        Assert.Equal(NegotiationStatus.QUOTED, negotiation.Status);
        Assert.Empty(negotiation.Events);
    }

    [Theory]
    [MemberData(nameof(Allowed))]
    public void TransitionTo_AllowedTransitionWithItsActor_ChangesStatus(
        NegotiationStatus from, NegotiationStatus to, NegotiationActor actor)
    {
        var negotiation = CreateNegotiationIn(from);
        var eventsBefore = negotiation.Events.Count;

        negotiation.TransitionTo(to, actor, Now, CorrelationId);

        Assert.Equal(to, negotiation.Status);
        Assert.Equal(eventsBefore + 1, negotiation.Events.Count);
    }

    [Fact]
    public void TransitionTo_AllowedTransition_RecordsStatusChangedEvent()
    {
        var negotiation = CreateNegotiation();
        var occurredAt = new DateTimeOffset(2026, 1, 15, 12, 7, 30, TimeSpan.Zero);

        negotiation.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER, occurredAt, CorrelationId);

        var evt = Assert.Single(negotiation.Events);
        Assert.Equal(negotiation.Id, evt.NegotiationId);
        Assert.Equal(NegotiationEventType.STATUS_CHANGED, evt.EventType);
        Assert.Equal(NegotiationStatus.QUOTED, evt.FromStatus);
        Assert.Equal(NegotiationStatus.CONFIRMED, evt.ToStatus);
        Assert.Equal(nameof(NegotiationActor.SUPPLIER), evt.Actor);
        Assert.Equal(occurredAt, evt.OccurredAt);
        Assert.Equal(CorrelationId, evt.CorrelationId);
    }

    [Fact]
    public void RecordQuoted_NewNegotiation_RecordsCreationEventWithoutPreviousStatus()
    {
        var negotiation = CreateNegotiation();

        negotiation.RecordQuoted(NegotiationActor.SUPPLIER, Now, CorrelationId);

        var evt = Assert.Single(negotiation.Events);
        Assert.Equal(NegotiationEventType.STATUS_CHANGED, evt.EventType);
        Assert.Null(evt.FromStatus);
        Assert.Equal(NegotiationStatus.QUOTED, evt.ToStatus);
        Assert.Equal(nameof(NegotiationActor.SUPPLIER), evt.Actor);
        Assert.Equal(Now, evt.OccurredAt);
        Assert.Equal(CorrelationId, evt.CorrelationId);
    }

    [Fact]
    public void RecordQuoted_CalledTwice_Throws()
    {
        var negotiation = CreateNegotiation();
        negotiation.RecordQuoted(NegotiationActor.SUPPLIER, Now, CorrelationId);

        Assert.Throws<InvalidOperationException>(() => negotiation.RecordQuoted(NegotiationActor.SUPPLIER, Now, CorrelationId));
        Assert.Single(negotiation.Events);
    }

    [Theory]
    [MemberData(nameof(NotAllowed))]
    public void TransitionTo_NotAllowedTransition_ThrowsAndKeepsNegotiationUnchanged(
        NegotiationStatus from, NegotiationStatus to, NegotiationActor actor)
    {
        var negotiation = CreateNegotiationIn(from);
        var eventsBefore = negotiation.Events.ToList();

        var ex = Assert.Throws<InvalidNegotiationTransitionException>(() => negotiation.TransitionTo(to, actor, Now, CorrelationId));

        Assert.Equal(from, ex.From);
        Assert.Equal(to, ex.To);
        Assert.Equal(actor, ex.Actor);
        // RN-13: se rechaza sin cambiar nada
        Assert.Equal(from, negotiation.Status);
        Assert.Equal(eventsBefore, negotiation.Events);
    }

    [Theory]
    [InlineData(NegotiationStatus.QUOTED, NegotiationActor.SUPPLIER, new[] { NegotiationAction.CONFIRM })]
    [InlineData(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER, new[] { NegotiationAction.CANCEL })]
    [InlineData(NegotiationStatus.CONFIRMED, NegotiationActor.OPERATOR, new NegotiationAction[0])]
    [InlineData(NegotiationStatus.DISBURSING, NegotiationActor.SUPPLIER, new NegotiationAction[0])]
    [InlineData(NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.OPERATOR,
        new[] { NegotiationAction.RETRY, NegotiationAction.CLOSE })]
    [InlineData(NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.SUPPLIER, new NegotiationAction[0])]
    [InlineData(NegotiationStatus.EXPIRED, NegotiationActor.SUPPLIER, new NegotiationAction[0])]
    [InlineData(NegotiationStatus.CANCELLED, NegotiationActor.SUPPLIER, new NegotiationAction[0])]
    public void AllowedActions_DependOnStatusAndActor(
        NegotiationStatus status, NegotiationActor actor, NegotiationAction[] expected)
    {
        Assert.Equal(expected, NegotiationStateMachine.AllowedActions(status, actor));
    }

    [Fact]
    public void NotAllowed_CoversEveryCombinationExceptTheAllowedOnes()
    {
        var statuses = Enum.GetValues<NegotiationStatus>().Length;
        var actors = Enum.GetValues<NegotiationActor>().Length;

        Assert.Equal(statuses * statuses * actors - AllowedTransitions.Length, NotAllowed().Count);
    }

    [Theory]
    [InlineData(NegotiationStatus.DISBURSED)]
    [InlineData(NegotiationStatus.CANCELLED)]
    [InlineData(NegotiationStatus.CLOSED)]
    [InlineData(NegotiationStatus.EXPIRED)]
    public void TransitionTo_FromTerminalStatus_AlwaysThrows(NegotiationStatus terminal)
    {
        foreach (var to in Enum.GetValues<NegotiationStatus>())
        foreach (var actor in Enum.GetValues<NegotiationActor>())
        {
            var negotiation = CreateNegotiationIn(terminal);

            Assert.Throws<InvalidNegotiationTransitionException>(() => negotiation.TransitionTo(to, actor, Now, CorrelationId));
            Assert.Equal(terminal, negotiation.Status);
        }
    }

    [Fact]
    public void TransitionTo_FullHappyPath_ReachesDisbursed()
    {
        var negotiation = CreateNegotiation();

        negotiation.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER, Now, CorrelationId);
        negotiation.TransitionTo(NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM, Now, CorrelationId);
        negotiation.TransitionTo(NegotiationStatus.DISBURSED, NegotiationActor.SYSTEM, Now, CorrelationId);

        Assert.Equal(NegotiationStatus.DISBURSED, negotiation.Status);
        Assert.Equal(
            [
                (NegotiationStatus.QUOTED, NegotiationStatus.CONFIRMED),
                (NegotiationStatus.CONFIRMED, NegotiationStatus.DISBURSING),
                (NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSED),
            ],
            negotiation.Events.Select(e => (e.FromStatus, e.ToStatus)));
    }

    [Fact]
    public void TransitionTo_RetryAfterFailure_CanFailAgainAndThenBeClosed()
    {
        var negotiation = CreateNegotiationIn(NegotiationStatus.DISBURSING);

        negotiation.TransitionTo(NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.SYSTEM, Now, CorrelationId);
        negotiation.TransitionTo(NegotiationStatus.DISBURSING, NegotiationActor.OPERATOR, Now, CorrelationId);
        negotiation.TransitionTo(NegotiationStatus.DISBURSEMENT_FAILED, NegotiationActor.SYSTEM, Now, CorrelationId);
        negotiation.TransitionTo(NegotiationStatus.CLOSED, NegotiationActor.OPERATOR, Now, CorrelationId);

        Assert.Equal(NegotiationStatus.CLOSED, negotiation.Status);
    }

    [Theory]
    [InlineData(-1, "EXPIRED")]  // vigencia pasada
    [InlineData(0, "EXPIRED")]   // vence en el instante ExpiresAt, como HoldsInvoicesAt
    [InlineData(1, "QUOTED")]    // aun vigente
    public void DisplayStatusAt_Quoted_IsExpiredOnceItsValidityEnds(int minutesUntilExpiry, string expected)
    {
        var status = Negotiation.DisplayStatusAt(NegotiationStatus.QUOTED, Now.AddMinutes(minutesUntilExpiry), Now);

        Assert.Equal(expected, status.ToString());
    }

    [Theory]
    [InlineData(NegotiationStatus.CONFIRMED)]
    [InlineData(NegotiationStatus.DISBURSED)]
    [InlineData(NegotiationStatus.CANCELLED)]
    public void DisplayStatusAt_NotQuoted_KeepsStoredStatusEvenIfExpiresAtPassed(NegotiationStatus stored)
    {
        Assert.Equal(stored, Negotiation.DisplayStatusAt(stored, Now.AddHours(-1), Now));
    }

    public static TheoryData<NegotiationStatus, int> StoredStatusAndMinutesUntilExpiry()
    {
        var data = new TheoryData<NegotiationStatus, int>();
        foreach (var stored in Enum.GetValues<NegotiationStatus>())
        foreach (var minutes in new[] { -1, 0, 1 })
        {
            data.Add(stored, minutes);
        }
        return data;
    }

    /// <summary>
    /// RF-08: el filtro de la lista coincide con el estado mostrado. Para cada estado guardado y cada vigencia
    /// (vencida, vence ahora, vigente), la negociacion entra en exactamente un filtro: el de DisplayStatusAt.
    /// </summary>
    [Theory]
    [MemberData(nameof(StoredStatusAndMinutesUntilExpiry))]
    public void HasDisplayStatusAt_MatchesOnlyTheDisplayedStatus(NegotiationStatus stored, int minutesUntilExpiry)
    {
        var negotiation = CreateNegotiationIn(stored);
        negotiation.ExpiresAt = Now.AddMinutes(minutesUntilExpiry);
        var displayed = Negotiation.DisplayStatusAt(stored, negotiation.ExpiresAt, Now);

        var matching = Enum.GetValues<NegotiationStatus>()
            .Where(filter => Negotiation.HasDisplayStatusAt(filter, Now).Compile()(negotiation));

        Assert.Equal([displayed], matching);
    }
}
