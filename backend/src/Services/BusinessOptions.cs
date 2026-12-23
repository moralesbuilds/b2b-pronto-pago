using System.Globalization;

namespace ProntoPago.Backend.Services;

/// <summary>
/// Configuracion del reloj y del calendario del negocio. Se lee de la seccion "Business"
/// (variables de entorno Business__StartTime, Business__UtcOffset, Business__Holidays).
/// </summary>
public class BusinessOptions
{
    public const string SectionName = "Business";

    /// <summary>
    /// Hora inicial del negocio (p. ej. "2026-03-02T10:00:00-05:00"). El reloj arranca en esta hora
    /// al iniciar el backend y avanza al ritmo del reloj real. Si se omite se usa la hora real.
    /// </summary>
    public DateTimeOffset? StartTime { get; set; }

    /// <summary>
    /// Zona horaria del negocio como desfase respecto a UTC. Define cual es el dia "hoy" (RN-02).
    /// </summary>
    public TimeSpan UtcOffset { get; set; } = TimeSpan.FromHours(-5);

    /// <summary>
    /// Festivos separados por coma en formato yyyy-MM-dd (p. ej. "2026-03-09,2026-05-01").
    /// </summary>
    public string? Holidays { get; set; }

    public bool TryParseHolidays(out IReadOnlySet<DateOnly> holidays)
    {
        var result = new HashSet<DateOnly>();
        holidays = result;

        foreach (var raw in (Holidays ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return false;

            result.Add(day);
        }

        return true;
    }

    public IReadOnlySet<DateOnly> ParseHolidays() =>
        TryParseHolidays(out var holidays)
            ? holidays
            : throw new InvalidOperationException("Business:Holidays debe ser una lista de fechas yyyy-MM-dd separadas por coma");
}
