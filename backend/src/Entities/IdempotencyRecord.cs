namespace ProntoPago.Backend.Entities;

/// <summary>
/// RN-18: respuesta guardada de una escritura, identificada por la cabecera Idempotency-Key y el usuario que la envio.
/// Repetir la misma clave devuelve esta respuesta sin volver a ejecutar la operacion.
/// </summary>
public class IdempotencyRecord
{
    public Guid Key { get; set; }

    public long UserId { get; set; }

    /// <summary>
    /// Metodo y ruta de la solicitud original (p. ej. "POST /quote_invoices"), seguidos del contenido que la identifica
    /// cuando la operacion lo indica (p. ej. "POST /confirm_quote negotiationId=5"). Distingue una repeticion de un reuso
    /// indebido de la clave.
    /// </summary>
    public required string RequestPath { get; set; }

    public int StatusCode { get; set; }

    /// <summary>
    /// Cuerpo JSON de la respuesta original, tal como se envio al cliente.
    /// </summary>
    public required string ResponseBody { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
