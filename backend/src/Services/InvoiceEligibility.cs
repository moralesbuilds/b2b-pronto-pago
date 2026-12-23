using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Services;

public record InvoiceEligibilityResult(int TermDays, IReadOnlyList<IneligibilityReason> Reasons)
{
    public bool Eligible => Reasons.Count == 0;
}

/// <summary>
/// RN-08: una factura es elegible si esta AVAILABLE, es del proveedor, su plazo esta entre 10 y 120 dias,
/// vale 100,00 o mas y no esta en una negociacion activa. Que sea del proveedor lo garantiza la consulta
/// (solo se evaluan facturas del proveedor autenticado).
/// </summary>
public static class InvoiceEligibility
{
    public const int MinTermDays = 10;
    public const int MaxTermDays = 120;
    public const decimal MinAmount = 100.00m;

    public const string NotAvailable = "NOT_AVAILABLE";
    public const string TermTooShort = "TERM_TOO_SHORT";
    public const string TermTooLong = "TERM_TOO_LONG";
    public const string AmountTooLow = "AMOUNT_TOO_LOW";
    public const string InActiveNegotiation = "IN_ACTIVE_NEGOTIATION";

    /// <param name="inActiveNegotiation">Si la factura esta en una negociacion con <see cref="Negotiation.IsActive"/>.</param>
    public static InvoiceEligibilityResult Evaluate(Invoice invoice, DateOnly valueDate, bool inActiveNegotiation)
    {
        var termDays = BusinessCalendar.TermDays(valueDate, invoice.DueDate);
        var reasons = new List<IneligibilityReason>();

        if (invoice.Status != InvoiceStatus.AVAILABLE)
            reasons.Add(new(NotAvailable, $"La factura no esta disponible (estado {invoice.Status})."));

        if (termDays < MinTermDays)
            reasons.Add(new(TermTooShort, $"El plazo es de {termDays} dias; el minimo es {MinTermDays}."));
        else if (termDays > MaxTermDays)
            reasons.Add(new(TermTooLong, $"El plazo es de {termDays} dias; el maximo es {MaxTermDays}."));

        if (invoice.Amount < MinAmount)
            reasons.Add(new(AmountTooLow, $"El monto {invoice.Amount:0.00} es menor al minimo de {MinAmount:0.00}."));

        if (inActiveNegotiation)
            reasons.Add(new(InActiveNegotiation, "La factura ya esta en una negociacion activa."));

        return new InvoiceEligibilityResult(termDays, reasons);
    }
}
