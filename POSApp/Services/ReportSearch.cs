using System.Collections.Frozen;
using POSApp.Client.Enums;

namespace POSApp.Services;

public sealed record ReportSearchToken(string? Field, string Value);

/// <summary>
/// Parses free-text and optional field-prefixed search queries (e.g. "supplier:nn category:watch h57")
/// for use across sales, inventory, receiving, stock loss, and analytics reports.
/// </summary>
public static class ReportSearch
{
    private static readonly FrozenDictionary<string, string> FieldAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["supplier"] = "supplier",
        ["sup"] = "supplier",
        ["vendor"] = "supplier",
        ["category"] = "category",
        ["cat"] = "category",
        ["product"] = "product",
        ["item"] = "product",
        ["name"] = "product",
        ["barcode"] = "barcode",
        ["sku"] = "barcode",
        ["customer"] = "customer",
        ["cust"] = "customer",
        ["party"] = "customer",
        ["phone"] = "customer",
        ["location"] = "location",
        ["loc"] = "location",
        ["receipt"] = "reference",
        ["invoice"] = "reference",
        ["ref"] = "reference",
        ["number"] = "reference",
        ["note"] = "notes",
        ["notes"] = "notes",
        ["reason"] = "notes",
        ["method"] = "method",
        ["payment"] = "method",
        ["cashier"] = "cashier",
        ["tech"] = "technician",
        ["technician"] = "technician",
        ["user"] = "cashier",
        ["status"] = "status",
        ["tier"] = "tier",
        ["segment"] = "tier",
        ["id"] = "id"
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> FieldAliasSpanLookup =
        FieldAliases.GetAlternateLookup<ReadOnlySpan<char>>();

    public static IReadOnlyList<ReportSearchToken> Parse(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return [];
        }

        var tokens = new List<ReportSearchToken>();
        var input = search.Trim();
        var index = 0;

        while (index < input.Length)
        {
            while (index < input.Length && char.IsWhiteSpace(input[index]))
            {
                index++;
            }
            if (index >= input.Length)
            {
                break;
            }

            if (input[index] == '"')
            {
                index++;
                var start = index;
                while (index < input.Length && input[index] != '"')
                {
                    index++;
                }
                var val = input[start..index].Trim();
                if (index < input.Length && input[index] == '"')
                {
                    index++;
                }
                if (val.Length > 0)
                {
                    tokens.Add(new ReportSearchToken(null, val));
                }
                continue;
            }

            var tokenStart = index;
            while (index < input.Length && !char.IsWhiteSpace(input[index]))
            {
                if (input[index] == '"')
                {
                    index++;
                    while (index < input.Length && input[index] != '"')
                    {
                        index++;
                    }
                    if (index < input.Length && input[index] == '"')
                    {
                        index++;
                    }
                }
                else
                {
                    index++;
                }
            }

            var raw = input[tokenStart..index].Trim();
            if (raw.Length == 0)
            {
                continue;
            }

            var colon = raw.IndexOf(':');
            if (colon > 0 && colon < raw.Length - 1)
            {
                var prefix = raw.AsSpan(0, colon);
                if (FieldAliasSpanLookup.TryGetValue(prefix, out var canonicalField))
                {
                    var fieldVal = raw[(colon + 1)..].Trim().Trim('"');
                    if (fieldVal.Length > 0)
                    {
                        tokens.Add(new ReportSearchToken(canonicalField, fieldVal));
                        continue;
                    }
                }
            }

            tokens.Add(new ReportSearchToken(null, raw.Trim('"')));
        }

        return tokens;
    }

    public static int TryParseId(string value)
    {
        var trimmed = value.Trim().TrimStart('#');
        return int.TryParse(trimmed, out var parsed) && parsed > 0 ? parsed : -1;
    }

    public static bool Contains(string? source, string value)
        => !string.IsNullOrEmpty(source) && source.Contains(value, StringComparison.OrdinalIgnoreCase);

    public static bool HasField(ReportSearchToken token, params ReadOnlySpan<string> fields)
    {
        if (token.Field is null) return true;
        foreach (var field in fields)
        {
            if (string.Equals(token.Field, field, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static PaymentMethod[] MatchPaymentMethods(string value)
    {
        var term = value.Trim().ToLowerInvariant();
        if (term.Length == 0)
        {
            return [];
        }

        var matched = new List<PaymentMethod>(4);
        if ("cash".Contains(term) || term.Contains("cash"))
        {
            matched.Add(PaymentMethod.Cash);
        }
        if ("card".Contains(term) || term.Contains("card") || "visa".Contains(term) || "mastercard".Contains(term))
        {
            matched.Add(PaymentMethod.Card);
        }
        if ("mobilewallet".Contains(term) || "mobile wallet".Contains(term) || "bkash".Contains(term)
            || "nagad".Contains(term) || "rocket".Contains(term) || "upay".Contains(term) || "wallet".Contains(term))
        {
            matched.Add(PaymentMethod.MobileWallet);
        }
        if ("banktransfer".Contains(term) || "bank transfer".Contains(term) || "bank".Contains(term))
        {
            matched.Add(PaymentMethod.BankTransfer);
        }
        if ("cashondelivery".Contains(term) || "cash on delivery".Contains(term) || term.Contains("cod") || "delivery".Contains(term))
        {
            matched.Add(PaymentMethod.CashOnDelivery);
        }

        return [.. matched];
    }
}
