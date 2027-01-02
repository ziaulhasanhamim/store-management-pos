using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;

namespace POSApp.Client.Components;

public partial class StockTakeEditor
{
    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    [Parameter]
    public string? DraftOwner { get; set; }

    private readonly SemaphoreSlim SaveGate = new(1, 1);
    private readonly string SessionId = Guid.NewGuid().ToString("N");
    private readonly HashSet<int> DirtyProductIds = [];
    private bool ReasonDirty;
    private bool MetadataDirty;
    private long ChangeVersion;
    private long SavedVersion;
    private long BackupVersion;
    private CancellationTokenSource? SaveCancellation;
    private IJSObjectReference? DraftModule;
    private StockTakeLocalDraft? Recovery;
    private bool Connected;
    private bool RecoveryReady;
    private bool ServerRecoveryReady;
    private bool Disposed;
    private bool Saving;
    private string? StorageWarning;
    private bool CountsDirty => DirtyProductIds.Count > 0 || ReasonDirty || MetadataDirty || ChangeVersion != SavedVersion || HasInvalid;
    private bool Unsaved => CountsDirty;
    private string DraftKey => $"pos:stock-take:{DraftOwner}:{Data.Id}";
    private string DraftVersion => $"{SessionId}:{BackupVersion}";
    private string SaveStatus => Saving ? "Saving…" : HasInvalid ? "Fix invalid counts"
        : CountsDirty ? Error is null ? "Unsaved changes…" : "Save failed · retry" : "All changes saved";

    private async Task InitializeRecoveryAsync()
    {
        Connected = true;
        if (!Data.CanEdit || string.IsNullOrEmpty(DraftOwner))
        {
            RecoveryReady = true;
            await RenderAsync();
            return;
        }
        try
        {
            DraftModule = await JS.InvokeAsync<IJSObjectReference>("import", "./js/stock-take-draft.js");
            await RestoreFiltersAsync();
            var draft = await DraftModule.InvokeAsync<StockTakeLocalDraft?>("read", DraftKey);
            if (draft is null)
            {
                return;
            }
            if (MatchesSaved(draft))
            {
                await DraftModule.InvokeVoidAsync("clear", DraftKey, draft.Version);
            }
            else if (draft.Revision == Data.Revision)
            {
                await RestoreDraftAsync(draft);
            }
            else
            {
                Recovery = draft;
            }
        }
        catch (JSException)
        {
            StorageWarning = "Browser recovery is unavailable. Wait for “All changes saved” before leaving.";
        }
        finally
        {
            RecoveryReady = true;
            if (!Disposed && !string.IsNullOrWhiteSpace(ProductSearch))
            {
                await ProductSearchChanged();
            }
            await RenderAsync();
        }
    }

    private bool MatchesSaved(StockTakeLocalDraft draft) => draft.Reason.Trim() == Data.Reason
        && draft.Name.Trim() == Data.Name
        && draft.Note.Trim() == Data.Note
        && draft.Rows.Count == Data.Items.Count
        && draft.Rows.All(row => row.Valid && Data.Items.Any(item => item.ProductId == row.Item.ProductId
            && item.Counted == row.Count));

    private async Task RestoreDraftAsync(StockTakeLocalDraft draft)
    {
        TakeName = draft.Name;
        TakeNote = draft.Note;
        Reason = draft.Reason;
        ReasonDirty = Reason.Trim() != Data.Reason;
        MetadataDirty = TakeName.Trim() != Data.Name || TakeNote.Trim() != Data.Note;
        DirtyProductIds.Clear();
        Rows = draft.Rows.Select(saved =>
        {
            var server = Data.Items.FirstOrDefault(item => item.ProductId == saved.Item.ProductId);
            if (server is null || server.Counted != saved.Count)
            {
                DirtyProductIds.Add(saved.Item.ProductId);
            }
            return new CountRow
            {
                Item = server ?? saved.Item,
                Count = saved.Count,
                Text = saved.Text,
                Valid = saved.Valid
            };
        }).ToList();
        if (ListData is not null)
        {
            SetList(ListData);
        }
        Recovery = null;
        Notice = "Recovered your unsaved draft. Check any invalid quantities before continuing.";
        await ChangedAsync(immediate: true);
    }

