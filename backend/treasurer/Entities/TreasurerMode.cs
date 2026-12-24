namespace Treasurer.Entities;

/// <summary>
/// Comportamiento que simula la tesoreria al recibir un pago.
/// </summary>
public enum TreasurerMode
{
    /// <summary>Paga y confirma.</summary>
    OK,

    /// <summary>Falla N veces por referencia con un error temporal y luego paga.</summary>
    TRANSIENT_ERROR,

    /// <summary>Paga, pero la respuesta nunca llega al cliente.</summary>
    TIMEOUT_AFTER_SUCCESS,

    /// <summary>Rechaza el pago de forma definitiva.</summary>
    PERMANENT_REJECTION,
}
