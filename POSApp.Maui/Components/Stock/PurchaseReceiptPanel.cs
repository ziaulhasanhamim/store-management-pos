using System.Text;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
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
public sealed partial class PurchaseReceiptPanel : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReceivingClient _receivingClient;
    [Inject] ISalesClient _salesClient;
    [Inject] ICatalogClient _catalogClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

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

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var (detail, setDetail) = UseState<PurchaseDetail?>(null);
        var (profile, setProfile) = UseState<AppCustomizationSettings?>(_cache.Get<AppCustomizationSettings>("store:profile"));
        var (loading, setLoading) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (showAdminEdit, setShowAdminEdit) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var profileCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;

        async Task LoadDetailAsync(int id)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true);
            setError(null);
            try
            {
                var loaded = await _receivingClient.GetReceiptAsync(id, ct);
                if (!mountedRef.Current || ct.IsCancellationRequested) return;
                if (loaded is null)
                {
                    setError($"Purchase receipt #{id} was not found.");
                }
                else
                {
                    setDetail(loaded);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested)
                {
                    setError($"Unable to load receipt #{id}. {ex.Message}");
                }
            }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested)
                {
                    setLoading(false);
                }
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        async Task PrintA4Async()
        {
            if (detail is null || printing) return;
            setPrinting(true);
            setError(null);
            try
            {
                var pdf = InvoicePdfRenderer.RenderPurchaseReceiptA4(detail, profile, _brand, currency);
                var fileName = $"PurchaseReceipt_{detail.Receipt.Number}.pdf";
                var ok = await _printer.PrintPdfAsync(pdf, fileName, $"Purchase Receipt {detail.Receipt.Number}");
                if (_toaster is not null)
                {
                    if (ok) await _toaster.SuccessAsync($"Opened print dialog for {detail.Receipt.Number}");
                    else await _toaster.InfoAsync("Print cancelled or unavailable");
                }
            }
            catch (Exception ex)
            {
                setError($"Unable to print receipt. {ex.Message}");
            }
            finally
            {
                setPrinting(false);
            }
        }

        async Task SavePdfAsync()
        {
            if (detail is null || printing) return;
            setPrinting(true);
            setError(null);
            try
            {
                var pdf = InvoicePdfRenderer.RenderPurchaseReceiptA4(detail, profile, _brand, currency);
                var fileName = $"PurchaseReceipt_{detail.Receipt.Number}.pdf";
                var shared = await _printer.SaveOrSharePdfAsync(pdf, fileName, $"Purchase Receipt {detail.Receipt.Number}");
                if (_toaster is not null)
                {
                    await _toaster.InfoAsync(shared ? $"Saved/shared {fileName}" : $"Could not share {fileName}");
                }
            }
            catch (Exception ex)
            {
                setError($"Unable to save PDF. {ex.Message}");
            }
            finally
            {
                setPrinting(false);
            }
        }

        async Task PrintBarcodeLabelsAsync()
        {
            if (detail is null || printing) return;
            var positiveLines = detail.Lines.Where(l => l.Quantity > 0m).ToArray();
            if (positiveLines.Length == 0)
            {
                if (_toaster is not null) await _toaster.InfoAsync("No positive received lines to label.");
                return;
            }
            setPrinting(true);
            setError(null);
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var items = positiveLines
                    .Select((l, idx) => (
                        Label: new BarcodeLabel(idx + 1, l.Name, string.IsNullOrWhiteSpace(l.Barcode) ? l.Name : l.Barcode),
                        Price: (decimal?)null,
                        Copies: Math.Clamp((int)Math.Ceiling(l.Quantity), 1, 500)))
                    .ToArray();
                if (items.Length == 0) return false;
                var storeName = !string.IsNullOrWhiteSpace(profile?.StoreName) ? profile.StoreName.Trim() : _brand.StoreName;
                var pdf = InvoicePdfRenderer.RenderBarcodeLabelsPdf(items, 50, 30, storeName, currency);
                return await _printer.PrintPdfAsync(pdf, $"Labels_{detail.Receipt.Number}.pdf", $"Barcode Labels · {detail.Receipt.Number}");
            });
            if (!mountedRef.Current) return;
            setPrinting(false);
            if (res.IsFailure)
            {
                setError($"Unable to print barcode labels. {res.UserMessage()}");
                return;
            }
            if (_toaster is not null)
            {
                await _toaster.InfoAsync(res.TryGetOk(out var ok) && ok ? "Opened barcode label print dialog" : "No printable labels found");
            }
        }

        printActiveRef.Current = PrintA4Async;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadProfileAsync();
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Purchase Receipt");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(profileCtsRef);
            };
        }, []);

        async Task LoadProfileAsync()
        {
            if (profile is not null) return;
            var cts = RequestCancellation.Replace(profileCtsRef, out var ct);
            try
            {
                var loaded = await _salesClient.GetStoreProfileAsync(ct);
                if (!mountedRef.Current || ct.IsCancellationRequested) return;
                _cache.Set("store:profile", loaded);
                setProfile(loaded);
            }
            catch { }
            finally
            {
                RequestCancellation.ReleaseOwned(profileCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            if (_receiptId > 0)
            {
                _ = LoadDetailAsync(_receiptId);
            }
            return () =>
            {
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

            var shared = await _essentials.ShareTextAsync($"Receipt {r.Number}", sb.ToString().TrimEnd());
            if (_toaster is not null)
            {
                await _toaster.InfoAsync(shared ? "Receipt summary shared" : "Receipt summary copied to clipboard");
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

        IReadOnlyList<DataGridColumn> BuildLineColumns()
        {
            var cols = new List<DataGridColumn>
            {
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
                }
            };
            if (canViewCost)
            {
                cols.Add(new()
                {
                    Title = "Unit Cost",
                    PropertyName = nameof(PurchaseDetailLine.Cost),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((PurchaseDetailLine)x).Cost,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                cols.Add(new()
                {
                    Title = "Total",
                    PropertyName = nameof(PurchaseDetailLine.Total),
                    Width = new GridLength(1.05, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((PurchaseDetailLine)x).Total,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
            }
            return cols;
        }

        if (showAdminEdit && _receiptId > 0)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("purchase")
                    .RecordId(_receiptId)
                    .Tier(_tier)
                    .OnClose(() => setShowAdminEdit(false))
                    .OnChanged(_result => _ = LoadDetailAsync(_receiptId))
            ).WithKey($"purchase:admin-edit:{_receiptId}");
        }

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
                    new ShinyFlexLayout(
                        new VisualNode?[]
                        {
                            _onClose is not null
                                ? new ShinyButton()
                                    .Text("← Back")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .OnClicked(_onClose)
                                : null,
                            new ShinyButton()
                                .Text(printing ? "Preparing…" : "Print A4 (⌘P)")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(printing)
                                .HeightRequest(34)
                                .OnClicked(PrintA4Async),
                            new ShinyButton()
                                .Text("Save PDF")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .IsEnabled(!printing)
                                .HeightRequest(34)
                                .OnClicked(SavePdfAsync),
                            new ShinyButton()
                                .Text("Print Barcode Labels")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .IsEnabled(!printing)
                                .HeightRequest(34)
                                .OnClicked(PrintBarcodeLabelsAsync),
                            new ShinyButton()
                                .Text("Share Summary")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(34)
                                .OnClicked(() => _ = ShareSummaryAsync(detail)),
                            canManageUsers
                                ? new ShinyButton()
                                    .Text("Edit / Void Record")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(() => setShowAdminEdit(true))
                                : null
                        }.OfType<VisualNode>().ToArray())
                    .Wrap(Microsoft.Maui.Layouts.FlexWrap.Wrap)
                    .ColumnSpacing(8)
                    .RowSpacing(6),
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
                                        Label(canViewCost ? $"{line.Quantity:0.##} {line.Unit} × {UiHelpers.Money(line.Cost, currency)}" : $"{line.Quantity:0.##} {line.Unit}")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(11)
                                    ).GridColumn(0),
                                    canViewCost
                                        ? Label(UiHelpers.Money(line.Total, currency))
                                            .TextColor(line.Quantity < 0 ? BrandTheme.Warning : BrandTheme.TextPrimary)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(1)
                                        : null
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
            (canViewCost
                ? (VisualNode)Border(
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
                : BoxView().HeightRequest(0))
            .GridRow(2)
        )
        .RowSpacing(10);
    }
}
