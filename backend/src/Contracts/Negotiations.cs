namespace ProntoPago.Backend.Contracts;

/// <summary>
/// RF-05: una pagina de negociaciones: las del proveedor autenticado o, para un operador, las de todos. <c>Page</c> empieza en 1.
/// </summary>
public record NegotiationListResponse(
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    IReadOnlyList<NegotiationItem> Items);

/// <summary>
/// Una negociacion de la lista. <c>Status</c> es el estado que ve el cliente: una cotizacion QUOTED ya vencida
/// se muestra como EXPIRED (RN-10). <c>Supplier</c> es el nombre del proveedor. <c>QuotedAt</c> y <c>ExpiresAt</c>
/// van en hora del negocio.
/// </summary>
public record NegotiationItem(
    long Id,
    string Supplier,
    string Status,
    DateOnly ValueDate,
    decimal TotalAmount,
    decimal TotalDiscount,
    decimal TotalCommission,
    decimal TotalNet,
    DateTimeOffset QuotedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// RF-04: detalle de una negociacion con sus facturas y su linea de tiempo. Montos y tasas son los guardados al
/// cotizar (no se recalculan). <c>Status</c> sigue el mismo criterio que <see cref="NegotiationItem"/> (RN-10).
/// Las horas van en hora del negocio. <c>AllowedActions</c>: acciones que el usuario autenticado puede pedir ahora
/// (CONFIRM, CANCEL, RETRY, CLOSE), segun el estado mostrado y su rol (RN-13, RN-19).
/// </summary>
public record NegotiationDetailResponse(
    long Id,
    string Status,
    string Payer,
    DateOnly ValueDate,
    decimal TotalAmount,
    decimal TotalDiscount,
    decimal TotalCommission,
    decimal TotalNet,
    DateTimeOffset QuotedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<NegotiationInvoiceDetail> Invoices,
    IReadOnlyList<NegotiationEventDetail> Events,
    IReadOnlyList<string> AllowedActions);

/// <summary>
/// Una factura de la negociacion con el calculo guardado al cotizar. <c>AnnualRate</c> es una fraccion (0.125 = 12,5 %).
/// </summary>
public record NegotiationInvoiceDetail(
    string Invoice,
    decimal Amount,
    DateOnly DueDate,
    int TermDays,
    decimal AnnualRate,
    decimal Discount,
    decimal Commission,
    decimal Net);

/// <summary>
/// RN-20: un registro de la bitacora. <c>FromStatus</c> es nulo en la creacion de la negociacion. Un evento
/// PAYMENT_RESULT_UNKNOWN indica que tesoreria no respondio y el resultado del pago es desconocido (RN-17).
/// </summary>
public record NegotiationEventDetail(
    long Id,
    string EventType,
    string? FromStatus,
    string ToStatus,
    string Actor,
    DateTimeOffset OccurredAt,
    string CorrelationId);

/// <summary>
/// RF-09 / RF-06: resultado de una accion sobre una negociacion. <c>Status</c> es el estado nuevo: DISBURSING al
/// reintentar (el desembolso queda programado, no se espera), CLOSED al cerrar o CANCELLED al cancelar.
/// <c>ReleasedAmount</c> solo al cerrar o cancelar: el cupo liberado (RN-12: la suma del valor de las facturas).
/// </summary>
public record NegotiationActionResponse(
    long NegotiationId,
    string Status,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] decimal? ReleasedAmount = null);
