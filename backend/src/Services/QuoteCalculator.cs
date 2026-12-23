namespace ProntoPago.Backend.Services;

/// <summary>
/// Calculo de una factura dentro de una cotizacion. Montos en USD con 2 decimales.
/// </summary>
public record QuoteLine(decimal Amount, int TermDays, decimal AnnualRate, decimal Discount, decimal Commission, decimal Net);

/// <summary>
/// RN-01 y RN-04 a RN-07: tasa, descuento, comision y neto de una factura, con aritmetica decimal exacta.
/// </summary>
public static class QuoteCalculator
{
    public const decimal MinCommission = 2.00m;
    public const decimal CommissionRate = 0.005m;
    public const int DayCountBasis = 360;

    /// <summary>
    /// RN-04: tasa anual (fraccion) por tramo de plazo, de mayor a menor: (plazo maximo del tramo, tasa).
    /// </summary>
    private static readonly (int MaxTermDays, decimal Rate)[] RateTable =
    [
        (30, 0.0900m),
        (60, 0.1050m),
        (90, 0.1200m),
        (120, 0.1350m),
    ];

    /// <summary>
    /// RN-04: tasa anual del tramo que contiene <paramref name="termDays"/>; nulo si esta fuera de 10 a 120 dias.
    /// </summary>
    public static decimal? AnnualRateFor(int termDays)
    {
        if (termDays is < InvoiceEligibility.MinTermDays or > InvoiceEligibility.MaxTermDays)
            return null;

        foreach (var (maxTermDays, rate) in RateTable)
        {
            if (termDays <= maxTermDays)
                return rate;
        }

        return null;
    }

    /// <summary>
    /// Calcula la linea de una factura. El plazo debe estar entre 10 y 120 dias (RN-08).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">El plazo no tiene tasa.</exception>
    public static QuoteLine Calculate(decimal amount, int termDays)
    {
        var rate = AnnualRateFor(termDays)
                   ?? throw new ArgumentOutOfRangeException(nameof(termDays), termDays, "El plazo no tiene tasa definida.");

        // RN-05 y RN-06: se redondea una sola vez por factura, al final de cada calculo.
        var discount = RoundMoney(amount * rate * termDays / DayCountBasis);
        var commission = Math.Max(MinCommission, RoundMoney(amount * CommissionRate));
        // RN-07: resta de valores ya redondeados, exacta.
        var net = amount - discount - commission;

        return new QuoteLine(amount, termDays, rate, discount, commission, net);
    }

    /// <summary>
    /// RN-01: 2 decimales con mitad hacia arriba (0,005 sube a 0,01). Los montos son positivos,
    /// asi que alejarse de cero equivale a subir.
    /// </summary>
    public static decimal RoundMoney(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
