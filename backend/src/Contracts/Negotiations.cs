namespace ProntoPago.Backend.Contracts;

/// <summary>
/// RF-05: una pagina de negociaciones del proveedor autenticado. <c>Page</c> empieza en 1.
/// </summary>
public record NegotiationListResponse(
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    IReadOnlyList<NegotiationItem> Items);

/// <summary>
/// Una negociacion de la lista. <c>Status</c> es el estado que ve el cliente: una cotizacion QUOTED ya vencida
/// se muestra como EXPIRED (RN-10). <c>QuotedAt</c> y <c>ExpiresAt</c> van en hora del negocio.
/// </summary>
public record NegotiationItem(
    long Id,
    string Status,
    DateOnly ValueDate,
    decimal TotalAmount,
    decimal TotalDiscount,
    decimal TotalCommission,
    decimal TotalNet,
    DateTimeOffset QuotedAt,
    DateTimeOffset ExpiresAt);
