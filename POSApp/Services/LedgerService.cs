using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Security;

namespace POSApp.Services;

public record PartyLedgerReport(
    int PartyId,
    string PartyName,
    string? Phone,
    string? Address,
    bool IsSupplier,
    DateOnly Start,
    DateOnly End,
    string Period,
    decimal OpeningBalance,
    decimal TotalDebit,
    decimal TotalCredit,
    decimal ClosingBalance,
    IReadOnlyList<PartyLedgerRow> Entries,
    bool IncludeVoided = false,
    int VoidedCount = 0
);

public record PartyLedgerRow(
    DateTimeOffset Date,
    string Subject,
    string? Reference,
    decimal? Debit,
    decimal? Credit,
    decimal Balance,
    string? Remarks,
    bool IsVoided = false
);

public sealed class LedgerService(IServiceScopeFactory scopes, IConfiguration configuration)
{
    public static (DateOnly Start, DateOnly End, string ResolvedPeriod) ResolveRange(
        string? period, DateOnly? start, DateOnly? end, TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);

        var p = (period ?? "all").ToLowerInvariant();
        return p switch
        {
            "month" => (firstOfMonth, today, "month"),
            "lastmonth" => (firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1), "lastmonth"),
            "30days" => (today.AddDays(-29), today, "30days"),
            "custom" when start.HasValue && end.HasValue =>
                (start.Value <= end.Value ? start.Value : end.Value,
                 start.Value <= end.Value ? end.Value : start.Value, "custom"),
            "custom" when start.HasValue => (start.Value, today, "custom"),
            "custom" when end.HasValue => (firstOfMonth, end.Value, "custom"),
            "all" => (new DateOnly(2020, 1, 1), today, "all"),
            _ => (new DateOnly(2020, 1, 1), today, "all")
        };
    }

    /// <summary>
    /// Formats auto-generated GUID codes (e.g. REC-88a4...a8e9, PAY-cc31...f150, SAL-...)
    /// into a compact identifier combining the integer ID and last 4 characters of the GUID (e.g. #5-A8E9).
    /// Preserves short human-entered references as-is.
    /// </summary>
    public static string FormatShortReference(string? rawCode, int? id)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return id.HasValue ? $"#{id.Value}" : "";
        }

        var trimmed = rawCode.Trim();
        var isAutoGuid = trimmed.Length > 18 && (
            trimmed.StartsWith("REC-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("SAL-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("PAY-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("CUSTOMER-PAY-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("SALE-PAY-", StringComparison.OrdinalIgnoreCase) ||
            HasLongHexSegment(trimmed));

        if (!isAutoGuid)
        {
            var clean = trimmed.StartsWith('#') ? trimmed : $"#{trimmed}";
            return clean.Length > 22 ? clean[..22] + "…" : clean;
        }

        string hexPart = trimmed;
        foreach (var range in trimmed.AsSpan().Split('-'))
        {
            var segment = trimmed.AsSpan()[range];
            if (segment.IsEmpty) continue;
            if (IsHexSegment(segment))
            {
                hexPart = segment.ToString();
                break;
            }
            hexPart = segment.ToString();
        }
        var last4 = hexPart.Length >= 4 ? hexPart[^4..].ToUpperInvariant() : hexPart.ToUpperInvariant();

        return id.HasValue ? $"#{id.Value}-{last4}" : $"#{last4}";
    }

    public static string? FormatRemarks(string? rawRemarks, int maxLength = 350)
    {
        if (string.IsNullOrWhiteSpace(rawRemarks))
        {
            return null;
        }

        var cleaned = rawRemarks.Trim();
        return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength].TrimEnd() + "…";
    }

    private static bool IsHexSegment(ReadOnlySpan<char> segment)
    {
        if (segment.Length < 20) return false;
        foreach (var ch in segment)
        {
            if (!Uri.IsHexDigit(ch)) return false;
        }
        return true;
    }

    private static bool HasLongHexSegment(string value)
    {
        foreach (var range in value.AsSpan().Split('-'))
        {
            if (IsHexSegment(value.AsSpan()[range]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasAdjustmentVoidNote(BalanceEntryType type, string? notes)
    {
        if (type != BalanceEntryType.Adjustment || string.IsNullOrWhiteSpace(notes))
        {
            return false;
        }

        return notes.StartsWith("Void ", StringComparison.OrdinalIgnoreCase)
            || notes.StartsWith("Sale void", StringComparison.OrdinalIgnoreCase)
            || notes.StartsWith("Purchase void", StringComparison.OrdinalIgnoreCase)
            || notes.Contains(" void #", StringComparison.OrdinalIgnoreCase)
            || notes.Contains("voided", StringComparison.OrdinalIgnoreCase)
            || notes.Contains("Reversal", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<PartyLedgerReport> ReadCustomerLedgerAsync(
        ClaimsPrincipal actor, int customerId, string? period, DateOnly? start, DateOnly? end, bool includeVoided = false, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var customer = await db.Customers.AsNoTracking()
            .Where(c => c.Id == customerId && !c.IsDeleted)
            .Select(c => new { c.Id, c.Name, c.Phone, c.Address })
            .SingleOrDefaultAsync(ct);

        if (customer is null)
        {
            throw new KeyNotFoundException($"Customer with ID {customerId} was not found.");
        }

        var zone = AccountingCalendar.Zone(configuration);
        var (effectiveStart, effectiveEnd, resolvedPeriod) = ResolveRange(period, start, end, zone, DateTimeOffset.UtcNow);

        var fromUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
            effectiveStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        var throughUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
            effectiveEnd.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

        // BalanceAfter is a posting-time snapshot; backdating does not rewrite it.
        // Reverse every posting on/after the boundary from the authoritative balance,
        // including later opening corrections and reversal entries.
        var openingBalance = await db.CustomerBalances.AsNoTracking()
            .Where(balance => balance.CustomerId == customerId)
            .Select(balance => balance.CurrentBalance
                - (balance.Entries.Where(entry => entry.OccurredAt >= fromUtc)
                    .Select(entry => (decimal?)entry.Amount).Sum() ?? 0m))
            .SingleOrDefaultAsync(ct);

        var periodEntries = await db.CustomerBalanceEntries.AsNoTracking()
            .Where(e => e.CustomerBalance!.CustomerId == customerId && e.OccurredAt >= fromUtc && e.OccurredAt < throughUtc)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => new
            {
                e.Id,
                e.OccurredAt,
                e.Type,
                e.Amount,
                e.Notes,
                e.SaleId,
                e.PaymentId,
                SaleIsDeleted = e.Sale != null && e.Sale.IsDeleted,
                SaleStatus = e.Sale != null ? (SaleStatus?)e.Sale.Status : null,
                SaleReceiptNumber = e.Sale != null ? e.Sale.ReceiptNumber : null,
                PaymentIsVoided = e.Payment != null && e.Payment.IsVoided,
                PaymentMethod = e.Payment != null ? (PaymentMethod?)e.Payment.Method : null,
                PaymentReference = e.Payment != null ? e.Payment.Reference : null,
                PaymentNotes = e.Payment != null ? e.Payment.Notes : null
            })
            .ToListAsync(ct);

        var displayStart = resolvedPeriod == "all" && periodEntries.Count > 0
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(periodEntries[0].OccurredAt, zone).DateTime)
            : (resolvedPeriod == "all" ? effectiveEnd : effectiveStart);

        var rows = new List<PartyLedgerRow>(periodEntries.Count);
        decimal runningBalance = openingBalance;
        decimal totalDebit = 0m;
        decimal totalCredit = 0m;
        int voidedCount = 0;

        foreach (var entry in periodEntries)
        {
            // Skip auto-generated empty 0-amount opening balance placeholders
            if (entry.Type == BalanceEntryType.OpeningBalance && entry.Amount == 0m && string.IsNullOrWhiteSpace(entry.Notes))
            {
                continue;
            }

            var isVoided = entry.SaleIsDeleted
                || entry.SaleStatus == SaleStatus.Voided
                || entry.PaymentIsVoided
                || HasAdjustmentVoidNote(entry.Type, entry.Notes);
            if (isVoided)
            {
                voidedCount++;
            }

            decimal? debit = null;
            decimal? credit = null;

            if (entry.Amount > 0)
            {
                debit = entry.Amount;
                totalDebit += entry.Amount;
                runningBalance += entry.Amount;
            }
            else if (entry.Amount < 0)
            {
                credit = Math.Abs(entry.Amount);
                totalCredit += credit.Value;
                runningBalance -= credit.Value;
            }

            // Visibility is a presentation filter. Never drop a signed posting from
            // totals or the running balance: original/reversal pairs cancel there.
            if (isVoided && !includeVoided)
            {
                continue;
            }

            string subject;
            string? reference = null;

            switch (entry.Type)
            {
                case BalanceEntryType.Invoice:
                    var saleCode = FormatShortReference(entry.SaleReceiptNumber, entry.SaleId ?? entry.Id);
                    subject = $"Sale invoice {saleCode}";
                    reference = saleCode;
                    break;

                case BalanceEntryType.Payment:
                    var method = entry.PaymentMethod?.ToString() ?? "Cash";
                    var payCode = FormatShortReference(entry.PaymentReference, entry.PaymentId ?? entry.Id);
                    subject = !string.IsNullOrEmpty(payCode)
                        ? $"Payment ({method}) · {payCode}"
                        : $"Payment ({method})";
                    reference = payCode;
                    break;

                case BalanceEntryType.Adjustment:
                    subject = $"Adjustment #{entry.Id}";
                    break;

                case BalanceEntryType.OpeningBalance:
                    subject = "Opening balance";
                    break;

                default:
                    subject = $"Transaction #{entry.Id}";
                    break;
            }

            var rawNote = !string.IsNullOrWhiteSpace(entry.Notes)
                ? entry.Notes
                : (!string.IsNullOrWhiteSpace(entry.PaymentNotes) ? entry.PaymentNotes : null);

            rows.Add(new PartyLedgerRow(
                Date: entry.OccurredAt,
                Subject: subject,
                Reference: reference,
                Debit: debit,
                Credit: credit,
                Balance: runningBalance,
                Remarks: FormatRemarks(rawNote),
                IsVoided: isVoided
            ));
        }

        return new PartyLedgerReport(
            PartyId: customer.Id,
            PartyName: customer.Name,
            Phone: customer.Phone,
            Address: customer.Address,
            IsSupplier: false,
            Start: displayStart,
            End: effectiveEnd,
            Period: resolvedPeriod,
            OpeningBalance: openingBalance,
            TotalDebit: totalDebit,
            TotalCredit: totalCredit,
            ClosingBalance: runningBalance,
            Entries: rows,
            IncludeVoided: includeVoided,
            VoidedCount: voidedCount
        );
    }

    public async Task<PartyLedgerReport> ReadSupplierLedgerAsync(
        ClaimsPrincipal actor, int supplierId, string? period, DateOnly? start, DateOnly? end, bool includeVoided = false, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var supplier = await db.Suppliers.AsNoTracking()
            .Where(s => s.Id == supplierId && !s.IsDeleted)
            .Select(s => new { s.Id, s.Name, s.Phone, s.Address })
            .SingleOrDefaultAsync(ct);

        if (supplier is null)
        {
            throw new KeyNotFoundException($"Supplier with ID {supplierId} was not found.");
        }

        var zone = AccountingCalendar.Zone(configuration);
        var (effectiveStart, effectiveEnd, resolvedPeriod) = ResolveRange(period, start, end, zone, DateTimeOffset.UtcNow);

        var fromUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
            effectiveStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        var throughUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
            effectiveEnd.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

        // BalanceAfter is a posting-time snapshot; backdating does not rewrite it.
        // Reverse every posting on/after the boundary from the authoritative balance,
        // including later opening corrections and reversal entries.
        var openingBalance = await db.SupplierBalances.AsNoTracking()
            .Where(balance => balance.SupplierId == supplierId)
            .Select(balance => balance.CurrentBalance
                - (balance.Entries.Where(entry => entry.OccurredAt >= fromUtc)
                    .Select(entry => (decimal?)entry.Amount).Sum() ?? 0m))
            .SingleOrDefaultAsync(ct);

        var periodEntries = await db.SupplierBalanceEntries.AsNoTracking()
            .Where(e => e.SupplierBalance!.SupplierId == supplierId && e.OccurredAt >= fromUtc && e.OccurredAt < throughUtc)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => new
            {
                e.Id,
                e.OccurredAt,
                e.Type,
                e.Amount,
                e.Notes,
                e.PurchaseId,
                e.SupplierPaymentId,
                PurchaseIsDeleted = e.Purchase != null && e.Purchase.IsDeleted,
                PurchaseStatus = e.Purchase != null ? (PurchaseStatus?)e.Purchase.Status : null,
                PurchaseNumber = e.Purchase != null ? e.Purchase.PurchaseNumber : null,
                SupplierInvoiceNumber = e.Purchase != null ? e.Purchase.SupplierInvoiceNumber : null,
                PurchaseNotes = e.Purchase != null ? e.Purchase.Notes : null,
                PaymentIsVoided = e.SupplierPayment != null && e.SupplierPayment.IsVoided,
                PaymentMethod = e.SupplierPayment != null ? (PaymentMethod?)e.SupplierPayment.Method : null,
                PaymentReference = e.SupplierPayment != null ? e.SupplierPayment.Reference : null,
                PaymentNotes = e.SupplierPayment != null ? e.SupplierPayment.Notes : null
            })
            .ToListAsync(ct);

        var displayStart = resolvedPeriod == "all" && periodEntries.Count > 0
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(periodEntries[0].OccurredAt, zone).DateTime)
            : (resolvedPeriod == "all" ? effectiveEnd : effectiveStart);

        var rows = new List<PartyLedgerRow>(periodEntries.Count);
        decimal runningBalance = openingBalance;
        decimal totalDebit = 0m;
        decimal totalCredit = 0m;
        int voidedCount = 0;

        foreach (var entry in periodEntries)
        {
            // Skip auto-generated empty 0-amount opening balance placeholders
            if (entry.Type == BalanceEntryType.OpeningBalance && entry.Amount == 0m && string.IsNullOrWhiteSpace(entry.Notes))
            {
                continue;
            }

            var isVoided = entry.PurchaseIsDeleted
                || entry.PurchaseStatus == PurchaseStatus.Cancelled
                || entry.PaymentIsVoided
                || HasAdjustmentVoidNote(entry.Type, entry.Notes);
            if (isVoided)
            {
                voidedCount++;
            }

            decimal? debit = null;
            decimal? credit = null;

            if (entry.Amount > 0)
            {
                debit = entry.Amount;
                totalDebit += entry.Amount;
                runningBalance += entry.Amount;
            }
            else if (entry.Amount < 0)
            {
                credit = Math.Abs(entry.Amount);
                totalCredit += credit.Value;
                runningBalance -= credit.Value;
            }

            // Visibility is a presentation filter. Never drop a signed posting from
            // totals or the running balance: original/reversal pairs cancel there.
            if (isVoided && !includeVoided)
            {
                continue;
            }

            string subject;
            string? reference = null;

            switch (entry.Type)
            {
                case BalanceEntryType.Invoice:
                    var purchaseCode = FormatShortReference(entry.PurchaseNumber, entry.PurchaseId ?? entry.Id);
                    var billNo = entry.SupplierInvoiceNumber?.Trim();
                    subject = $"Purchase {purchaseCode}" + (!string.IsNullOrWhiteSpace(billNo) ? $" (Bill: {billNo})" : "");
                    reference = billNo ?? purchaseCode;
                    break;

                case BalanceEntryType.Payment:
                    var method = entry.PaymentMethod?.ToString() ?? "Cash";
                    var payCode = FormatShortReference(entry.PaymentReference, entry.SupplierPaymentId ?? entry.Id);
                    subject = !string.IsNullOrEmpty(payCode)
                        ? $"Payment ({method}) · {payCode}"
                        : $"Payment ({method})";
                    reference = payCode;
                    break;

                case BalanceEntryType.Adjustment:
                    subject = $"Adjustment #{entry.Id}";
                    break;

                case BalanceEntryType.OpeningBalance:
                    subject = "Opening balance";
                    break;

                default:
                    subject = $"Transaction #{entry.Id}";
                    break;
            }

            var rawNote = !string.IsNullOrWhiteSpace(entry.Notes)
                ? entry.Notes
                : (!string.IsNullOrWhiteSpace(entry.PaymentNotes)
                    ? entry.PaymentNotes
                    : (!string.IsNullOrWhiteSpace(entry.PurchaseNotes) ? entry.PurchaseNotes : null));

            rows.Add(new PartyLedgerRow(
                Date: entry.OccurredAt,
                Subject: subject,
                Reference: reference,
                Debit: debit,
                Credit: credit,
                Balance: runningBalance,
                Remarks: FormatRemarks(rawNote),
                IsVoided: isVoided
            ));
        }

        return new PartyLedgerReport(
            PartyId: supplier.Id,
            PartyName: supplier.Name,
            Phone: supplier.Phone,
            Address: supplier.Address,
            IsSupplier: true,
            Start: displayStart,
            End: effectiveEnd,
            Period: resolvedPeriod,
            OpeningBalance: openingBalance,
            TotalDebit: totalDebit,
            TotalCredit: totalCredit,
            ClosingBalance: runningBalance,
            Entries: rows,
            IncludeVoided: includeVoided,
            VoidedCount: voidedCount
        );
    }
}
