using ProntoPago.Backend.Services;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Tests.Unit.Services;

/// <summary>
/// RN-08 con fecha valor 2026-03-02.
/// </summary>
public class InvoiceEligibilityTests
{
    private static readonly DateOnly ValueDate = new(2026, 3, 2);

    private static Invoice NewInvoice(decimal amount = 1000m, string due = "2026-04-01", InvoiceStatus status = InvoiceStatus.AVAILABLE) =>
        new() { Payer = "P-001", SupplierId = 1, Code = "T-1", Amount = amount, DueDate = DateOnly.Parse(due), Status = status };

    [Theory]
    [InlineData(1000, "2026-04-01")]
    [InlineData(100.00, "2026-03-12")] // limites inferiores: 100,00 y 10 dias
    [InlineData(100.00, "2026-06-30")] // limite superior: 120 dias
    public void Evaluate_EligibleInvoice_HasNoReasons(decimal amount, string due)
    {
        var result = InvoiceEligibility.Evaluate(NewInvoice(amount, due), ValueDate, inActiveNegotiation: false);

        Assert.True(result.Eligible);
        Assert.Empty(result.Reasons);
    }

    [Theory]
    [InlineData(1000, "2026-04-01", InvoiceStatus.NEGOTIATED, false, new[] { "NOT_AVAILABLE" })]
    [InlineData(1000, "2026-04-01", InvoiceStatus.BLOCKED, false, new[] { "NOT_AVAILABLE" })]
    [InlineData(1000, "2026-03-11", InvoiceStatus.AVAILABLE, false, new[] { "TERM_TOO_SHORT" })]
    [InlineData(1000, "2026-02-01", InvoiceStatus.AVAILABLE, false, new[] { "TERM_TOO_SHORT" })]
    [InlineData(1000, "2026-07-01", InvoiceStatus.AVAILABLE, false, new[] { "TERM_TOO_LONG" })]
    [InlineData(99.99, "2026-04-01", InvoiceStatus.AVAILABLE, false, new[] { "AMOUNT_TOO_LOW" })]
    [InlineData(1000, "2026-04-01", InvoiceStatus.AVAILABLE, true, new[] { "IN_ACTIVE_NEGOTIATION" })]
    [InlineData(50, "2026-03-05", InvoiceStatus.BLOCKED, true,
        new[] { "NOT_AVAILABLE", "TERM_TOO_SHORT", "AMOUNT_TOO_LOW", "IN_ACTIVE_NEGOTIATION" })]
    public void Evaluate_IneligibleInvoice_ListsEveryReason(decimal amount, string due, InvoiceStatus status, bool inNegotiation, string[] expected)
    {
        var result = InvoiceEligibility.Evaluate(NewInvoice(amount, due, status), ValueDate, inNegotiation);

        Assert.False(result.Eligible);
        Assert.Equal(expected, result.Reasons.Select(r => r.Code));
        Assert.All(result.Reasons, r => Assert.False(string.IsNullOrWhiteSpace(r.Message)));
    }
}
