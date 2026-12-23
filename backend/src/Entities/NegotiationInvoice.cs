namespace ProntoPago.Backend.Entities;

/// <summary>
/// Detalle del calculo de una factura dentro de una negociacion (RN-03 a RN-07).
/// </summary>
public class NegotiationInvoice
{
    public long NegotiationId { get; set; }

    public long InvoiceId { get; set; }

    public decimal Amount { get; set; }

    public int TermDays { get; set; }

    /// <summary>
    /// Tasa anual como fraccion (0.125000 = 12,5 %).
    /// </summary>
    public decimal AnnualRate { get; set; }

    public decimal Discount { get; set; }

    public decimal Commission { get; set; }

    public decimal Net { get; set; }

    public Negotiation Negotiation { get; set; } = default!;

    public Invoice Invoice { get; set; } = default!;
}
