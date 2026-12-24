using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Services;

/// <summary>
/// RF-06: el proveedor cancela una negociacion suya en CONFIRMED, antes de que empiece el desembolso.
/// <para>
/// RN-13: el estado cambia con un UPDATE condicional (<c>WHERE "Status" = 'CONFIRMED'</c> y del proveedor). Si no
/// afecta filas la negociacion no existe o es ajena (404, RN-19: misma respuesta) o esta en otro estado (409) y no se
/// cambia nada. El UPDATE bloquea la fila de la negociacion, igual que el proceso de desembolso al tomarla
/// (<c>FOR UPDATE</c>): si el desembolso la paso antes a DISBURSING, la cancelacion recibe 409; si la cancelacion
/// gana, el proceso la encuentra en CANCELLED y no paga.
/// </para>
/// <para>
/// En la misma transaccion: evento STATUS_CHANGED (RN-20), facturas a AVAILABLE y cupo liberado con su movimiento
/// RELEASE (RN-14, <see cref="NegotiationRelease"/>) y el mensaje DISBURSE_NEGOTIATION pendiente marcado como
/// procesado. Bloqueos en el mismo orden que la confirmacion y el desembolso: negociacion, facturas por Id, pagador
/// y, al final, el outbox.
/// </para>
/// Debe ejecutarse dentro de <see cref="IdempotencyService.ExecuteAsync"/>, que abre la transaccion y deshace todo
/// si la respuesta no es 2xx.
/// </summary>
public class CancelNegotiationService(AppDbContext db, IBusinessClock clock)
{
    private const NegotiationActor Actor = NegotiationActor.SUPPLIER;
    private const NegotiationStatus From = NegotiationStatus.CONFIRMED;
    private const NegotiationStatus To = NegotiationStatus.CANCELLED;

    /// <param name="supplierId">Proveedor autenticado (Users.Id), tomado del token (RN-19).</param>
    /// <param name="negotiationId">Negociacion a cancelar.</param>
    /// <param name="correlationId">RN-20: correlacion del evento y del movimiento de cupo.</param>
    public async Task<IdempotentResult> CancelAsync(
        long supplierId, long negotiationId, string correlationId, CancellationToken ct)
    {
        var fromName = From.ToString();
        var toName = To.ToString();
        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Negotiations" SET "Status" = {toName}
            WHERE "Id" = {negotiationId} AND "SupplierId" = {supplierId} AND "Status" = {fromName}
            """, ct);

        if (updated == 0)
        {
            var current = await db.Negotiations.AsNoTracking()
                .Where(n => n.Id == negotiationId && n.SupplierId == supplierId)
                .Select(n => new { n.Status, n.ExpiresAt })
                .SingleOrDefaultAsync(ct);

            if (current is null)
                return Error(StatusCodes.Status404NotFound, "NegotiationNotFound", "La negociacion no existe");

            var shown = Negotiation.DisplayStatusAt(current.Status, current.ExpiresAt, clock.Now);
            return Error(StatusCodes.Status409Conflict, "InvalidTransition",
                $"La negociacion esta en {shown} y no se puede cancelar; solo se puede desde {From}");
        }

        var occurredAt = clock.Now.ToUniversalTime();

        db.NegotiationEvents.Add(new NegotiationEvent
        {
            NegotiationId = negotiationId,
            EventType = NegotiationEventType.STATUS_CHANGED,
            FromStatus = From,
            ToStatus = To,
            Actor = Actor.ToString(),
            OccurredAt = occurredAt,
            CorrelationId = correlationId,
        });

        var amount = await NegotiationRelease.ReleaseAsync(db, negotiationId, Actor, occurredAt, correlationId, ct);

        // El desembolso ya no debe ocurrir. Si un proceso tenia el mensaje tomado, al volver encuentra que perdio la
        // reserva (LockedUntil nulo) y, aun si no, la negociacion en CANCELLED lo marcaria procesado sin efectos.
        var reason = $"Sin efectos: la negociacion se cancelo ({toName})";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "OutboxMessages"
            SET "ProcessedAt" = now(), "LockedUntil" = NULL, "LastError" = {reason}
            WHERE "NegotiationId" = {negotiationId}
              AND "MessageType" = {nameof(OutboxMessageType.DISBURSE_NEGOTIATION)}
              AND "ProcessedAt" IS NULL
            """, ct);

        await db.SaveChangesAsync(ct);

        return new IdempotentResult(StatusCodes.Status200OK,
            new NegotiationActionResponse(negotiationId, toName, amount));
    }

    private static IdempotentResult Error(int statusCode, string code, string message) =>
        new(statusCode, new ErrorResponse(code, message));
}
