using Microsoft.Extensions.Options;

namespace ProntoPago.Backend.Services;

/// <summary>
/// Reloj del negocio. Toda regla que dependa de "ahora" u "hoy" (RN-02, vigencia de cotizaciones)
/// debe leer la hora de aqui y no de <see cref="DateTime.Now"/>, para poder fijarla por configuracion y en pruebas.
/// </summary>
public interface IBusinessClock
{
    /// <summary>
    /// Hora actual del negocio, expresada en la zona horaria del negocio.
    /// </summary>
    DateTimeOffset Now { get; }

    /// <summary>
    /// Fecha calendario actual en la zona horaria del negocio.
    /// </summary>
    DateOnly Today => DateOnly.FromDateTime(Now.DateTime);
}

/// <summary>
/// Si <see cref="BusinessOptions.StartTime"/> esta configurada, el reloj arranca en esa hora cuando se crea
/// (al iniciar el backend) y avanza al ritmo de <see cref="TimeProvider"/>; si no, devuelve la hora real.
/// </summary>
public class BusinessClock(IOptions<BusinessOptions> options, TimeProvider timeProvider) : IBusinessClock
{
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly DateTimeOffset? _startTime = options.Value.StartTime;
    private readonly DateTimeOffset _realStart = timeProvider.GetUtcNow();
    private readonly TimeSpan _utcOffset = options.Value.UtcOffset;

    public DateTimeOffset Now
    {
        get
        {
            var realNow = _timeProvider.GetUtcNow();
            var now = _startTime is { } start ? start + (realNow - _realStart) : realNow;
            return now.ToOffset(_utcOffset);
        }
    }
}
