using POSApp.Shared.DTOs;

namespace POSApp.Maui.Services;

/// <summary>
/// Singleton cross-tab navigation and prefill coordinator.
/// </summary>
public sealed class AppNavigationState
{
    public ReceivingEditorState? PendingReceivingPrefill { get; set; }

    public string? PendingMoneyTab { get; set; }

    public int? PendingPartyId { get; set; }

    public string? PendingPartyKind { get; set; }

    public string? PendingPartyName { get; set; }

    public decimal? PendingPartyDue { get; set; }

    public string? PendingNewItemBarcode { get; set; }

    public string? PendingReportKey { get; set; }

    public Action<string>? NavigateHandler { get; set; }

    public Action? OpenEodChecklistHandler { get; set; }

    public void NavigateTo(string key) => NavigateHandler?.Invoke(key);

    public void OpenReport(string reportKey)
    {
        PendingReportKey = reportKey.Trim().ToLowerInvariant();
        NavigateHandler?.Invoke("reports");
    }

    public string? ConsumeReportKey()
    {
        var value = PendingReportKey;
        PendingReportKey = null;
        return value;
    }

    public void OpenEodChecklist() => OpenEodChecklistHandler?.Invoke();

    public void OpenCatalogNewItem(string barcode)
    {
        PendingNewItemBarcode = barcode.Trim();
        NavigateHandler?.Invoke("catalog");
    }

    public string? ConsumeNewItemBarcode()
    {
        var value = PendingNewItemBarcode;
        PendingNewItemBarcode = null;
        return value;
    }

    public void OpenReceivingWithPrefill(ReceivingEditorState prefill)
    {
        PendingReceivingPrefill = prefill;
        NavigateHandler?.Invoke("receiving");
    }

    public ReceivingEditorState? ConsumeReceivingPrefill()
    {
        var value = PendingReceivingPrefill;
        PendingReceivingPrefill = null;
        return value;
    }

    public void OpenMoneyTab(string tabKey)
    {
        PendingMoneyTab = tabKey;
        NavigateHandler?.Invoke("money");
    }

    public string? ConsumeMoneyTab()
    {
        var value = PendingMoneyTab;
        PendingMoneyTab = null;
        return value;
    }

    public void OpenPartyPayment(string kind, int partyId, string? name = null, decimal? due = null)
    {
        PendingPartyKind = kind;
        PendingPartyId = partyId;
        PendingPartyName = name;
        PendingPartyDue = due;
        PendingMoneyTab = "payments";
        NavigateHandler?.Invoke("money");
    }

    public (string Kind, int PartyId, string? Name, decimal? Due)? ConsumePartyPrefill()
    {
        if (PendingPartyId is not { } id || string.IsNullOrWhiteSpace(PendingPartyKind))
        {
            return null;
        }
        var result = (PendingPartyKind, id, PendingPartyName, PendingPartyDue);
        PendingPartyId = null;
        PendingPartyKind = null;
        PendingPartyName = null;
        PendingPartyDue = null;
        return result;
    }

    public void Clear()
    {
        PendingReceivingPrefill = null;
        PendingMoneyTab = null;
        PendingPartyId = null;
        PendingPartyKind = null;
        PendingPartyName = null;
        PendingPartyDue = null;
    }
}
