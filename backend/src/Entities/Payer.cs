namespace ProntoPago.Backend.Entities;

/// <summary>
/// Empresa pagadora de las facturas. Su cupo limita cuanto se puede adelantar a sus proveedores.
/// </summary>
public class Payer
{
    public long Id { get; set; }

    /// <summary>
    /// Codigo del pagador (p. ej. "P-001"). Columna "Payer".
    /// </summary>
    public required string Code { get; set; }

    /// <summary>
    /// Cupo maximo aprobado para el pagador.
    /// </summary>
    public decimal LimitQuota { get; set; }

    /// <summary>
    /// Cupo reservado por negociaciones confirmadas que aun no se desembolsan.
    /// </summary>
    public decimal ReservedQuota { get; set; }

    /// <summary>
    /// Cupo consumido por negociaciones ya desembolsadas.
    /// </summary>
    public decimal UsedQuota { get; set; }
}
