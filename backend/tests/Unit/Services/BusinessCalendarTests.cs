using ProntoPago.Backend.Services;

namespace ProntoPago.Backend.Tests.Unit.Services;

/// <summary>
/// RN-02 (fecha valor) y RN-03 (plazo) con los festivos del enunciado: 2026-03-09 y 2026-05-01.
/// </summary>
public class BusinessCalendarTests
{
    private readonly BusinessCalendar _calendar = new(new HashSet<DateOnly> { new(2026, 3, 9), new(2026, 5, 1) });

    [Theory]
    [InlineData("2026-03-02", "2026-03-02")] // lunes habil
    [InlineData("2026-03-06", "2026-03-06")] // viernes habil
    [InlineData("2026-03-07", "2026-03-10")] // sabado -> salta domingo y el lunes festivo
    [InlineData("2026-03-08", "2026-03-10")] // domingo -> salta el lunes festivo
    [InlineData("2026-03-09", "2026-03-10")] // lunes festivo
    [InlineData("2026-05-01", "2026-05-04")] // viernes festivo -> lunes
    public void ValueDateFor_ReturnsTodayOrNextBusinessDay(string today, string expected)
    {
        Assert.Equal(DateOnly.Parse(expected), _calendar.ValueDateFor(DateOnly.Parse(today)));
    }

    [Theory]
    [InlineData("2026-03-02", "2026-03-12", 10)]
    [InlineData("2026-03-02", "2026-06-30", 120)]
    [InlineData("2026-03-02", "2026-03-02", 0)]
    [InlineData("2026-03-02", "2026-02-27", -3)]
    public void TermDays_CountsCalendarDays(string valueDate, string dueDate, int expected)
    {
        Assert.Equal(expected, BusinessCalendar.TermDays(DateOnly.Parse(valueDate), DateOnly.Parse(dueDate)));
    }
}
