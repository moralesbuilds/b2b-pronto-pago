namespace ProntoPago.Backend.Contracts;

/// <summary>
/// RF-07: cupo del pagador. Los montos van como texto en USD con 2 decimales (p. ej. "50000.00", RN-01) para que el
/// cliente los muestre tal cual, sin recalcular. <c>Available</c> = <c>Limit</c> − <c>Reserved</c> − <c>Used</c>
/// (RN-12), calculado en el backend y nunca negativo.
/// </summary>
public record AvailableQuotaResponse(
    string PayerId,
    string Limit,
    string Reserved,
    string Used,
    string Available);
