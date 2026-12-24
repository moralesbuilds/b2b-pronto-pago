using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Services;

/// <summary>
/// RF-03: confirma una cotizacion del proveedor. No espera el desembolso: lo deja programado en el outbox.
/// <para>
/// RN-11: revalida todo y, en una sola transaccion, pasa la negociacion a CONFIRMED (con su evento, RN-20), marca sus
/// facturas como NEGOTIATED, reserva el cupo del pagador (con su movimiento, RN-20) y agrega el mensaje
/// DISBURSE_NEGOTIATION al outbox. Usa los valores guardados al cotizar; no recalcula montos ni tasas.
/// </para>
/// <para>
/// Bloqueos, siempre en este orden para no generar interbloqueos: la fila de la negociacion, sus facturas por Id
/// (FOR UPDATE, el mismo orden que usa <see cref="QuoteService"/>) y, al final, la fila del pagador con el UPDATE
/// condicional del cupo.
/// </para>
/// Debe ejecutarse dentro de <see cref="IdempotencyService.ExecuteAsync"/>, que abre la transaccion y deshace todo
/// si la respuesta no es 2xx.
/// </summary>
public class ConfirmQuoteService(AppDbContext db, IBusinessClock clock, BusinessCalendar calendar)
{
    /// <param name="supplierId">Proveedor autenticado (Users.Id), tomado del token (RN-19).</param>
    /// <param name="negotiationId">Cotizacion a confirmar.</param>
    /// <param name="correlationId">RN-20: correlacion del evento, del movimiento de cupo y del mensaje del outbox.</param>
    /// <param name="treasurerMode">Cabecera X-TREASURER-MODE ya validada; se guarda en el mensaje para que el proceso
    /// de desembolso la reenvie a tesoreria. Nulo: tesoreria usa su modo configurado.</param>
    public async Task<IdempotentResult> ConfirmAsync(
        long supplierId, long negotiationId, string correlationId, CancellationToken ct, string? treasurerMode = null)
    {
        var now = clock.Now;
        var utcNow = now.ToUniversalTime();

        // Bloquea la negociacion: una confirmacion paralela de la misma cotizacion espera aqui y, al continuar,
        // la encuentra CONFIRMED. Una ajena se busca igual que una inexistente (RN-19: mismo 404).
        var negotiation = (await db.Negotiations
            .FromSqlInterpolated($"""
                SELECT * FROM "Negotiations"
                WHERE "Id" = {negotiationId} AND "SupplierId" = {supplierId}
                FOR UPDATE
                """)
            .ToListAsync(ct))
            .SingleOrDefault();

        if (negotiation is null)
            return Error(StatusCodes.Status404NotFound, "NegotiationNotFound", "La negociacion no existe");

        // RN-13: solo QUOTED -> CONFIRMED y solo por el proveedor.
        if (!NegotiationStateMachine.CanTransition(negotiation.Status, NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER))
            return Error(StatusCodes.Status409Conflict, "InvalidTransition",
                $"La negociacion esta en {negotiation.Status} y no se puede confirmar");

        // RN-10: vence a los 15 minutos o al cambiar el dia habil. ExpiresAt ya contempla ambos; comparar la fecha
        // valor de hoy con la de la cotizacion lo garantiza aunque ExpiresAt se hubiera calculado con otro calendario.
        var valueDate = calendar.ValueDateFor(DateOnly.FromDateTime(now.DateTime));
        if (negotiation.ExpiresAt <= utcNow || negotiation.ValueDate != valueDate)
            return Error(StatusCodes.Status409Conflict, "QuoteExpired", "La cotizacion vencio; cotice de nuevo");

        var lines = await db.NegotiationInvoices
            .Where(ni => ni.NegotiationId == negotiation.Id)
            .OrderBy(ni => ni.InvoiceId)
            .ToListAsync(ct);

        // Bloquea las facturas en orden de Id: una cotizacion o confirmacion que comparta alguna espera aqui.
        var invoices = await db.Invoices
            .FromSqlInterpolated($"""
                SELECT * FROM "Invoices"
                WHERE "Id" IN (SELECT "InvoiceId" FROM "NegotiationInvoices" WHERE "NegotiationId" = {negotiation.Id})
                ORDER BY "Id"
                FOR UPDATE
                """)
            .ToDictionaryAsync(i => i.Id, ct);

        var invoiceIds = invoices.Keys.ToArray();
        var heldByOthers = await db.Negotiations.AsNoTracking()
            .Where(n => n.Id != negotiation.Id)
            .Where(Negotiation.HoldsInvoicesAt(now))
            .SelectMany(n => n.Invoices.Where(ni => invoiceIds.Contains(ni.InvoiceId)).Select(ni => ni.InvoiceId))
            .ToHashSetAsync(ct);

        // RN-11 / RN-08 / RN-09: revalida cada factura; si una falla se rechaza todo y se explica cada una.
        var items = new List<QuotedInvoice>(lines.Count);
        var failed = false;
        foreach (var line in lines)
        {
            var invoice = invoices[line.InvoiceId];
            var errors = new List<IneligibilityReason>();

            if (invoice.SupplierId != supplierId)
                errors.Add(new(QuoteService.InvoiceNotFound, "La factura no existe."));

            errors.AddRange(InvoiceEligibility.Evaluate(invoice, negotiation.ValueDate, heldByOthers.Contains(invoice.Id)).Reasons);

            if (invoice.Payer != negotiation.Payer)
                errors.Add(new(QuoteService.PayerMismatch,
                    $"La factura es del pagador {invoice.Payer}; la negociacion es del pagador {negotiation.Payer}."));

            failed |= errors.Count > 0;
            items.Add(errors.Count > 0
                ? new QuotedInvoice(invoice.Code, Errors: errors)
                : new QuotedInvoice(invoice.Code, line.Amount, invoice.DueDate, line.TermDays, line.AnnualRate,
                    line.Discount, line.Commission, line.Net));
        }

        if (failed)
            return new IdempotentResult(StatusCodes.Status422UnprocessableEntity,
                new ConfirmQuoteResponse(QuoteResult.Failed, negotiation.Id, items));

        // RN-12: se reserva la suma del valor de las facturas (no del neto), con los valores de la cotizacion.
        var reservedAmount = lines.Sum(l => l.Amount);

        // RN-12: reserva atomica. El UPDATE bloquea la fila del pagador; una confirmacion paralela espera y, al
        // continuar, PostgreSQL vuelve a evaluar el WHERE con el cupo ya descontado. CK_Payers_QuotaWithinLimit
        // respalda la regla en la base.
        var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Payers"
            SET "ReservedQuota" = "ReservedQuota" + {reservedAmount}
            WHERE "Payer" = {negotiation.Payer}
              AND "LimitQuota" - "ReservedQuota" - "UsedQuota" >= {reservedAmount}
            """, ct);

        if (reserved == 0)
        {
            var available = await db.Payers.AsNoTracking()
                .Where(p => p.Code == negotiation.Payer)
                .Select(p => p.LimitQuota - p.ReservedQuota - p.UsedQuota)
                .SingleAsync(ct);
            return Error(StatusCodes.Status422UnprocessableEntity, "InsufficientQuota",
                $"El cupo disponible del pagador {negotiation.Payer} es {available:0.00}; la negociacion requiere {reservedAmount:0.00}");
        }

        // RN-14: en CONFIRMED las facturas quedan reservadas.
        foreach (var invoice in invoices.Values)
            invoice.Status = InvoiceStatus.NEGOTIATED;

        negotiation.TransitionTo(NegotiationStatus.CONFIRMED, NegotiationActor.SUPPLIER, utcNow, correlationId);

        db.QuotaMovements.Add(new QuotaMovement
        {
            Payer = negotiation.Payer,
            NegotiationId = negotiation.Id,
            MovementType = QuotaMovementType.RESERVE,
            Amount = reservedAmount,
            Actor = nameof(NegotiationActor.SUPPLIER),
            OccurredAt = utcNow,
            CorrelationId = correlationId,
        });

        // RF-03: el desembolso lo hace otro proceso; aqui solo se programa.
        db.OutboxMessages.Add(new OutboxMessage
        {
            MessageType = OutboxMessageType.DISBURSE_NEGOTIATION,
            NegotiationId = negotiation.Id,
            CorrelationId = correlationId,
            TreasurerMode = treasurerMode,
        });

        await db.SaveChangesAsync(ct);

        return new IdempotentResult(StatusCodes.Status202Accepted, new ConfirmQuoteResponse(
            QuoteResult.Ok,
            negotiation.Id,
            items,
            negotiation.Status.ToString(),
            negotiation.Payer,
            negotiation.ValueDate,
            new QuoteTotals(negotiation.TotalAmount, negotiation.TotalDiscount, negotiation.TotalCommission, negotiation.TotalNet),
            reservedAmount,
            now));
    }

    private static IdempotentResult Error(int statusCode, string code, string message) =>
        new(statusCode, new ErrorResponse(code, message));
}
