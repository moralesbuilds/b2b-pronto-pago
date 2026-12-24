using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;
using ProntoPago.Backend.Services;

namespace ProntoPago.Backend.Workers;

/// <summary>
/// RF-10: atiende los mensajes DISBURSE_NEGOTIATION del outbox y paga el neto de la negociacion (RN-07) en tesoreria.
/// <para>
/// Toma mensajes con FOR UPDATE SKIP LOCKED y los reserva por <see cref="DisbursementOptions.LockDuration"/>
/// (<c>LockedUntil</c>, que sirve ademas de marca de la reserva). Ninguna transaccion queda abierta durante una
/// llamada a tesoreria: cada paso con efectos es una transaccion corta que bloquea la negociacion (FOR UPDATE),
/// comprueba que la reserva siga siendo suya y que no haya un mensaje mas antiguo pendiente de la misma negociacion
/// (si lo hay, este es un duplicado y se marca procesado sin efectos).
/// </para>
/// <para>
/// RN-15 / RN-17: la referencia de pago se guarda antes del primer POST y nunca cambia. Cada POST se registra como
/// intento antes de enviarse. Si al tomar el mensaje la negociacion ya estaba en DISBURSING (un intento anterior
/// pudo haber pagado sin respuesta, o el proceso se reinicio a mitad), primero se consulta GET /pay/{reference} y solo
/// se vuelve a pagar si tesoreria confirma que no hay pago (404, o REJECTED de un ciclo anterior cuando un operador
/// reintenta, RF-09). Con resultado desconocido nunca pasa a DISBURSEMENT_FAILED.
/// </para>
/// </summary>
public class DisbursementProcessor(
    IServiceScopeFactory scopes,
    ITreasurerClient treasurer,
    IOptions<DisbursementOptions> options,
    IBusinessClock businessClock,
    TimeProvider time,
    ILogger<DisbursementProcessor> logger)
{
    private const NegotiationActor Actor = NegotiationActor.SYSTEM;

    private DisbursementOptions Options => options.Value;

    private record ClaimedMessage(long Id, long NegotiationId, string CorrelationId, string? TreasurerMode, string LockedUntil);

    /// <summary>Lo que se sabe de la negociacion al tomar el mensaje.</summary>
    private record Start(bool WasDisbursing, string Reference, int Attempts);

    private record PayAttempt(string Reference, decimal Amount, int Attempt);

    private enum Guard
    {
        Ok,

        /// <summary>La reserva vencio y otro proceso tomo el mensaje, o ya se proceso.</summary>
        LostLock,

        /// <summary>Hay un mensaje mas antiguo pendiente para la misma negociacion; este se marco procesado.</summary>
        Duplicate,
    }

    /// <summary>
    /// Toma hasta <see cref="DisbursementOptions.BatchSize"/> mensajes listos y los procesa uno a uno.
    /// Devuelve cuantos tomo.
    /// </summary>
    public async Task<int> ProcessPendingAsync(CancellationToken ct)
    {
        var messages = await ClaimAsync(ct);

        foreach (var message in messages)
        {
            using var _ = logger.BeginScope(new Dictionary<string, object>
            {
                ["CorrelationId"] = message.CorrelationId,
                ["NegotiationId"] = message.NegotiationId,
                ["OutboxMessageId"] = message.Id,
            });

            try
            {
                await ProcessAsync(message, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Al apagar, el mensaje queda reservado hasta que vence LockedUntil; quien lo tome despues
                // encuentra la negociacion en DISBURSING y consulta antes de pagar.
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Fallo el procesamiento del mensaje {OutboxMessageId}; se reintentara", message.Id);
                await TryRescheduleAfterErrorAsync(message, ex, ct);
            }
        }

        return messages.Count;
    }

    private async Task<List<ClaimedMessage>> ClaimAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Una sola sentencia: elige y reserva. SKIP LOCKED salta los que otro proceso esta tomando en ese instante;
        // LockedUntil (texto ISO 8601 UTC) excluye los reservados por otro proceso hasta que vence la reserva.
        return await db.Database.SqlQuery<ClaimedMessage>($"""
            WITH picked AS (
                SELECT "Id" FROM "OutboxMessages"
                WHERE "ProcessedAt" IS NULL
                  AND "MessageType" = {nameof(OutboxMessageType.DISBURSE_NEGOTIATION)}
                  AND "NextAttemptAt" <= now()
                  AND ("LockedUntil" IS NULL OR "LockedUntil"::timestamptz <= now())
                ORDER BY "NextAttemptAt", "Id"
                LIMIT {Options.BatchSize}
                FOR UPDATE SKIP LOCKED
            )
            UPDATE "OutboxMessages" AS m
            SET "LockedUntil" = to_char((clock_timestamp() + {Options.LockDuration}) AT TIME ZONE 'UTC',
                                        'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
            FROM picked
            WHERE m."Id" = picked."Id"
            RETURNING m."Id", m."NegotiationId", m."CorrelationId", m."TreasurerMode", m."LockedUntil"
            """).ToListAsync(ct);
    }

    private async Task ProcessAsync(ClaimedMessage message, CancellationToken ct)
    {
        var (guard, start) = await InLockAsync(message, (db, negotiation, outbox) =>
        {
            switch (negotiation.Status)
            {
                case NegotiationStatus.CONFIRMED:
                    // RN-15: la referencia queda guardada en la misma transaccion que pasa a DISBURSING, antes del POST.
                    var reference = negotiation.EnsureDisbursementReference();
                    negotiation.TransitionTo(NegotiationStatus.DISBURSING, Actor, EventTime(), message.CorrelationId);
                    return Task.FromResult<Start?>(new Start(false, reference, outbox.Attempts));

                case NegotiationStatus.DISBURSING:
                    return Task.FromResult<Start?>(
                        new Start(true, negotiation.EnsureDisbursementReference(), outbox.Attempts));

                default:
                    logger.LogInformation(
                        "Negociacion {NegotiationId} en {Status}: el mensaje {OutboxMessageId} se marca procesado sin efectos",
                        negotiation.Id, negotiation.Status, message.Id);
                    MarkProcessed(outbox, $"Sin efectos: la negociacion estaba en {negotiation.Status}");
                    return Task.FromResult<Start?>(null);
            }
        }, ct);

        if (guard != Guard.Ok || start is null)
            return;

        if (!start.WasDisbursing)
        {
            await PayAsync(message, preEvent: null, ct);
            return;
        }

        // RN-17: un intento anterior pudo haber pagado sin respuesta. Antes de pagar otra vez, se averigua.
        var lookup = await treasurer.GetPaymentAsync(start.Reference, message.TreasurerMode, ct);
        logger.LogInformation("Consulta del pago {Reference}: {Outcome} ({Detail})", start.Reference, lookup.Outcome,
            lookup.Detail);

        switch (lookup.Outcome)
        {
            case PaymentLookupOutcome.Paid:
                WarnIfPaidMoreThanOnce(start.Reference, lookup.Executions);
                await CompleteAsync(message, NegotiationEventType.PAYMENT_STATUS_CHECKED, ct);
                break;

            case PaymentLookupOutcome.Rejected when start.Attempts == 0:
                // RF-09: un operador reintento tras un rechazo definitivo. Este ciclo aun no envio ningun POST, asi
                // que el rechazo es de un ciclo anterior y tesoreria confirma que no hubo pago: se paga (RN-15).
                await PayAsync(message, NegotiationEventType.PAYMENT_STATUS_CHECKED, ct);
                break;

            case PaymentLookupOutcome.Rejected:
                await FailAsync(message, NegotiationEventType.PAYMENT_STATUS_CHECKED,
                    $"Tesoreria rechazo el pago de forma definitiva ({lookup.Detail})", ct);
                break;

            case PaymentLookupOutcome.NotFound when start.Attempts >= Options.MaxAttempts:
                // El resultado ya no es desconocido: tesoreria confirma que no pago y no quedan intentos.
                await FailAsync(message, NegotiationEventType.PAYMENT_STATUS_CHECKED,
                    $"Reintentos agotados ({start.Attempts} de {Options.MaxAttempts}); tesoreria confirma que no hubo pago", ct);
                break;

            case PaymentLookupOutcome.NotFound:
                await PayAsync(message, NegotiationEventType.PAYMENT_STATUS_CHECKED, ct);
                break;

            default:
                // RN-17: sigue desconocido. Se queda en DISBURSING y se programa otra consulta; nunca se paga a ciegas.
                logger.LogWarning("Tesoreria tampoco respondio la consulta de {Reference}; se consultara de nuevo en {Delay}",
                    start.Reference, Options.StatusCheckDelay);
                await RescheduleAsync(message, eventType: null, Options.StatusCheckDelay,
                    $"Resultado desconocido; la consulta tampoco respondio ({lookup.Detail})", ct);
                break;
        }
    }

    /// <summary>
    /// Registra el intento (RN-16: cada POST cuenta, antes de enviarlo) y paga. <paramref name="preEvent"/> se
    /// registra en la misma transaccion que el intento (p. ej. la consulta que confirmo que no habia pago).
    /// </summary>
    private async Task PayAsync(ClaimedMessage message, NegotiationEventType? preEvent, CancellationToken ct)
    {
        var (guard, attempt) = await InLockAsync(message, async (db, negotiation, outbox) =>
        {
            if (negotiation.Status != NegotiationStatus.DISBURSING)
                throw new InvalidOperationException($"Se esperaba DISBURSING para pagar y la negociacion esta en {negotiation.Status}");
            if (outbox.Attempts >= Options.MaxAttempts)
                throw new InvalidOperationException($"El mensaje ya agoto sus {Options.MaxAttempts} intentos");

            if (preEvent is { } pre)
                negotiation.RecordPaymentEvent(pre, Actor, EventTime(), message.CorrelationId);

            outbox.Attempts++;
            negotiation.RecordPaymentEvent(NegotiationEventType.PAYMENT_ATTEMPTED, Actor, EventTime(), message.CorrelationId);

            await Task.CompletedTask;
            // RN-07: se paga el neto guardado al cotizar.
            return new PayAttempt(negotiation.DisbursementReference!, negotiation.TotalNet, outbox.Attempts);
        }, ct);

        if (guard != Guard.Ok || attempt is null)
            return;

        logger.LogInformation("Intento de pago {Attempt} de {MaxAttempts}: {Reference} por {Amount}",
            attempt.Attempt, Options.MaxAttempts, attempt.Reference, attempt.Amount);

        var result = await treasurer.PayAsync(attempt.Reference, attempt.Amount, message.TreasurerMode, ct);
        logger.LogInformation("Pago {Reference} intento {Attempt}: {Outcome} ({Detail})", attempt.Reference,
            attempt.Attempt, result.Outcome, result.Detail);

        switch (result.Outcome)
        {
            case PayOutcome.Paid:
                await CompleteAsync(message, preEvent: null, ct);
                break;

            case PayOutcome.Rejected:
                // RN-16: un rechazo definitivo no se reintenta.
                await FailAsync(message, preEvent: null, $"Tesoreria rechazo el pago de forma definitiva ({result.Detail})", ct);
                break;

            case PayOutcome.TransientError when attempt.Attempt >= Options.MaxAttempts:
                await FailAsync(message, NegotiationEventType.PAYMENT_TRANSIENT_ERROR,
                    $"Reintentos agotados ({attempt.Attempt} de {Options.MaxAttempts}); ultimo error: {result.Detail}", ct);
                break;

            case PayOutcome.TransientError:
                await RescheduleAsync(message, NegotiationEventType.PAYMENT_TRANSIENT_ERROR,
                    Options.RetryDelayFor(attempt.Attempt), result.Detail, ct);
                break;

            default:
                // RN-17: no se sabe si pago. Sigue en DISBURSING; al retomarlo se consulta antes de pagar.
                await RescheduleAsync(message, NegotiationEventType.PAYMENT_RESULT_UNKNOWN,
                    Options.RetryDelayFor(attempt.Attempt), $"Resultado desconocido: {result.Detail}", ct);
                break;
        }
    }

    /// <summary>
    /// RN-13 / RN-14: DISBURSING → DISBURSED. El cupo pasa de reservado a utilizado (movimiento CONSUME, RN-20) y las
    /// facturas quedan NEGOTIATED. Bloqueos en el mismo orden que la confirmacion: negociacion, facturas por Id, pagador.
    /// </summary>
    private async Task CompleteAsync(ClaimedMessage message, NegotiationEventType? preEvent, CancellationToken ct)
    {
        await InLockAsync(message, async (db, negotiation, outbox) =>
        {
            if (negotiation.Status != NegotiationStatus.DISBURSING)
                throw new InvalidOperationException($"Se esperaba DISBURSING para completar y la negociacion esta en {negotiation.Status}");

            var occurredAt = EventTime();
            if (preEvent is { } pre)
                negotiation.RecordPaymentEvent(pre, Actor, occurredAt, message.CorrelationId);

            var invoices = await db.Invoices
                .FromSqlInterpolated($"""
                    SELECT * FROM "Invoices"
                    WHERE "Id" IN (SELECT "InvoiceId" FROM "NegotiationInvoices" WHERE "NegotiationId" = {negotiation.Id})
                    ORDER BY "Id"
                    FOR UPDATE
                    """)
                .ToListAsync(ct);
            foreach (var invoice in invoices)
                invoice.Status = InvoiceStatus.NEGOTIATED;

            // RN-12: lo reservado fue la suma del valor de las facturas, con los valores de la cotizacion.
            var amount = await db.NegotiationInvoices
                .Where(ni => ni.NegotiationId == negotiation.Id)
                .SumAsync(ni => ni.Amount, ct);

            var moved = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Payers"
                SET "ReservedQuota" = "ReservedQuota" - {amount},
                    "UsedQuota" = "UsedQuota" + {amount}
                WHERE "Payer" = {negotiation.Payer} AND "ReservedQuota" >= {amount}
                """, ct);
            if (moved == 0)
                throw new InvalidOperationException(
                    $"El cupo reservado del pagador {negotiation.Payer} no cubre {amount:0.00} de la negociacion {negotiation.Id}");

            db.QuotaMovements.Add(new QuotaMovement
            {
                Payer = negotiation.Payer,
                NegotiationId = negotiation.Id,
                MovementType = QuotaMovementType.CONSUME,
                Amount = amount,
                Actor = Actor.ToString(),
                OccurredAt = occurredAt,
                CorrelationId = message.CorrelationId,
            });

            negotiation.TransitionTo(NegotiationStatus.DISBURSED, Actor, occurredAt, message.CorrelationId);
            MarkProcessed(outbox, lastError: null);
            return true;
        }, ct);
    }

    /// <summary>
    /// RN-13 / RN-14: DISBURSING → DISBURSEMENT_FAILED por rechazo definitivo o reintentos agotados con resultado
    /// conocido. El cupo y las facturas siguen reservados.
    /// </summary>
    private async Task FailAsync(ClaimedMessage message, NegotiationEventType? preEvent, string reason, CancellationToken ct)
    {
        await InLockAsync(message, (db, negotiation, outbox) =>
        {
            if (negotiation.Status != NegotiationStatus.DISBURSING)
                throw new InvalidOperationException($"Se esperaba DISBURSING para fallar y la negociacion esta en {negotiation.Status}");

            var occurredAt = EventTime();
            if (preEvent is { } pre)
                negotiation.RecordPaymentEvent(pre, Actor, occurredAt, message.CorrelationId);

            negotiation.TransitionTo(NegotiationStatus.DISBURSEMENT_FAILED, Actor, occurredAt, message.CorrelationId);
            MarkProcessed(outbox, reason);
            logger.LogWarning("Desembolso fallido de la negociacion {NegotiationId}: {Reason}", negotiation.Id, reason);
            return Task.FromResult(true);
        }, ct);
    }

    /// <summary>
    /// Libera la reserva y programa el siguiente paso. La negociacion sigue en DISBURSING.
    /// </summary>
    private async Task RescheduleAsync(ClaimedMessage message, NegotiationEventType? eventType, TimeSpan delay,
        string error, CancellationToken ct)
    {
        await InLockAsync(message, (db, negotiation, outbox) =>
        {
            if (eventType is { } type && negotiation.Status == NegotiationStatus.DISBURSING)
                negotiation.RecordPaymentEvent(type, Actor, EventTime(), message.CorrelationId);

            outbox.LockedUntil = null;
            outbox.NextAttemptAt = time.GetUtcNow() + delay;
            outbox.LastError = error;
            return Task.FromResult(true);
        }, ct);
    }

    /// <summary>
    /// Ante un error inesperado (p. ej. la base no responde) libera el mensaje para reintentarlo mas tarde. Si tampoco
    /// se puede, la reserva vence sola. Al retomarlo, una negociacion en DISBURSING se consulta antes de pagar.
    /// </summary>
    private async Task TryRescheduleAfterErrorAsync(ClaimedMessage message, Exception error, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var retryAt = time.GetUtcNow() + Options.StatusCheckDelay;
            var lastError = $"{error.GetType().Name}: {error.Message}";
            await db.OutboxMessages
                .Where(m => m.Id == message.Id && m.ProcessedAt == null && m.LockedUntil == message.LockedUntil)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.LockedUntil, (string?)null)
                    .SetProperty(m => m.NextAttemptAt, retryAt)
                    .SetProperty(m => m.LastError, lastError), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "No se pudo liberar el mensaje {OutboxMessageId}; se liberara al vencer su reserva", message.Id);
        }
    }

    /// <summary>
    /// Transaccion corta: bloquea la negociacion y el mensaje, verifica que la reserva siga siendo de este proceso y
    /// que el mensaje no sea un duplicado, ejecuta <paramref name="action"/>, guarda y confirma. Despues registra en
    /// los logs los eventos y movimientos de cupo guardados (RN-20).
    /// </summary>
    private async Task<(Guard Guard, T? Value)> InLockAsync<T>(
        ClaimedMessage message, Func<AppDbContext, Negotiation, OutboxMessage, Task<T>> action, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var negotiation = (await db.Negotiations
            .FromSqlInterpolated($"""SELECT * FROM "Negotiations" WHERE "Id" = {message.NegotiationId} FOR UPDATE""")
            .ToListAsync(ct))
            .Single();

        var outbox = (await db.OutboxMessages
            .FromSqlInterpolated($"""SELECT * FROM "OutboxMessages" WHERE "Id" = {message.Id} FOR UPDATE""")
            .ToListAsync(ct))
            .Single();

        if (outbox.ProcessedAt is not null || outbox.LockedUntil != message.LockedUntil)
        {
            logger.LogWarning("El mensaje {OutboxMessageId} ya no esta reservado por este proceso; se abandona", message.Id);
            return (Guard.LostLock, default);
        }

        // Con la negociacion bloqueada, solo el mensaje pendiente mas antiguo de la negociacion actua: dos mensajes
        // repetidos tomados por procesos distintos no pueden pagar los dos (RN-15).
        var olderPending = await db.OutboxMessages.AnyAsync(
            m => m.NegotiationId == message.NegotiationId && m.Id < message.Id && m.ProcessedAt == null, ct);
        if (olderPending)
        {
            logger.LogInformation(
                "El mensaje {OutboxMessageId} es un duplicado de otro pendiente de la negociacion {NegotiationId}; se marca procesado sin efectos",
                message.Id, message.NegotiationId);
            MarkProcessed(outbox, "Sin efectos: duplicado de un mensaje anterior pendiente de la misma negociacion");
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (Guard.Duplicate, default);
        }

        var value = await action(db, negotiation, outbox);

        var events = db.ChangeTracker.Entries<NegotiationEvent>()
            .Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        var movements = db.ChangeTracker.Entries<QuotaMovement>()
            .Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var evt in events)
            logger.LogInformation(
                "Negociacion {NegotiationId}: {EventType} {FromStatus} -> {ToStatus} por {Actor} a las {OccurredAt:O} (correlacion {CorrelationId})",
                evt.NegotiationId, evt.EventType, evt.FromStatus, evt.ToStatus, evt.Actor, evt.OccurredAt, evt.CorrelationId);
        foreach (var movement in movements)
            logger.LogInformation(
                "Cupo del pagador {Payer}: {MovementType} de {Amount} por la negociacion {NegotiationId}, por {Actor} a las {OccurredAt:O} (correlacion {CorrelationId})",
                movement.Payer, movement.MovementType, movement.Amount, movement.NegotiationId, movement.Actor,
                movement.OccurredAt, movement.CorrelationId);

        return (Guard.Ok, value);
    }

    private void MarkProcessed(OutboxMessage outbox, string? lastError)
    {
        outbox.ProcessedAt = time.GetUtcNow();
        outbox.LockedUntil = null;
        outbox.LastError = lastError;
    }

    private void WarnIfPaidMoreThanOnce(string reference, int executions)
    {
        if (executions > 1)
            logger.LogCritical("Tesoreria registra {Executions} pagos con la referencia {Reference}: pago doble", executions, reference);
    }

    /// <summary>
    /// Los eventos usan el reloj del negocio, como la cotizacion y la confirmacion, para que la linea de tiempo sea
    /// coherente. La cola (NextAttemptAt, ProcessedAt) usa la hora real, la misma que now() de la base.
    /// </summary>
    private DateTimeOffset EventTime() => businessClock.Now.ToUniversalTime();
}
