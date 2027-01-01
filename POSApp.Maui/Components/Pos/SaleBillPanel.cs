using System.Globalization;
using System.Text;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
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
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class SaleBillPanel : HookComponent
{
    private const string StoreProfileCacheKey = "store:profile";

    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ISalesClient _salesClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] WhatsAppShareService _whatsApp;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] PosPreferences _posPrefs;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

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
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var targetId = _saleId ?? _initialBill?.Id;

        var cachedProfile = _cache.Get<AppCustomizationSettings>(StoreProfileCacheKey);

        var (bill, setBill) = UseState<SaleBill?>(_initialBill);
        var (profile, setProfile) = UseState<AppCustomizationSettings?>(cachedProfile);
        var (viewMode, setViewMode) = UseState(_posPrefs.DefaultBillFormat); // "a4" | "thermal"
        var (loading, setLoading) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (voiding, setVoiding) = UseState(false);
        var (showAdminEdit, setShowAdminEdit) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var profileCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task LoadProfileAsync()
        {
            var cts = RequestCancellation.Replace(profileCtsRef, out var ct);
            var res = await _salesClient.GetStoreProfileAsync(ct).ToResultAsync(ct);
            RequestCancellation.ReleaseOwned(profileCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.TryGetOk(out var loaded) && loaded is not null)
            {
                _cache.Set(StoreProfileCacheKey, loaded);
                setProfile(loaded);
            }
        }

        async Task LoadBillAsync(int id)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);

            setLoading(true);
            setError(null);
            var res = await _salesClient.BillAsync(id, ct).ToResultAsync(ct);
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setLoading(false);
                    setError(res.UserMessage());
                }
                return;
            }
            setLoading(false);
            if (!res.TryGetOk(out var loadedBill) || loadedBill is null)
            {
                setError($"Sale bill #{id} was not found.");
            }
            else
            {
                setBill(loadedBill);
            }
        }

        async Task PrintPdfAsync(string format)
        {
            if (bill is null || bill.IsVoided || printing) return;
            setPrinting(true);
            setError(null);
            var isThermal = format == "thermal";
            var fileName = isThermal ? $"Receipt_80mm_{bill.Id}.pdf" : $"Invoice_A4_{bill.Id}.pdf";
            var title = isThermal ? $"Receipt #{bill.Id} (80mm)" : $"Invoice #{bill.Id} (A4)";
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var pdf = isThermal
                    ? InvoicePdfRenderer.RenderSaleBillThermal80mm(bill, profile, _brand, currency)
                    : InvoicePdfRenderer.RenderSaleBillA4(bill, profile, _brand, currency);
                return await _printer.PrintPdfAsync(pdf, fileName, title);
            });
            if (!mountedRef.Current) return;
            setPrinting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to print invoice. {res.UserMessage()}");
                return;
            }
            if (_toaster is not null && res.TryGetOk(out var printed))
            {
                if (printed) await _toaster.SuccessAsync($"Opened print dialog for {title}");
                else await _toaster.InfoAsync("Print cancelled or unavailable");
            }
        }

        async Task SavePdfAsync()
        {
            if (bill is null || printing) return;
            setPrinting(true);
            setError(null);
            var isThermal = viewMode == "thermal";
            var fileName = isThermal ? $"Receipt_80mm_{bill.Id}.pdf" : $"Invoice_A4_{bill.Id}.pdf";
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var pdf = isThermal
                    ? InvoicePdfRenderer.RenderSaleBillThermal80mm(bill, profile, _brand, currency)
                    : InvoicePdfRenderer.RenderSaleBillA4(bill, profile, _brand, currency);
                return await _printer.SaveOrSharePdfAsync(pdf, fileName, $"Invoice #{bill.Id}");
            });
            if (!mountedRef.Current) return;
            setPrinting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to save PDF. {res.UserMessage()}");
                return;
            }
            if (_toaster is not null && res.TryGetOk(out var saved))
            {
                await _toaster.InfoAsync(saved ? $"Saved/shared {fileName}" : $"Could not share {fileName}");
            }
        }

        printActiveRef.Current = () => bill is null || bill.IsVoided
            ? (_toaster is not null ? _toaster.InfoAsync("Printing is disabled for voided invoices.") : Task.CompletedTask)
            : PrintPdfAsync(viewMode);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadProfileAsync();
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Sale Invoice");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(profileCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            if (_initialBill is not null && (!_saleId.HasValue || _initialBill.Id == _saleId.Value))
            {
                setBill(_initialBill);
                setError(null);
                return;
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
            if (_dialogs is null) return;

            var prompt = await _dialogs.Prompt(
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
                setError("A reason is required to void this sale.");
                return;
            }

            var confirmed = await _dialogs.Confirm(
                "Confirm Void Sale",
                $"Permanently void receipt #{bill.Number} ({UiHelpers.Money(bill.Total, currency)})?\nStock, cash/bank postings, and customer dues will be reversed.\n\nReason: {reason}",
                "Void Sale",
                "Cancel");
            if (!confirmed) return;

            setVoiding(true);
            setError(null);
            var voidRes = await _salesClient.VoidSaleAsync(bill.Id, new RecordCorrectionInput
            {
                Reason = reason,
                ExpectedRevision = bill.Revision
            }).ToResultAsync();
            if (voidRes.IsFailure)
            {
                if (mountedRef.Current) setVoiding(false);
                if (!voidRes.IsCanceled() && mountedRef.Current) setError(voidRes.UserMessage());
                return;
            }
            CacheInvalidator.InvalidateSale(_cache);
            _essentials.HapticLongPress();
            if (_toaster is not null) await _toaster.SuccessAsync($"Receipt #{bill.Number} voided");

            var updatedRes = await _salesClient.BillAsync(bill.Id).ToResultAsync();
            if (!mountedRef.Current) return;
            setVoiding(false);
            if (updatedRes.TryGetOk(out var updatedBill) && updatedBill is not null)
            {
                setBill(updatedBill);
                _onVoided?.Invoke(updatedBill);
            }
            else
            {
                var fallback = bill with { IsVoided = true, VoidedAt = DateTimeOffset.UtcNow, CanVoid = false };
                setBill(fallback);
                _onVoided?.Invoke(fallback);
            }
        }

        string FormatReceipt80mm(SaleBill b)
        {
            var storeName = !string.IsNullOrWhiteSpace(profile?.StoreName) ? profile.StoreName.Trim() : _brand.StoreName;
            var sb = new StringBuilder();
            const string line = "--------------------------------";
            sb.AppendLine(storeName.ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(profile?.StoreAddress)) sb.AppendLine(profile.StoreAddress.Trim());
            if (!string.IsNullOrWhiteSpace(profile?.StorePhone)) sb.AppendLine($"Phone: {profile.StorePhone.Trim()}");
            sb.AppendLine(b.Location);
            sb.AppendLine(line);
            sb.AppendLine($"Invoice: #{b.Id} ({b.Number})");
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
                sb.AppendLine($"  {item.Quantity:0.###} {item.Unit} x {item.UnitPrice:N2} = {item.Total:N2}");
                if (!string.IsNullOrWhiteSpace(item.Warranty)) sb.AppendLine($"  Warranty: {item.Warranty}");
                if (item.UnitDiscount > 0m) sb.AppendLine($"  (Unit disc: -{item.UnitDiscount:N2})");
            }
            sb.AppendLine(line);
            sb.AppendLine($"Subtotal: {UiHelpers.Money(b.Subtotal, currency)}");
            if (b.Discount > 0m) sb.AppendLine($"Discount: -{UiHelpers.Money(b.Discount, currency)}");
            if (b.DeliveryCharge > 0m) sb.AppendLine($"Delivery: {UiHelpers.Money(b.DeliveryCharge, currency)}");
            sb.AppendLine($"TOTAL:    {UiHelpers.Money(b.Total, currency)}");
            if (b.PreviousDue != 0m) sb.AppendLine($"Prev Due: {UiHelpers.Money(b.PreviousDue, currency)}");
            sb.AppendLine($"Paid:     {UiHelpers.Money(b.Paid, currency)}");
            var due = Math.Max(0m, b.Total + b.PreviousDue - b.Paid);
            if (due > 0m) sb.AppendLine($"Due:      {UiHelpers.Money(due, currency)}");
            if (b.Tendered > b.Paid) sb.AppendLine($"Change:   {UiHelpers.Money(b.Tendered - b.Paid, currency)}");
            if (b.Payments.Length > 0)
            {
                sb.AppendLine(line);
                foreach (var p in b.Payments)
                {
                    sb.AppendLine($"{PaymentMethods.DisplayName(p.Method)}: {UiHelpers.Money(p.Amount, currency)}");
                }
            }
            if (!string.IsNullOrWhiteSpace(b.Notes))
            {
                sb.AppendLine(line);
                sb.AppendLine($"Notes: {b.Notes}");
            }
            sb.AppendLine(line);
            sb.AppendLine(!string.IsNullOrWhiteSpace(profile?.InvoiceFooter) ? profile.InvoiceFooter.Trim() : "Thank you for shopping with us!");
            sb.AppendLine($"POS {b.Id}");
            return sb.ToString().TrimEnd();
        }

        if (loading && bill is null)
        {
            return UiHelpers.Card(
                new SkeletonView(
                [
                    VStack(12,
                        BoxView().HeightRequest(44).Color(BrandTheme.SurfaceSubtle),
                        BoxView().HeightRequest(220).Color(BrandTheme.SurfaceSubtle),
                        BoxView().HeightRequest(90).Color(BrandTheme.SurfaceSubtle)
                    )
                ])
                .IsBusy(true)
                .ItemCount(5)
                .BaseColor(BrandTheme.SurfaceSubtle)
                .MinimumHeightRequest(380),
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
                            .Text("New Sale")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .HStart()
                            .OnClicked(_onClose)
                        : null
                ),
                padding: 16);
        }

        var storeName = !string.IsNullOrWhiteSpace(profile?.StoreName) ? profile.StoreName.Trim() : _brand.StoreName;
        var showBreakdown = profile?.ShowPaymentBreakdownOnBill ?? true;
        var footerText = !string.IsNullOrWhiteSpace(profile?.InvoiceFooter)
            ? profile.InvoiceFooter.Trim()
            : "Thank you for your business.";

        var collectedPayments = bill.Payments
            .Where(p => p.Method != PaymentMethod.CashOnDelivery)
            .GroupBy(p => p.Method)
            .Select(g => (Method: g.Key, Amount: g.Sum(x => x.Amount)))
            .Where(g => g.Amount != 0)
            .ToArray();
        var collectedPaid = collectedPayments.Sum(p => p.Amount);
        var codAmount = bill.IsPendingDelivery
            ? bill.PendingCodAmount
            : bill.Payments.Where(p => p.Method == PaymentMethod.CashOnDelivery).Sum(p => p.Amount);
        var presentDue = bill.IsPendingDelivery
            ? Math.Max(0m, bill.Total + bill.PreviousDue - collectedPaid - codAmount)
            : (bill.IsDeliveryReturned || bill.IsVoided)
                ? bill.PreviousDue
                : bill.Total + bill.PreviousDue - bill.Paid;
        var totalQty = bill.Lines.Sum(l => l.Quantity);
        var localTime = bill.At.ToLocalTime();

        VisualNode PaperRow(string label, string val, Color? color = null, bool bold = false, double fontSize = 11) =>
            Grid("Auto", "*,Auto",
                Label(label)
                    .TextColor(color ?? BrandTheme.PaperInkMuted)
                    .FontSize(fontSize)
                    .FontAttributes(bold ? FontAttributes.Bold : FontAttributes.None)
                    .GridColumn(0),
                Label(val)
                    .TextColor(color ?? BrandTheme.PaperInk)
                    .FontSize(fontSize)
                    .FontAttributes(FontAttributes.Bold)
                    .HorizontalTextAlignment(TextAlignment.End)
                    .GridColumn(1)
            );

        VisualNode RenderA4Sheet() =>
            Border(
                VStack(12,
                    bill.IsVoided
                        ? Border(
                            Label("*** VOIDED TRANSACTION ***")
                                .TextColor(BrandTheme.PaperDanger)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .Padding(8, 6)
                        )
                        .BackgroundColor(BrandTheme.PaperDangerBg)
                        .Stroke(BrandTheme.PaperDanger)
                        .StrokeThickness(1.5)
                        .StrokeShape(RoundRectangle().CornerRadius(6))
                        : null,

                    // Store header
                    Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                        VStack(2,
                            Label(storeName.ToUpperInvariant())
                                .TextColor(BrandTheme.PaperInk)
                                .FontSize(compact ? 18 : 22)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.WordWrap),
                            !string.IsNullOrWhiteSpace(profile?.StoreSubtitle)
                                ? Label(profile.StoreSubtitle.Trim()).TextColor(BrandTheme.PaperInkMuted).FontSize(11)
                                : null,
                            !string.IsNullOrWhiteSpace(profile?.StoreWebsite)
                                ? Label(profile.StoreWebsite.Trim()).TextColor(BrandTheme.PaperAccent).FontSize(11).FontAttributes(FontAttributes.Bold)
                                : null
                        )
                        .GridRow(0)
                        .GridColumn(0),

                        VStack(1,
                            Label(storeName)
                                .TextColor(BrandTheme.PaperInk)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End),
                            !string.IsNullOrWhiteSpace(profile?.StoreAddress)
                                ? Label(profile.StoreAddress.Trim()).TextColor(BrandTheme.PaperInkMuted).FontSize(11).HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End)
                                : null,
                            !string.IsNullOrWhiteSpace(profile?.StoreCity)
                                ? Label(profile.StoreCity.Trim()).TextColor(BrandTheme.PaperInkMuted).FontSize(11).HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End)
                                : null,
                            !string.IsNullOrWhiteSpace(profile?.StorePhone)
                                ? Label($"Phone: {profile.StorePhone.Trim()}").TextColor(BrandTheme.PaperInk).FontSize(11).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End)
                                : null,
                            !string.IsNullOrWhiteSpace(profile?.StoreEmail)
                                ? Label(profile.StoreEmail.Trim()).TextColor(BrandTheme.PaperAccent).FontSize(11).HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End)
                                : null
                        )
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 1)
                    )
                    .RowSpacing(8)
                    .ColumnSpacing(12),

                    // Accent divider
                    BoxView().HeightRequest(2).Color(BrandTheme.PaperAccentRule),

                    // Meta section: INVOICE TO + INVOICE : Id
                    Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                        HStack(10,
                            BoxView().WidthRequest(4).Color(BrandTheme.PaperAccent).VFill(),
                            VStack(2,
                                Label("INVOICE TO:")
                                    .TextColor(BrandTheme.PaperInkLight)
                                    .FontSize(10)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(string.IsNullOrWhiteSpace(bill.Customer) ? "Walk-in Customer" : bill.Customer)
                                    .TextColor(BrandTheme.PaperInk)
                                    .FontSize(16)
                                    .FontAttributes(FontAttributes.Bold),
                                !string.IsNullOrWhiteSpace(bill.CustomerAddress)
                                    ? Label(bill.CustomerAddress).TextColor(BrandTheme.PaperInkMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap)
                                    : null,
                                !string.IsNullOrWhiteSpace(bill.CustomerPhone)
                                    ? Label(bill.CustomerPhone).TextColor(BrandTheme.PaperInk).FontSize(11).FontAttributes(FontAttributes.Bold)
                                    : null
                            )
                        )
                        .GridRow(0)
                        .GridColumn(0),

                        VStack(2,
                            Label($"INVOICE : {bill.Id}")
                                .TextColor(BrandTheme.PaperAccent)
                                .FontSize(compact ? 18 : 22)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End),
                            Label($"Date of Invoice: {localTime:dd/MM/yyyy}")
                                .TextColor(BrandTheme.PaperInk)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End),
                            Label($"Time: {localTime:hh:mm:ss tt} · Sold by: {bill.Cashier}")
                                .TextColor(BrandTheme.PaperInkMuted)
                                .FontSize(11)
                                .HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End),
                            !string.IsNullOrWhiteSpace(bill.DeliveryCourier) || !string.IsNullOrWhiteSpace(bill.TrackingNumber)
                                ? Label(string.Join(" · ", new[]
                                    {
                                        string.IsNullOrWhiteSpace(bill.DeliveryCourier) ? null : $"Courier: {bill.DeliveryCourier}",
                                        string.IsNullOrWhiteSpace(bill.TrackingNumber) ? null : $"Tracking: {bill.TrackingNumber}"
                                    }.Where(x => x is not null)))
                                    .TextColor(BrandTheme.PaperInk)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .HorizontalTextAlignment(compact ? TextAlignment.Start : TextAlignment.End)
                                : null
                        )
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 1)
                    )
                    .RowSpacing(8)
                    .ColumnSpacing(12),

                    // Table Header
                    VStack(0,
                        BoxView().HeightRequest(1.5).Color(BrandTheme.PaperRuleDark),
                        Grid("Auto", compact ? "24,*,44,72" : "30,*,64,86,90",
                            Label("#").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).GridColumn(0),
                            Label("DESCRIPTION").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).GridColumn(1),
                            Label("QTY").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.Center).GridColumn(2),
                            compact
                                ? Label("TOTAL").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(3)
                                : Label("UNIT PRICE").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(3),
                            compact ? null : Label("TOTAL").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(4)
                        )
                        .Padding(4, 7),
                        BoxView().HeightRequest(1.5).Color(BrandTheme.PaperRuleDark),

                        VStack(0,
                            bill.Lines.Select((line, idx) =>
                                Border(
                                    Grid("Auto", compact ? "24,*,44,72" : "30,*,64,86,90",
                                        Label($"{idx + 1}")
                                            .TextColor(BrandTheme.PaperInkMuted)
                                            .FontSize(11)
                                            .GridColumn(0),
                                        VStack(3,
                                            Label(line.Name)
                                                .TextColor(BrandTheme.PaperInk)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .LineBreakMode(LineBreakMode.WordWrap),
                                            !string.IsNullOrWhiteSpace(line.Warranty)
                                                ? Border(
                                                    Label($"W: {line.Warranty}")
                                                        .TextColor(BrandTheme.PaperAccent)
                                                        .FontSize(9)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .Padding(5, 1)
                                                )
                                                .BackgroundColor(BrandTheme.PaperAccentBg)
                                                .Stroke(BrandTheme.PaperAccentBorder)
                                                .StrokeThickness(1)
                                                .StrokeShape(RoundRectangle().CornerRadius(4))
                                                .HStart()
                                                : null
                                        )
                                        .GridColumn(1),
                                        Label(line.Quantity.ToString("0.###", CultureInfo.InvariantCulture))
                                            .TextColor(BrandTheme.PaperInk)
                                            .FontSize(11)
                                            .HorizontalTextAlignment(TextAlignment.Center)
                                            .GridColumn(2),
                                        compact
                                            ? Label(line.Total < 0 ? $"-{Math.Abs(line.Total):N2}" : $"{line.Total:N2}")
                                                .TextColor(BrandTheme.PaperInk)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HorizontalTextAlignment(TextAlignment.End)
                                                .GridColumn(3)
                                            : Label($"{line.UnitPrice:N2}")
                                                .TextColor(BrandTheme.PaperInkMuted)
                                                .FontSize(11)
                                                .HorizontalTextAlignment(TextAlignment.End)
                                                .GridColumn(3),
                                        compact
                                            ? null
                                            : Label(line.Total < 0 ? $"-{Math.Abs(line.Total):N2}" : $"{line.Total:N2}")
                                                .TextColor(BrandTheme.PaperInk)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HorizontalTextAlignment(TextAlignment.End)
                                                .GridColumn(4)
                                    )
                                    .Padding(4, 7)
                                )
                                .BackgroundColor(idx % 2 == 1 ? BrandTheme.PaperZebra : BrandTheme.LabelPaperBg)
                                .Stroke(BrandTheme.PaperRule)
                                .StrokeThickness(0.5))
                            .Cast<VisualNode>()
                            .ToArray()
                        ),

                        // TOTAL QNTY row
                        BoxView().HeightRequest(1.5).Color(BrandTheme.PaperRuleDark),
                        Grid("Auto", compact ? "*,44,72" : "*,64,86,90",
                            Label("TOTAL QNTY")
                                .TextColor(BrandTheme.PaperInk)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(TextAlignment.End)
                                .Margin(0, 0, 8, 0)
                                .GridColumn(0),
                            Label(totalQty.ToString("0.###", CultureInfo.InvariantCulture))
                                .TextColor(BrandTheme.PaperInk)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(TextAlignment.Center)
                                .GridColumn(1),
                            compact
                                ? Label($"{bill.Subtotal:N2}")
                                    .TextColor(BrandTheme.PaperInk)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .HorizontalTextAlignment(TextAlignment.End)
                                    .GridColumn(2)
                                : BoxView().HeightRequest(0).GridColumn(2),
                            compact
                                ? null
                                : Label($"{bill.Subtotal:N2}")
                                    .TextColor(BrandTheme.PaperInk)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .HorizontalTextAlignment(TextAlignment.End)
                                    .GridColumn(3)
                        )
                        .Padding(4, 7),
                        BoxView().HeightRequest(1.5).Color(BrandTheme.PaperRuleDark)
                    ),

                    // Financial breakdown (right-aligned)
                    VStack(4,
                        PaperRow("SUB TOTAL", $"{bill.Subtotal:N2}", BrandTheme.PaperInkMuted),
                        BoxView().HeightRequest(0.7).Color(BrandTheme.PaperRule),
                        PaperRow("DISCOUNT", bill.Discount > 0 ? $"-{bill.Discount:N2}" : "0.00", bill.Discount > 0 ? BrandTheme.PaperDanger : BrandTheme.PaperInkLight),
                        BoxView().HeightRequest(0.7).Color(BrandTheme.PaperRule),
                        bill.DeliveryCharge > 0 ? PaperRow("DELIVERY CHARGE", $"{bill.DeliveryCharge:N2}", BrandTheme.PaperInkMuted) : null,
                        bill.DeliveryCharge > 0 ? BoxView().HeightRequest(0.7).Color(BrandTheme.PaperRule) : null,
                        PaperRow("INVOICE TOTAL", $"{bill.Total:N2}", BrandTheme.PaperInk),
                        BoxView().HeightRequest(0.7).Color(BrandTheme.PaperRule),
                        PaperRow("PREVIOUS DUES", $"{bill.PreviousDue:N2}", BrandTheme.PaperInkMuted),
                        BoxView().HeightRequest(0.7).Color(BrandTheme.PaperRule),
                        PaperRow("GRAND TOTAL", $"{(bill.Total + bill.PreviousDue):N2}", BrandTheme.PaperInk, bold: true),
                        BoxView().HeightRequest(0.7).Color(BrandTheme.PaperRule),
                        PaperRow("PAYMENT", $"{collectedPaid:N2}", BrandTheme.PaperInkMuted),
                        showBreakdown && collectedPayments.Length > 0
                            ? VStack(2,
                                collectedPayments.Select(p =>
                                    PaperRow($"   ↳ {PaymentMethods.DisplayName(p.Method)}", $"{p.Amount:N2}", BrandTheme.PaperInkLight, fontSize: 10))
                                .ToArray())
                            : null,
                        BoxView().HeightRequest(1.5).Color(BrandTheme.PaperRuleDark).Margin(0, 4, 0, 2),
                        codAmount > 0
                            ? PaperRow("CASH ON DELIVERY, COLLECT", $"{codAmount:N2} {currency}", BrandTheme.PaperWarn, bold: true, fontSize: 13)
                            : presentDue > 0
                                ? PaperRow("PRESENT DUES", $"{presentDue:N2} {currency}", BrandTheme.PaperSuccess, bold: true, fontSize: 13)
                                : bill.Tendered > bill.Paid
                                    ? PaperRow("CHANGE DUE", $"{(bill.Tendered - bill.Paid):N2} {currency}", BrandTheme.PaperSuccess, bold: true, fontSize: 13)
                                    : PaperRow("PAID IN FULL", $"0.00 {currency}", BrandTheme.PaperSuccess, bold: true, fontSize: 13),
                        codAmount > 0 && presentDue > 0
                            ? PaperRow("PRESENT DUES", $"{presentDue:N2} {currency}", BrandTheme.PaperSuccess, bold: true, fontSize: 11)
                            : null
                    )
                    .WidthRequest(compact ? double.NaN : 310)
                    .HEnd()
                    .Margin(0, 6, 0, 0),

                    // Closing / Thank you / Signatures
                    BoxView().HeightRequest(1).Color(BrandTheme.PaperRule).Margin(0, 12, 0, 4),
                    Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                        VStack(4,
                            Label("Thank you!")
                                .TextColor(BrandTheme.PaperInk)
                                .FontSize(22),
                            !string.IsNullOrWhiteSpace(bill.Notes)
                                ? Label(bill.Notes).TextColor(BrandTheme.PaperInkMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap)
                                : null,
                            Label(footerText)
                                .TextColor(BrandTheme.PaperInkLight)
                                .FontSize(10)
                                .LineBreakMode(LineBreakMode.WordWrap)
                        )
                        .GridRow(0)
                        .GridColumn(0),

                        HStack(20,
                            VStack(4,
                                BoxView().HeightRequest(1).WidthRequest(120).Color(BrandTheme.PaperBorder),
                                Label("Customer Signature").TextColor(BrandTheme.PaperInkLight).FontSize(9).FontAttributes(FontAttributes.Bold).HCenter()
                            ),
                            VStack(4,
                                BoxView().HeightRequest(1).WidthRequest(135).Color(BrandTheme.PaperBorder),
                                Label("Authorized Seal & Signature").TextColor(BrandTheme.PaperInkLight).FontSize(9).FontAttributes(FontAttributes.Bold).HCenter()
                            )
                        )
                        .Margin(0, compact ? 24 : 32, 0, 0)
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 1)
                    )
                    .RowSpacing(10)
                    .ColumnSpacing(16)
                )
                .Padding(compact ? 14 : 28)
            )
            .BackgroundColor(BrandTheme.LabelPaperBg)
            .Stroke(BrandTheme.PaperBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(8))
            .MaximumWidthRequest(800)
            .HCenter();

        VisualNode RenderThermalSheet() =>
            Border(
                VStack(8,
                    bill.IsVoided
                        ? Border(
                            Label("*** VOIDED TRANSACTION ***")
                                .TextColor(BrandTheme.PaperDanger)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .Padding(6, 4)
                        )
                        .BackgroundColor(BrandTheme.PaperDangerBg)
                        .Stroke(BrandTheme.PaperDanger)
                        .StrokeThickness(1)
                        : null,

                    VStack(2,
                        Label(storeName.ToUpperInvariant())
                            .TextColor(BrandTheme.PaperInk)
                            .FontSize(16)
                            .FontAttributes(FontAttributes.Bold)
                            .HCenter(),
                        !string.IsNullOrWhiteSpace(profile?.StoreAddress)
                            ? Label(profile.StoreAddress.Trim()).TextColor(BrandTheme.PaperInkMuted).FontSize(10).HCenter()
                            : null,
                        !string.IsNullOrWhiteSpace(profile?.StorePhone)
                            ? Label($"Phone: {profile.StorePhone.Trim()}").TextColor(BrandTheme.PaperInk).FontSize(10).HCenter()
                            : null,
                        !string.IsNullOrWhiteSpace(profile?.StoreEmail)
                            ? Label(profile.StoreEmail.Trim()).TextColor(BrandTheme.PaperInkLight).FontSize(10).HCenter()
                            : null,
                        Label("MINI INVOICE")
                            .TextColor(BrandTheme.PaperInk)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold)
                            .Margin(0, 6, 0, 2)
                            .HCenter(),
                        BoxView().HeightRequest(1).Color(BrandTheme.PaperBorder),
                        Label($"Sold by: {bill.Cashier}").TextColor(BrandTheme.PaperInkMuted).FontSize(10).HCenter(),
                        Label(localTime.ToString("dd.MM.yyyy hh:mm:ss tt", CultureInfo.InvariantCulture)).TextColor(BrandTheme.PaperInkMuted).FontSize(10).HCenter(),
                        !string.IsNullOrWhiteSpace(bill.DeliveryCourier)
                            ? Label($"Courier: {bill.DeliveryCourier}").TextColor(BrandTheme.PaperInk).FontSize(10).HCenter()
                            : null,
                        !string.IsNullOrWhiteSpace(bill.TrackingNumber)
                            ? Label($"Tracking: {bill.TrackingNumber}").TextColor(BrandTheme.PaperInk).FontSize(10).HCenter()
                            : null
                    ),

                    BoxView().HeightRequest(1).Color(BrandTheme.PaperRuleDark),
                    Grid("Auto", "*,44,72",
                        Label("Item").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).GridColumn(0),
                        Label("Qty").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.Center).GridColumn(1),
                        Label("Total").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(2)
                    ),
                    BoxView().HeightRequest(1).Color(BrandTheme.PaperRuleDark),

                    VStack(6,
                        bill.Lines.Select(line =>
                            Grid("Auto", "*,44,72",
                                VStack(1,
                                    Label(line.Name).TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).LineBreakMode(LineBreakMode.WordWrap),
                                    !string.IsNullOrWhiteSpace(line.Warranty)
                                        ? Label($"W: {line.Warranty}").TextColor(BrandTheme.PaperAccent).FontSize(9)
                                        : null
                                ).GridColumn(0),
                                Label(line.Quantity.ToString("0.###", CultureInfo.InvariantCulture)).TextColor(BrandTheme.PaperInk).FontSize(10).HorizontalTextAlignment(TextAlignment.Center).GridColumn(1),
                                Label(line.Total < 0 ? $"-{Math.Abs(line.Total):N2}" : $"{line.Total:N2}").TextColor(BrandTheme.PaperInk).FontSize(10).FontAttributes(FontAttributes.Bold).HorizontalTextAlignment(TextAlignment.End).GridColumn(2)
                            ))
                        .Cast<VisualNode>()
                        .ToArray()
                    ),

                    BoxView().HeightRequest(1).Color(BrandTheme.PaperRuleDark),
                    PaperRow("Sub Total", $"{bill.Subtotal:N2}", BrandTheme.PaperInkMuted, fontSize: 10),
                    PaperRow("Discount", bill.Discount > 0 ? $"-{bill.Discount:N2}" : "0.00", bill.Discount > 0 ? BrandTheme.PaperDanger : BrandTheme.PaperInkLight, fontSize: 10),
                    bill.DeliveryCharge > 0 ? PaperRow("Delivery Charge", $"{bill.DeliveryCharge:N2}", BrandTheme.PaperInkMuted, fontSize: 10) : null,
                    PaperRow("Invoice Total", $"{bill.Total:N2}", BrandTheme.PaperInk, bold: true, fontSize: 12),
                    bill.PreviousDue > 0 ? PaperRow("Previous Dues", $"{bill.PreviousDue:N2}", BrandTheme.PaperInkMuted, fontSize: 10) : null,
                    collectedPaid != 0 ? PaperRow("Paid", $"{collectedPaid:N2}", BrandTheme.PaperInkMuted, fontSize: 10) : null,
                    showBreakdown && collectedPayments.Length > 0
                        ? VStack(2,
                            collectedPayments.Select(p => PaperRow($"  ↳ {PaymentMethods.DisplayName(p.Method)}", $"{p.Amount:N2}", BrandTheme.PaperInkLight, fontSize: 9))
                            .ToArray())
                        : null,
                    codAmount > 0 ? PaperRow("COD, Collect", $"{codAmount:N2}", BrandTheme.PaperWarn, bold: true, fontSize: 11) : null,
                    presentDue > 0
                        ? PaperRow("Present Dues", $"{presentDue:N2} {currency}", BrandTheme.PaperSuccess, bold: true, fontSize: 11)
                        : bill.Tendered > bill.Paid
                            ? PaperRow("Change Due", $"{(bill.Tendered - bill.Paid):N2} {currency}", BrandTheme.PaperInk, bold: true, fontSize: 10)
                            : null,

                    !string.IsNullOrWhiteSpace(footerText)
                        ? Label(footerText)
                            .TextColor(BrandTheme.PaperInkLight)
                            .FontSize(9)
                            .HorizontalTextAlignment(TextAlignment.Center)
                            .LineBreakMode(LineBreakMode.WordWrap)
                            .Margin(0, 6, 0, 0)
                        : null,

                    new BarcodeView()
                        .Value($"POS {bill.Id}")
                        .PixelWidth(320)
                        .PixelHeight(84)
                        .WidthRequest(220)
                        .HeightRequest(56)
                        .HCenter()
                        .Margin(0, 6, 0, 0),
                    Label($"POS {bill.Id}")
                        .TextColor(BrandTheme.PaperInk)
                        .FontSize(11)
                        .FontAttributes(FontAttributes.Bold)
                        .HCenter()
                )
                .Padding(18)
            )
            .BackgroundColor(BrandTheme.LabelPaperBg)
            .Stroke(BrandTheme.PaperBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(8))
            .WidthRequest(compact ? double.NaN : 332)
            .MaximumWidthRequest(340)
            .HCenter();

        if (showAdminEdit)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("sale")
                    .RecordId(bill.Id)
                    .Tier(_tier)
                    .OnClose(() => setShowAdminEdit(false))
                    .OnChanged(_result =>
                    {
                        _ = LoadBillAsync(bill.Id);
                        _onVoided?.Invoke(bill);
                    })
            ).WithKey($"bill:admin-edit:{bill.Id}");
        }

        return Grid("Auto,Auto,*", "*",
            // Row 0: Wrapping Action Toolbar
            UiHelpers.Card(
                VStack(8,
                    new ShinyFlexLayout(
                        new VisualNode?[]
                        {
                            UiHelpers.SegmentedTabs(
                                [("a4", "Full A4 Invoice"), ("thermal", "Thermal Receipt (80mm)")],
                                viewMode,
                                setViewMode),

                            _onClose is not null
                                ? new ShinyButton()
                                    .Text("New Sale")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(36)
                                    .OnClicked(_onClose)
                                : null,

                            !bill.IsVoided
                                ? (VisualNode)new ShinyButton()
                                    .Text(printing ? "Preparing…" : (viewMode == "thermal" ? "Print 80mm (⌘P)" : "Print A4 (⌘P)"))
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(printing)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = PrintPdfAsync(viewMode))
                                : new PillView()
                                    .Text("Printing Disabled (Voided)")
                                    .Type(PillType.Critical)
                                    .FontSize(10)
                                    .VCenter(),

                            !bill.IsVoided
                                ? new ShinyButton()
                                    .Text(viewMode == "thermal" ? "Print A4" : "Print 80mm")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .IsEnabled(!printing)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = PrintPdfAsync(viewMode == "thermal" ? "a4" : "thermal"))
                                : null,

                            new ShinyButton()
                                .Text("Save PDF")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .IsEnabled(!printing)
                                .HeightRequest(36)
                                .OnClicked(SavePdfAsync),

                            new ShinyButton()
                                .Text("Share Text")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(36)
                                .OnClicked(async () =>
                                {
                                    var shared = await _essentials.ShareTextAsync($"Receipt #{bill.Id}", FormatReceipt80mm(bill));
                                    if (_toaster is not null)
                                    {
                                        await _toaster.InfoAsync(shared ? "Receipt text shared" : "Receipt text copied to clipboard");
                                    }
                                }),

                            new ShinyButton()
                                .Text("WhatsApp")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(36)
                                .OnClicked(async () =>
                                {
                                    var res = await _whatsApp.OpenWhatsAppAsync(bill.CustomerPhone, FormatReceipt80mm(bill));
                                    if (res.IsFailure && _toaster is not null)
                                    {
                                        await _toaster.DangerAsync($"WhatsApp failed: {res.UserMessage()}");
                                    }
                                }),

                            new ShinyButton()
                                .Text("Copy #")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(36)
                                .OnClicked(async () =>
                                {
                                    await _essentials.CopyTextAsync(bill.Number);
                                    if (_toaster is not null) await _toaster.InfoAsync($"Copied {bill.Number}");
                                }),

                            bill.CanVoid && !bill.IsVoided
                                ? new ShinyButton()
                                    .Text(voiding ? "Voiding…" : "Void Sale")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .IsBusy(voiding)
                                    .IsEnabled(!voiding)
                                    .HeightRequest(36)
                                    .OnClicked(VoidSaleAsync)
                                : null,

                            targetId.HasValue && targetId.Value > 0
                                ? new ShinyButton()
                                    .Text(loading ? "Refreshing…" : "Refresh")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .IsBusy(loading)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = LoadBillAsync(targetId.Value))
                                : null,

                            canManageUsers
                                ? new ShinyButton()
                                    .Text("Edit / Void Record")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(36)
                                    .OnClicked(() => setShowAdminEdit(true))
                                : null
                        }.OfType<VisualNode>().ToArray())
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(8)
                    .RowSpacing(8)
                    .JustifyContent(FlexJustify.Start)
                    .AlignItems(FlexAlignItems.Center)
                ),
                padding: 12
            )
            .GridRow(0),

            // Row 1: Status Banners (Error / Voided / Pending Delivery / Delivery Returned)
            (error is not null || bill.IsVoided || bill.IsPendingDelivery || bill.IsDeliveryReturned)
                ? VStack(6,
                    error is not null ? UiHelpers.ErrorBanner(error) : null,
                    bill.IsVoided
                        ? Border(
                            HStack(10,
                                new PillView().Text("VOIDED").Type(PillType.Critical).FontSize(10).VCenter(),
                                Label($"Transaction voided / reversed{(bill.VoidedAt is not null ? $" on {bill.VoidedAt.Value.ToLocalTime():dd MMM yyyy, HH:mm}" : "")}. All inventory and payment postings were reversed.")
                                    .TextColor(BrandTheme.DangerSoftFg)
                                    .FontSize(12)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                                    .VCenter()
                            ).Padding(12, 10)
                        )
                        .BackgroundColor(BrandTheme.DangerSoft)
                        .Stroke(BrandTheme.DangerSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : bill.IsPendingDelivery
                            ? Border(
                                HStack(10,
                                    new PillView().Text("IN TRANSIT").Type(PillType.Warning).FontSize(10).VCenter(),
                                    Label("Pending Delivery — inventory is reserved for courier delivery. Revenue and customer ledger post once marked delivered.")
                                        .TextColor(BrandTheme.WarningSoftFg)
                                        .FontSize(12)
                                        .LineBreakMode(LineBreakMode.WordWrap)
                                        .VCenter()
                                ).Padding(12, 10)
                            )
                            .BackgroundColor(BrandTheme.WarningSoft)
                            .Stroke(BrandTheme.WarningSoftBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : bill.IsDeliveryReturned
                                ? Border(
                                    HStack(10,
                                        new PillView().Text("RETURNED (RTO)").Type(PillType.Critical).FontSize(10).VCenter(),
                                        Label($"Delivery returned{(bill.DeliveryReturnedAt is not null ? $" on {bill.DeliveryReturnedAt.Value.ToLocalTime():dd MMM yyyy, HH:mm}" : "")}. Refund: {bill.DeliveryReturnRefund:N2} · Courier: {bill.DeliveryReturnCourierCost:N2} · Fine: {bill.DeliveryReturnFine:N2}")
                                            .TextColor(BrandTheme.DangerSoftFg)
                                            .FontSize(12)
                                            .LineBreakMode(LineBreakMode.WordWrap)
                                            .VCenter()
                                    ).Padding(12, 10)
                                )
                                .BackgroundColor(BrandTheme.DangerSoft)
                                .Stroke(BrandTheme.DangerSoftBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                : null
                )
                .GridRow(1)
                : BoxView().HeightRequest(0).GridRow(1),

            // Row 2: Scrollable White-Paper Preview
            ScrollView(
                VStack(12,
                    (viewMode == "thermal" ? RenderThermalSheet() : RenderA4Sheet()).WithKey($"bill-sheet:{viewMode}:{bill.Id}")
                )
                .Padding(4, 4, 4, 24)
            )
            .GridRow(2)
        )
        .RowSpacing(10);
    }
}
