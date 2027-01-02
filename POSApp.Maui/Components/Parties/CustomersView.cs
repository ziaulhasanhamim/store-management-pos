using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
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

public sealed partial class CustomersView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICustomerDirectoryClient _customerClient;
    [Inject] ISalesClient _salesClient;
    [Inject] AppNavigationState _navState;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] WhatsAppShareService _whatsApp;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;

    public CustomersView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;
        var compact = _tier == LayoutTier.Phone;

        var (directory, setDirectory) = UseState<CustomerDirectory?>(_cache.Get<CustomerDirectory>("more:customers"));
        var (pageNum, setPageNum) = UseState(1);
        var (showArchived, setShowArchived) = UseState(false);
        var (sortKey, setSortKey) = UseState("id");
        var (sortDesc, setSortDesc) = UseState(false);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (selected, setSelected) = UseState<CustomerAccount?>(null);
        var (ledgerParty, setLedgerParty) = UseState<(int Id, string Name)?>(null);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (showAdd, setShowAdd) = UseState(false);
        var (newName, setNewName) = UseState(string.Empty);
        var (newPhone, setNewPhone) = UseState(string.Empty);
        var (newBalance, setNewBalance) = UseState("0");

        var (editingCustomer, setEditingCustomer) = UseState<CustomerRow?>(null);
        var (editName, setEditName) = UseState(string.Empty);
        var (editPhone, setEditPhone) = UseState(string.Empty);
        var (editAddress, setEditAddress) = UseState(string.Empty);

        var searchRef = UseRef(string.Empty);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);

        SortOption[] sortOptions =
        [
            new("id", "ID"),
            new("name", "Name"),
            new("phone", "Phone"),
            new("balance", "Balance"),
            new("due", "Due", DefaultDescending: true)
        ];

        string EffectiveSort(string key, bool desc) => desc ? $"{key}-desc" : key;

        async Task LoadAsync(int? overridePage = null, string? overrideSort = null, string? overrideSearch = null)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            var targetPage = overridePage ?? pageNum;
            var targetSort = overrideSort ?? EffectiveSort(sortKey, sortDesc);
            setLoading(true); setError(null);
            var rawSearch = overrideSearch ?? searchRef.Current;
            var q = string.IsNullOrWhiteSpace(rawSearch) ? null : rawSearch.Trim();
            var res = await _customerClient.GetCustomersAsync(
                q,
                page: targetPage,
                pageSize: 30,
                archived: showArchived,
                ct: CancellationToken.None,
                sort: string.Equals(targetSort, "id", StringComparison.OrdinalIgnoreCase) ? null : targetSort).ToResultAsync(ct);
            if (!ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) setError(res.UserMessage());
                }
                else if (res.TryGetOk(out var data) && data is not null)
                {
                    if (q is null && !showArchived && targetPage == 1 && targetSort == "id") _cache.Set("more:customers", data);
                    setDirectory(data);
                }
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
        }

        async Task InspectAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            var res = await _customerClient.GetCustomerAsync(id, ct: CancellationToken.None).ToResultAsync(ct);
            if (!ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) setError(res.UserMessage());
                }
                else if (res.TryGetOk(out var detail))
                {
                    setSelected(detail);
                }
            }
            RequestCancellation.ReleaseOwned(detailCtsRef, cts);
        }

        UseEffect(() =>
        {
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync(pageNum);
        }, [pageNum, showArchived, sortKey, sortDesc]);

        async Task AddCustomerAsync()
        {
            if (saving) return;
            var name = newName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a customer name.");
                return;
            }
            if (!decimal.TryParse(newBalance, NumberStyles.Any, CultureInfo.InvariantCulture, out var opening)) opening = 0m;
            setSaving(true); setError(null);
            var res = await _salesClient.AddCustomerAsync(new CustomerInput(name, string.IsNullOrWhiteSpace(newPhone) ? null : newPhone.Trim(), opening)).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            _essentials.HapticClick();
            if (_toaster is not null) await _toaster.SuccessAsync($"Customer \"{name}\" added.");
            setNewName(string.Empty);
            setNewPhone(string.Empty);
            setNewBalance("0");
            setShowAdd(false);
            setSaving(false);
            await LoadAsync(1);
            setPageNum(1);
        }

        async Task SaveEditAsync()
        {
            if (saving || editingCustomer is null) return;
            var name = editName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Customer name cannot be empty.");
                return;
            }
            setSaving(true); setError(null);
            var res = await _customerClient.UpdateCustomerAsync(
                editingCustomer.Id,
                new PartyUpdateInput(name, string.IsNullOrWhiteSpace(editPhone) ? null : editPhone.Trim())
                {
                    Address = editAddress.Trim()
                },
                CancellationToken.None).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            if (res.TryGetOk(out var updated) && updated is not null)
            {
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"Updated \"{updated.Name}\".");
                setEditingCustomer(null);
                setSaving(false);
                await LoadAsync();
                await InspectAsync(updated.Id);
            }
            else
            {
                setSaving(false);
            }
        }

        async Task ArchiveActionAsync(CustomerRow row, string action)
        {
            var label = action == "restore" ? "Restore" : "Archive";
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm($"{label} Customer", $"{label} \"{row.Name}\"?", label, "Cancel");
                if (!ok) return;
            }
            setSaving(true); setError(null);
            var res = await _customerClient.SetArchiveAsync(row.Id, action, CancellationToken.None).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            _essentials.HapticLongPress();
            if (_toaster is not null) await _toaster.SuccessAsync($"{label}: {row.Name}");
            setSelected(null); setEditingCustomer(null);
            setSaving(false);
            await LoadAsync();
        }

        if (ledgerParty is { } lp)
        {
            return new PartyLedgerView()
                .Tier(_tier)
                .Party(isSupplier: false, lp.Id, lp.Name)
                .OnClose(() => setLedgerParty(null));
        }

        IReadOnlyList<DataGridColumn> BuildColumns() =>
        [
            new()
            {
                Title = "ID",
                PropertyName = nameof(CustomerRow.Id),
                Width = new GridLength(74, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.Center,
                ValueGetter = x => ((CustomerRow)x).Id,
                TextFormatter = v => v is int id ? $"#{id}" : "—",
                CellStyle = _ => new DataGridCellStyle
                {
                    TextColor = BrandTheme.PrimarySoftFg,
                    FontAttributes = FontAttributes.Bold
                }
            },
            new()
            {
                Title = "Customer",
                PropertyName = nameof(CustomerRow.Name),
                Width = new GridLength(220, GridUnitType.Absolute),
                Wrap = true,
                ValueGetter = x => ((CustomerRow)x).Name,
                CellStyle = _ => new DataGridCellStyle { FontAttributes = FontAttributes.Bold }
            },
            new()
            {
                Title = "Phone",
                PropertyName = nameof(CustomerRow.Phone),
                Width = new GridLength(140, GridUnitType.Absolute),
                NullText = "—",
                ValueGetter = x => ((CustomerRow)x).Phone
            },
            new()
            {
                Title = "Address",
                PropertyName = nameof(CustomerRow.Address),
                Width = new GridLength(190, GridUnitType.Absolute),
                Wrap = true,
                NullText = "—",
                ValueGetter = x => ((CustomerRow)x).Address
            },
            new()
            {
                Title = "Balance",
                PropertyName = nameof(CustomerRow.Balance),
                Width = new GridLength(130, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((CustomerRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is CustomerRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Danger : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        var pInfo = directory?.Listing.Pagination;

        return Grid("Auto,Auto,Auto,Auto,Auto,*,Auto", "*",
            // Row 0: Header
            Grid("Auto", "*,Auto,Auto",
                Label("Customer Directory")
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
                    .Text(showAdd ? "Cancel" : "+ Add Customer")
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
                            Label("New Customer").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                                new ShinyTextEntry().Placeholder("Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                new ShinyTextEntry().Placeholder("Phone").Text(newPhone).OnTextChanged((_, e) => setNewPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                                new ShinyTextEntry().Placeholder("Opening balance").Text(newBalance).OnTextChanged((_, e) => setNewBalance(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                            ).ColumnSpacing(8).RowSpacing(8),
                            new ShinyButton()
                                .Text(saving ? "Saving…" : "Save Customer")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(38)
                                .HStart()
                                .OnClicked(AddCustomerAsync)
                        ),
                        padding: 12)
                    : null
            ).GridRow(1),

            // Row 2: ServerTableToolbar (Search + Sort + Clear)
            new ServerTableToolbar()
                .Tier(_tier)
                .SearchText(searchText)
                .SearchPlaceholder("Search customer name or phone…")
                .OnSearchChanged(val =>
                {
                    searchRef.Current = val;
                    setSearchText(val);
                    if (pageNum != 1) setPageNum(1);
                    else _ = LoadAsync(1, overrideSearch: val);
                })
                .SortOptions(sortOptions)
                .SortKey(sortKey)
                .SortDescending(sortDesc)
                .OnSortChanged((k, desc) =>
                {
                    setSortKey(k);
                    setSortDesc(desc);
                    setPageNum(1);
                })
                .OnClear(() =>
                {
                    searchRef.Current = string.Empty;
                    setSearchText(string.Empty);
                    setSortKey("id");
                    setSortDesc(false);
                    if (pageNum != 1) setPageNum(1);
                    else _ = LoadAsync(1, overrideSort: "id", overrideSearch: string.Empty);
                })
                .GridRow(2),

            // Row 3: KPIs
            directory is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Total Due", UiHelpers.ShortMoney(directory.Due, currency), "Receivable from customers", BrandTheme.Warning, compact).GridColumn(0),
                    UiHelpers.KpiTile("Total Credit", UiHelpers.ShortMoney(directory.Credit, currency), $"{directory.Listing.Pagination.Total} accounts", BrandTheme.Success, compact).GridColumn(1)
                ).ColumnSpacing(10).GridRow(3)
                : BoxView().HeightRequest(0).GridRow(3),

            // Row 4: Selected customer card / inline editor
            selected is not null
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label(selected.Customer.Name).TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Label($"{selected.Customer.Phone ?? "No phone"} · Balance {UiHelpers.Money(selected.Customer.Balance, currency)} · {selected.History.Count} entries")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                            ).GridColumn(0),
                            new ShinyButton()
                                .Text("Close")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(32)
                                .OnClicked(() => { setSelected(null); setEditingCustomer(null); })
                                .GridColumn(1)
                        ),

                        editingCustomer?.Id == selected.Customer.Id
                            ? VStack(8,
                                Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                                    new ShinyTextEntry().Placeholder("Name *").Text(editName).OnTextChanged((_, e) => setEditName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                    new ShinyTextEntry().Placeholder("Phone").Text(editPhone).OnTextChanged((_, e) => setEditPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                                    new ShinyTextEntry().Placeholder("Address").Text(editAddress).OnTextChanged((_, e) => setEditAddress(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                                ).ColumnSpacing(8).RowSpacing(8),
                                new ShinyFlexLayout([
                                    new ShinyButton().Text(saving ? "Saving…" : "Save Changes").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(saving).HeightRequest(34).OnClicked(SaveEditAsync),
                                    new ShinyButton().Text("Cancel").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).OnClicked(() => setEditingCustomer(null))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                            )
                            : new ShinyFlexLayout([
                                new ShinyButton()
                                    .Text(selected.Customer.Balance > 0m ? $"Collect Due ({UiHelpers.ShortMoney(selected.Customer.Balance, currency)})" : "Collect Due")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .HeightRequest(34)
                                    .OnClicked(() => _navState.OpenPartyPayment("customer", selected.Customer.Id, selected.Customer.Name, selected.Customer.Balance > 0m ? selected.Customer.Balance : null)),
                                new ShinyButton()
                                    .Text("Full Ledger")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(() => setLedgerParty((selected.Customer.Id, selected.Customer.Name))),
                                new ShinyButton()
                                    .Text("Edit")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(() =>
                                    {
                                        setEditingCustomer(selected.Customer);
                                        setEditName(selected.Customer.Name);
                                        setEditPhone(selected.Customer.Phone ?? string.Empty);
                                        setEditAddress(selected.Customer.Address ?? string.Empty);
                                    }),
                                canManageUsers
                                    ? new ShinyButton()
                                        .Text(selected.Customer.IsArchived ? "Restore" : "Archive")
                                        .Type(selected.Customer.IsArchived ? ButtonType.Primary : ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .IsEnabled(!saving)
                                        .OnClicked(() => ArchiveActionAsync(selected.Customer, selected.Customer.IsArchived ? "restore" : "archive"))
                                    : null,
                                !string.IsNullOrWhiteSpace(selected.Customer.Phone)
                                    ? new ShinyButton()
                                        .Text("Copy Phone")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            await _essentials.CopyTextAsync(selected.Customer.Phone!);
                                            if (_toaster is not null) await _toaster.InfoAsync($"Copied {selected.Customer.Phone}");
                                        })
                                    : null,
                                !string.IsNullOrWhiteSpace(selected.Customer.Phone)
                                    ? new ShinyButton()
                                        .Text("Call")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            if (!_essentials.DialPhone(selected.Customer.Phone!))
                                            {
                                                await _essentials.CopyTextAsync(selected.Customer.Phone!);
                                                if (_toaster is not null) await _toaster.InfoAsync("Dialer unavailable — phone copied");
                                            }
                                        })
                                    : null,
                                !string.IsNullOrWhiteSpace(selected.Customer.Phone)
                                    ? new ShinyButton()
                                        .Text("WhatsApp")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            var c = selected.Customer;
                                            var msg = c.Balance > 0m
                                                ? $"Hello {c.Name}, this is {_brand.StoreName}. Your current account balance due is {UiHelpers.Money(c.Balance, currency)}. Thank you!"
                                                : $"Hello {c.Name}, greetings from {_brand.StoreName}!";
                                            var res = await _whatsApp.OpenWhatsAppAsync(c.Phone, msg);
                                            if (res.IsFailure && _toaster is not null)
                                            {
                                                await _toaster.DangerAsync($"WhatsApp failed: {res.UserMessage()}");
                                            }
                                        })
                                    : null
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                        selected.History.Count > 0
                            ? HScrollView(
                                HStack(8,
                                    selected.History.Take(6).Select(h =>
                                        Border(
                                            VStack(1,
                                                Label(h.Type).TextColor(BrandTheme.TextPrimary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                Label(UiHelpers.Money(h.Amount, currency))
                                                    .TextColor(h.Amount >= 0 ? BrandTheme.Warning : BrandTheme.Success)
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
                    padding: 14).GridRow(4)
                : BoxView().HeightRequest(0).GridRow(4),

            // Row 5: DataGrid
            new ShinyDataGrid<CustomerRow>()
                .ItemsSource(directory?.Listing.Items ?? [])
                .Columns($"customers:{currency}:{BrandTheme.IsDark}", BuildColumns)
                .RowHeight(56)
                .ServerPaginated()
                .HorizontalScroll(true)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No customers found")
                .OnItemSelected(row =>
                {
                    if (row is not null) _ = InspectAsync(row.Id);
                })
                .GridRow(5),

            // Row 6: Pagination
            pInfo is not null && pInfo.Pages > 1
                ? HStack(8,
                    new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum > 1).OnClicked(() => setPageNum(Math.Max(1, pageNum - 1))),
                    Label($"Page {pInfo.Number} of {pInfo.Pages} ({pInfo.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                    new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum < pInfo.Pages).OnClicked(() => setPageNum(pageNum + 1))
                ).HCenter().GridRow(6)
                : BoxView().HeightRequest(0).GridRow(6)
        )
        .RowSpacing(10);
    }
}
