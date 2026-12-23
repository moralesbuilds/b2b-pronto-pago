using ProntoPago.Backend.Services;

namespace ProntoPago.Backend.Tests.Unit.Services;

/// <summary>
/// RN-01 y RN-04 a RN-07: tasa por tramo, descuento, comision y neto de una factura.
/// </summary>
public class QuoteCalculatorTests
{
    [Theory]
    [InlineData(10, "0.09")]
    [InlineData(30, "0.09")]
    [InlineData(31, "0.105")]
    [InlineData(60, "0.105")]
    [InlineData(61, "0.12")]
    [InlineData(90, "0.12")]
    [InlineData(91, "0.135")]
    [InlineData(120, "0.135")]
    public void AnnualRateFor_TermInsideATier_ReturnsTierRate(int termDays, string expected)
    {
        Assert.Equal(decimal.Parse(expected), QuoteCalculator.AnnualRateFor(termDays));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(121)]
    [InlineData(-5)]
    public void AnnualRateFor_TermOutsideTable_ReturnsNull(int termDays)
    {
        Assert.Null(QuoteCalculator.AnnualRateFor(termDays));
    }

    [Theory]
    // valor, plazo, tasa, descuento, comision, neto
    [InlineData("1000.00", 30, "0.09", "7.50", "5.00", "987.50")]
    [InlineData("2500.50", 30, "0.09", "18.75", "12.50", "2469.25")] // 18,75375 baja a 18,75; 12,5025 baja a 12,50
    [InlineData("1006.00", 30, "0.09", "7.55", "5.03", "993.42")]    // 7,545 sube a 7,55 (mitad hacia arriba)
    [InlineData("200.00", 10, "0.09", "0.50", "2.00", "197.50")]     // comision minima 2,00 (0,5 % = 1,00)
    [InlineData("10000.00", 45, "0.105", "131.25", "50.00", "9818.75")]
    [InlineData("4200.00", 88, "0.12", "123.20", "21.00", "4055.80")]
    [InlineData("12000.00", 100, "0.135", "450.00", "60.00", "11490.00")]
    [InlineData("100.00", 120, "0.135", "4.50", "2.00", "93.50")]    // peor caso: el neto sigue siendo positivo
    public void Calculate_ReturnsRoundedLine(string amount, int term, string rate, string discount, string commission, string net)
    {
        var line = QuoteCalculator.Calculate(decimal.Parse(amount), term);

        Assert.Equal(decimal.Parse(amount), line.Amount);
        Assert.Equal(term, line.TermDays);
        Assert.Equal(decimal.Parse(rate), line.AnnualRate);
        Assert.Equal(decimal.Parse(discount), line.Discount);
        Assert.Equal(decimal.Parse(commission), line.Commission);
        Assert.Equal(decimal.Parse(net), line.Net);
        Assert.Equal(line.Amount - line.Discount - line.Commission, line.Net);
    }

    [Theory]
    [InlineData("401.00", "2.01")] // 2,005 sube a 2,01 y supera el minimo
    [InlineData("501.00", "2.51")] // 2,505 sube a 2,51
    [InlineData("399.00", "2.00")] // 1,995 sube a 2,00
    [InlineData("300.00", "2.00")] // 1,50: aplica el minimo
    public void Calculate_Commission_RoundsHalfUpAndAppliesMinimum(string amount, string expected)
    {
        Assert.Equal(decimal.Parse(expected), QuoteCalculator.Calculate(decimal.Parse(amount), 30).Commission);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(121)]
    public void Calculate_TermWithoutRate_Throws(int termDays)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QuoteCalculator.Calculate(1000m, termDays));
    }

    [Theory]
    [InlineData("0.005", "0.01")]
    [InlineData("0.004", "0.00")]
    [InlineData("7.545", "7.55")]
    [InlineData("7.5449999", "7.54")]
    public void RoundMoney_RoundsHalfUpToTwoDecimals(string value, string expected)
    {
        Assert.Equal(decimal.Parse(expected), QuoteCalculator.RoundMoney(decimal.Parse(value)));
    }
}

/// <summary>
/// RN-10: la cotizacion vence a los 15 minutos o al cambiar el dia habil, lo que ocurra primero. Hora del negocio UTC-5.
/// </summary>
public class QuoteExpirationTests
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(-5);

    private static DateTimeOffset At(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, Offset);

    [Fact]
    public void ExpiresAt_EarlyInTheBusinessDay_Is15MinutesLater()
    {
        Assert.Equal(At(3, 2, 10, 15), QuoteService.ExpiresAt(At(3, 2, 10, 0), new DateOnly(2026, 3, 2)));
    }

    [Fact]
    public void ExpiresAt_CloseToMidnight_IsAtTheBusinessDayChange()
    {
        Assert.Equal(At(3, 3, 0, 0), QuoteService.ExpiresAt(At(3, 2, 23, 55), new DateOnly(2026, 3, 2)));
    }

    [Fact]
    public void ExpiresAt_SaturdayNight_IsNotCutAtMidnightBecauseTheValueDateDoesNotChange()
    {
        // Sabado 23:59: la fecha valor es el martes 2026-03-10 (el lunes 09 es festivo) y sigue siendolo el domingo.
        Assert.Equal(At(3, 8, 0, 14), QuoteService.ExpiresAt(At(3, 7, 23, 59), new DateOnly(2026, 3, 10)));
    }
}
