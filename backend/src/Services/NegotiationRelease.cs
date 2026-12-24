using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Services;

/// <summary>
/// RN-14: libera todo lo que reservo una negociacion al salir del ciclo sin pago (CANCELLED o CLOSED): sus facturas
/// vuelven a AVAILABLE y el cupo reservado vuelve a disponible con un movimiento RELEASE (RN-20).
/// <para>
/// Debe llamarse en la misma transaccion que el cambio de estado y despues de bloquear la fila de la negociacion.
/// Bloquea en el orden de siempre: facturas por Id y, al final, la fila del pagador.
/// </para>
/// </summary>
public static class NegotiationRelease
{
    /// <returns>El cupo liberado: la suma del valor de las facturas (RN-12).</returns>
    /// <exception cref="InvalidOperationException">El cupo reservado del pagador no cubre el monto; la excepcion
    /// deshace toda la transaccion.</exception>
    public static async Task<decimal> ReleaseAsync(
        AppDbContext db, long negotiationId, NegotiationActor actor, DateTimeOffset occurredAt, string correlationId,
        CancellationToken ct)
    {
        var payer = await db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId)
            .Select(n => n.Payer)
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
            WHERE "Payer" = {payer} AND "ReservedQuota" >= {amount}
            """, ct);
        if (released == 0)
            // Inconsistencia de datos, no un error del cliente.
            throw new InvalidOperationException(
                $"El cupo reservado del pagador {payer} no cubre {amount:0.00} de la negociacion {negotiationId}");

        db.QuotaMovements.Add(new QuotaMovement
        {
            Payer = payer,
            NegotiationId = negotiationId,
            MovementType = QuotaMovementType.RELEASE,
            Amount = amount,
            Actor = actor.ToString(),
            OccurredAt = occurredAt,
            CorrelationId = correlationId,
        });

        return amount;
    }
}
