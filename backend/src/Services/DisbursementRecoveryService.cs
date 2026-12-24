using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Services;

/// <summary>
/// RF-09: acciones del operador sobre una negociacion en DISBURSEMENT_FAILED: reintentar el desembolso o cerrarla.
/// <para>
/// RN-13: el estado cambia con un UPDATE condicional (<c>WHERE "Status" = 'DISBURSEMENT_FAILED'</c>). Si no afecta
/// filas la negociacion no existe (404) o esta en otro estado (409) y no se cambia nada. El UPDATE bloquea la fila de
/// la negociacion: dos acciones paralelas sobre la misma negociacion se ordenan y la segunda no encuentra la fila en
/// DISBURSEMENT_FAILED. Bloqueos en el mismo orden que la confirmacion y el desembolso: negociacion, facturas por Id,
/// pagador.
/// </para>
/// Debe ejecutarse dentro de <see cref="IdempotencyService.ExecuteAsync"/>, que abre la transaccion y deshace todo
/// si la respuesta no es 2xx.
/// </summary>
public class DisbursementRecoveryService(AppDbContext db, IBusinessClock clock)
{
    private const NegotiationActor Actor = NegotiationActor.OPERATOR;

    /// <summary>
    /// DISBURSEMENT_FAILED → DISBURSING y un mensaje DISBURSE_NEGOTIATION nuevo en el outbox (Attempts = 0: RN-16,
    /// un ciclo nuevo de hasta 3 intentos). No espera el pago ni mueve cupo (RN-14: sigue reservado). La referencia de
    /// pago no cambia: el proceso de desembolso consulta en tesoreria antes de volver a pagar (RN-15).
    /// </summary>
    /// <param name="treasurerMode">Cabecera X-TREASURER-MODE ya validada; nulo: tesoreria usa su modo configurado.</param>
    public async Task<IdempotentResult> RetryAsync(
        long negotiationId, string correlationId, CancellationToken ct, string? treasurerMode = null)
    {
        var error = await TransitionAsync(negotiationId, NegotiationStatus.DISBURSING, "reintentar", correlationId, ct);
        if (error is not null)
            return error;

        db.OutboxMessages.Add(new OutboxMessage
        {
            MessageType = OutboxMessageType.DISBURSE_NEGOTIATION,
            NegotiationId = negotiationId,
            CorrelationId = correlationId,
            TreasurerMode = treasurerMode,
        });

        await db.SaveChangesAsync(ct);

        return new IdempotentResult(StatusCodes.Status202Accepted,
            new NegotiationActionResponse(negotiationId, nameof(NegotiationStatus.DISBURSING)));
    }

    /// <summary>
    /// DISBURSEMENT_FAILED → CLOSED. RN-14: se libera todo: las facturas vuelven a AVAILABLE y el cupo reservado
    /// (la suma del valor de las facturas, RN-12) vuelve a disponible con un movimiento RELEASE (RN-20).
    /// </summary>
    public async Task<IdempotentResult> CloseAsync(long negotiationId, string correlationId, CancellationToken ct)
    {
        var error = await TransitionAsync(negotiationId, NegotiationStatus.CLOSED, "cerrar", correlationId, ct);
        if (error is not null)
            return error;

        var negotiation = await db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId)
            .Select(n => new { n.Payer })
            .SingleAsync(ct);

        var invoices = await db.Invoices
            .FromSqlInterpolated($"""
                SELECT * FROM "Invoices"
                WHERE "Id" IN (SELECT "InvoiceId" FROM "NegotiationInvoices" WHERE "NegotiationId" = {negotiationId})
                ORDER BY "Id"
                FOR UPDATE
                """)
            .ToListAsync(ct);
        foreach (var invoice in invoices)
            invoice.Status = InvoiceStatus.AVAILABLE;

        // RN-12: lo reservado fue la suma del valor de las facturas, con los valores de la cotizacion.
        var amount = await db.NegotiationInvoices
            .Where(ni => ni.NegotiationId == negotiationId)
            .SumAsync(ni => ni.Amount, ct);

        var released = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Payers"
            SET "ReservedQuota" = "ReservedQuota" - {amount}
            WHERE "Payer" = {negotiation.Payer} AND "ReservedQuota" >= {amount}
            """, ct);
        if (released == 0)
            // Inconsistencia de datos, no un error del cliente: la excepcion deshace toda la transaccion.
            throw new InvalidOperationException(
                $"El cupo reservado del pagador {negotiation.Payer} no cubre {amount:0.00} de la negociacion {negotiationId}");

        db.QuotaMovements.Add(new QuotaMovement
        {
            Payer = negotiation.Payer,
            NegotiationId = negotiationId,
            MovementType = QuotaMovementType.RELEASE,
            Amount = amount,
            Actor = Actor.ToString(),
            OccurredAt = EventTime(),
            CorrelationId = correlationId,
        });

        await db.SaveChangesAsync(ct);

        return new IdempotentResult(StatusCodes.Status200OK,
            new NegotiationActionResponse(negotiationId, nameof(NegotiationStatus.CLOSED), amount));
    }

    /// <summary>
    /// UPDATE condicional desde DISBURSEMENT_FAILED y evento STATUS_CHANGED (RN-20). Devuelve el error a responder,
    /// o nulo si la transicion se hizo.
    /// </summary>
    private async Task<IdempotentResult?> TransitionAsync(
        long negotiationId, NegotiationStatus to, string action, string correlationId, CancellationToken ct)
    {
        const NegotiationStatus from = NegotiationStatus.DISBURSEMENT_FAILED;
        // RN-13: la maquina de estados sigue siendo la unica fuente de verdad de lo permitido.
        NegotiationStateMachine.EnsureCanTransition(from, to, Actor);

        var fromName = from.ToString();
        var toName = to.ToString();
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Negotiations" SET "Status" = {toName}
            WHERE "Id" = {negotiationId} AND "Status" = {fromName}
            """, ct);

        if (updated == 0)
        {
            var current = await db.Negotiations.AsNoTracking()
                .Where(n => n.Id == negotiationId)
                .Select(n => new { n.Status, n.ExpiresAt })
                .SingleOrDefaultAsync(ct);

            if (current is null)
                return Error(StatusCodes.Status404NotFound, "NegotiationNotFound", "La negociacion no existe");

            var shown = Negotiation.DisplayStatusAt(current.Status, current.ExpiresAt, clock.Now);
            return Error(StatusCodes.Status409Conflict, "InvalidTransition",
                $"La negociacion esta en {shown} y no se puede {action}; solo se puede desde {from}");
        }

        db.NegotiationEvents.Add(new NegotiationEvent
        {
            NegotiationId = negotiationId,
            EventType = NegotiationEventType.STATUS_CHANGED,
            FromStatus = from,
            ToStatus = to,
            Actor = Actor.ToString(),
            OccurredAt = EventTime(),
            CorrelationId = correlationId,
        });

        return null;
    }

    /// <summary>
    /// Mismo reloj del negocio que la cotizacion, la confirmacion y el desembolso, para una linea de tiempo coherente.
    /// </summary>
    private DateTimeOffset EventTime() => clock.Now.ToUniversalTime();

    private static IdempotentResult Error(int statusCode, string code, string message) =>
        new(statusCode, new ErrorResponse(code, message));
}
