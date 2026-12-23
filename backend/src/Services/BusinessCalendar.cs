namespace ProntoPago.Backend.Services;

/// <summary>
/// Dias habiles del negocio: lunes a viernes, excepto los festivos configurados.
/// </summary>
public class BusinessCalendar(IReadOnlySet<DateOnly> holidays)
{
    public IReadOnlySet<DateOnly> Holidays { get; } = holidays;

    public bool IsBusinessDay(DateOnly day) =>
        day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !Holidays.Contains(day);

    /// <summary>
    /// RN-02: fecha valor = <paramref name="today"/> si es dia habil; si no, el siguiente dia habil.
    /// </summary>
    public DateOnly ValueDateFor(DateOnly today)
    {
        var day = today;
        while (!IsBusinessDay(day))
            day = day.AddDays(1);

        return day;
    }

    /// <summary>
    /// RN-03: plazo = dias calendario entre la fecha valor y el vencimiento (negativo si ya vencio).
    /// </summary>
    public static int TermDays(DateOnly valueDate, DateOnly dueDate) => dueDate.DayNumber - valueDate.DayNumber;
}
