using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components;

public sealed class AuditLogView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public AuditLogView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var adminClient = Component.Services.GetRequiredService<IAdminClient>();
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (search, setSearch) = UseState(string.Empty);
        var (pageNum, setPageNum) = UseState(1);
        var (result, setResult) = UseState<PagedResult<AuditRow>?>(null);
        var (selected, setSelected) = UseState<AuditRow?>(null);
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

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
                var q = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
                var res = await adminClient.GetAuditLogAsync(q, page: targetPage, pageSize: 30, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested) SafeSet(() => setResult(res));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load audit log. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync(pageNum);
        }, [pageNum]);

        IReadOnlyList<DataGridColumn> BuildColumns() =>
        [
            new()
            {
                Title = "When",
                PropertyName = nameof(AuditRow.At),
                Width = new GridLength(1.05, GridUnitType.Star),
                ValueGetter = x => ((AuditRow)x).At.ToLocalTime().ToString("MMM d, HH:mm")
            },
            new()
            {
                Title = "Actor",
                PropertyName = nameof(AuditRow.Actor),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => ((AuditRow)x).Actor
            },
            new()
            {
                Title = "Action",
                PropertyName = nameof(AuditRow.Action),
                Width = new GridLength(1.1, GridUnitType.Star),
                ValueGetter = x => ((AuditRow)x).Action
            },
            new()
            {
                Title = "Record",
                PropertyName = nameof(AuditRow.Kind),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => $"{((AuditRow)x).Kind} #{((AuditRow)x).Id}"
            },
            new()
            {
                Title = "Reason",
                PropertyName = nameof(AuditRow.Reason),
                Width = new GridLength(1.5, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => string.IsNullOrWhiteSpace(((AuditRow)x).Reason) ? null : ((AuditRow)x).Reason
            }
        ];

        var pInfo = result?.Pagination;

        return Grid("Auto,Auto,Auto,*,Auto", "*",
            Grid("Auto", "*,Auto",
                new ShinyTextEntry()
                    .Placeholder("Search actor, action, record type, #id, or reason…")
                    .Text(search)
                    .OnTextChanged((_, e) => setSearch(e.NewTextValue ?? string.Empty))
                    .HeightRequest(42)
                    .GridColumn(0),
                new ShinyButton()
                    .Text(loading ? "Searching…" : "Search")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .IsBusy(loading)
                    .HeightRequest(42)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(() => { setPageNum(1); _ = LoadAsync(1); })
                    .GridColumn(1)
            ).GridRow(0),

            error is not null ? UiHelpers.ErrorBanner(error).GridRow(1) : BoxView().HeightRequest(0).GridRow(1),

            selected is not null
                ? UiHelpers.Card(
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            Label($"{selected.Action} · {selected.Kind} #{selected.Id} by {selected.Actor}")
                                .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            new ShinyButton().Text("Close").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(28).OnClicked(() => setSelected(null)).GridColumn(1)
                        ),
                        UiHelpers.InfoRow("Reason", string.IsNullOrWhiteSpace(selected.Reason) ? "—" : selected.Reason),
                        UiHelpers.InfoRow("Before", string.IsNullOrWhiteSpace(selected.Before) ? "—" : selected.Before),
                        UiHelpers.InfoRow("After", string.IsNullOrWhiteSpace(selected.After) ? "—" : selected.After)
                    ),
                    padding: 12).GridRow(2)
                : BoxView().HeightRequest(0).GridRow(2),

            new ShinyDataGrid<AuditRow>()
                .ItemsSource(result?.Items ?? [])
                .Columns($"audit:{compact}:{BrandTheme.IsDark}", BuildColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No audit entries found")
                .OnItemSelected(setSelected)
                .GridRow(3),

            pInfo is not null && pInfo.Pages > 1
                ? HStack(8,
                    new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum > 1).OnClicked(() => setPageNum(Math.Max(1, pageNum - 1))),
                    Label($"Page {pInfo.Number} of {pInfo.Pages} ({pInfo.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                    new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum < pInfo.Pages).OnClicked(() => setPageNum(pageNum + 1))
                ).HCenter().GridRow(4)
                : BoxView().HeightRequest(0).GridRow(4)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
