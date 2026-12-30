using System.Text;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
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

public sealed class SaleBillPanel : HookComponent
{
    private int? _saleId;
    private SaleBill? _initialBill;
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onClose;
    private Action<SaleBill>? _onVoided;

    public SaleBillPanel SaleId(int? saleId)
    {
        _saleId = saleId;
        return this;
    }

    public SaleBillPanel Bill(SaleBill? bill)
    {
        _initialBill = bill;
        return this;
    }

    public SaleBillPanel Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SaleBillPanel OnClose(Action? onClose)
    {
        _onClose = onClose;
        return this;
    }

    public SaleBillPanel OnVoided(Action<SaleBill>? onVoided)
    {
        _onVoided = onVoided;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var salesClient = Component.Services.GetRequiredService<ISalesClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var targetId = _saleId ?? _initialBill?.Id;

        var (bill, setBill) = UseState<SaleBill?>(_initialBill);
        var (loading, setLoading) = UseState(false);
        var (voiding, setVoiding) = UseState(false);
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

        void CancelLoad()
        {
            var prev = loadCtsRef.Current;
            loadCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadBillAsync(int id)
        {
            CancelLoad();
            var cts = new CancellationTokenSource();
            loadCtsRef.Current = cts;
            var ct = cts.Token;

            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var loaded = await salesClient.BillAsync(id, ct);
                if (ct.IsCancellationRequested) return;
                if (loaded is null)
                {
                    SafeSet(() => setError($"Sale bill #{id} was not found."));
                }
                else
                {
                    SafeSet(() => setBill(loaded));
                }
            }
            catch (OperationCanceledException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load bill. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                CancelLoad();
            };
        }, []);

        UseEffect(() =>
        {
            if (_initialBill is not null && (!_saleId.HasValue || _initialBill.Id == _saleId.Value))
            {
                setBill(_initialBill);
                setError(null);
                if (!_saleId.HasValue) return;
            }

            if (targetId.HasValue && targetId.Value > 0)
            {
                _ = LoadBillAsync(targetId.Value);
            }
            else
            {
                setBill(null);
            }
        }, [targetId ?? 0, _initialBill?.Id ?? 0, _initialBill?.Revision ?? ""]);

