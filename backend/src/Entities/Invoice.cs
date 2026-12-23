namespace ProntoPago.Backend.Entities;

public class Invoice
{
    public long Id { get; set; }

    /// <summary>
    /// Codigo del pagador que debe la factura (FK Payers.Payer).
    /// </summary>
    public required string Payer { get; set; }

    /// <summary>
    /// Usuario proveedor que emitio la factura (FK Users.Id).
    /// </summary>
    public long SupplierId { get; set; }

    /// <summary>
    /// Numero de la factura (p. ej. "F-00001"). Columna "Invoice".
    /// </summary>
    public required string Code { get; set; }

    public decimal Amount { get; set; }

    public DateOnly DueDate { get; set; }

    public InvoiceStatus Status { get; set; }
}

public enum InvoiceStatus
{
    AVAILABLE,
    NEGOTIATED,
    BLOCKED,
}
