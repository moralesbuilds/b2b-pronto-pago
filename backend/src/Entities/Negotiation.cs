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

    public NegotiationStatus Status { get; set; }

    public DateOnly ValueDate { get; set; }

    public decimal TotalAmount { get; set; }

    public decimal TotalDiscount { get; set; }

    public decimal TotalCommission { get; set; }

    public decimal TotalNet { get; set; }

    public DateTimeOffset QuotedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public List<NegotiationInvoice> Invoices { get; set; } = [];

    public List<NegotiationEvent> Events { get; set; } = [];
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
