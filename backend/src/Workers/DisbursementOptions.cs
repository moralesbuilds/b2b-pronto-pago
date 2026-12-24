namespace ProntoPago.Backend.Workers;

/// <summary>
/// Configuracion del proceso de desembolso (Disbursement__*). Se valida al iniciar.
/// </summary>
public class DisbursementOptions
{
    public const string SectionName = "Disbursement";

    /// <summary>
    /// Si es falso el worker no arranca (las pruebas de integracion lo apagan y ejecutan el procesador a mano).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// URL base de la tesoreria (POST /pay y GET /pay/{reference}).
    /// </summary>
    public string TreasurerUrl { get; set; } = "http://localhost:5001";

    /// <summary>
    /// Tiempo maximo de espera de una llamada a tesoreria. Vencido, el resultado es desconocido (RN-17).
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Espera entre consultas a la cola cuando no hay mensajes pendientes.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Cuanto tiempo queda reservado un mensaje tomado. Debe cubrir un GET y un POST completos
    /// (ver <see cref="IsLockLongEnough"/>); si vence, otro proceso puede tomar el mensaje.
    /// </summary>
    public TimeSpan LockDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// RN-16: intentos de pago (POST) por ciclo.
    /// </summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>
    /// RN-16: espera despues del primer intento fallido. Las siguientes crecen por <see cref="RetryBackoffFactor"/>.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    public double RetryBackoffFactor { get; set; } = 2;

    /// <summary>
    /// RN-17: espera antes de volver a consultar el estado de un pago cuando tesoreria tampoco respondio la consulta.
    /// </summary>
    public TimeSpan StatusCheckDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Mensajes que se toman de una vez.
    /// </summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>
    /// Espera antes del siguiente paso tras el intento numero <paramref name="attempt"/> (desde 1): base, base x factor, ...
    /// </summary>
    public TimeSpan RetryDelayFor(int attempt) =>
        RetryBaseDelay * Math.Pow(RetryBackoffFactor, Math.Max(0, attempt - 1));

    /// <summary>
    /// La reserva debe durar mas que una consulta y un pago seguidos, con margen: si venciera durante el POST,
    /// otro proceso podria consultar antes de que tesoreria registre el pago y volver a pagar.
    /// </summary>
    public bool IsLockLongEnough() => LockDuration > RequestTimeout * 3;
}
