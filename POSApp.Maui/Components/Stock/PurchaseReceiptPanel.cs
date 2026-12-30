using System.Text;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

/// <summary>
/// Full purchase receipt drill-down panel using IReceivingClient.GetReceiptAsync.
/// </summary>
public sealed class PurchaseReceiptPanel : HookComponent
{
    private int _receiptId;
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onClose;

    public PurchaseReceiptPanel ReceiptId(int receiptId)
    {
        _receiptId = receiptId;
        return this;
    }

    public PurchaseReceiptPanel Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public PurchaseReceiptPanel OnClose(Action? onClose)
    {
        _onClose = onClose;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var (detail, setDetail) = UseState<PurchaseDetail?>(null);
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

        async Task LoadDetailAsync(int id)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var loaded = await receivingClient.GetReceiptAsync(id, CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                if (loaded is null)
                {
                    SafeSet(() => setError($"Purchase receipt #{id} was not found."));
                }
                else
                {
                    SafeSet(() => setDetail(loaded));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load receipt #{id}. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoading(false));
                }
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            if (_receiptId > 0)
            {
                _ = LoadDetailAsync(_receiptId);
            }
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, [_receiptId]);

        async Task ShareSummaryAsync(PurchaseDetail d)
        {
            var r = d.Receipt;
            var due = r.Total - r.Paid;
            var sb = new StringBuilder();
            sb.AppendLine($"Purchase Receipt {r.Number}");
            sb.AppendLine($"Supplier: {r.Party}");
            sb.AppendLine($"Location: {d.Location}");
            sb.AppendLine($"Date: {r.At.ToLocalTime():yyyy-MM-dd HH:mm}");
            if (!string.IsNullOrWhiteSpace(d.Invoice)) sb.AppendLine($"Invoice: {d.Invoice}");
            sb.AppendLine("--------------------------------");
            foreach (var line in d.Lines)
            {
                sb.AppendLine($"{line.Name} ({line.Quantity:0.##} {line.Unit} × {line.Cost:N2}) = {line.Total:N2}");
            }
            sb.AppendLine("--------------------------------");
            sb.AppendLine($"Total: {UiHelpers.Money(r.Total, currency)}");
            sb.AppendLine($"Paid: {UiHelpers.Money(r.Paid, currency)}");
            sb.AppendLine($"Due: {UiHelpers.Money(due, currency)}");
            if (!string.IsNullOrWhiteSpace(d.Notes)) sb.AppendLine($"Notes: {d.Notes}");

            var shared = await essentials.ShareTextAsync($"Receipt {r.Number}", sb.ToString().TrimEnd());
            if (toaster is not null)
            {
                await toaster.InfoAsync(shared ? "Receipt summary shared" : "Receipt summary copied to clipboard");
            }
        }

        if (loading && detail is null)
        {
            return new SkeletonView([UiHelpers.EmptyState("Loading receipt…", $"Fetching receipt #{_receiptId}")])
                .IsBusy(true)
                .ItemCount(5)
                .BaseColor(BrandTheme.SurfaceSubtle);
        }

        if (error is not null && detail is null)
        {
            return VStack(10,
                _onClose is not null
                    ? new ShinyButton()
                        .Text("← Back to Receipts")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(36)
                        .HStart()
                        .OnClicked(_onClose)
                    : null,
                UiHelpers.ErrorBanner(error)
            );
        }

        if (detail is null)
        {
            return UiHelpers.EmptyState("Select a receipt", "Tap any purchase receipt row to inspect line items and payment summary.");
        }

        var receipt = detail.Receipt;
        var dueAmount = receipt.Total - receipt.Paid;
        var isReturn = receipt.Total < 0m;
        var statusLabel = isReturn ? "RETURN" : dueAmount <= 0m ? "PAID" : receipt.Paid > 0m ? "PARTIAL" : "DUE";
        var statusType = isReturn ? PillType.Info : dueAmount <= 0m ? PillType.Success : receipt.Paid > 0m ? PillType.Warning : PillType.Critical;

        IReadOnlyList<DataGridColumn> BuildLineColumns() =>
        [
            new()
            {
                Title = "Item",
                PropertyName = nameof(PurchaseDetailLine.Name),
                Width = new GridLength(2.0, GridUnitType.Star),
                ValueGetter = x => ((PurchaseDetailLine)x).Name
            },
            new()
            {
                Title = "Qty",
                PropertyName = nameof(PurchaseDetailLine.Quantity),
                Width = new GridLength(0.85, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((PurchaseDetailLine)x).Quantity,
                TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
            },
            new()
            {
                Title = "Unit Cost",
                PropertyName = nameof(PurchaseDetailLine.Cost),
                Width = new GridLength(1.0, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((PurchaseDetailLine)x).Cost,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Total",
                PropertyName = nameof(PurchaseDetailLine.Total),
                Width = new GridLength(1.05, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((PurchaseDetailLine)x).Total,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            }
        ];

        return Grid("Auto,*,Auto", "*",
            // Header
            UiHelpers.Card(
                VStack(10,
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            Label(receipt.Number)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
                                .FontAttributes(FontAttributes.Bold),
                            Label($"{receipt.Party} · {detail.Location}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                        ).GridColumn(0),
                        new PillView()
                            .Text(statusLabel)
                            .Type(statusType)
                            .FontSize(10)
                            .VCenter()
                            .GridColumn(1)
                    ),
                    HStack(8,
                        _onClose is not null
                            ? new ShinyButton()
                                .Text("← Back")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(34)
                                .OnClicked(_onClose)
                            : null,
                        new ShinyButton()
                            .Text("Share Summary")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(34)
                            .OnClicked(() => _ = ShareSummaryAsync(detail))
                    ),
                    VStack(4,
                        UiHelpers.InfoRow("Date", receipt.At.ToLocalTime().ToString("MMM d, yyyy · HH:mm")),
                        !string.IsNullOrWhiteSpace(detail.Invoice) ? UiHelpers.InfoRow("Invoice #", detail.Invoice!) : null,
                        !string.IsNullOrWhiteSpace(detail.Notes) ? UiHelpers.InfoRow("Notes", detail.Notes!) : null
                    )
                ),
                padding: 14)
                .GridRow(0),

            // Lines
            compact
                ? ScrollView(
                    VStack(6,
                        detail.Lines.Select(line =>
                            Border(
                                Grid("Auto", "*,Auto",
                                    VStack(1,
                                        Label(line.Name)
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        Label($"{line.Quantity:0.##} {line.Unit} × {UiHelpers.Money(line.Cost, currency)}")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(11)
                                    ).GridColumn(0),
                                    Label(UiHelpers.Money(line.Total, currency))
                                        .TextColor(line.Quantity < 0 ? BrandTheme.Warning : BrandTheme.TextPrimary)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(1)
                                ).Padding(10, 8)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                    )
                ).GridRow(1)
                : new ShinyDataGrid<PurchaseDetailLine>()
                    .ItemsSource(detail.Lines)
                    .Columns($"purchase-detail:{detail.Receipt.Id}:{currency}:{BrandTheme.IsDark}", BuildLineColumns)
                    .SortMode(DataGridSortMode.Single)
                    .SelectionMode(DataGridSelectionMode.None)
                    .Striped(true)
                    .Bordered(true)
                    .EmptyText("No line items")
                    .GridRow(1),

            // Totals footer
            Border(
                VStack(5,
                    UiHelpers.InfoRow("Total", UiHelpers.Money(receipt.Total, currency), BrandTheme.PrimaryText),
                    UiHelpers.InfoRow("Paid", UiHelpers.Money(receipt.Paid, currency), BrandTheme.SuccessSoftFg),
                    UiHelpers.InfoRow("Balance Due", UiHelpers.Money(dueAmount, currency), dueAmount > 0m ? BrandTheme.WarningSoftFg : BrandTheme.SuccessSoftFg)
                ).Padding(14, 12)
            )
            .BackgroundColor(BrandTheme.SurfaceSubtle)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .GridRow(2)
        )
        .RowSpacing(10);
    }
}
