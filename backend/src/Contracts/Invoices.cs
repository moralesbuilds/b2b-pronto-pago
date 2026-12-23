using ProntoPago.Backend.Services;

namespace ProntoPago.Backend.Contracts;

public record IneligibilityReason(string Code, string Message);

public record InvoiceListResponse(DateOnly ValueDate, IReadOnlyList<InvoiceItem> Items);

public record InvoiceItem(
    long Id,
    string Invoice,
    decimal Amount,
    DateOnly DueDate,
    string Status,
    int TermDays,
    bool Eligible,
    IReadOnlyList<IneligibilityReason> IneligibilityReasons);