        async Task VoidSaleAsync()
        {
            if (voiding || bill is null || bill.IsVoided || !bill.CanVoid) return;
            if (dialogs is null) return;

            var prompt = await dialogs.Prompt(
                "Void Sale",
                $"Enter a reason to void receipt #{bill.Number}:",
                "Void Reason",
                "Continue",
                "Cancel",
                initialValue: "",
                maxLength: 500,
                keyboard: Keyboard.Default,
                configure: null);
            if (!prompt.Ok) return;

            var reason = (prompt.Value ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(reason))
            {
                SafeSet(() => setError("A reason is required to void this sale."));
                return;
            }

            var confirmed = await dialogs.Confirm(
                "Confirm Void Sale",
                $"Permanently void receipt #{bill.Number} ({UiHelpers.Money(bill.Total, currency)})?\nStock, cash/bank postings, and customer dues will be reversed.\n\nReason: {reason}",
                "Void Sale",
                "Cancel");
            if (!confirmed) return;

            SafeSet(() =>
            {
                setVoiding(true);
                setError(null);
            });
            try
            {
                await salesClient.VoidSaleAsync(bill.Id, new RecordCorrectionInput
                {
                    Reason = reason,
                    ExpectedRevision = bill.Revision
                });
                essentials.HapticLongPress();
                if (toaster is not null) await toaster.SuccessAsync($"Receipt #{bill.Number} voided");

                var updated = await salesClient.BillAsync(bill.Id);
                SafeSet(() =>
                {
                    if (updated is not null)
                    {
                        setBill(updated);
                        _onVoided?.Invoke(updated);
                    }
                    else
                    {
                        var fallback = bill with { IsVoided = true, VoidedAt = DateTimeOffset.UtcNow, CanVoid = false };
                        setBill(fallback);
                        _onVoided?.Invoke(fallback);
                    }
                });
            }
            catch (InventoryRequestException ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to void sale. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setVoiding(false));
            }
        }

        string FormatReceipt80mm(SaleBill b)
        {
            var sb = new StringBuilder();
            const string line = "--------------------------------";
            sb.AppendLine(brand.StoreName.ToUpperInvariant());
            sb.AppendLine(b.Location);
            sb.AppendLine(line);
            sb.AppendLine($"Receipt: #{b.Number}");
            sb.AppendLine($"Date:    {b.At.ToLocalTime():yyyy-MM-dd HH:mm}");
            sb.AppendLine($"Cashier: {b.Cashier}");
            if (!string.IsNullOrWhiteSpace(b.Customer))
            {
                sb.AppendLine($"Customer: {b.Customer}");
                if (!string.IsNullOrWhiteSpace(b.CustomerPhone)) sb.AppendLine($"Phone:    {b.CustomerPhone}");
                if (!string.IsNullOrWhiteSpace(b.CustomerAddress)) sb.AppendLine($"Address:  {b.CustomerAddress}");
            }
            if (b.IsVoided) sb.AppendLine("*** VOIDED ***");
            sb.AppendLine(line);
            foreach (var item in b.Lines)
            {
                sb.AppendLine(item.Name);
                sb.AppendLine($"  {item.Quantity:0.##} {item.Unit} x {item.UnitPrice:N2} = {item.Total:N2}");
                if (item.UnitDiscount > 0m) sb.AppendLine($"  (Unit disc: -{item.UnitDiscount:N2})");
            }
            sb.AppendLine(line);
            sb.AppendLine($"Subtotal: {UiHelpers.Money(b.Subtotal, currency)}");
            if (b.Discount > 0m) sb.AppendLine($"Discount: -{UiHelpers.Money(b.Discount, currency)}");
            if (b.RequiresDelivery && b.DeliveryCharge > 0m) sb.AppendLine($"Delivery: {UiHelpers.Money(b.DeliveryCharge, currency)}");
            sb.AppendLine($"TOTAL:    {UiHelpers.Money(b.Total, currency)}");
            sb.AppendLine($"Paid:     {UiHelpers.Money(b.Paid, currency)}");
            var due = Math.Max(0m, b.Total - b.Paid);
            if (due > 0m) sb.AppendLine($"Due:      {UiHelpers.Money(due, currency)}");
            if (b.Tendered > b.Paid) sb.AppendLine($"Change:   {UiHelpers.Money(b.Tendered - b.Paid, currency)}");
            if (b.PreviousDue != 0m) sb.AppendLine($"Prev Due: {UiHelpers.Money(b.PreviousDue, currency)}");
            if (b.Payments.Length > 0)
            {
                sb.AppendLine(line);
                foreach (var p in b.Payments)
                {
                    sb.AppendLine($"{PaymentMethods.DisplayName(p.Method)}: {UiHelpers.Money(p.Amount, currency)}");
                }
            }
            if (b.RequiresDelivery)
            {
                sb.AppendLine(line);
                if (!string.IsNullOrWhiteSpace(b.DeliveryCourier)) sb.AppendLine($"Courier:  {b.DeliveryCourier}");
                if (!string.IsNullOrWhiteSpace(b.TrackingNumber)) sb.AppendLine($"Tracking: {b.TrackingNumber}");
                if (b.PendingCodAmount > 0m) sb.AppendLine($"COD Due:  {UiHelpers.Money(b.PendingCodAmount, currency)}");
            }
            if (!string.IsNullOrWhiteSpace(b.Notes))
            {
                sb.AppendLine(line);
                sb.AppendLine($"Notes: {b.Notes}");
            }
            sb.AppendLine(line);
            sb.AppendLine("Thank you for shopping with us!");
            return sb.ToString().TrimEnd();
        }

        IReadOnlyList<DataGridColumn> BuildLineColumns()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Item",
                    PropertyName = nameof(BillLine.Name),
                    Width = new GridLength(2.0, GridUnitType.Star),
                    ValueGetter = x => ((BillLine)x).Name
                },
                new()
                {
                    Title = "Qty",
                    PropertyName = nameof(BillLine.Quantity),
                    Width = new GridLength(0.85, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((BillLine)x).Quantity,
                    TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                }
            };

            if (!compact)
            {
                cols.Add(new()
                {
                    Title = "Unit Price",
                    PropertyName = nameof(BillLine.UnitPrice),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((BillLine)x).UnitPrice,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
            }

            cols.Add(new()
            {
                Title = "Total",
                PropertyName = nameof(BillLine.Total),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((BillLine)x).Total,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });

            return cols;
        }

        if (loading && bill is null)
        {
            return UiHelpers.Card(
                UiHelpers.EmptyState("Loading receipt…", "Fetching invoice lines and payment breakdown."),
                padding: 16);
        }

        if (bill is null)
        {
            return UiHelpers.Card(
                VStack(10,
                    error is not null ? UiHelpers.ErrorBanner(error) : null,
                    UiHelpers.EmptyState("No bill selected", "Select a sale to view its invoice details."),
                    _onClose is not null
                        ? new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .HStart()
                            .OnClicked(_onClose)
                        : null
                ),
                padding: 16);
        }

        var billDue = Math.Max(0m, bill.Total - bill.Paid);
        var change = Math.Max(0m, bill.Tendered - bill.Paid);

        return UiHelpers.Card(
            Grid("Auto,Auto,Auto,*,Auto", "*",
                // Row 0: Header
                Grid("Auto", "*,Auto",
                    VStack(3,
                        HStack(8,
                            Label($"Invoice #{bill.Number}")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(compact ? 16 : 18)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            bill.IsVoided
                                ? new PillView().Text("VOIDED").Type(PillType.Critical).FontSize(10).VCenter()
                                : bill.IsDeliveryReturned
                                    ? new PillView().Text("Returned").Type(PillType.Warning).FontSize(10).VCenter()
                                    : bill.IsPendingDelivery
                                        ? new PillView().Text("Pending Delivery").Type(PillType.Info).FontSize(10).VCenter()
                                        : new PillView().Text("Completed").Type(PillType.Success).FontSize(10).VCenter()
                        ),
                        Label($"{bill.At.ToLocalTime():MMM d, yyyy · HH:mm} · {bill.Location} · Cashier: {bill.Cashier}")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                    )
                    .GridColumn(0),

                    _onClose is not null
                        ? new ShinyButton()
                            .Text("← Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .Margin(8, 0, 0, 0)
                            .VCenter()
                            .OnClicked(_onClose)
                            .GridColumn(1)
                        : null
                )
                .GridRow(0),

                // Row 1: Error banner (if any)
                (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                    .GridRow(1),

                // Row 2: Customer & Previous Due summary strip
                Border(
                    Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                        VStack(2,
                            Label(string.IsNullOrWhiteSpace(bill.Customer) ? "Walk-in Customer" : bill.Customer)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold),
                            !string.IsNullOrWhiteSpace(bill.CustomerPhone) || !string.IsNullOrWhiteSpace(bill.CustomerAddress)
                                ? Label(string.Join(" · ", new[] { bill.CustomerPhone, bill.CustomerAddress }.Where(s => !string.IsNullOrWhiteSpace(s))))
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                                : null,
                            bill.RequiresDelivery
                                ? Label($"Delivery: {bill.DeliveryCourier ?? "Standard"}{(string.IsNullOrWhiteSpace(bill.TrackingNumber) ? "" : $" · #{bill.TrackingNumber}")}")
                                    .TextColor(BrandTheme.SkySoftFg)
                                    .FontSize(11)
                                : null
                        )
                        .GridRow(0)
                        .GridColumn(0),

                        HStack(8,
                            bill.PreviousDue != 0m
                                ? new PillView()
                                    .Text($"Prev Due {UiHelpers.Money(bill.PreviousDue, currency)}")
                                    .Type(bill.PreviousDue > 0m ? PillType.Warning : PillType.Info)
                                    .FontSize(10)
                                    .VCenter()
                                : null,
                            bill.PendingCodAmount > 0m
                                ? new PillView()
                                    .Text($"COD {UiHelpers.Money(bill.PendingCodAmount, currency)}")
                                    .Type(PillType.Warning)
                                    .FontSize(10)
                                    .VCenter()
                                : null
                        )
                        .VCenter()
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 1)
                    )
                    .RowSpacing(6)
                    .ColumnSpacing(10)
                    .Padding(12, 10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                .GridRow(2),

                // Row 3: Line Items DataGrid in bounded '*' slot
                new ShinyDataGrid<BillLine>()
                    .ItemsSource(bill.Lines)
                    .Columns($"salebill:lines:{_tier}:{currency}:{BrandTheme.IsDark}", BuildLineColumns)
                    .SortMode(DataGridSortMode.None)
                    .SelectionMode(DataGridSelectionMode.None)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No line items")
                    .GridRow(3),

                // Row 4: Totals + Payments + Actions
                VStack(10,
                    Border(
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1.2*,1*",
                            VStack(4,
                                UiHelpers.InfoRow("Subtotal", UiHelpers.Money(bill.Subtotal, currency)),
                                bill.Discount > 0m ? UiHelpers.InfoRow("Discount", $"-{UiHelpers.Money(bill.Discount, currency)}", BrandTheme.WarningSoftFg) : null,
                                bill.RequiresDelivery && bill.DeliveryCharge > 0m ? UiHelpers.InfoRow("Delivery", UiHelpers.Money(bill.DeliveryCharge, currency), BrandTheme.SkySoftFg) : null,
                                UiHelpers.InfoRow("Total", UiHelpers.Money(bill.Total, currency), BrandTheme.PrimaryText),
                                UiHelpers.InfoRow("Paid", UiHelpers.Money(bill.Paid, currency), BrandTheme.SuccessSoftFg),
                                billDue > 0m ? UiHelpers.InfoRow("Due", UiHelpers.Money(billDue, currency), BrandTheme.DangerSoftFg) : null,
                                change > 0m ? UiHelpers.InfoRow("Change", UiHelpers.Money(change, currency), BrandTheme.Info) : null
                            )
                            .GridRow(0)
                            .GridColumn(0),

                            VStack(4,
                                Label("Payments")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold),
                                bill.Payments.Length == 0
                                    ? Label("No payments recorded").TextColor(BrandTheme.TextMuted).FontSize(11)
                                    : VStack(3,
                                        bill.Payments.Select(p =>
                                            UiHelpers.InfoRow(PaymentMethods.DisplayName(p.Method), UiHelpers.Money(p.Amount, currency)))
                                    ),
                                !string.IsNullOrWhiteSpace(bill.Notes)
                                    ? Label($"Note: {bill.Notes}")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.WordWrap)
                                    : null
                            )
                            .GridRow(compact ? 1 : 0)
                            .GridColumn(compact ? 0 : 1)
                        )
                        .ColumnSpacing(16)
                        .RowSpacing(8)
                        .Padding(12)
                    )
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    HScrollView(
                        HStack(8,
                            new ShinyButton()
                                .Text("Copy #")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(38)
                                .OnClicked(async () =>
                                {
                                    await essentials.CopyTextAsync(bill.Number);
                                    if (toaster is not null) await toaster.InfoAsync($"Copied {bill.Number}");
                                }),

                            new ShinyButton()
                                .Text("Share 80mm Receipt")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(38)
                                .OnClicked(async () =>
                                {
                                    var text = FormatReceipt80mm(bill);
                                    var shared = await essentials.ShareTextAsync($"Receipt #{bill.Number}", text);
                                    if (toaster is not null)
                                    {
                                        await toaster.InfoAsync(shared ? "80mm receipt shared" : "80mm receipt copied to clipboard");
                                    }
                                }),

                            bill.CanVoid && !bill.IsVoided
                                ? new ShinyButton()
                                    .Text(voiding ? "Voiding…" : "Void Sale")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(voiding)
                                    .IsEnabled(!voiding)
                                    .HeightRequest(38)
                                    .OnClicked(VoidSaleAsync)
                                : null
                        )
                    )
                )
                .GridRow(4)
            )
            .RowSpacing(10),
            padding: compact ? 12 : 16);
    }
}