    private Task RestoreRecoveryAsync() => Recovery is not null ? RestoreDraftAsync(Recovery) : Task.CompletedTask;

    private async Task DiscardRecoveryAsync()
    {
        if (Recovery is not null && DraftModule is not null)
        {
            try
            {
                await DraftModule.InvokeVoidAsync("clear", DraftKey, Recovery.Version);
            }
            catch (JSException)
            {
                StorageWarning = "Unable to clear browser recovery. The server version has been kept.";
            }
        }
        Recovery = null;
    }

    private StockTakeLocalDraft ServerRecoveryState => new(DraftVersion, Data.Revision, Reason,
        Rows.Select(row => new StockTakeLocalRow(row.Item, row.Text, row.Count, row.Valid)).ToArray())
    {
        Name = TakeName,
        Note = TakeNote
    };

    private async Task RestoreServerRecoveryAsync(StockTakeLocalDraft draft)
    {
        if (draft.Reason is null || draft.Rows is null
            || draft.Rows.Any(row => row is null || row.Item is null))
        {
            throw new InvalidOperationException("This saved count draft is incompatible. Your copy has been kept.");
        }
        if (draft.Revision != Data.Revision && !MatchesSaved(draft))
        {
            Recovery = draft;
            return;
        }
        await RestoreDraftAsync(draft);
    }

    private async Task UseSavedCountsAsync()
    {
        SaveCancellation?.Cancel();
        await SaveGate.WaitAsync();
        try
        {
            DirtyProductIds.Clear();
            ReasonDirty = false;
            MetadataDirty = false;
            Load(await Takes.ReadAsync(Data.Id));
            Recovery = null;
            SavedVersion = ChangeVersion;
            await BackupAsync();
            await LoadListAsync();
        }
        finally
        {
            SaveGate.Release();
        }
    }

    private async Task BackupAsync()
    {
        if (DraftModule is null)
        {
            return;
        }
        try
        {
            await DraftModule.InvokeVoidAsync("save", DraftKey, new StockTakeLocalDraft(DraftVersion, Data.Revision,
                Reason, Rows.Select(row => new StockTakeLocalRow(row.Item, row.Text, row.Count, row.Valid)).ToArray())
            {
                Name = TakeName,
                Note = TakeNote
            });
        }
        catch (JSException)
        {
            StorageWarning = "Browser recovery is unavailable. Wait for “All changes saved” before leaving.";
        }
    }

