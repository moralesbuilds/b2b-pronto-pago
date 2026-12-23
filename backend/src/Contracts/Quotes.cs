using System.Text.Json.Serialization;

namespace ProntoPago.Backend.Contracts;

/// <summary>
/// RN-19: el cliente solo envia los codigos de las facturas (p. ej. "INV-001"); montos, tasas y estados
/// los calcula el servidor.
/// </summary>
public record QuoteInvoicesRequest(IReadOnlyList<string?>? Invoices);

public static class QuoteResult
{
    public const string Ok = "ok";
    public const string Failed = "failed";
}

/// <summary>
/// RF-02: resultado de cotizar un lote. Con <c>result = "ok"</c> trae la negociacion creada, la fecha valor,
/// la hora de la cotizacion y su vencimiento (hora del negocio) y los totales; con <c>"failed"</c> solo el detalle por factura (RN-09: no se guarda nada).
/// </summary>
public record QuoteInvoicesResponse(
    string Result,
    IReadOnlyList<QuotedInvoice> Invoices,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? NegotiationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? ValueDate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ExpiresAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteTotals? Totals = null,
    // Con ExpiresAt, permite al cliente calcular la vigencia restante sin comparar con su propio reloj
    // (el reloj del negocio puede no ser la hora real; ver Business__StartTime).
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? QuotedAt = null);

public record QuoteTotals(decimal Amount, decimal Discount, decimal Commission, decimal Net);

/// <summary>
/// Una factura del lote. Si es valida trae su calculo; si no, los motivos en <see cref="Errors"/>.
/// </summary>
public record QuotedInvoice(
    string Invoice,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? DueDate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TermDays = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? AnnualRate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Discount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Commission = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Net = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<IneligibilityReason>? Errors = null);
