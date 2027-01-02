using System.Globalization;
using System.Text.Json;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Security;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using DataGridSummaryScope = Shiny.Maui.Controls.DataGrid.DataGridSummaryScope;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class StockTakeViewState
{
    // Directory state
    public IReadOnlyList<StockTakeRow> History { get; set; } = [];
    public bool LoadingHistory { get; set; }
    public IReadOnlyList<Lookup> Locations { get; set; } = [];
    public int? StartLocId { get; set; }
    public string StartName { get; set; } = string.Empty;
    public string StartNote { get; set; } = string.Empty;
    public bool Starting { get; set; }

    // Active count state
    public int? ActiveTakeId { get; set; }
    public StockTakePage? ActivePage { get; set; }
    public StockTakeList? ListData { get; set; }
    public bool LoadingActive { get; set; }
    public bool BusyAction { get; set; }
    public string MetaName { get; set; } = string.Empty;
    public string MetaNote { get; set; } = string.Empty;
    public bool MetaDirty { get; set; }
    public bool SavingMeta { get; set; }

    public bool BlindMode { get; set; }
    public bool MoreActionsOpen { get; set; }
    public string InputMode { get; set; } = "type"; // "scan" | "type"
    public string StatusFilter { get; set; } = "all"; // "all" | "uncounted" | "counted" | "differences" | "matched"
    public int? CategoryFilterId { get; set; }
    public int BrowsePage { get; set; } = 1;
    public bool ReviewMode { get; set; }
    public string SearchText { get; set; } = string.Empty;

    public int? SelectedProductId { get; set; }
    public string PadQtyText { get; set; } = string.Empty;
    public bool AddToCurrentMode { get; set; }
    public string ApplyReason { get; set; } = "Routine cycle count";
    public bool ShowAdminEdit { get; set; }
    public bool ShowCameraScanner { get; set; }
    public (int ProductId, string Name, decimal PreviousCount, decimal Count)? LastScanned { get; set; }
    public int PendingDirtyCount { get; set; }
    public string? Error { get; set; }
}