    private async Task ChangedAsync(bool immediate = false)
    {
        ChangeVersion++;
        BackupVersion++;
        SaveCancellation?.Cancel();
        SaveCancellation?.Dispose();
        SaveCancellation = new CancellationTokenSource();
        var token = SaveCancellation.Token;
        await BackupAsync();
        if (HasInvalid || Recovery is not null)
        {
            return;
        }
        try
        {
            if (!immediate)
            {
                await Task.Delay(450, token);
            }
            if (!token.IsCancellationRequested)
            {
                await PersistCountsAsync();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> PersistCountsAsync(bool force = false)
    {
        await SaveGate.WaitAsync();
        try
        {
            if (HasInvalid || Recovery is not null)
            {
                return false;
            }
            if (!force && !CountsDirty)
            {
                return true;
            }
            var dirtyIds = DirtyProductIds.ToArray();
            var updateReason = ReasonDirty;
            var reasonSnapshot = Reason;
            var updateMetadata = MetadataDirty;
            var nameSnapshot = TakeName;
            var noteSnapshot = TakeNote;
            if (dirtyIds.Length == 0 && !updateReason && !updateMetadata)
            {
                SavedVersion = ChangeVersion;
                if (DraftModule is not null)
                {
                    try
                    {
                        await DraftModule.InvokeVoidAsync("clear", DraftKey, DraftVersion);
                    }
                    catch (JSException)
                    {
                    }
                }
                return true;
            }
            Saving = true;
            await RenderAsync();
            var version = ChangeVersion;
            var backupVersion = DraftVersion;
            var counts = dirtyIds
                .Select(productId =>
                {
                    var row = Rows.FirstOrDefault(r => r.Item.ProductId == productId);
                    return new StockTakeCount(productId, row?.Count);
                })
                .ToArray();
            var sentMap = counts.ToDictionary(c => c.ProductId, c => c.Quantity);
            var saved = await Takes.UpsertCountsAsync(
                Data.Id,
                new StockTakeDeltaSave(
                    updateReason ? reasonSnapshot : null,
                    counts,
                    updateReason,
                    updateMetadata ? nameSnapshot : null,
                    updateMetadata ? noteSnapshot : null,
                    updateMetadata));
            Data = saved;

            foreach (var (productId, sentQty) in sentMap)
            {
                var currentRow = Rows.FirstOrDefault(r => r.Item.ProductId == productId);
                if ((currentRow?.Count) == sentQty)
                {
                    DirtyProductIds.Remove(productId);
                }
            }
            if (updateReason && Reason == reasonSnapshot)
            {
                ReasonDirty = false;
            }
            if (updateMetadata && TakeName == nameSnapshot && TakeNote == noteSnapshot)
            {
                MetadataDirty = false;
            }
            if (!MetadataDirty)
            {
                TakeName = saved.Name;
                TakeNote = saved.Note;
            }

            var existingByProduct = Rows.ToDictionary(r => r.Item.ProductId);
            foreach (var item in saved.Items)
            {
                if (existingByProduct.TryGetValue(item.ProductId, out var row))
                {
                    if (!DirtyProductIds.Contains(item.ProductId) && EditingId != item.ProductId)
                    {
                        row.Item = item;
                        row.Count = item.Counted;
                        row.Text = item.Counted?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        row.Valid = true;
                    }
                    else
                    {
                        row.Item = item;
                    }
                }
                else
                {
                    Rows.Add(new CountRow
                    {
                        Item = item,
                        Count = item.Counted,
                        Text = item.Counted?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? ""
                    });
                }
            }
            SearchResults = SearchResults.Select(result => Rows.FirstOrDefault(row => row.Item.ProductId == result.Item.ProductId)
                ?? result).ToList();
            if (DirtyProductIds.Count == 0 && !ReasonDirty && !MetadataDirty)
            {
                SavedVersion = version;
            }
            Error = null;
            if (DirtyProductIds.Count == 0 && !ReasonDirty && !MetadataDirty && version == ChangeVersion && backupVersion == DraftVersion)
            {
                if (DraftModule is not null)
                {
                    try
                    {
                        await DraftModule.InvokeVoidAsync("clear", DraftKey, backupVersion);
                    }
                    catch (JSException)
                    {
                        StorageWarning = "Changes are saved, but browser recovery could not be cleared.";
                    }
                }
            }
            else
            {
                await BackupAsync();
            }
            if (!CountsDirty && EditingId is null && !Review && !IsApplied)
            {
                await LoadListAsync();
            }
            return true;
        }
        catch (Exception exception)
        {
            Error = exception is InventoryRequestException or ValidationException
                ? exception.Message : "Unable to save changes. Your draft is kept; use Save draft to retry.";
            return false;
        }
        finally
        {
            Saving = false;
            SaveGate.Release();
            await RenderAsync();
        }
    }

    private Task RenderAsync() => Connected && !Disposed ? InvokeAsync(StateHasChanged) : Task.CompletedTask;

    private async Task BeforeNavigationAsync(LocationChangingContext context)
    {
        if (Unsaved && !await PersistCountsAsync())
        {
            context.PreventNavigation();
        }
    }
}
