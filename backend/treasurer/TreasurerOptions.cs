using Treasurer.Entities;

namespace Treasurer;

/// <summary>
/// Configuracion de la tesoreria simulada (Treasurer__Mode, Treasurer__TransientFailures,
/// Treasurer__TimeoutDelaySeconds).
/// </summary>
public class TreasurerOptions
{
    public const string SectionName = "Treasurer";

    /// <summary>Modo por defecto. Una solicitud puede cambiarlo con la cabecera X-TREASURER-MODE.</summary>
    public TreasurerMode Mode { get; set; } = TreasurerMode.OK;

    /// <summary>En TRANSIENT_ERROR, cuantas veces falla cada referencia antes de pagar.</summary>
    public int TransientFailures { get; set; } = 2;

    /// <summary>En TIMEOUT_AFTER_SUCCESS, cuanto se retiene la solicitud antes de cortar la conexion sin responder.</summary>
    public int TimeoutDelaySeconds { get; set; } = 30;
}