public sealed partial class StockTakeView : Component<StockTakeViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IStockTakeClient _stockTakeClient;
    [Inject] IReceivingClient _receivingClient;
    [Inject] IDraftClient _draftClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] SoundFeedbackService _sound;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private const int BrowsePageSize = 50;

    private static readonly (string Key, string Label)[] BlindStatusTabs =
    [
        ("all", "All"),
        ("uncounted", "Uncounted"),
        ("counted", "Counted")
    ];

    private static readonly (string Key, string Label)[] FullStatusTabs =
    [
        ("all", "All"),
        ("uncounted", "Uncounted"),
        ("counted", "Counted"),
        ("differences", "Discrepancies"),
        ("matched", "Matched"),
        ("not-added", "Not Added"),
        ("recount", "Needs Recount")
    ];

    private static readonly string[] ReasonPresets =
    [
        "Routine cycle count",
        "Year-end audit",
        "Shrinkage check",
        "Discrepancy review"
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _searchCts = new(null);
    private readonly Ref<CancellationTokenSource?> _flushCts = new(null);
    private readonly Dictionary<int, StockTakeCount> _dirtyCounts = [];
    private StockTakePage? _activePageRef;

    public StockTakeView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool CanViewCost => _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
    private bool CanManageUsers => _session.CurrentSession?.HasPermission("ManageUsers") == true;
    private bool IsPhone => _tier == LayoutTier.Phone;

    private static decimal? ParseNullableDecimal(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : null;
    }

    private static Border Badge(string text, Color fg, Color bg, double fontSize = 11, Color? border = null) =>
        Border(
            Label(text)
                .TextColor(fg)
                .FontSize(fontSize)
                .FontAttributes(FontAttributes.Bold)
                .LineBreakMode(LineBreakMode.NoWrap)
                .Padding(9, 4)
        )
        .BackgroundColor(bg)
        .Stroke(border ?? Colors.Transparent)
        .StrokeThickness(border is not null ? 1 : 0)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
        .VCenter();

    private static Border Tile(VisualNode child, double padding = 10) =>
        Border(child)
            .Padding(padding)
            .BackgroundColor(BrandTheme.CardElevated)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));

    private static VisualNode StepperBtn(string text, Action onTap) =>
        Border(
            Label(text)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(16)
                .FontAttributes(FontAttributes.Bold)
                .HCenter()
                .VCenter()
        )
        .BackgroundColor(BrandTheme.SurfaceSubtle)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(8))
        .WidthRequest(38)
        .HeightRequest(42)
        .OnTapped(onTap);

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;
        _ = LoadHistoryAsync();
        _ = LoadLocationsAsync();
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_searchCts);
        RequestCancellation.CancelSlot(_flushCts);
        base.OnWillUnmount();
    }

    private async Task LoadHistoryAsync()
    {
        SetState(s =>
        {
            s.LoadingHistory = true;
            s.Error = null;
        });
        var res = await _stockTakeClient.HistoryAsync(1, 50).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.LoadingHistory = false;
                if (!res.IsCanceled()) s.Error = $"Unable to load stock takes. {res.UserMessage()}";
            });
            return;
        }
        SetState(s =>
        {
            s.LoadingHistory = false;
            if (res.TryGetOk(out var hist) && hist is not null)
            {
                s.History = hist.Items;
            }
        });
    }

    private async Task LoadLocationsAsync()
    {
        var res = await _receivingClient.OptionsAsync().ToResultAsync();
        if (!_mounted) return;
        if (res.TryGetOk(out var opts) && opts is not null)
        {
            SetState(s =>
            {
                s.Locations = opts.Locations;
                if (!s.StartLocId.HasValue && opts.Locations.Count > 0)
                {
                    s.StartLocId = opts.Locations[0].Id;
                }
            });
        }
    }

    private async Task BrowseAsync(int takeId, string? q, string status, int? catId, int targetPage, CancellationToken ct)
    {
        var apiStatus = status == "all" ? "" : status;
        var res = await _stockTakeClient.BrowseAsync(takeId, q, apiStatus, catId, "name", targetPage, BrowsePageSize, ct).ToResultAsync(ct);
        if (!_mounted || ct.IsCancellationRequested) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled())
            {
                SetState(s => s.Error = res.UserMessage());
            }
            return;
        }
        if (res.TryGetOk(out var list))
        {
            SetState(s =>
            {
                s.BrowsePage = targetPage;
                s.ListData = list;
            });
        }
    }

    private async Task OpenTakeAsync(int takeId)
    {
        SetState(s =>
        {
            s.ActiveTakeId = takeId;
            s.LoadingActive = true;
            s.SelectedProductId = null;
            s.PadQtyText = string.Empty;
            s.CategoryFilterId = null;
            s.BrowsePage = 1;
            s.ReviewMode = false;
            s.BlindMode = false;
            s.MoreActionsOpen = false;
            s.StatusFilter = "all";
            s.SearchText = string.Empty;
            s.MetaName = string.Empty;
            s.MetaNote = string.Empty;
            s.MetaDirty = false;
            s.SavingMeta = false;
            s.Error = null;
        });
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var pg = await _stockTakeClient.ReadAsync(takeId);
            var list = await _stockTakeClient.BrowseAsync(takeId, string.Empty, "", null, "name", 1, BrowsePageSize);
            return (Page: pg, List: list);
        });
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.LoadingActive = false;
                if (!res.IsCanceled()) s.Error = $"Unable to open stock take #{takeId}. {res.UserMessage()}";
            });
            return;
        }
        if (res.TryGetOk(out var data))
        {
            _activePageRef = data.Page;
            SetState(s =>
            {
                s.LoadingActive = false;
                s.ActivePage = data.Page;
                s.ListData = data.List;
                s.MetaName = data.Page.Name;
                s.MetaNote = data.Page.Note;
                s.MetaDirty = false;
            });
        }
        else
        {
            SetState(s => s.LoadingActive = false);
        }
    }

    private async Task StartNewTakeAsync()
    {
        if (State.Starting || State.StartLocId is not { } locId || locId <= 0) return;
        SetState(s =>
        {
            s.Starting = true;
            s.Error = null;
        });
        var res = await _stockTakeClient.StartAsync(new StockTakeStartInput
        {
            RequestId = Guid.NewGuid(),
            LocationId = locId,
            Name = State.StartName.Trim(),
            Note = State.StartNote.Trim()
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Starting = false;
                if (!res.IsCanceled()) s.Error = $"Unable to start stock take. {res.UserMessage()}";
            });
            return;
        }
        if (res.TryGetOk(out var takeId))
        {
            _essentials.HapticClick();
            SetState(s =>
            {
                s.StartName = string.Empty;
                s.StartNote = string.Empty;
            });
            if (_toaster is not null) await _toaster.SuccessAsync($"Started stock take #{takeId}");
            await OpenTakeAsync(takeId);
        }
        if (_mounted) SetState(s => s.Starting = false);
    }

    private async Task DebouncedBrowseAsync(int takeId, string q, string status, int? catId = null, int targetPage = 1)
    {
        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        _ = await ResultTaskExtensions.TryAsync(async () =>
        {
            if (!await RequestCancellation.DelayAsync(200, ct)) return;
            await BrowseAsync(takeId, q, status, catId ?? State.CategoryFilterId, targetPage, ct);
        }, ct);
        RequestCancellation.ReleaseOwned(_searchCts, cts);
    }

    private async Task SaveBatchCountsAsync(IReadOnlyList<StockTakeCount> counts, string toastLabel)
    {
        var activeTakeId = State.ActiveTakeId;
        var activePage = State.ActivePage;
        if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit || counts.Count == 0 || State.BusyAction) return;
        SetState(s =>
        {
            s.BusyAction = true;
            s.Error = null;
        });

        var res = await _stockTakeClient.UpsertCountsAsync(
            activeTakeId.Value,
            new StockTakeDeltaSave(null, counts, UpdateReason: false)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.BusyAction = false;
                if (!res.IsCanceled()) s.Error = $"Save failed. {res.UserMessage()}";
            });
            return;
        }

        if (!res.TryGetOk(out var updated) || updated is null)
        {
            SetState(s => s.BusyAction = false);
            return;
        }
        _activePageRef = updated;
        SetState(s => s.ActivePage = updated);
        await BrowseAsync(activeTakeId.Value, State.SearchText, State.StatusFilter, State.CategoryFilterId, State.BrowsePage, CancellationToken.None);
        if (!_mounted) return;
        SetState(s => s.BusyAction = false);

        // Best-effort draft sync (AOT-safe source-generated JSON)
        var takeId = activeTakeId.Value;
        var draftPayload = new StockTakeDraftPayload(updated.Revision, counts.Count);
        _ = Task.Run(() => ResultTaskExtensions.TryAsync(async () =>
        {
            var payload = JsonSerializer.Serialize(draftPayload, SessionJsonContext.Default.StockTakeDraftPayload);
            await _draftClient.SaveAsync($"stock-take:{takeId}", new EditorDraftInput(updated.Revision, payload, Guid.NewGuid()));
        }));

        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync(toastLabel);
    }

    private async Task SaveCountAsync(int productId, decimal? qty, string toastLabel)
    {
        var activePage = State.ActivePage;
        if (activePage is null) return;
        SetState(s => s.PadQtyText = qty.HasValue ? qty.Value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty);
        await SaveBatchCountsAsync([new StockTakeCount(productId, qty)], toastLabel);
    }

    private async Task<bool> SaveMetadataAsync()
    {
        var activeTakeId = State.ActiveTakeId;
        var activePage = _activePageRef ?? State.ActivePage;
        if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit || State.SavingMeta)
        {
            return false;
        }
        var nameSnapshot = State.MetaName;
        var noteSnapshot = State.MetaNote;
        SetState(s =>
        {
            s.SavingMeta = true;
            s.Error = null;
        });

        var res = await _stockTakeClient.UpsertCountsAsync(
            activeTakeId.Value,
            new StockTakeDeltaSave(
                null,
                [],
                UpdateReason: false,
                Name: nameSnapshot,
                Note: noteSnapshot,
                UpdateMetadata: true)).ToResultAsync();
        if (!_mounted) return false;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.SavingMeta = false;
                if (!res.IsCanceled()) s.Error = $"Unable to save details. {res.UserMessage()}";
            });
            return false;
        }
        if (res.TryGetOk(out var updated) && updated is not null)
        {
            _activePageRef = updated;
            SetState(s =>
            {
                s.SavingMeta = false;
                s.ActivePage = updated;
                if (s.MetaName == nameSnapshot && s.MetaNote == noteSnapshot)
                {
                    s.MetaName = updated.Name;
                    s.MetaNote = updated.Note;
                    s.MetaDirty = false;
                }
            });
            await LoadHistoryAsync();
            if (_mounted && _toaster is not null) await _toaster.SuccessAsync("Stock take details saved");
            return true;
        }
        SetState(s => s.SavingMeta = false);
        return false;
    }

    private async Task FlushDirtyCountsAsync()
    {
        var pageSnapshot = _activePageRef;
        var activeTakeId = State.ActiveTakeId;
        if (!activeTakeId.HasValue || pageSnapshot is null || !pageSnapshot.CanEdit || (_dirtyCounts.Count == 0 && !State.MetaDirty))
        {
            return;
        }

        var batch = _dirtyCounts.Values.ToArray();
        _dirtyCounts.Clear();
        var updateMeta = State.MetaDirty;
        var nameSnapshot = State.MetaName;
        var noteSnapshot = State.MetaNote;
        SetState(s => s.PendingDirtyCount = 0);

        var res = await _stockTakeClient.UpsertCountsAsync(
            activeTakeId.Value,
            new StockTakeDeltaSave(
                null,
                batch,
                UpdateReason: false,
                Name: updateMeta ? nameSnapshot : null,
                Note: updateMeta ? noteSnapshot : null,
                UpdateMetadata: updateMeta)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            // Re-queue failed dirty counts so user never loses scanned work
            foreach (var item in batch)
            {
                _dirtyCounts.TryAdd(item.ProductId, item);
            }
            SetState(s =>
            {
                s.PendingDirtyCount = _dirtyCounts.Count;
                if (!res.IsCanceled()) s.Error = $"Background save failed. {res.UserMessage()}";
            });
            return;
        }
        if (res.TryGetOk(out var updated) && updated is not null)
        {
            _activePageRef = updated;
            SetState(s =>
            {
                s.ActivePage = updated;
                if (updateMeta && s.MetaName == nameSnapshot && s.MetaNote == noteSnapshot)
                {
                    s.MetaName = updated.Name;
                    s.MetaNote = updated.Note;
                    s.MetaDirty = false;
                }
            });
        }
    }

    private void ScheduleDirtyFlush()
    {
        var cts = RequestCancellation.Replace(_flushCts, out var ct);
        _ = Task.Run(async () =>
        {
            var ok = await RequestCancellation.DelayAsync(2000, ct);
            RequestCancellation.ReleaseOwned(_flushCts, cts);
            if (ok && _mounted)
            {
                UiHelpers.OnMainThread(() =>
                {
                    if (_mounted) _ = FlushDirtyCountsAsync();
                });
            }
        });
    }

    private void QueueLocalCount(StockTakeLine item, decimal prevCount, decimal nextQty)
    {
        _dirtyCounts[item.ProductId] = new StockTakeCount(item.ProductId, nextQty)
        {
            Snapshot = item with { Counted = nextQty }
        };
        var pendingCount = _dirtyCounts.Count;

        // Immediately update local ActivePage & ListData so UI stays 100% responsive
        SetState(s =>
        {
            if (s.ActivePage is not null)
            {
                var updatedItems = s.ActivePage.Items
                    .Select(i => i.ProductId == item.ProductId
                        ? i with { Counted = nextQty, NeedsRecount = false, RecountReason = null }
                        : i)
                    .ToArray();
                var nextPage = s.ActivePage with { Items = updatedItems };
                s.ActivePage = nextPage;
                _activePageRef = nextPage;
            }
            if (s.ListData is not null)
            {
                var updatedRows = s.ListData.Rows
                    .Select(r => r.Item.ProductId == item.ProductId
                        ? r with { Item = r.Item with { Counted = nextQty, NeedsRecount = false, RecountReason = null } }
                        : r)
                    .ToArray();
                s.ListData = s.ListData with { Rows = updatedRows };
            }
            s.PendingDirtyCount = pendingCount;
            s.LastScanned = (item.ProductId, item.Name, prevCount, nextQty);
        });
        ScheduleDirtyFlush();
    }

    private async Task HandleScanPlusOneAsync(string? rawOverride = null)
    {
        var activeTakeId = State.ActiveTakeId;
        var activePage = State.ActivePage;
        if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit) return;
        var code = (rawOverride ?? State.SearchText).Trim();
        if (string.IsNullOrEmpty(code)) return;

        var match = State.ListData?.Rows.Select(r => r.Item).FirstOrDefault(i =>
            string.Equals(i.Barcode, code, StringComparison.OrdinalIgnoreCase))
            ?? activePage.Items.FirstOrDefault(i =>
                string.Equals(i.Barcode, code, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            var searchRes = await _stockTakeClient.SearchAsync(activeTakeId.Value, code).ToResultAsync();
            if (!_mounted) return;
            if (searchRes.IsFailure)
            {
                _sound.PlayError();
                if (!searchRes.IsCanceled()) SetState(s => s.Error = searchRes.UserMessage());
                return;
            }
            if (searchRes.TryGetOk(out var matches) && matches is not null)
            {
                match = matches.FirstOrDefault(i =>
                    string.Equals(i.Barcode, code, StringComparison.OrdinalIgnoreCase))
                    ?? (matches.Count == 1 ? matches[0] : null);
            }
        }

        if (match is null)
        {
            _sound.PlayError();
            SetState(s => s.Error = $"No item matched barcode '{code}'.");
            return;
        }

        _sound.PlaySuccess();
        _essentials.HapticClick();
        var prevQty = match.Counted ?? 0m;
        var nextQty = prevQty + 1m;
        SetState(s =>
        {
            s.SelectedProductId = match.ProductId;
            s.SearchText = string.Empty;
        });
        QueueLocalCount(match, prevQty, nextQty);
    }

    private async Task RefreshTakeAsync()
    {
        var activeTakeId = State.ActiveTakeId;
        if (!activeTakeId.HasValue || State.ActivePage is null || State.BusyAction) return;
        SetState(s =>
        {
            s.MoreActionsOpen = false;
            s.BusyAction = true;
            s.Error = null;
        });

        await FlushDirtyCountsAsync();
        if (!_mounted) return;
        var currentPage = _activePageRef ?? State.ActivePage;
        if (currentPage is null)
        {
            SetState(s => s.BusyAction = false);
            return;
        }

        var res = await _stockTakeClient.RefreshAsync(activeTakeId.Value, new StockTakeRefresh(currentPage.Revision)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.BusyAction = false;
                if (!res.IsCanceled()) s.Error = $"Sync failed. {res.UserMessage()}";
            });
            return;
        }
        StockTakePage? synced = null;
        if (res.TryGetOk(out var refreshed) && refreshed is not null)
        {
            synced = refreshed;
            _activePageRef = refreshed;
            SetState(s => s.ActivePage = refreshed);
        }
        await BrowseAsync(activeTakeId.Value, State.SearchText, State.StatusFilter, State.CategoryFilterId, State.BrowsePage, CancellationToken.None);
        if (!_mounted) return;
        SetState(s => s.BusyAction = false);
        if (_toaster is not null)
        {
            var parts = new List<string>();
            if (synced is not null)
            {
                if (synced.RolledForwardCount > 0) parts.Add($"{synced.RolledForwardCount} rolled forward");
                if (synced.AddedProductsCount > 0) parts.Add($"{synced.AddedProductsCount} new added");
                if (synced.NeedsRecountCount > 0) parts.Add($"{synced.NeedsRecountCount} need recount");
            }
            var msg = parts.Count > 0
                ? $"Live movements synced: {string.Join(" · ", parts)}"
                : "Live movements synced — all counts up to date";
            await _toaster.InfoAsync(msg);
        }
    }

    private async Task BulkFillUncountedAsync(bool asZero)
    {
        var activePage = State.ActivePage;
        var categoryFilterId = State.CategoryFilterId;
        if (activePage is null || !activePage.CanEdit || State.BusyAction) return;
        SetState(s => s.MoreActionsOpen = false);
        var targets = activePage.Items
            .Where(i => !i.Counted.HasValue && (!categoryFilterId.HasValue || i.CategoryId == categoryFilterId.Value))
            .ToList();
        if (targets.Count == 0)
        {
            if (_toaster is not null) await _toaster.InfoAsync(categoryFilterId.HasValue
                ? "All items in the selected category are already counted."
                : "All items are already counted.");
            return;
        }

        if (_dialogs is not null)
        {
            if (asZero)
            {
                var loss = targets.Sum(i => decimal.Round(i.Expected * i.UnitCost, 2, MidpointRounding.AwayFromZero));
                var lossText = CanViewCost ? $", creating an estimated shortage impact of {UiHelpers.Money(-loss, Currency)}" : "";
                var ok = await _dialogs.Confirm(
                    "Set remaining uncounted to 0?",
                    $"This will set {targets.Count} uncounted items to 0{lossText}.",
                    $"Set {targets.Count} to 0",
                    "Cancel");
                if (!ok) return;
            }
            else
            {
                var ok = await _dialogs.Confirm(
                    "Fill remaining uncounted as Expected?",
                    $"This will set {targets.Count} uncounted items to their current expected quantity (0 variance).",
                    $"Fill {targets.Count} items",
                    "Cancel");
                if (!ok) return;
            }
        }

        var batch = targets.Select(i =>
            new StockTakeCount(i.ProductId, asZero ? 0m : i.Expected) { Snapshot = i }).ToList();
        await SaveBatchCountsAsync(batch, asZero ? $"Set {targets.Count} items to 0" : $"Filled {targets.Count} items as Expected");
    }

    private bool IsAdmin =>
        _session.CurrentSession?.Roles.Contains(AppRoles.Admin, StringComparer.OrdinalIgnoreCase) == true;

    private async Task DeleteDraftByIdAsync(int id, bool returnToDirectory)
    {
        if (State.BusyAction || !IsAdmin) return;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                $"Delete Stock take #{id}?",
                "Unapplied counts will be permanently removed and inventory will not be changed.",
                "Delete",
                "Keep");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.BusyAction = true;
            s.MoreActionsOpen = false;
            s.Error = null;
        });
        var res = await _stockTakeClient.DiscardDraftAsync(id).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.BusyAction = false;
                if (!res.IsCanceled()) s.Error = $"Delete failed. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        if (returnToDirectory)
        {
            _activePageRef = null;
            SetState(s =>
            {
                s.ActiveTakeId = null;
                s.ActivePage = null;
                s.ListData = null;
                s.SelectedProductId = null;
                s.ReviewMode = false;
            });
        }
        await LoadHistoryAsync();
        if (_mounted) SetState(s => s.BusyAction = false);
        if (_toaster is not null) await _toaster.InfoAsync($"Stock take #{id} deleted");
    }

    private async Task ApplyTakeAsync()
    {
        var activeTakeId = State.ActiveTakeId;
        var activePage = State.ActivePage;
        var listData = State.ListData;
        var applyReason = State.ApplyReason;
        if (!activeTakeId.HasValue || activePage is null || !activePage.CanEdit || State.BusyAction) return;
        var counted = listData?.Counted ?? activePage.Items.Count(i => i.Counted.HasValue);
        var totalScoped = listData?.TotalScoped ?? activePage.Items.Count;
        var shortages = listData?.Shortages ?? activePage.Items.Count(i => i.Counted.HasValue && (i.Difference ?? 0m) < 0m);
        var extras = listData?.Extras ?? activePage.Items.Count(i => i.Counted.HasValue && (i.Difference ?? 0m) > 0m);
        var netVariance = activePage.Items.Sum(i => i.Value ?? 0m);
        var maxAbsUnitDiff = activePage.Items.Where(i => i.Difference.HasValue).Select(i => Math.Abs(i.Difference!.Value)).DefaultIfEmpty(0m).Max();
        var maxAbsValDiff = activePage.Items.Where(i => i.Value.HasValue).Select(i => Math.Abs(i.Value!.Value)).DefaultIfEmpty(0m).Max();
        var isLargeVariance = maxAbsUnitDiff >= 10m || maxAbsValDiff >= 5000m || Math.Abs(netVariance) >= 5000m;

        if (_dialogs is not null)
        {
            var varianceLine = CanViewCost ? $"\nNet Value Impact: {UiHelpers.Money(netVariance, Currency)}" : "";
            var guardrail = isLargeVariance
                ? $"\n\n⚠ LARGE VARIANCE DETECTED (≥10 units or ≥5,000 value). Double-check recount rows before posting!"
                : "";
            var msg = $"Reason: {(string.IsNullOrWhiteSpace(applyReason) ? "Stock take" : applyReason.Trim())}\nCounted: {counted} / {totalScoped}\nShortages: {shortages} · Extras: {extras}{varianceLine}{guardrail}\n\nApply adjustments to inventory?";
            var ok = await _dialogs.Confirm(isLargeVariance ? "⚠ Confirm Large-Variance Apply" : "Review & Apply Stock Take", msg, "Apply Stock Take", "Cancel");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.BusyAction = true;
            s.Error = null;
        });
        await FlushDirtyCountsAsync();
        if (!_mounted) return;
        var currentPage = _activePageRef ?? activePage;
        var res = await _stockTakeClient.ApplyAsync(
            activeTakeId.Value,
            new StockTakeApply(Guid.NewGuid(), currentPage.Revision, Confirmed: true)
            {
                Reason = string.IsNullOrWhiteSpace(applyReason) ? null : applyReason.Trim()
            }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            var errMsg = res.IsCanceled() ? null : $"Apply failed. {res.UserMessage()}";
            var reloadRes = await _stockTakeClient.ReadAsync(activeTakeId.Value).ToResultAsync();
            if (!_mounted) return;
            var switchToRecount = false;
            if (reloadRes.TryGetOk(out var latest) && latest is not null)
            {
                _activePageRef = latest;
                switchToRecount = latest.NeedsRecountCount > 0;
                SetState(s =>
                {
                    s.ActivePage = latest;
                    if (switchToRecount)
                    {
                        s.ReviewMode = false;
                        s.StatusFilter = "recount";
                    }
                });
            }
            await BrowseAsync(activeTakeId.Value, State.SearchText, switchToRecount ? "recount" : State.StatusFilter, State.CategoryFilterId, 1, CancellationToken.None);
            if (!_mounted) return;
            SetState(s =>
            {
                s.BusyAction = false;
                if (errMsg is not null) s.Error = errMsg;
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        _essentials.HapticLongPress();
        if (res.TryGetOk(out var applied) && applied is not null)
        {
            _activePageRef = applied;
            SetState(s =>
            {
                s.ActivePage = applied;
                s.ReviewMode = false;
            });
            await BrowseAsync(activeTakeId.Value, State.SearchText, State.StatusFilter, State.CategoryFilterId, State.BrowsePage, CancellationToken.None);
            if (_mounted) SetState(s => s.BusyAction = false);
            if (_toaster is not null) await _toaster.SuccessAsync($"Stock take #{applied.Id} applied");
        }
        else
        {
            SetState(s => s.BusyAction = false);
        }
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var canViewCost = CanViewCost;
        var canManageUsers = CanManageUsers;
        var pad = IsPhone ? 12 : 18;
        var isPhone = IsPhone;
        var activeTakeId = State.ActiveTakeId;
        var activePage = State.ActivePage;
        var listData = State.ListData;
        var loadingActive = State.LoadingActive;
        var busyAction = State.BusyAction;
        var blindMode = State.BlindMode;
        var moreActionsOpen = State.MoreActionsOpen;
        var inputMode = State.InputMode;
        var statusFilter = State.StatusFilter;
        var categoryFilterId = State.CategoryFilterId;
        var browsePage = State.BrowsePage;
        var reviewMode = State.ReviewMode;
        var searchText = State.SearchText;
        var selectedProductId = State.SelectedProductId;
        var padQtyText = State.PadQtyText;
        var addToCurrentMode = State.AddToCurrentMode;
        var applyReason = State.ApplyReason;
        var error = State.Error;

        // ────────────────────────────────────────────────────────────────
        // DIRECTORY VIEW (matching web Takes.razor)
        // ────────────────────────────────────────────────────────────────
        if (!activeTakeId.HasValue)
        {
            var activeDrafts = State.History.Where(r => !r.CompletedAt.HasValue).ToList();
            var completedRows = State.History.Where(r => r.CompletedAt.HasValue).ToList();
            var starting = State.Starting;
            var startLocId = State.StartLocId;

            VisualNode RenderDraftCard(StockTakeRow draft)
            {
                var pct = draft.Items > 0 ? Math.Min(100, (int)Math.Round(draft.Counted * 100.0 / draft.Items)) : 0;
                var varColor = draft.VarianceValue < 0m
                    ? BrandTheme.DangerSoftFg
                    : draft.VarianceValue > 0m
                        ? BrandTheme.SuccessSoftFg
                        : BrandTheme.TextMuted;
                var varText = !canViewCost
                    ? string.Empty
                    : draft.VarianceValue == 0m
                        ? "No variance"
                        : $"{(draft.VarianceValue > 0m ? "+" : "")}{UiHelpers.Money(draft.VarianceValue, currency)}";

                return UiHelpers.Card(
                    VStack(12,
                        Grid("Auto", "*,Auto",
                            VStack(3,
                                HStack(8,
                                    Label(string.IsNullOrWhiteSpace(draft.Name) ? $"Stock take #{draft.Id}" : draft.Name)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(14)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                        .VCenter(),
                                    Badge("In progress", BrandTheme.WarningSoftFg, BrandTheme.WarningSoft, 10, BrandTheme.WarningSoftBorder)
                                ),
                                Label(string.IsNullOrWhiteSpace(draft.Name)
                                    ? $"{draft.Location} · {draft.Date:dd MMM yyyy}"
                                    : $"#{draft.Id} · {draft.Location} · {draft.Date:dd MMM yyyy}")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11),
                                !string.IsNullOrWhiteSpace(draft.Note)
                                    ? Label(draft.Note)
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                        .MaxLines(2)
                                    : BoxView().WidthRequest(0).HeightRequest(0)
                            ).GridColumn(0),
                            Label(varText)
                                .TextColor(varColor)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(TextAlignment.End)
                                .VCenter()
                                .GridColumn(1)
                        ),

                        VStack(5,
                            Grid("Auto", "*,Auto",
                                Label($"{draft.Counted} of {draft.Items} items counted")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .GridColumn(0),
                                draft.Items > 0
                                    ? Label($"{pct}%")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .GridColumn(1)
                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1)
                            ),
                            new ShinyProgressBar()
                                .Value(pct)
                                .Minimum(0)
                                .Maximum(100)
                                .TrackHeight(7)
                                .CornerRadius(4)
                                .BarColor(BrandTheme.Primary)
                                .TrackColor(BrandTheme.SurfaceSubtle)
                        ),

                        Grid("Auto", "Auto,*,Auto",
                            IsAdmin
                                ? new ShinyButton()
                                    .Text("Delete")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .FontSize(12)
                                    .IsEnabled(!busyAction)
                                    .OnClicked(() => _ = DeleteDraftByIdAsync(draft.Id, returnToDirectory: false))
                                    .GridColumn(0)
                                : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                            BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1),
                            new ShinyButton()
                                .Text("Resume counting →")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .HeightRequest(34)
                                .FontSize(12)
                                .OnClicked(() => _ = OpenTakeAsync(draft.Id))
                                .GridColumn(2)
                        )
                    ),
                    padding: 16,
                    radius: BrandTheme.TileRadius,
                    border: BrandTheme.WarningSoftBorder);
            }

            VisualNode RenderDraftsGrid()
            {
                var cols = _tier == LayoutTier.Phone ? 1 : _tier == LayoutTier.Tablet ? 2 : 3;
                var rowCount = (activeDrafts.Count + cols - 1) / cols;
                var colDefs = string.Join(",", Enumerable.Repeat("*", cols));
                var rowDefs = string.Join(",", Enumerable.Repeat("Auto", rowCount));
                var nodes = new List<VisualNode>();
                for (var i = 0; i < activeDrafts.Count; i++)
                {
                    nodes.Add(RenderDraftCard(activeDrafts[i]).GridRow(i / cols).GridColumn(i % cols));
                }
                return Grid(rowDefs, colDefs, nodes.ToArray())
                    .ColumnSpacing(12)
                    .RowSpacing(12);
            }

            return Grid("Auto,Auto,Auto,*", "*",
                Grid("Auto", "*,Auto",
                    VStack(2,
                        Label("Stock Takes")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(18)
                            .FontAttributes(FontAttributes.Bold),
                        Label("Physical count sessions and inventory variance reconciliation.")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                    ).VCenter().GridColumn(0),
                    new ShinyButton()
                        .Text("Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .OnClicked(() => _ = LoadHistoryAsync())
                        .VCenter()
                        .GridColumn(1)
                )
                .GridRow(0),

                VStack(10,
                    error is not null ? UiHelpers.ErrorBanner(error) : null,

                    activeDrafts.Count > 0
                        ? VStack(8,
                            Grid("Auto", "Auto,*,Auto",
                                Label("Active drafts")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(14)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                Badge($"{activeDrafts.Count}", BrandTheme.WarningSoftFg, BrandTheme.WarningSoft, 10, BrandTheme.WarningSoftBorder)
                                    .Margin(8, 0, 0, 0)
                                    .HStart()
                                    .GridColumn(1),
                                !isPhone
                                    ? Label("Inventory changes only after you review & apply")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                        .VCenter()
                                        .GridColumn(2)
                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(2)
                            ),
                            ScrollView(RenderDraftsGrid()).MaximumHeightRequest(isPhone ? 180 : 210)
                        )
                        : null
                )
                .GridRow(1),

                // Compact Start a physical count card
                UiHelpers.Card(
                    VStack(12,
                        VStack(2,
                            Label("Start a physical count")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold),
                            Label("Count items one by one at the selected location. Any items you don't count stay marked as uncounted and remain unchanged.")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                                .LineBreakMode(LineBreakMode.WordWrap)
                        ),
                        isPhone
                            ? VStack(10,
                                new SearchablePicker<Lookup>()
                                    .Items(State.Locations)
                                    .IdSelector(l => l.Id)
                                    .LabelSelector(l => l.Name)
                                    .SelectedId(startLocId)
                                    .Placeholder("Select location…")
                                    .SearchPlaceholder("Filter locations…")
                                    .OnSelectedId(id => SetState(s => s.StartLocId = id)),
                                new ShinyTextEntry()
                                    .Placeholder("Optional name (e.g., Yearly Stock Take 2027)")
                                    .Text(State.StartName)
                                    .OnTextChanged((_, e) => SetState(s => s.StartName = e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40),
                                new ShinyTextEntry()
                                    .Placeholder("Optional note or scope (e.g., Aisles A–C)")
                                    .Text(State.StartNote)
                                    .OnTextChanged((_, e) => SetState(s => s.StartNote = e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40),
                                new ShinyButton()
                                    .Text(starting ? "Preparing count…" : "+ Start stock take")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(starting)
                                    .IsEnabled(startLocId.HasValue && startLocId.Value > 0 && !starting)
                                    .HeightRequest(40)
                                    .HFill()
                                    .OnClicked(StartNewTakeAsync)
                            )
                            : VStack(10,
                                Grid("Auto", "260,*,Auto",
                                    new SearchablePicker<Lookup>()
                                        .Items(State.Locations)
                                        .IdSelector(l => l.Id)
                                        .LabelSelector(l => l.Name)
                                        .SelectedId(startLocId)
                                        .Placeholder("Select location…")
                                        .SearchPlaceholder("Filter locations…")
                                        .OnSelectedId(id => SetState(s => s.StartLocId = id))
                                        .GridColumn(0),
                                    new ShinyTextEntry()
                                        .Placeholder("Optional name (e.g., Yearly Stock Take 2027)")
                                        .Text(State.StartName)
                                        .OnTextChanged((_, e) => SetState(s => s.StartName = e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .Margin(10, 0, 0, 0)
                                        .GridColumn(1),
                                    new ShinyButton()
                                        .Text(starting ? "Preparing count…" : "+ Start stock take")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(starting)
                                        .IsEnabled(startLocId.HasValue && startLocId.Value > 0 && !starting)
                                        .HeightRequest(40)
                                        .Margin(10, 0, 0, 0)
                                        .VCenter()
                                        .OnClicked(StartNewTakeAsync)
                                        .GridColumn(2)
                                ),
                                new ShinyTextEntry()
                                    .Placeholder("Optional note or scope (e.g., Aisles A–C)")
                                    .Text(State.StartNote)
                                    .OnTextChanged((_, e) => SetState(s => s.StartNote = e.NewTextValue ?? string.Empty))
                                    .HeightRequest(38)
                            )
                    ),
                    padding: 16,
                    radius: BrandTheme.TileRadius)
                .GridRow(2),

                // Stock take history (bounded '*' row — zero nested ScrollView)
                UiHelpers.Card(
                    Grid("Auto,*", "*",
                        Grid("Auto", "*,Auto",
                            Label(activeDrafts.Count > 0 ? "Completed stock takes" : "Stock take history")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label("Click any record to view its count sheet")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                                .GridColumn(1)
                        )
                        .GridRow(0),
                        new ShinyDataGrid<StockTakeRow>()
                            .ItemsSource(completedRows)
                            .Columns($"stock-takes:{_tier}:{currency}:{BrandTheme.IsDark}", () =>
                            [
                                new DataGridColumn { Title = "Reference", PropertyName = nameof(StockTakeRow.Id), Width = new GridLength(1.4, GridUnitType.Star), ValueGetter = x => { var r = (StockTakeRow)x; return string.IsNullOrWhiteSpace(r.Name) ? $"Stock take #{r.Id}" : $"{r.Name} (#{r.Id})"; } },
                                new DataGridColumn { Title = "Note", PropertyName = nameof(StockTakeRow.Note), Width = new GridLength(1.2, GridUnitType.Star), NullText = "—", ValueGetter = x => string.IsNullOrWhiteSpace(((StockTakeRow)x).Note) ? null : ((StockTakeRow)x).Note },
                                new DataGridColumn { Title = "Working date", PropertyName = nameof(StockTakeRow.Date), Width = new GridLength(0.95, GridUnitType.Star), ValueGetter = x => ((StockTakeRow)x).Date.ToString("dd MMM yyyy") },
                                new DataGridColumn { Title = "Location", PropertyName = nameof(StockTakeRow.Location), Width = new GridLength(1.3, GridUnitType.Star), ValueGetter = x => ((StockTakeRow)x).Location },
                                new DataGridColumn
                                {
                                    Title = "Status",
                                    PropertyName = nameof(StockTakeRow.CompletedAt),
                                    Width = new GridLength(0.85, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.Center,
                                    ValueGetter = _ => "Applied",
                                    CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.SuccessSoftFg, FontAttributes = FontAttributes.Bold }
                                },
                                new DataGridColumn { Title = "Counted items", PropertyName = "Progress", Width = new GridLength(0.95, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => $"{((StockTakeRow)x).Counted} / {((StockTakeRow)x).Items}" },
                                canViewCost
                                    ? new DataGridColumn
                                    {
                                        Title = "Net value change",
                                        PropertyName = nameof(StockTakeRow.VarianceValue),
                                        Width = new GridLength(1.2, GridUnitType.Star),
                                        Alignment = DataGridCellAlignment.End,
                                        ValueGetter = x => ((StockTakeRow)x).VarianceValue,
                                        TextFormatter = v => v is decimal d ? $"{(d > 0m ? "+" : "")}{UiHelpers.Money(d, currency)}" : "—",
                                        CellStyle = x =>
                                        {
                                            var val = ((StockTakeRow)x).VarianceValue;
                                            return val < 0m
                                                ? new DataGridCellStyle { TextColor = BrandTheme.DangerSoftFg, FontAttributes = FontAttributes.Bold }
                                                : val > 0m
                                                    ? new DataGridCellStyle { TextColor = BrandTheme.SuccessSoftFg, FontAttributes = FontAttributes.Bold }
                                                    : new DataGridCellStyle { TextColor = BrandTheme.TextSecondary };
                                        }
                                    }
                                    : new DataGridColumn { Title = "Shortages / Extras", PropertyName = nameof(StockTakeRow.VarianceValue), Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = _ => "—" }
                            ])
                            .SortMode(DataGridSortMode.Single)
                            .FilterMode(DataGridFilterMode.Menu)
                            .SelectionMode(DataGridSelectionMode.Single)
                            .Striped(true)
                            .Bordered(true)
                            .Dense(isPhone)
                            .IsLoading(State.LoadingHistory)
                            .EmptyText(activeDrafts.Count > 0 ? "No completed stock takes yet." : "No stock takes yet. Start your first physical count above.")
                            .OnItemSelected(row =>
                            {
                                if (row is not null) _ = OpenTakeAsync(row.Id);
                            })
                            .GridRow(1)
                    )
                    .RowSpacing(10),
                    padding: 16,
                    radius: BrandTheme.TileRadius)
                .GridRow(3)
            )
            .RowSpacing(12)
            .Padding(pad)
            .WithKey("take:directory");
        }

        // ────────────────────────────────────────────────────────────────
        // ACTIVE COUNT WORKSTATION (matching web StockTakeEditor.razor)
        // ────────────────────────────────────────────────────────────────
        var rows = listData?.Rows ?? [];
        var totalScoped = listData?.TotalScoped ?? activePage?.Items.Count ?? 0;
        var countedCount = listData?.Counted ?? activePage?.Items.Count(i => i.Counted.HasValue) ?? 0;
        var uncountedCount = listData?.Uncounted ?? activePage?.Items.Count(i => !i.Counted.HasValue) ?? 0;
        var shortagesCount = listData?.Shortages ?? activePage?.Items.Count(i => i.Counted.HasValue && (i.Difference ?? 0m) < 0m) ?? 0;
        var extrasCount = listData?.Extras ?? activePage?.Items.Count(i => i.Counted.HasValue && (i.Difference ?? 0m) > 0m) ?? 0;
        var matchedCount = listData?.Matched ?? activePage?.Items.Count(i => i.Counted.HasValue && i.Difference == 0m) ?? 0;
        var needsRecountCount = listData?.NeedsRecount ?? activePage?.NeedsRecountCount ?? activePage?.Items.Count(i => i.NeedsRecount) ?? 0;
        var netVariance = activePage?.Items.Sum(i => i.Value ?? 0m) ?? 0m;
        var isApplied = activePage?.CompletedAt.HasValue == true;
        var canEdit = activePage?.CanEdit == true && !isApplied;
        var showExpected = !blindMode || reviewMode || isApplied;
        var progressPct = totalScoped > 0 ? Math.Min(100, (int)Math.Round(countedCount * 100.0 / totalScoped)) : 0;

        var selectedRow = selectedProductId.HasValue
            ? rows.FirstOrDefault(r => r.Item.ProductId == selectedProductId.Value)
            : null;
        var selectedLine = selectedRow?.Item
            ?? (selectedProductId.HasValue ? activePage?.Items.FirstOrDefault(i => i.ProductId == selectedProductId.Value) : null);

        var statusOptions = blindMode
            ? (needsRecountCount > 0 ? [.. BlindStatusTabs, ("recount", "Needs Recount")] : BlindStatusTabs)
            : FullStatusTabs;
        var effectiveStatus = statusOptions.Any(s => s.Key == statusFilter) ? statusFilter : "all";

        string StatusTabLabel(string key, string baseLabel) => key switch
        {
            "all" => $"{baseLabel} ({totalScoped})",
            "uncounted" => $"{baseLabel} ({uncountedCount})",
            "counted" => $"{baseLabel} ({countedCount})",
            "differences" => $"{baseLabel} ({shortagesCount + extrasCount})",
            "matched" => $"{baseLabel} ({matchedCount})",
            "recount" => $"{baseLabel} ({needsRecountCount})",
            _ => baseLabel
        };

        VisualNode RenderStepBadge(string num, string text, bool active, bool done) =>
            HStack(6,
                Border(
                    Label(done ? "✓" : num)
                        .TextColor(done ? BrandTheme.SuccessSoftFg : active ? BrandTheme.OnPrimary : BrandTheme.TextMuted)
                        .FontSize(10)
                        .FontAttributes(FontAttributes.Bold)
                        .HCenter()
                        .VCenter()
                )
                .WidthRequest(20)
                .HeightRequest(20)
                .BackgroundColor(done ? BrandTheme.SuccessSoft : active ? BrandTheme.Primary : BrandTheme.SurfaceSubtle)
                .Stroke(Colors.Transparent)
                .StrokeThickness(0)
                .StrokeShape(RoundRectangle().CornerRadius(10)),
                Label(text)
                    .TextColor(active ? BrandTheme.PrimarySoftFg : done ? BrandTheme.TextPrimary : BrandTheme.TextMuted)
                    .FontSize(12)
                    .FontAttributes(active ? FontAttributes.Bold : FontAttributes.None)
                    .VCenter()
            );

        Border RenderHeaderStepperCard() =>
            UiHelpers.Card(
                VStack(12,
                    new ShinyFlexLayout([
                        HStack(8,
                            new ShinyButton()
                                .Text("← All Takes")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Text)
                                .HeightRequest(32)
                                .FontSize(12)
                                .OnClicked(() =>
                                {
                                    _activePageRef = null;
                                    SetState(s =>
                                    {
                                        s.ActiveTakeId = null;
                                        s.ActivePage = null;
                                        s.ListData = null;
                                        s.SelectedProductId = null;
                                        s.MoreActionsOpen = false;
                                        s.ReviewMode = false;
                                        s.MetaName = string.Empty;
                                        s.MetaNote = string.Empty;
                                        s.MetaDirty = false;
                                    });
                                    _ = LoadHistoryAsync();
                                }),
                            RenderStepBadge("1", "Count items", !reviewMode && !isApplied, reviewMode || isApplied),
                            Label("→").TextColor(BrandTheme.TextMuted).FontSize(12).VCenter(),
                            RenderStepBadge("2", isApplied ? "Applied" : "Review & apply", reviewMode && !isApplied, isApplied),
                            Label(activePage is null
                                ? $"· #{activeTakeId}"
                                : string.IsNullOrWhiteSpace(activePage.Name)
                                    ? $"· #{activeTakeId} · {activePage.Location} · {activePage.Date:dd MMM yyyy}"
                                    : $"· {activePage.Name} (#{activeTakeId}) · {activePage.Location} · {activePage.Date:dd MMM yyyy}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                                .VCenter(),
                            new PillView()
                                .Text(isApplied ? "APPLIED" : "DRAFT")
                                .Type(isApplied ? PillType.Success : PillType.Warning)
                                .FontSize(10)
                                .VCenter()
                        ),

                        !isApplied
                            ? HStack(6,
                                canEdit && !reviewMode
                                    ? UiHelpers.Chip(blindMode ? "Blind count: On" : "Blind count", blindMode, () => SetState(s => s.BlindMode = !s.BlindMode))
                                    : BoxView().WidthRequest(0).HeightRequest(0),
                                canEdit && !reviewMode
                                    ? new ShinyButton()
                                        .Text(moreActionsOpen ? "More actions ▴" : "More actions ▾")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(32)
                                        .FontSize(11)
                                        .OnClicked(() => SetState(s => s.MoreActionsOpen = !s.MoreActionsOpen))
                                    : BoxView().WidthRequest(0).HeightRequest(0),
                                IsAdmin
                                    ? new ShinyButton()
                                        .Text("Delete")
                                        .Type(ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(32)
                                        .FontSize(11)
                                        .IsEnabled(!busyAction)
                                        .OnClicked(() => _ = DeleteDraftByIdAsync(activeTakeId.Value, returnToDirectory: true))
                                    : BoxView().WidthRequest(0).HeightRequest(0),
                                canEdit && !reviewMode
                                    ? new ShinyButton()
                                        .Text($"Review & apply ({countedCount})")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .HeightRequest(32)
                                        .FontSize(11)
                                        .IsBusy(busyAction)
                                        .IsEnabled(!busyAction && countedCount > 0)
                                        .OnClicked(() => SetState(s =>
                                        {
                                            s.MoreActionsOpen = false;
                                            s.ReviewMode = true;
                                        }))
                                    : canEdit && reviewMode
                                        ? new ShinyButton()
                                            .Text("← Back to counting")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .HeightRequest(32)
                                            .FontSize(11)
                                            .IsEnabled(!busyAction)
                                            .OnClicked(() => SetState(s => s.ReviewMode = false))
                                        : BoxView().WidthRequest(0).HeightRequest(0)
                            )
                            : canManageUsers && activeTakeId.HasValue
                                ? new ShinyButton()
                                    .Text("Edit / Void Record")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(32)
                                    .FontSize(11)
                                    .OnClicked(() => SetState(s => s.ShowAdminEdit = true))
                                : BoxView().WidthRequest(0).HeightRequest(0)
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .JustifyContent(FlexJustify.SpaceBetween)
                    .AlignItems(FlexAlignItems.Center)
                    .RowSpacing(8)
                    .ColumnSpacing(12),

                    canEdit
                        ? (isPhone
                            ? VStack(6,
                                new ShinyTextEntry()
                                    .Placeholder("Stock take name (optional)")
                                    .Text(State.MetaName)
                                    .OnTextChanged((_, e) =>
                                    {
                                        var val = e.NewTextValue ?? string.Empty;
                                        SetState(s => { s.MetaName = val; s.MetaDirty = true; });
                                    })
                                    .HeightRequest(36),
                                new ShinyTextEntry()
                                    .Placeholder("Note or scope (optional)")
                                    .Text(State.MetaNote)
                                    .OnTextChanged((_, e) =>
                                    {
                                        var val = e.NewTextValue ?? string.Empty;
                                        SetState(s => { s.MetaNote = val; s.MetaDirty = true; });
                                    })
                                    .HeightRequest(36),
                                new ShinyButton()
                                    .Text(State.SavingMeta ? "Saving…" : "Save details")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(State.MetaDirty ? ButtonAppearance.Tonal : ButtonAppearance.Outlined)
                                    .HeightRequest(32)
                                    .FontSize(11)
                                    .IsBusy(State.SavingMeta)
                                    .IsEnabled(State.MetaDirty && !State.SavingMeta && !busyAction)
                                    .OnClicked(() => _ = SaveMetadataAsync())
                                    .HEnd()
                            )
                            : Grid("Auto", "*,1.4*,Auto",
                                new ShinyTextEntry()
                                    .Placeholder("Stock take name (optional)")
                                    .Text(State.MetaName)
                                    .OnTextChanged((_, e) =>
                                    {
                                        var val = e.NewTextValue ?? string.Empty;
                                        SetState(s => { s.MetaName = val; s.MetaDirty = true; });
                                    })
                                    .HeightRequest(36)
                                    .GridColumn(0),
                                new ShinyTextEntry()
                                    .Placeholder("Note or scope (optional)")
                                    .Text(State.MetaNote)
                                    .OnTextChanged((_, e) =>
                                    {
                                        var val = e.NewTextValue ?? string.Empty;
                                        SetState(s => { s.MetaNote = val; s.MetaDirty = true; });
                                    })
                                    .HeightRequest(36)
                                    .Margin(8, 0, 0, 0)
                                    .GridColumn(1),
                                new ShinyButton()
                                    .Text(State.SavingMeta ? "Saving…" : "Save details")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(State.MetaDirty ? ButtonAppearance.Tonal : ButtonAppearance.Outlined)
                                    .HeightRequest(36)
                                    .FontSize(11)
                                    .Margin(8, 0, 0, 0)
                                    .IsBusy(State.SavingMeta)
                                    .IsEnabled(State.MetaDirty && !State.SavingMeta && !busyAction)
                                    .OnClicked(() => _ = SaveMetadataAsync())
                                    .GridColumn(2)
                            ))
                        : !string.IsNullOrWhiteSpace(activePage?.Note)
                            ? Label($"Note: {activePage.Note}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.WordWrap)
                            : BoxView().WidthRequest(0).HeightRequest(0),

                    moreActionsOpen && canEdit && !reviewMode
                        ? Tile(
                            new ShinyFlexLayout([
                                new ShinyButton()
                                    .Text("Sync Live Movements")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .FontSize(11)
                                    .IsEnabled(!busyAction)
                                    .OnClicked(RefreshTakeAsync),
                                new ShinyButton()
                                    .Text("Fill remaining uncounted as Expected")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .FontSize(11)
                                    .IsEnabled(!busyAction && uncountedCount > 0)
                                    .OnClicked(() => BulkFillUncountedAsync(asZero: false)),
                                new ShinyButton()
                                    .Text("Set remaining uncounted to 0")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .FontSize(11)
                                    .IsEnabled(!busyAction && uncountedCount > 0)
                                    .OnClicked(() => BulkFillUncountedAsync(asZero: true))
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(8)
                            .RowSpacing(6),
                            padding: 10)
                        : BoxView().WidthRequest(0).HeightRequest(0),

                    VStack(6,
                        new ShinyFlexLayout([
                            HStack(6,
                                Label($"{countedCount} / {totalScoped} counted")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold),
                                Label($"({progressPct}%)")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11),
                                uncountedCount > 0 && !isApplied
                                    ? Label($"· Uncounted: {uncountedCount}")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                    : BoxView().WidthRequest(0).HeightRequest(0)
                            ),
                            showExpected
                                ? HStack(10,
                                    Label($"✓ Matched: {matchedCount}")
                                        .TextColor(BrandTheme.SuccessSoftFg)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label($"Shortages: {shortagesCount}")
                                        .TextColor(BrandTheme.DangerSoftFg)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label($"Extras: {extrasCount}")
                                        .TextColor(BrandTheme.SuccessSoftFg)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold),
                                    canViewCost
                                        ? Label($"Net: {(netVariance > 0m ? "+" : "")}{UiHelpers.Money(netVariance, currency)}")
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(11)
                                            .FontAttributes(FontAttributes.Bold)
                                        : null
                                )
                                : Label("Blind count active — expected stock & variances hidden until Review")
                                    .TextColor(BrandTheme.SkySoftFg)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .JustifyContent(FlexJustify.SpaceBetween)
                        .RowSpacing(4)
                        .ColumnSpacing(12),
                        new ShinyProgressBar()
                            .Value(progressPct)
                            .Minimum(0)
                            .Maximum(100)
                            .TrackHeight(7)
                            .CornerRadius(4)
                            .BarColor(isApplied || progressPct == 100 ? BrandTheme.Success : BrandTheme.Primary)
                            .TrackColor(BrandTheme.SurfaceSubtle)
                    )
                ),
                padding: 14,
                radius: BrandTheme.TileRadius);

        IReadOnlyList<DataGridColumn> BuildWorkstationColumns()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Product",
                    PropertyName = nameof(StockTakeLine.Name),
                    Width = new GridLength(2.0, GridUnitType.Star),
                    ValueGetter = x => ((StockTakeListRow)x).Item.Name
                },
                new()
                {
                    Title = "Barcode",
                    PropertyName = nameof(StockTakeLine.Barcode),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((StockTakeListRow)x).Item.Barcode
                }
            };

            if (!blindMode)
            {
                cols.Add(new()
                {
                    Title = "Expected",
                    PropertyName = nameof(StockTakeLine.Expected),
                    Width = new GridLength(0.85, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((StockTakeListRow)x).Item.Expected,
                    TextFormatter = v => v is decimal d ? $"{d:0.###}" : "—"
                });
            }

            cols.Add(new()
            {
                Title = "Counted",
                PropertyName = nameof(StockTakeLine.Counted),
                Width = new GridLength(0.85, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                NullText = "—",
                ValueGetter = x => ((StockTakeListRow)x).Item.Counted,
                TextFormatter = v => v is decimal d ? $"{d:0.###}" : "—",
                CellStyle = x => x is StockTakeListRow r && r.Item.Counted.HasValue
                    ? new DataGridCellStyle { TextColor = BrandTheme.PrimarySoftFg, FontAttributes = FontAttributes.Bold }
                    : null
            });

            cols.Add(new()
            {
                Title = "Live / Status",
                PropertyName = nameof(StockTakeLine.NeedsRecount),
                Width = new GridLength(1.2, GridUnitType.Star),
                Alignment = DataGridCellAlignment.Start,
                ValueGetter = x =>
                {
                    var item = ((StockTakeListRow)x).Item;
                    if (item.NeedsRecount) return "Needs Recount";
                    if (item.PostCountDelta != 0m && item.BaselineCounted.HasValue && item.Counted.HasValue)
                    {
                        return $"Orig {item.BaselineCounted.Value:0.###} · {item.PostCountDelta:+0.###;-0.###;0} live";
                    }
                    return item.Counted.HasValue ? "Counted" : "Uncounted";
                },
                CellStyle = x => x is StockTakeListRow r
                    ? r.Item.NeedsRecount
                        ? new DataGridCellStyle { TextColor = BrandTheme.WarningSoftFg, FontAttributes = FontAttributes.Bold }
                        : r.Item.PostCountDelta != 0m && r.Item.Counted.HasValue
                            ? new DataGridCellStyle { TextColor = BrandTheme.SkySoftFg, FontAttributes = FontAttributes.Bold }
                            : new DataGridCellStyle { TextColor = BrandTheme.TextMuted }
                    : null
            });

            if (!blindMode)
            {
                cols.Add(new()
                {
                    Title = "Diff",
                    PropertyName = nameof(StockTakeLine.Difference),
                    Width = new GridLength(0.8, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x => ((StockTakeListRow)x).Item.Difference,
                    TextFormatter = v => v is decimal d ? $"{d:+0.###;-0.###;0}" : "—",
                    CellStyle = x => x is StockTakeListRow r && r.Item.Difference.HasValue
                        ? new DataGridCellStyle
                        {
                            TextColor = r.Item.Difference < 0m ? BrandTheme.DangerSoftFg : r.Item.Difference > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextSecondary,
                            FontAttributes = FontAttributes.Bold
                        }
                        : null
                });
                if (canViewCost)
                {
                    cols.Add(new()
                    {
                        Title = "Value Impact",
                        PropertyName = "ValueImpact",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        NullText = "—",
                        ValueGetter = x => ((StockTakeListRow)x).Item.Value,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                }
            }

            return cols;
        }

        IReadOnlyList<DataGridSummaryRow> BuildSummaryRows()
        {
            if (blindMode || !canViewCost) return [];
            var row = new DataGridSummaryRow { Scope = DataGridSummaryScope.Grid };
            row.Cells.Add(new DataGridSummaryCell { Column = nameof(StockTakeLine.Name), Text = "Total Impact", Bold = true });
            row.Cells.Add(new DataGridSummaryCell
            {
                Column = "ValueImpact",
                Aggregate = DataGridAggregateType.Sum,
                StringFormat = "N2",
                Bold = true,
                Alignment = DataGridCellAlignment.End
            });
            return [row];
        }

        VisualNode RenderCountPad()
        {
            if (selectedLine is null) return BoxView().WidthRequest(0).HeightRequest(0);
            var currentVal = ParseNullableDecimal(padQtyText) ?? 0m;

            return UiHelpers.Card(
                ScrollView(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label(selectedLine.Name)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(14)
                                    .FontAttributes(FontAttributes.Bold)
                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                Label($"{selectedLine.Barcode ?? "No barcode"} · {selectedLine.Unit}")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                            ).GridColumn(0),
                            Button("×", () => SetState(s =>
                            {
                                s.SelectedProductId = null;
                                s.PadQtyText = string.Empty;
                            }))
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .TextColor(BrandTheme.TextSecondary)
                            .WidthRequest(30)
                            .HeightRequest(30)
                            .CornerRadius(7)
                            .Padding(0)
                            .GridColumn(1)
                        ),

                        !blindMode
                            ? UiHelpers.InfoRow("Expected", $"{selectedLine.Expected:0.###} {selectedLine.Unit}")
                            : Badge("Blind Count Active", BrandTheme.SkySoftFg, BrandTheme.SkySoft, 10, BrandTheme.SkySoftBorder).HStart(),

                        selectedLine.PostCountDelta != 0m && selectedLine.BaselineCounted.HasValue && selectedLine.Counted.HasValue
                            ? Badge(
                                $"Orig {selectedLine.BaselineCounted.Value:0.###} · {selectedLine.PostCountDelta:+0.###;-0.###;0} live → {selectedLine.Counted.Value:0.###}",
                                BrandTheme.SkySoftFg, BrandTheme.SkySoft, 10, BrandTheme.SkySoftBorder).HStart()
                            : BoxView().WidthRequest(0).HeightRequest(0),

                        selectedLine.NeedsRecount
                            ? VStack(4,
                                Badge("Needs Recount", BrandTheme.WarningSoftFg, BrandTheme.WarningSoft, 10, BrandTheme.WarningSoftBorder).HStart(),
                                !string.IsNullOrWhiteSpace(selectedLine.RecountReason)
                                    ? Label(selectedLine.RecountReason)
                                        .TextColor(BrandTheme.WarningSoftFg)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.WordWrap)
                                    : BoxView().WidthRequest(0).HeightRequest(0)
                            )
                            : BoxView().WidthRequest(0).HeightRequest(0),

                        !blindMode && selectedLine.Difference.HasValue
                            ? UiHelpers.InfoRow(
                                "Difference",
                                $"{selectedLine.Difference.Value:+0.###;-0.###;0}",
                                selectedLine.Difference.Value < 0m ? BrandTheme.DangerSoftFg : selectedLine.Difference.Value > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextSecondary)
                            : BoxView().WidthRequest(0).HeightRequest(0),

                        Grid("Auto", "Auto,*,Auto",
                            StepperBtn("−", () => SetState(s => s.PadQtyText = Math.Max(0m, currentVal - 1m).ToString("0.###", CultureInfo.InvariantCulture)))
                                .GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder("Counted qty")
                                .Text(padQtyText)
                                .OnTextChanged((_, e) => SetState(s => s.PadQtyText = e.NewTextValue ?? string.Empty))
                                .HeightRequest(42)
                                .GridColumn(1),
                            StepperBtn("+", () => SetState(s => s.PadQtyText = (currentVal + 1m).ToString("0.###", CultureInfo.InvariantCulture)))
                                .GridColumn(2)
                        ).ColumnSpacing(8),

                        canEdit
                            ? VStack(8,
                                new ShinyFlexLayout([
                                    !blindMode
                                        ? new ShinyButton()
                                            .Text($"= Expected ({selectedLine.Expected:0.###})")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Tonal)
                                            .HeightRequest(34)
                                            .FontSize(11)
                                            .IsEnabled(!busyAction)
                                            .OnClicked(() => SaveCountAsync(selectedLine.ProductId, selectedLine.Expected, $"{selectedLine.Name} matched expected"))
                                        : BoxView().WidthRequest(0).HeightRequest(0),
                                    new ShinyButton()
                                        .Text("Mark 0")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .FontSize(11)
                                        .IsEnabled(!busyAction)
                                        .OnClicked(() => SaveCountAsync(selectedLine.ProductId, 0m, $"{selectedLine.Name} marked 0")),
                                    new ShinyButton()
                                        .Text("Clear")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .FontSize(11)
                                        .IsEnabled(!busyAction)
                                        .OnClicked(() => SaveCountAsync(selectedLine.ProductId, null, $"{selectedLine.Name} cleared"))
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(6)
                                .RowSpacing(6),
                                new ShinyFlexLayout([
                                    UiHelpers.Chip(addToCurrentMode ? "+ Add to current ON" : "+ Add to current", addToCurrentMode, () => SetState(s => s.AddToCurrentMode = !s.AddToCurrentMode))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                                new ShinyButton()
                                    .Text(busyAction ? "Saving…" : (addToCurrentMode ? "Add to Count" : "Save Count"))
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(busyAction)
                                    .IsEnabled(!busyAction)
                                    .HeightRequest(42)
                                    .HFill()
                                    .OnClicked(() =>
                                    {
                                        var entered = ParseNullableDecimal(State.PadQtyText);
                                        var targetQty = State.AddToCurrentMode && entered.HasValue
                                            ? (selectedLine.Counted ?? 0m) + entered.Value
                                            : entered;
                                        var msg = State.AddToCurrentMode && entered.HasValue
                                            ? $"Added {entered.Value:0.###} to {selectedLine.Name} (now {targetQty:0.###})"
                                            : $"Saved {selectedLine.Name}";
                                        return SaveCountAsync(selectedLine.ProductId, targetQty, msg);
                                    })
                            )
                            : Label("This stock take is applied and read-only.")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                    )
                ),
                padding: 14,
                radius: BrandTheme.TileRadius);
        }

        if (State.ShowAdminEdit && activeTakeId.HasValue)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("stock-take")
                    .RecordId(activeTakeId.Value)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.ShowAdminEdit = false))
                    .OnChanged(_result => _ = LoadHistoryAsync())
            ).Padding(pad).WithKey($"stocktake:admin-edit:{activeTakeId.Value}");
        }

        // STEP 2: REVIEW DISCREPANCIES VIEW
        if (reviewMode && activePage is not null)
        {
            var discrepancies = activePage.Items
                .Where(i => i.Counted.HasValue && (i.Difference ?? 0m) != 0m)
                .OrderBy(i => i.Value ?? 0m)
                .ToList();

            IReadOnlyList<DataGridColumn> BuildReviewCols()
            {
                List<DataGridColumn> cols =
                [
                    new() { Title = "Product", PropertyName = nameof(StockTakeLine.Name), Width = new GridLength(2.0, GridUnitType.Star), ValueGetter = x => ((StockTakeLine)x).Name },
                    new() { Title = "Expected", PropertyName = nameof(StockTakeLine.Expected), Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockTakeLine)x).Expected, TextFormatter = v => v is decimal d ? $"{d:0.###}" : "—" },
                    new() { Title = "Counted", PropertyName = nameof(StockTakeLine.Counted), Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockTakeLine)x).Counted, TextFormatter = v => v is decimal d ? $"{d:0.###}" : "—" },
                    new()
                    {
                        Title = "Diff",
                        PropertyName = nameof(StockTakeLine.Difference),
                        Width = new GridLength(0.85, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockTakeLine)x).Difference,
                        TextFormatter = v => v is decimal d ? $"{d:+0.###;-0.###;0}" : "—",
                        CellStyle = x => x is StockTakeLine l
                            ? new DataGridCellStyle { TextColor = (l.Difference ?? 0m) < 0m ? BrandTheme.DangerSoftFg : BrandTheme.SuccessSoftFg, FontAttributes = FontAttributes.Bold }
                            : null
                    }
                ];
                if (canViewCost)
                {
                    cols.Add(new()
                    {
                        Title = "Impact",
                        PropertyName = nameof(StockTakeLine.Value),
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockTakeLine)x).Value,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                }
                return cols;
            }

            return Grid("Auto,Auto,*", "*",
                RenderHeaderStepperCard().Margin(0, 0, 0, 10).GridRow(0),

                error is not null
                    ? UiHelpers.ErrorBanner(error).Margin(0, 0, 0, 10).GridRow(1)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

                UiHelpers.Card(
                    Grid("Auto,Auto,*,Auto", "*",
                        VStack(2,
                            Label("Review & apply adjustments")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
                                .FontAttributes(FontAttributes.Bold),
                            Label("Only counted items with a difference will adjust stock. Uncounted items remain unchanged.")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                        ).Margin(0, 0, 0, 10).GridRow(0),

                        Grid("Auto", isPhone ? "*,*" : "*,*,*,*,*",
                            Tile(VStack(1,
                                Label("COUNTED").TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                Label($"{countedCount}").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold)
                            ), padding: 8).GridColumn(0),
                            Tile(VStack(1,
                                Label("UNCOUNTED").TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                Label($"{uncountedCount}").TextColor(BrandTheme.TextSecondary).FontSize(15).FontAttributes(FontAttributes.Bold)
                            ), padding: 8).GridColumn(1),
                            !isPhone
                                ? Tile(VStack(1,
                                    Label("SHORTAGES").TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                    Label($"{shortagesCount}").TextColor(BrandTheme.DangerSoftFg).FontSize(15).FontAttributes(FontAttributes.Bold)
                                ), padding: 8).GridColumn(2)
                                : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                            !isPhone
                                ? Tile(VStack(1,
                                    Label("EXTRAS").TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                    Label($"{extrasCount}").TextColor(BrandTheme.SuccessSoftFg).FontSize(15).FontAttributes(FontAttributes.Bold)
                                ), padding: 8).GridColumn(3)
                                : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                            !isPhone && canViewCost
                                ? Tile(VStack(1,
                                    Label("NET").TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                    Label($"{(netVariance > 0m ? "+" : "")}{UiHelpers.Money(netVariance, currency)}")
                                        .TextColor(netVariance < 0m ? BrandTheme.DangerSoftFg : netVariance > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextPrimary)
                                        .FontSize(15).FontAttributes(FontAttributes.Bold)
                                ), padding: 8).GridColumn(4)
                                : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0)
                        ).ColumnSpacing(8).Margin(0, 0, 0, 10).GridRow(1),

                        new ShinyDataGrid<StockTakeLine>()
                            .ItemsSource(discrepancies)
                            .Columns($"st-review:{_tier}:{currency}:{BrandTheme.IsDark}", BuildReviewCols)
                            .SortMode(DataGridSortMode.Single)
                            .FilterMode(DataGridFilterMode.Menu)
                            .SelectionMode(DataGridSelectionMode.None)
                            .Striped(true)
                            .Bordered(true)
                            .Dense(isPhone)
                            .EmptyText("No discrepancies found — all counted items match expected stock!")
                            .GridRow(2),

                        VStack(8,
                            new ShinyFlexLayout([
                                Label("Apply Reason:").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold).VCenter(),
                                ..ReasonPresets.Select(preset => UiHelpers.Chip(preset, applyReason == preset, () => SetState(s => s.ApplyReason = preset)))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                            new ShinyTextEntry()
                                .Placeholder("Enter stock take reason…")
                                .Text(applyReason)
                                .OnTextChanged((_, e) => SetState(s => s.ApplyReason = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            HStack(8,
                                new ShinyButton()
                                    .Text("← Back to counting")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(40)
                                    .OnClicked(() => SetState(s => s.ReviewMode = false)),
                                new ShinyButton()
                                    .Text(busyAction ? "Applying…" : "Confirm & Apply Stock Take")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(busyAction)
                                    .IsEnabled(!busyAction)
                                    .HeightRequest(40)
                                    .OnClicked(ApplyTakeAsync)
                            ).HEnd()
                        )
                        .Margin(0, 10, 0, 0)
                        .GridRow(3)
                    ),
                    padding: 14)
                    .GridRow(2)
            )
            .Padding(pad)
            .WithKey($"take:review:{activeTakeId}");
        }

        // STEP 1: COUNTING
        var totalBrowsePages = listData is null ? 1 : Math.Max(1, (int)Math.Ceiling(listData.Count / (double)Math.Max(1, listData.PageSize)));

        VisualNode RenderTakeGrid() =>
            new ShinyDataGrid<StockTakeListRow>()
                .ItemsSource(rows)
                .Columns($"st-work:{_tier}:{blindMode}:{currency}:{BrandTheme.IsDark}", BuildWorkstationColumns)
                .SummaryRows(BuildSummaryRows)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(isPhone)
                .IsLoading(loadingActive)
                .EmptyText("No items match this filter")
                .OnItemSelected(row =>
                {
                    if (row is not null)
                    {
                        SetState(s =>
                        {
                            s.SelectedProductId = row.Item.ProductId;
                            s.PadQtyText = row.Item.Counted.HasValue ? row.Item.Counted.Value.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;
                        });
                    }
                });

        Grid RenderPaginationBar() =>
            Grid("Auto", "Auto,*,Auto",
                new ShinyButton()
                    .Text("Prev")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .IsEnabled(browsePage > 1 && !loadingActive)
                    .HeightRequest(32)
                    .OnClicked(() =>
                    {
                        if (activeTakeId.HasValue)
                        {
                            _ = BrowseAsync(activeTakeId.Value, State.SearchText, effectiveStatus, State.CategoryFilterId, Math.Max(1, browsePage - 1), CancellationToken.None);
                        }
                    })
                    .GridColumn(0),
                Label($"Page {browsePage} of {totalBrowsePages} · {listData?.Count ?? 0} matching")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(11)
                    .HorizontalTextAlignment(TextAlignment.Center)
                    .VCenter()
                    .GridColumn(1),
                new ShinyButton()
                    .Text("Next")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .IsEnabled(browsePage < totalBrowsePages && !loadingActive)
                    .HeightRequest(32)
                    .OnClicked(() =>
                    {
                        if (activeTakeId.HasValue)
                        {
                            _ = BrowseAsync(activeTakeId.Value, State.SearchText, effectiveStatus, State.CategoryFilterId, Math.Min(totalBrowsePages, browsePage + 1), CancellationToken.None);
                        }
                    })
                    .GridColumn(2)
            );

        return Grid("Auto,Auto,Auto,*", "*",
            RenderHeaderStepperCard().Margin(0, 0, 0, 10).GridRow(0),

            VStack(6,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                needsRecountCount > 0 && !isApplied
                    ? Border(
                        Grid("Auto", "*,Auto",
                            Label($"{needsRecountCount} {(needsRecountCount == 1 ? "item needs" : "items need")} recounting due to post-count adjustments or conflicts.")
                                .TextColor(BrandTheme.WarningSoftFg)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.WordWrap)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Needs Recount")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(28)
                                .FontSize(11)
                                .OnClicked(() =>
                                {
                                    SetState(s => s.StatusFilter = "recount");
                                    if (activeTakeId.HasValue)
                                    {
                                        _ = BrowseAsync(activeTakeId.Value, State.SearchText, "recount", State.CategoryFilterId, 1, CancellationToken.None);
                                    }
                                })
                                .GridColumn(1)
                        ).ColumnSpacing(8).Padding(10, 6)
                    )
                    .BackgroundColor(BrandTheme.WarningSoft)
                    .Stroke(BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : null
            ).Margin(0, 0, 0, (error is not null || (needsRecountCount > 0 && !isApplied)) ? 8 : 0).GridRow(1),

            // Filter tabs + category + search/scan bar
            UiHelpers.Card(
                VStack(8,
                    new ShinyFlexLayout([
                        ..statusOptions.Select(t =>
                            UiHelpers.Chip(StatusTabLabel(t.Key, t.Label), effectiveStatus == t.Key, () =>
                            {
                                SetState(s => s.StatusFilter = t.Key);
                                if (activeTakeId.HasValue)
                                {
                                    _ = DebouncedBrowseAsync(activeTakeId.Value, State.SearchText, t.Key, State.CategoryFilterId, 1);
                                }
                            }))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                    isPhone
                        ? VStack(8,
                            new SearchablePicker<Lookup>()
                                .Items(listData?.Categories ?? [])
                                .IdSelector(c => c.Id)
                                .LabelSelector(c => c.Name)
                                .SelectedId(categoryFilterId)
                                .AllLabel("All Categories")
                                .AllowClear()
                                .SearchPlaceholder("Filter category…")
                                .OnSelectedId(id =>
                                {
                                    SetState(s => s.CategoryFilterId = id);
                                    if (activeTakeId.HasValue)
                                    {
                                        _ = BrowseAsync(activeTakeId.Value, State.SearchText, effectiveStatus, id, 1, CancellationToken.None);
                                    }
                                }),
                            Grid("Auto", "*,Auto,Auto",
                                new ShinyTextEntry()
                                    .Placeholder(inputMode == "scan" ? "Scan barcode for +1 (Enter)…" : "Search name or barcode…")
                                    .Text(searchText)
                                    .OnCompleted(() =>
                                    {
                                        if (State.InputMode == "scan") _ = HandleScanPlusOneAsync();
                                    })
                                    .OnTextChanged((_, e) =>
                                    {
                                        var val = e.NewTextValue ?? string.Empty;
                                        SetState(s => s.SearchText = val);
                                        if (activeTakeId.HasValue && State.InputMode == "type")
                                        {
                                            _ = DebouncedBrowseAsync(activeTakeId.Value, val, effectiveStatus, State.CategoryFilterId, 1);
                                        }
                                    })
                                    .HeightRequest(38)
                                    .GridColumn(0),
                                new ShinyButton()
                                    .Text("Scan")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(38)
                                    .Margin(6, 0, 0, 0)
                                    .OnClicked(() => SetState(s => s.ShowCameraScanner = true))
                                    .GridColumn(1),
                                inputMode == "scan"
                                    ? new ShinyButton()
                                        .Text("+1")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(38)
                                        .Margin(6, 0, 0, 0)
                                        .OnClicked(() => _ = HandleScanPlusOneAsync())
                                        .GridColumn(2)
                                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(2)
                            ),
                            new ButtonGroup(
                            [
                                new ShinyButton().Text("Scan +1").HeightRequest(32),
                                new ShinyButton().Text("Search & Type").HeightRequest(32)
                            ])
                            .SelectionMode(ButtonGroupSelectionMode.Single)
                            .SelectedIndex(inputMode == "scan" ? 0 : 1)
                            .OnSelectionChanged((_, e) => SetState(s => s.InputMode = e.SelectedIndex == 0 ? "scan" : "type"))
                            .HStart()
                        )
                        : Grid("Auto", "210,*,Auto,Auto,Auto",
                            new SearchablePicker<Lookup>()
                                .Items(listData?.Categories ?? [])
                                .IdSelector(c => c.Id)
                                .LabelSelector(c => c.Name)
                                .SelectedId(categoryFilterId)
                                .AllLabel("All Categories")
                                .AllowClear()
                                .SearchPlaceholder("Filter category…")
                                .OnSelectedId(id =>
                                {
                                    SetState(s => s.CategoryFilterId = id);
                                    if (activeTakeId.HasValue)
                                    {
                                        _ = BrowseAsync(activeTakeId.Value, State.SearchText, effectiveStatus, id, 1, CancellationToken.None);
                                    }
                                })
                                .GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder(inputMode == "scan" ? "Scan barcode for +1 (Enter)…" : "Search name, barcode, or #ID…")
                                .Text(searchText)
                                .OnCompleted(() =>
                                {
                                    if (State.InputMode == "scan") _ = HandleScanPlusOneAsync();
                                })
                                .OnTextChanged((_, e) =>
                                {
                                    var val = e.NewTextValue ?? string.Empty;
                                    SetState(s => s.SearchText = val);
                                    if (activeTakeId.HasValue && State.InputMode == "type")
                                    {
                                        _ = DebouncedBrowseAsync(activeTakeId.Value, val, effectiveStatus, State.CategoryFilterId, 1);
                                    }
                                })
                                .HeightRequest(38)
                                .VCenter()
                                .GridColumn(1),
                            new ShinyButton()
                                .Text("Scan")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(38)
                                .OnClicked(() => SetState(s => s.ShowCameraScanner = true))
                                .VCenter()
                                .GridColumn(2),
                            inputMode == "scan"
                                ? new ShinyButton()
                                    .Text("Scan +1")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(38)
                                    .OnClicked(() => _ = HandleScanPlusOneAsync())
                                    .VCenter()
                                    .GridColumn(3)
                                : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(3),
                            new ButtonGroup(
                            [
                                new ShinyButton().Text("Scan +1").HeightRequest(32),
                                new ShinyButton().Text("Search & Type").HeightRequest(32)
                            ])
                            .SelectionMode(ButtonGroupSelectionMode.Single)
                            .SelectedIndex(inputMode == "scan" ? 0 : 1)
                            .OnSelectionChanged((_, e) => SetState(s => s.InputMode = e.SelectedIndex == 0 ? "scan" : "type"))
                            .VCenter()
                            .GridColumn(4)
                        ).ColumnSpacing(10),
                    State.LastScanned is { } last
                        ? Border(
                            Grid("Auto", "*,Auto",
                                HStack(8,
                                    Label($"Last Scanned: {last.Name} → {last.Count:0.###}")
                                        .TextColor(BrandTheme.SuccessSoftFg)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                        .VCenter(),
                                    State.PendingDirtyCount > 0
                                        ? new PillView().Text($"Syncing {State.PendingDirtyCount}…").Type(PillType.Info).FontSize(9).VCenter()
                                        : new PillView().Text("Synced").Type(PillType.Success).FontSize(9).VCenter()
                                ).GridColumn(0),
                                HStack(6,
                                    new ShinyButton().Text("Undo").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(28)
                                        .OnClicked(() =>
                                        {
                                            var it = State.ActivePage?.Items.FirstOrDefault(i => i.ProductId == last.ProductId);
                                            if (it is not null) QueueLocalCount(it, last.Count, last.PreviousCount);
                                            SetState(s => s.LastScanned = null);
                                        }),
                                    new ShinyButton().Text("+1").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).HeightRequest(28)
                                        .OnClicked(() =>
                                        {
                                            var it = State.ActivePage?.Items.FirstOrDefault(i => i.ProductId == last.ProductId);
                                            if (it is not null) QueueLocalCount(it, last.Count, last.Count + 1m);
                                        }),
                                    new ShinyButton().Text("-1").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(28)
                                        .OnClicked(() =>
                                        {
                                            var it = State.ActivePage?.Items.FirstOrDefault(i => i.ProductId == last.ProductId);
                                            if (it is not null) QueueLocalCount(it, last.Count, Math.Max(0m, last.Count - 1m));
                                        })
                                ).GridColumn(1)
                            ).Padding(10, 6)
                        )
                        .BackgroundColor(BrandTheme.SuccessSoft)
                        .Stroke(BrandTheme.SuccessSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null
                ),
                padding: 12,
                radius: BrandTheme.TileRadius)
                .Margin(0, 0, 0, 10)
                .GridRow(2),

            // Full-width counting grid; Count Pad ONLY when a row is selected
            (isPhone
                ? (VisualNode)Grid("*,Auto,Auto", "*",
                    RenderTakeGrid().GridRow(0),
                    RenderPaginationBar().Margin(0, 6, 0, 0).GridRow(1),
                    selectedLine is not null
                        ? Grid(RenderCountPad()).Margin(0, 8, 0, 0).GridRow(2)
                        : BoxView().WidthRequest(0).HeightRequest(0).GridRow(2)
                )
                : selectedLine is not null
                    ? Grid("*", "*,320",
                        Grid("*,Auto", "*",
                            RenderTakeGrid().GridRow(0),
                            RenderPaginationBar().Margin(0, 6, 0, 0).GridRow(1)
                        ).GridColumn(0),
                        RenderCountPad().GridColumn(1)
                    ).ColumnSpacing(12)
                    : Grid("*,Auto", "*",
                        RenderTakeGrid().GridRow(0),
                        RenderPaginationBar().Margin(0, 6, 0, 0).GridRow(1)
                    ))
                .GridRow(3),

            State.ShowCameraScanner
                ? new BarcodeScannerModal()
                    .Title("Scan Stock Take Item (+1)")
                    .ContinuousDefault(true)
                    .OnScanned(code => _ = HandleScanPlusOneAsync(code))
                    .OnClose(() => SetState(s => s.ShowCameraScanner = false))
                    .GridRowSpan(4)
                    .WithKey("take:scanner")
                : null
        )
        .Padding(pad)
        .WithKey($"take:active:{activeTakeId}");
    }
}
