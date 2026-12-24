using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Treasurer.Contracts;
using Treasurer.Data;
using Treasurer.Entities;

namespace Treasurer.Endpoints;

public static class PaymentEndpoints
{
    /// <summary>
    /// Cabecera que cambia el modo de la tesoreria solo para la solicitud actual.
    /// </summary>
    public const string ModeHeader = "X-TREASURER-MODE";

    private const int MaxReferenceLength = 100;

    public static void MapTreasurerApi(this IEndpointRouteBuilder app)
    {
        app.MapPost("/pay", PayAsync).WithName("Pay");
        app.MapGet("/pay/{reference}", GetPaymentAsync).WithName("GetPayment");
        // Ruta aparte (no /pay/events) para no tapar una referencia que se llame "events".
        app.MapGet("/payment_events", ListPaymentEventsAsync).WithName("ListPaymentEvents");
    }

    /// <summary>
    /// Ejecuta un pago según el modo configurado (o el de la cabecera X-TREASURER-MODE):
    /// <list type="bullet">
    /// <item>OK: 200 con el pago ejecutado.</item>
    /// <item>TRANSIENT_ERROR: 503 las primeras N veces para la referencia; después paga y responde 200.</item>
    /// <item>TIMEOUT_AFTER_SUCCESS: ejecuta el pago, retiene la solicitud y corta la conexion sin responder.</item>
    /// <item>PERMANENT_REJECTION: 422 sin ejecutar el pago.</item>
    /// </list>
    /// No hay deduplicación por referencia: cada exito ejecuta un pago nuevo, de modo que un pago doble
    /// del cliente queda registrado y se ve en GET /pay/{reference}.
    /// </summary>
    private static async Task<IResult> PayAsync(
        PayRequest? body,
        HttpContext http,
        AppDbContext db,
        IOptions<TreasurerOptions> options,
        TimeProvider clock,
        ILogger<AppDbContext> logger,
        CancellationToken ct)
    {
        if (!TryResolveMode(http.Request, options.Value.Mode, out var mode))
            return Results.BadRequest(new ErrorResponse("InvalidMode",
                $"{ModeHeader} debe ser uno de: {string.Join(", ", Enum.GetNames<TreasurerMode>())}"));

        var reference = body?.Reference?.Trim();
        if (string.IsNullOrEmpty(reference) || reference.Length > MaxReferenceLength)
            return Results.BadRequest(new ErrorResponse("InvalidReference",
                $"reference es obligatoria y tiene como maximo {MaxReferenceLength} caracteres"));
        if (body!.Amount <= 0)
            return Results.BadRequest(new ErrorResponse("InvalidAmount", "amount debe ser mayor que cero"));

        var now = clock.GetUtcNow();
        var amount = body.Amount;

        switch (mode)
        {
            case TreasurerMode.TRANSIENT_ERROR:
            {
                var failures = await db.PaymentAttempts.CountAsync(
                    a => a.Reference == reference && a.Outcome == AttemptOutcome.TRANSIENT_ERROR, ct);
                if (failures < options.Value.TransientFailures)
                {
                    await RecordAttemptAsync(db, reference, amount, mode, AttemptOutcome.TRANSIENT_ERROR, now, ct);
                    logger.LogInformation("Pago {Reference}: error temporal {Failure}/{Total}",
                        reference, failures + 1, options.Value.TransientFailures);
                    return Results.Json(new ErrorResponse("TransientError", "Tesoreria no disponible, intente de nuevo"),
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                var payment = await ExecutePaymentAsync(db, reference, amount, mode, AttemptOutcome.PAID, now, ct);
                logger.LogInformation("Pago {Reference}: ejecutado despues de {Failures} errores temporales", reference, failures);
                return Results.Ok(ToResponse(payment));
            }

            case TreasurerMode.TIMEOUT_AFTER_SUCCESS:
            {
                await ExecutePaymentAsync(db, reference, amount, mode, AttemptOutcome.PAID_WITHOUT_RESPONSE, now, ct);
                logger.LogInformation("Pago {Reference}: ejecutado; la respuesta no se enviara", reference);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.Value.TimeoutDelaySeconds), clock, ct);
                }
                catch (OperationCanceledException)
                {
                    // El cliente se rindio antes; no hay nada que responder.
                }

                http.Abort();
                return Results.Empty;
            }

            case TreasurerMode.PERMANENT_REJECTION:
            {
                db.Payments.Add(new Payment
                {
                    Reference = reference, Amount = amount, Status = PaymentStatus.REJECTED, CreatedAt = now,
                });
                await RecordAttemptAsync(db, reference, amount, mode, AttemptOutcome.REJECTED, now, ct);
                logger.LogInformation("Pago {Reference}: rechazado de forma definitiva", reference);
                return Results.UnprocessableEntity(new ErrorResponse("PaymentRejected", "Tesoreria rechazo el pago"));
            }

            default:
            {
                var payment = await ExecutePaymentAsync(db, reference, amount, mode, AttemptOutcome.PAID, now, ct);
                logger.LogInformation("Pago {Reference}: ejecutado", reference);
                return Results.Ok(ToResponse(payment));
            }
        }
    }

    /// <summary>
    /// 200 con el estado de la referencia: PAID si se ejecuto al menos un pago (Executions &gt; 1 indica pago doble),
    /// REJECTED si solo fue rechazada; 404 si nunca se pago ni se rechazo (por ejemplo, si solo tuvo errores temporales).
    /// </summary>
    private static async Task<IResult> GetPaymentAsync(string reference, AppDbContext db, CancellationToken ct)
    {
        // Los agregados se calculan en memoria: SQLite no compara DateTimeOffset ni suma decimal de forma nativa.
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.Reference == reference)
            .ToListAsync(ct);

        var paid = payments.Where(p => p.Status == PaymentStatus.PAID).ToList();
        if (paid.Count > 0)
            return Results.Ok(new PaymentStatusResponse(reference, nameof(PaymentStatus.PAID), paid.Count,
                paid.Sum(p => p.Amount), paid.Max(p => p.CreatedAt)));

        if (payments.Count > 0)
            return Results.Ok(new PaymentStatusResponse(reference, nameof(PaymentStatus.REJECTED), 0, 0m, null));

        return Results.NotFound(new ErrorResponse("PaymentNotFound", "No hay pagos con esa referencia"));
    }

    /// <summary>
    /// 200 con el registro de actividad: una fila por cada POST /pay recibido (PaymentAttempts), con su modo y resultado
    /// (PAID, TRANSIENT_ERROR, PAID_WITHOUT_RESPONSE, REJECTED), del mas antiguo al mas reciente. Con
    /// <paramref name="reference"/> solo los de esa referencia (lista vacia si no tiene ninguno). Sirve para ver los
    /// reintentos del backend y detectar un pago doble (mas de un PAID o PAID_WITHOUT_RESPONSE por referencia).
    /// </summary>
    private static async Task<IResult> ListPaymentEventsAsync(string? reference, AppDbContext db, CancellationToken ct)
    {
        var query = db.PaymentAttempts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(reference))
        {
            var trimmed = reference.Trim();
            query = query.Where(a => a.Reference == trimmed);
        }

        // Orden por Id (orden de llegada): SQLite no ordena DateTimeOffset de forma nativa.
        var events = await query
            .OrderBy(a => a.Id)
            .Select(a => new PaymentEventResponse(a.Id, a.Reference, a.Amount, a.Mode.ToString(), a.Outcome.ToString(), a.ReceivedAt))
            .ToListAsync(ct);

        return Results.Ok(new PaymentEventListResponse(events.Count, events));
    }

    private static bool TryResolveMode(HttpRequest request, TreasurerMode configured, out TreasurerMode mode)
    {
        var header = request.Headers[ModeHeader].ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            mode = configured;
            return true;
        }

        return Enum.TryParse(header.Trim(), ignoreCase: true, out mode) && Enum.IsDefined(mode);
    }

    private static async Task<Payment> ExecutePaymentAsync(AppDbContext db, string reference, decimal amount,
        TreasurerMode mode, AttemptOutcome outcome, DateTimeOffset now, CancellationToken ct)
    {
        var payment = new Payment { Reference = reference, Amount = amount, Status = PaymentStatus.PAID, CreatedAt = now };
        db.Payments.Add(payment);
        // El pago y su registro de actividad se guardan juntos en un solo SaveChanges (una transaccion).
        await RecordAttemptAsync(db, reference, amount, mode, outcome, now, ct);
        return payment;
    }

    private static async Task RecordAttemptAsync(AppDbContext db, string reference, decimal amount,
        TreasurerMode mode, AttemptOutcome outcome, DateTimeOffset now, CancellationToken ct)
    {
        db.PaymentAttempts.Add(new PaymentAttempt
        {
            Reference = reference, Amount = amount, Mode = mode, Outcome = outcome, ReceivedAt = now,
        });
        await db.SaveChangesAsync(ct);
    }

    private static PayResponse ToResponse(Payment p) =>
        new(p.Reference, nameof(PaymentStatus.PAID), p.Id, p.Amount, p.CreatedAt);
}
