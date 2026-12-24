using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Primitives;

namespace ProntoPago.Backend.Workers;

/// <summary>
/// Modos de la tesoreria simulada que se aceptan en la cabecera X-TREASURER-MODE y se reenvian a tesoreria.
/// </summary>
public static class TreasurerModes
{
    public const string HeaderName = "X-TREASURER-MODE";

    public static readonly string[] Allowed = ["OK", "TRANSIENT_ERROR", "TIMEOUT_AFTER_SUCCESS", "PERMANENT_REJECTION"];

    /// <summary>
    /// Sin cabecera (o en blanco): verdadero con <paramref name="mode"/> nulo. Con un modo conocido (sin distinguir
    /// mayusculas): verdadero con el modo en mayusculas. Repetida o desconocida: falso.
    /// </summary>
    public static bool TryParse(StringValues header, out string? mode)
    {
        mode = null;
        if (header.Count == 0 || (header.Count == 1 && string.IsNullOrWhiteSpace(header[0])))
            return true;
        if (header.Count > 1)
            return false;

        var value = header[0]!.Trim().ToUpperInvariant();
        if (!Allowed.Contains(value))
            return false;

        mode = value;
        return true;
    }
}

public enum PayOutcome
{
    /// <summary>Tesoreria pago (200).</summary>
    Paid,

    /// <summary>Rechazo definitivo (422 u otro 4xx): no se reintenta (RN-16).</summary>
    Rejected,

    /// <summary>Tesoreria respondio que no pudo atender (503, 429, 408): no pago y se puede reintentar.</summary>
    TransientError,

    /// <summary>Sin respuesta (tiempo agotado, conexion cortada) o 5xx ambiguo: no se sabe si pago (RN-17).</summary>
    Unknown,
}

public record PayResult(PayOutcome Outcome, string Detail);

public enum PaymentLookupOutcome
{
    Paid,
    Rejected,

    /// <summary>Tesoreria no tiene un pago ni un rechazo con esa referencia: no se pago.</summary>
    NotFound,

    /// <summary>La consulta tampoco obtuvo respuesta: el resultado sigue desconocido.</summary>
    Unknown,
}

/// <param name="Executions">Pagos ejecutados con la referencia; mas de 1 es un pago doble.</param>
public record PaymentLookup(PaymentLookupOutcome Outcome, int Executions, string Detail);

/// <summary>
/// Adaptador de la tesoreria externa. No lanza excepciones por fallas de red o de tesoreria: las traduce a un
/// resultado. Solo propaga la cancelacion del proceso.
/// </summary>
public interface ITreasurerClient
{
    Task<PayResult> PayAsync(string reference, decimal amount, string? mode, CancellationToken ct);

    Task<PaymentLookup> GetPaymentAsync(string reference, string? mode, CancellationToken ct);
}

public class TreasurerClient(HttpClient http, ILogger<TreasurerClient> logger) : ITreasurerClient
{
    private record PayRequest(string Reference, decimal Amount);

    private record PaymentStatusResponse(string Reference, string Status, int Executions);

    public async Task<PayResult> PayAsync(string reference, decimal amount, string? mode, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "pay")
        {
            Content = JsonContent.Create(new PayRequest(reference, amount)),
        };
        AddMode(request, mode);

        try
        {
            using var response = await http.SendAsync(request, ct);
            var status = (int)response.StatusCode;
            var detail = $"POST /pay respondio {status}";

            return response.StatusCode switch
            {
                HttpStatusCode.OK or HttpStatusCode.Created => new PayResult(PayOutcome.Paid, detail),
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
                    => new PayResult(PayOutcome.TransientError, detail),
                _ when status is >= 400 and < 500 => new PayResult(PayOutcome.Rejected, detail),
                // 500, 502, 504 u otro: tesoreria pudo haber pagado antes de fallar.
                _ => new PayResult(PayOutcome.Unknown, detail),
            };
        }
        catch (Exception ex) when (IsNoResponse(ex, ct))
        {
            logger.LogWarning(ex, "POST /pay {Reference} sin respuesta", reference);
            return new PayResult(PayOutcome.Unknown, $"POST /pay sin respuesta: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public async Task<PaymentLookup> GetPaymentAsync(string reference, string? mode, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"pay/{Uri.EscapeDataString(reference)}");
        AddMode(request, mode);

        try
        {
            using var response = await http.SendAsync(request, ct);
            var detail = $"GET /pay respondio {(int)response.StatusCode}";

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new PaymentLookup(PaymentLookupOutcome.NotFound, 0, detail);
            if (response.StatusCode != HttpStatusCode.OK)
                return new PaymentLookup(PaymentLookupOutcome.Unknown, 0, detail);

            var body = await response.Content.ReadFromJsonAsync<PaymentStatusResponse>(ct);
            return body?.Status switch
            {
                "PAID" => new PaymentLookup(PaymentLookupOutcome.Paid, body.Executions, $"{detail} PAID"),
                "REJECTED" => new PaymentLookup(PaymentLookupOutcome.Rejected, 0, $"{detail} REJECTED"),
                _ => new PaymentLookup(PaymentLookupOutcome.Unknown, 0, $"{detail} con estado desconocido '{body?.Status}'"),
            };
        }
        catch (Exception ex) when (IsNoResponse(ex, ct) || ex is System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "GET /pay/{Reference} sin respuesta valida", reference);
            return new PaymentLookup(PaymentLookupOutcome.Unknown, 0,
                $"GET /pay sin respuesta: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void AddMode(HttpRequestMessage request, string? mode)
    {
        if (!string.IsNullOrEmpty(mode))
            request.Headers.TryAddWithoutValidation(TreasurerModes.HeaderName, mode);
    }

    /// <summary>
    /// Falla de red o tiempo agotado (HttpClient.Timeout lanza TaskCanceledException). La cancelacion del proceso
    /// no cuenta: se propaga.
    /// </summary>
    private static bool IsNoResponse(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or IOException;
}
