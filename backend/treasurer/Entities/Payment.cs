namespace Treasurer.Entities;

public enum PaymentStatus
{
    PAID,
    REJECTED,
}

/// <summary>
/// Resultado definitivo de un pago. Cada fila PAID es un pago realmente ejecutado: la referencia
/// no es unica a proposito, para que un pago doble quede registrado como dos filas y se pueda detectar.
/// </summary>
public class Payment
{
    public long Id { get; set; }
    public required string Reference { get; set; }
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
