using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Unit.Entities;

/// <summary>
/// RN-15: la referencia de pago es una por negociacion y no cambia. RN-20: los eventos de pago quedan en la bitacora
/// sin cambiar el estado.
/// </summary>
public class NegotiationDisbursementTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 2, 15, 0, 0, TimeSpan.Zero);

    private static Negotiation Disbursing()
    {
        var negotiation = new Negotiation { Id = 7, Payer = "P-001" };
        negotiation.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER, Now, "c1");
        negotiation.TransitionTo(NegotiationStatus.DISBURSING, NegotiationActor.SYSTEM, Now, "c1");
        return negotiation;
    }

    [Fact]
    public void EnsureDisbursementReference_IsAssignedOnceAndNeverChanges()
    {
        var negotiation = new Negotiation { Id = 7, Payer = "P-001" };
        Assert.Null(negotiation.DisbursementReference);

        var first = negotiation.EnsureDisbursementReference();
        var second = negotiation.EnsureDisbursementReference();

        Assert.StartsWith("NEG-7-", first);
        Assert.Equal(first, second);
        Assert.Equal(first, negotiation.DisbursementReference);
        Assert.True(first.Length <= 100, "tesoreria acepta referencias de hasta 100 caracteres");
    }

    [Fact]
    public void EnsureDisbursementReference_DiffersBetweenNegotiationsWithSameId() =>
        Assert.NotEqual(new Negotiation { Id = 1, Payer = "P" }.EnsureDisbursementReference(),
            new Negotiation { Id = 1, Payer = "P" }.EnsureDisbursementReference());

    [Theory]
    [InlineData(NegotiationEventType.PAYMENT_ATTEMPTED)]
    [InlineData(NegotiationEventType.PAYMENT_TRANSIENT_ERROR)]
    [InlineData(NegotiationEventType.PAYMENT_RESULT_UNKNOWN)]
    [InlineData(NegotiationEventType.PAYMENT_STATUS_CHECKED)]
    public void RecordPaymentEvent_InDisbursing_AddsEventWithoutChangingStatus(NegotiationEventType type)
    {
        var negotiation = Disbursing();

        negotiation.RecordPaymentEvent(type, NegotiationActor.SYSTEM, Now, "c2");

        Assert.Equal(NegotiationStatus.DISBURSING, negotiation.Status);
        var evt = negotiation.Events[^1];
        Assert.Equal((type, NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSING, "SYSTEM", "c2"),
            (evt.EventType, evt.FromStatus, evt.ToStatus, evt.Actor, evt.CorrelationId));
    }

    [Fact]
    public void RecordPaymentEvent_OutsideDisbursing_Throws()
    {
        var negotiation = new Negotiation { Id = 7, Payer = "P-001" };

        Assert.Throws<InvalidOperationException>(() =>
            negotiation.RecordPaymentEvent(NegotiationEventType.PAYMENT_ATTEMPTED, NegotiationActor.SYSTEM, Now, "c"));
        Assert.Empty(negotiation.Events);
    }

    [Fact]
    public void RecordPaymentEvent_StatusChanged_Throws() =>
        Assert.Throws<ArgumentException>(() =>
            Disbursing().RecordPaymentEvent(NegotiationEventType.STATUS_CHANGED, NegotiationActor.SYSTEM, Now, "c"));
}
