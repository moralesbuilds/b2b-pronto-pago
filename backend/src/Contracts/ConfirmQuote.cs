using System.Text.Json.Serialization;

namespace ProntoPago.Backend.Contracts;

/// <summary>
/// RF-03: el cliente solo envia el identificador de la cotizacion (negociacion en QUOTED); montos, tasas, facturas y
/// cupo los toma el servidor de lo guardado al cotizar (RN-11, RN-19).
/// </summary>
public record ConfirmQuoteRequest(long? NegotiationId);

/// <summary>
/// RF-03: resultado de confirmar una cotizacion. Con <c>result = "ok"</c> la negociacion queda CONFIRMED, el cupo y
/// las facturas reservados y el desembolso programado (no se espera). Con <c>"failed"</c> alguna factura ya no es
/// valida: se explica cada una y no se reserva nada (RN-09).
/// </summary>
public record ConfirmQuoteResponse(
    string Result,
    long NegotiationId,
    IReadOnlyList<QuotedInvoice> Invoices,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Payer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? ValueDate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteTotals? Totals = null,
    // RN-12: cupo reservado al pagador: la suma del valor de las facturas (no del neto).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ReservedAmount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ConfirmedAt = null);
