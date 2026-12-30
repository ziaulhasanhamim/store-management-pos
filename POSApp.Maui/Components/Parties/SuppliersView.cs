using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components;

public sealed class SuppliersView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public SuppliersView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var supplierClient = Component.Services.GetRequiredService<ISupplierDirectoryClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var navState = Component.Services.GetRequiredService<AppNavigationState>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var (suppliers, setSuppliers) = UseState<PagedResult<SupplierRow>?>(cache.Get<PagedResult<SupplierRow>>("more:suppliers"));
        var (pageNum, setPageNum) = UseState(1);
        var (selected, setSelected) = UseState<SupplierDetail?>(null);
        var (ledgerParty, setLedgerParty) = UseState<(int Id, string Name)?>(null);
        var (showArchived, setShowArchived) = UseState(false);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (showAdd, setShowAdd) = UseState(false);
        var (newName, setNewName) = UseState(string.Empty);
        var (newPhone, setNewPhone) = UseState(string.Empty);
        var (newBalance, setNewBalance) = UseState("0");

        var (editingSupplier, setEditingSupplier) = UseState<SupplierRow?>(null);
        var (editName, setEditName) = UseState(string.Empty);
        var (editPhone, setEditPhone) = UseState(string.Empty);

        var searchRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadAsync(int? overridePage = null)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            var targetPage = overridePage ?? pageNum;
            SafeSet(() => { setLoading(true); setError(null); });
            try
            {
                var q = string.IsNullOrWhiteSpace(searchRef.Current) ? null : searchRef.Current.Trim();
                var res = await supplierClient.GetSuppliersAsync(q, archived: showArchived, page: targetPage, pageSize: 30, ct: CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                if (q is null && !showArchived && targetPage == 1) cache.Set("more:suppliers", res);
                SafeSet(() => setSuppliers(res));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        async Task InspectAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            try
            {
                var detail = await supplierClient.GetSupplierAsync(id, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested) SafeSet(() => setSelected(detail));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            finally
            {
                RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync(pageNum);
        }, [pageNum, showArchived]);

        async Task AddSupplierAsync()
        {
            if (saving) return;
            var name = newName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SafeSet(() => setError("Enter a supplier name."));
                return;
            }
            if (!decimal.TryParse(newBalance, NumberStyles.Any, CultureInfo.InvariantCulture, out var opening)) opening = 0m;
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                await receivingClient.AddSupplierAsync(new SupplierInput(name, string.IsNullOrWhiteSpace(newPhone) ? null : newPhone.Trim(), opening));
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Supplier \"{name}\" added.");
                SafeSet(() =>
                {
                    setNewName(string.Empty);
                    setNewPhone(string.Empty);
                    setNewBalance("0");
                    setShowAdd(false);
                });
                await LoadAsync(1);
                SafeSet(() => setPageNum(1));
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        async Task SaveEditAsync()
        {
            if (saving || editingSupplier is null) return;
            var name = editName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SafeSet(() => setError("Supplier name cannot be empty."));
                return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                var updated = await supplierClient.UpdateSupplierAsync(
                    editingSupplier.Id,
                    new PartyUpdateInput(name, string.IsNullOrWhiteSpace(editPhone) ? null : editPhone.Trim()),
                    CancellationToken.None);
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Updated \"{updated.Name}\".");
                SafeSet(() => setEditingSupplier(null));
                await LoadAsync();
                await InspectAsync(updated.Id);
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        async Task ToggleArchiveAsync(SupplierRow row)
        {
            var action = row.IsArchived ? "restore" : "archive";
            var label = row.IsArchived ? "Restore" : "Archive";
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm($"{label} Supplier", $"{label} \"{row.Name}\"?", label, "Cancel");
                if (!ok) return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                await supplierClient.SetArchiveAsync(row.Id, action, CancellationToken.None);
                essentials.HapticLongPress();
                if (toaster is not null) await toaster.SuccessAsync($"{label}: {row.Name}");
                SafeSet(() => { setSelected(null); setEditingSupplier(null); });
                await LoadAsync();
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        if (ledgerParty is { } lp)
        {
            return new PartyLedgerView()
                .Tier(_tier)
                .Party(isSupplier: true, lp.Id, lp.Name)
                .OnClose(() => setLedgerParty(null));
        }

        IReadOnlyList<DataGridColumn> BuildColumns() =>
        [
            new()
            {
                Title = "Supplier",
                PropertyName = nameof(SupplierRow.Name),
                Width = new GridLength(1.9, GridUnitType.Star),
                ValueGetter = x => ((SupplierRow)x).Name
            },
            new()
            {
                Title = "Phone",
                PropertyName = nameof(SupplierRow.Phone),
                Width = new GridLength(1.1, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((SupplierRow)x).Phone
            },
            new()
            {
                Title = "Stock Value",
                PropertyName = nameof(SupplierRow.StockValue),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((SupplierRow)x).StockValue,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Payable",
                PropertyName = nameof(SupplierRow.Balance),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((SupplierRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is SupplierRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Warning : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        var pInfo = suppliers?.Pagination;

        return Grid("Auto,Auto,Auto,Auto,*,Auto", "*",
            // Row 0: Header
            Grid("Auto", "*,Auto,Auto",
                Label("Supplier Directory")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(16)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(0),
                UiHelpers.Chip(showArchived ? "Showing Archived" : "Show Archived", showArchived, () =>
                {
                    setShowArchived(!showArchived);
                    setSelected(null);
                    setPageNum(1);
                })
                .Margin(0, 0, 8, 0)
                .VCenter()
                .GridColumn(1),
                new ShinyButton()
                    .Text(showAdd ? "Cancel" : "+ Add Supplier")
                    .Type(ButtonType.Primary)
                    .Appearance(showAdd ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                    .HeightRequest(34)
                    .OnClicked(() => setShowAdd(!showAdd))
                    .GridColumn(2)
            ).GridRow(0),

            // Row 1: Error + Add form
            VStack(8,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                showAdd
                    ? UiHelpers.Card(
                        VStack(8,
                            Label("New Supplier").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                                new ShinyTextEntry().Placeholder("Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                new ShinyTextEntry().Placeholder("Phone").Text(newPhone).OnTextChanged((_, e) => setNewPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                                new ShinyTextEntry().Placeholder("Opening due").Text(newBalance).OnTextChanged((_, e) => setNewBalance(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                            ).ColumnSpacing(8).RowSpacing(8),
                            new ShinyButton()
                                .Text(saving ? "Saving…" : "Save Supplier")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(38)
                                .HStart()
                                .OnClicked(AddSupplierAsync)
                        ),
                        padding: 12)
                    : null
            ).GridRow(1),

            // Row 2: Search bar
            Grid("Auto", "*,Auto",
                new ShinyTextEntry()
                    .Placeholder("Search supplier name or phone…")
                    .Text(searchRef.Current)
                    .OnTextChanged((_, e) => searchRef.Current = e.NewTextValue ?? string.Empty)
                    .HeightRequest(42)
                    .GridColumn(0),
                new ShinyButton()
                    .Text("Search")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .IsBusy(loading)
                    .HeightRequest(42)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(() =>
                    {
                        setPageNum(1);
                        _ = LoadAsync(1);
                    })
                    .GridColumn(1)
            ).GridRow(2),

            // Row 3: Selected supplier card / inline editor
            selected is not null
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label(selected.Supplier.Name).TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Label($"{selected.Supplier.Phone ?? "No phone"} · Payable {UiHelpers.Money(selected.Supplier.Balance, currency)} · {selected.Entries.Count} entries")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                            ).GridColumn(0),
                            new ShinyButton()
                                .Text("Close")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(32)
                                .OnClicked(() => { setSelected(null); setEditingSupplier(null); })
                                .GridColumn(1)
                        ),

                        editingSupplier?.Id == selected.Supplier.Id
                            ? VStack(8,
                                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                                    new ShinyTextEntry().Placeholder("Name *").Text(editName).OnTextChanged((_, e) => setEditName(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridRow(0).GridColumn(0),
                                    new ShinyTextEntry().Placeholder("Phone").Text(editPhone).OnTextChanged((_, e) => setEditPhone(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                                ).ColumnSpacing(8).RowSpacing(8),
                                new ShinyFlexLayout([
                                    new ShinyButton().Text(saving ? "Saving…" : "Save Changes").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(saving).HeightRequest(34).OnClicked(SaveEditAsync),
                                    new ShinyButton().Text("Cancel").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).OnClicked(() => setEditingSupplier(null))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                            )
                            : new ShinyFlexLayout([
                                new ShinyButton()
                                    .Text("Record Payment")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .HeightRequest(34)
                                    .OnClicked(() =>
                                    {
                                        navState.PendingMoneyTab = "payments";
                                        navState.NavigateTo("money");
                                    }),
                                new ShinyButton()
                                    .Text("Full Ledger")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(() => setLedgerParty((selected.Supplier.Id, selected.Supplier.Name))),
                                new ShinyButton()
                                    .Text("Edit")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(() =>
                                    {
                                        setEditingSupplier(selected.Supplier);
                                        setEditName(selected.Supplier.Name);
                                        setEditPhone(selected.Supplier.Phone ?? string.Empty);
                                    }),
                                new ShinyButton()
                                    .Text(selected.Supplier.IsArchived ? "Restore" : "Archive")
                                    .Type(selected.Supplier.IsArchived ? ButtonType.Primary : ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .IsEnabled(!saving)
                                    .OnClicked(() => ToggleArchiveAsync(selected.Supplier)),
                                !string.IsNullOrWhiteSpace(selected.Supplier.Phone)
                                    ? new ShinyButton()
                                        .Text("Copy Phone")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            await essentials.CopyTextAsync(selected.Supplier.Phone!);
                                            if (toaster is not null) await toaster.InfoAsync($"Copied {selected.Supplier.Phone}");
                                        })
                                    : null,
                                !string.IsNullOrWhiteSpace(selected.Supplier.Phone)
                                    ? new ShinyButton()
                                        .Text("Call")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            if (!essentials.DialPhone(selected.Supplier.Phone!))
                                            {
                                                await essentials.CopyTextAsync(selected.Supplier.Phone!);
                                                if (toaster is not null) await toaster.InfoAsync("Dialer unavailable — phone copied");
                                            }
                                        })
                                    : null
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                        selected.Entries.Count > 0
                            ? HScrollView(
                                HStack(8,
                                    selected.Entries.Take(6).Select(h =>
                                        Border(
                                            VStack(1,
                                                Label(h.Type).TextColor(BrandTheme.TextPrimary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                Label(UiHelpers.Money(h.Amount, currency))
                                                    .TextColor(h.Amount >= 0 ? BrandTheme.Danger : BrandTheme.Success)
                                                    .FontSize(11)
                                                    .FontAttributes(FontAttributes.Bold),
                                                Label(h.At.ToLocalTime().ToString("MMM d")).TextColor(BrandTheme.TextMuted).FontSize(10)
                                            ).Padding(10, 6)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                )
                            )
                            : null
                    ),
                    padding: 14).GridRow(3)
                : BoxView().HeightRequest(0).GridRow(3),

            // Row 4: DataGrid
            new ShinyDataGrid<SupplierRow>()
                .ItemsSource(suppliers?.Items ?? [])
                .Columns($"suppliers:{showArchived}:{currency}:{BrandTheme.IsDark}", BuildColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No suppliers found")
                .OnItemSelected(row =>
                {
                    if (row is not null) _ = InspectAsync(row.Id);
                })
                .GridRow(4),

            // Row 5: Pagination
            pInfo is not null && pInfo.Pages > 1
                ? HStack(8,
                    new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum > 1).OnClicked(() => setPageNum(Math.Max(1, pageNum - 1))),
                    Label($"Page {pInfo.Number} of {pInfo.Pages} ({pInfo.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                    new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum < pInfo.Pages).OnClicked(() => setPageNum(pageNum + 1))
                ).HCenter().GridRow(5)
                : BoxView().HeightRequest(0).GridRow(5)
        )
        .RowSpacing(10);
    }
}
