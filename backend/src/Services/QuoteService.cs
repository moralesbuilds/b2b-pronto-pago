using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;

namespace ProntoPago.Backend.Services;

/// <summary>
/// RF-02: cotiza un lote de facturas del proveedor y guarda la negociacion en QUOTED.
/// <para>
/// RN-09: es todo o nada. Si alguna factura falla se responde 422 con el motivo de cada una y no se guarda nada;
/// si todas pasan se responde 201 con el detalle, los totales, la fecha valor y la vigencia.
/// RN-10: no reserva cupo (eso ocurre al confirmar).
/// </para>
/// Debe ejecutarse dentro de <see cref="IdempotencyService.ExecuteAsync"/>, que abre la transaccion: el bloqueo de
/// las facturas (FOR UPDATE) dura hasta que esa transaccion confirma.
/// </summary>
public class QuoteService(AppDbContext db, IBusinessClock clock, BusinessCalendar calendar)
{
    public const int MaxInvoicesPerBatch = 50;

    public const string InvoiceNotFound = "INVOICE_NOT_FOUND";
    public const string DuplicateInvoice = "DUPLICATE_INVOICE";
    public const string PayerMismatch = "PAYER_MISMATCH";
    public const string NetNotPositive = "NET_NOT_POSITIVE";

    /// <param name="supplierId">Proveedor autenticado (Users.Id), tomado del token (RN-19).</param>
    /// <param name="invoiceCodes">Codigos tal como los envio el cliente, ya validados: de 1 a 50 y sin vacios.</param>
    /// <param name="correlationId">RN-20: identificador de correlacion del evento de creacion.</param>
    public async Task<IdempotentResult> QuoteAsync(
        long supplierId, IReadOnlyList<string> invoiceCodes, string correlationId, CancellationToken ct)
    {
        // Una sola lectura del reloj: hoy, la fecha valor y la vigencia salen del mismo instante.
        var now = clock.Now;
        var valueDate = calendar.ValueDateFor(DateOnly.FromDateTime(now.DateTime));

        var distinctCodes = invoiceCodes.Distinct().ToArray();

        // Bloquea las facturas del lote, en orden de Id para que dos lotes que se cruzan no se bloqueen mutuamente.
        // Una cotizacion paralela con alguna de estas facturas espera aqui y, al continuar, ve la negociacion
        // de esta como activa (RN-08). Solo se buscan facturas del proveedor: una ajena se trata como inexistente.
        var invoices = await db.Invoices
            .FromSqlInterpolated($"""
                SELECT * FROM "Invoices"
                WHERE "SupplierId" = {supplierId} AND "Invoice" = ANY({distinctCodes})
                ORDER BY "Id"
                FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(ct);
        var invoicesByCode = invoices.ToDictionary(i => i.Code);

        var invoiceIds = invoices.Select(i => i.Id).ToArray();
        var heldInvoiceIds = await db.Negotiations.AsNoTracking()
            .Where(Negotiation.HoldsInvoicesAt(now))
            .SelectMany(n => n.Invoices.Where(ni => invoiceIds.Contains(ni.InvoiceId)).Select(ni => ni.InvoiceId))
            .ToHashSetAsync(ct);

        // El pagador del lote es el de la primera factura encontrada: una negociacion pertenece a un solo pagador.
        var batchPayer = distinctCodes.Select(code => invoicesByCode.GetValueOrDefault(code)?.Payer)
            .FirstOrDefault(payer => payer is not null);

        var items = new List<QuotedInvoice>(distinctCodes.Length);
        var lines = new List<(Invoice Invoice, QuoteLine Line)>(distinctCodes.Length);

        foreach (var code in distinctCodes)
        {
            var errors = new List<IneligibilityReason>();

            if (invoiceCodes.Count(c => c == code) > 1)
                errors.Add(new(DuplicateInvoice, "La factura esta repetida en el lote."));

            if (!invoicesByCode.TryGetValue(code, out var invoice))
            {
                errors.Add(new(InvoiceNotFound, "La factura no existe."));
                items.Add(new QuotedInvoice(code, Errors: errors));
                continue;
            }

            errors.AddRange(InvoiceEligibility.Evaluate(invoice, valueDate, heldInvoiceIds.Contains(invoice.Id)).Reasons);

            if (invoice.Payer != batchPayer)
                errors.Add(new(PayerMismatch, $"La factura es del pagador {invoice.Payer}; el lote es del pagador {batchPayer}."));

            // Con plazo y monto elegibles el neto siempre es positivo (minimo 100,00 - 4,50 - 2,00); se valida igual.
            var term = BusinessCalendar.TermDays(valueDate, invoice.DueDate);
            QuoteLine? line = QuoteCalculator.AnnualRateFor(term) is null ? null : QuoteCalculator.Calculate(invoice.Amount, term);
            if (line is { Net: <= 0 })
                errors.Add(new(NetNotPositive, $"El neto {line.Net:0.00} debe ser mayor que 0."));

            if (errors.Count > 0 || line is null)
            {
                items.Add(new QuotedInvoice(code, Errors: errors));
                continue;
            }

            lines.Add((invoice, line));
            items.Add(new QuotedInvoice(code, line.Amount, invoice.DueDate, line.TermDays, line.AnnualRate,
                line.Discount, line.Commission, line.Net));
        }

        if (lines.Count != distinctCodes.Length)
            return new IdempotentResult(StatusCodes.Status422UnprocessableEntity, new QuoteInvoicesResponse(QuoteResult.Failed, items));

        var totals = new QuoteTotals(
            lines.Sum(l => l.Line.Amount),
            lines.Sum(l => l.Line.Discount),
            lines.Sum(l => l.Line.Commission),
            lines.Sum(l => l.Line.Net));
        var expiresAt = ExpiresAt(now, valueDate);

        var negotiation = new Negotiation
        {
            Payer = batchPayer!,
            SupplierId = supplierId,
            ValueDate = valueDate,
            TotalAmount = totals.Amount,
            TotalDiscount = totals.Discount,
            TotalCommission = totals.Commission,
            TotalNet = totals.Net,
            QuotedAt = now.ToUniversalTime(),
            ExpiresAt = expiresAt.ToUniversalTime(),
            Invoices = [.. lines.Select(l => new NegotiationInvoice
            {
                InvoiceId = l.Invoice.Id,
                Amount = l.Line.Amount,
                TermDays = l.Line.TermDays,
                AnnualRate = l.Line.AnnualRate,
                Discount = l.Line.Discount,
                Commission = l.Line.Commission,
                Net = l.Line.Net,
            })],
        };
        negotiation.RecordQuoted(NegotiationActor.SUPPLIER, now.ToUniversalTime(), correlationId);

        db.Negotiations.Add(negotiation);
        await db.SaveChangesAsync(ct);

        return new IdempotentResult(StatusCodes.Status201Created,
            new QuoteInvoicesResponse(QuoteResult.Ok, items, negotiation.Id, valueDate, expiresAt, totals, now));
    }

    /// <summary>
    /// RN-10: la cotizacion vence a los 15 minutos o al cambiar el dia habil, lo que ocurra primero.
    /// El dia habil cambia cuando cambia la fecha valor: a la medianoche (hora del negocio) que sigue a la fecha valor.
    /// Una cotizacion del sabado tiene fecha valor lunes, asi que solo la limitan los 15 minutos.
    /// </summary>
    public static DateTimeOffset ExpiresAt(DateTimeOffset now, DateOnly valueDate)
    {
        var businessDayEnd = new DateTimeOffset(valueDate.AddDays(1).ToDateTime(TimeOnly.MinValue), now.Offset);
        var maxValidity = now + Negotiation.QuoteValidity;
        return maxValidity < businessDayEnd ? maxValidity : businessDayEnd;
    }
}
