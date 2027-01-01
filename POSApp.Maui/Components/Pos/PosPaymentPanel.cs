using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

internal sealed record SplitTenderRow(Guid Id, PaymentMethod Method, string AmountText);

internal static class PosPaymentPanel
{
    private static readonly (string Label, PaymentMethod Method)[] MethodChoices =
    [
        ("Cash", PaymentMethod.Cash),
        ("Card", PaymentMethod.Card),
        ("Wallet", PaymentMethod.MobileWallet),
        ("Bank", PaymentMethod.BankTransfer),
        ("COD", PaymentMethod.CashOnDelivery)
    ];

    public static decimal ParseAmount(string? text) =>
        decimal.TryParse(text?.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

    public static string ShortMethodName(PaymentMethod method) => method switch
    {
        PaymentMethod.MobileWallet => "Wallet",
        PaymentMethod.BankTransfer => "Bank",
        PaymentMethod.CashOnDelivery => "COD",
        _ => method.ToString()
    };

    public static VisualNode Render(
        string currency,
        decimal grandTotal,
        bool isSplit,
        Action<bool> onSetSplit,
        PaymentMethod paymentMethod,
        Action<PaymentMethod> onSetPaymentMethod,
        string paymentText,
        Action<string> onSetPaymentText,
        IReadOnlyList<SplitTenderRow> splitRows,
        Action<List<SplitTenderRow>> onSetSplitRows,
        bool onlineDeliveryEnabled,
        bool requiresDelivery,
        Action<bool> onToggleDelivery,
        string deliveryChargeText,
        Action<string> onSetDeliveryChargeText,
        string deliveryCourier,
        Action<string> onSetDeliveryCourier,
        string trackingNumber,
        Action<string> onSetTrackingNumber,
        decimal previousDue = 0m)
    {
        var isRefund = grandTotal < 0m;
        var absInvoiceTotal = Math.Abs(grandTotal);
        var payableTotal = isRefund
            ? absInvoiceTotal
            : Math.Max(0m, grandTotal + Math.Max(0m, previousDue));

        var availableMethods = onlineDeliveryEnabled && requiresDelivery && !isRefund
            ? MethodChoices
            : MethodChoices.Where(m => m.Method != PaymentMethod.CashOnDelivery).ToArray();

        // Explicit 0 or cleared "" stays 0 (credit/due sale) — never snaps back to full total!
        var singleTendered = string.IsNullOrWhiteSpace(paymentText)
            ? 0m
            : ParseAmount(paymentText);
        var singleBalance = isRefund
            ? singleTendered - absInvoiceTotal
            : singleTendered - payableTotal;

        var splitPaid = splitRows.Sum(r => ParseAmount(r.AmountText));
        var splitRemaining = Math.Max(0m, payableTotal - splitPaid);
        var splitChange = Math.Max(0m, splitPaid - payableTotal);

        decimal[] BuildSmartBdtDenominations(decimal target)
        {
            if (target <= 0m) return [];
            var steps = new[] { 50m, 100m, 500m, 1000m, 2000m };
            var results = new List<decimal>();
            foreach (var step in steps)
            {
                var rounded = Math.Ceiling(target / step) * step;
                if (rounded > target && !results.Contains(rounded))
                {
                    results.Add(rounded);
                }
            }
            foreach (var fixedBill in steps)
            {
                if (fixedBill > target && !results.Contains(fixedBill))
                {
                    results.Add(fixedBill);
                }
            }
            return results.OrderBy(v => v).Take(5).ToArray();
        }

        var smartBills = isRefund ? [] : BuildSmartBdtDenominations(payableTotal);

        void UpdateSplitRow(Guid id, string nextText)
        {
            var next = splitRows.Select(r => r.Id == id ? r with { AmountText = nextText } : r).ToList();
            onSetSplitRows(next);
        }

        void RemoveSplitRow(Guid id)
        {
            var next = splitRows.Where(r => r.Id != id).ToList();
            onSetSplitRows(next);
        }

        void AddSplitRow(PaymentMethod method)
        {
            var next = splitRows.ToList();
            var defaultAmount = splitRemaining > 0m ? splitRemaining.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            next.Add(new SplitTenderRow(Guid.NewGuid(), method, defaultAmount));
            onSetSplitRows(next);
        }

        void FillRemaining()
        {
            if (payableTotal <= 0m) return;
            var next = splitRows.ToList();
            if (next.Count == 0)
            {
                next.Add(new SplitTenderRow(Guid.NewGuid(), PaymentMethod.Cash, payableTotal.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            else
            {
                var otherPaid = next.Take(next.Count - 1).Sum(r => ParseAmount(r.AmountText));
                var needed = Math.Max(0m, payableTotal - otherPaid);
                var last = next[^1];
                next[^1] = last with { AmountText = needed.ToString("0.##", CultureInfo.InvariantCulture) };
            }
            onSetSplitRows(next);
        }

        return VStack(10,
            // Payment Mode ButtonGroup + optional Delivery toggle chip
            Grid("Auto", "*,Auto",
                new ButtonGroup(
                [
                    new ShinyButton().Text("Single").HeightRequest(34),
                    new ShinyButton().Text("Split").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(isSplit ? 1 : 0)
                .OnSelectionChanged((_, e) =>
                {
                    var nextSplit = e.SelectedIndex == 1;
                    if (nextSplit != isSplit)
                    {
                        onSetSplit(nextSplit);
                        if (nextSplit && splitRows.Count == 0 && payableTotal > 0m)
                        {
                            var safeMethod = paymentMethod == PaymentMethod.CashOnDelivery && (!onlineDeliveryEnabled || !requiresDelivery || isRefund)
                                ? PaymentMethod.Cash
                                : paymentMethod;
                            onSetSplitRows([new SplitTenderRow(Guid.NewGuid(), safeMethod, payableTotal.ToString("0.##", CultureInfo.InvariantCulture))]);
                        }
                    }
                })
                .GridColumn(0),

                onlineDeliveryEnabled && !isRefund
                    ? UiHelpers.Chip(requiresDelivery ? "Delivery ON" : "Delivery", requiresDelivery, () => onToggleDelivery(!requiresDelivery))
                        .Margin(8, 0, 0, 0)
                        .VCenter()
                        .GridColumn(1)
                    : null
            ),

            // Delivery section (when toggled on)
            requiresDelivery && !isRefund
                ? Border(
                    VStack(8,
                        HStack(6,
                            new PillView().Text("Delivery Order").Type(PillType.Info).FontSize(10).VCenter(),
                            Label("Applied to total and saved on receipt")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                        ),
                        Grid("Auto", "*,*",
                            new ShinyTextEntry()
                                .Placeholder("Delivery Charge")
                                .Text(deliveryChargeText)
                                .OnTextChanged((_, e) => onSetDeliveryChargeText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder("Courier")
                                .Text(deliveryCourier)
                                .OnTextChanged((_, e) => onSetDeliveryCourier(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .GridColumn(1)
                        )
                        .ColumnSpacing(8),
                        new ShinyTextEntry()
                            .Placeholder("Tracking # (optional)")
                            .Text(trackingNumber)
                            .OnTextChanged((_, e) => onSetTrackingNumber(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40)
                    )
                    .Padding(10)
                )
                .BackgroundColor(BrandTheme.SkySoft)
                .Stroke(BrandTheme.SkySoftBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                : null,

            // Single vs Split body
            !isSplit
                ? VStack(10,
                    new ShinyTextEntry()
                        .Placeholder(isRefund ? $"Refund Paid ({absInvoiceTotal:0.##})" : $"Tendered (0 for due, {payableTotal:0.##} full)")
                        .Text(paymentText)
                        .OnTextChanged((_, e) => onSetPaymentText(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42),

                    new ShinyFlexLayout([
                        ..availableMethods.Select(m =>
                            UiHelpers.Chip(m.Label, paymentMethod == m.Method, () => onSetPaymentMethod(m.Method)))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                    new ShinyFlexLayout(
                        ((Func<VisualNode[]>)(() =>
                        {
                            var chips = new List<VisualNode>
                            {
                                UiHelpers.Chip(isRefund ? "Full Refund" : "Exact",
                                    !string.IsNullOrWhiteSpace(paymentText) && singleTendered == absInvoiceTotal,
                                    () => onSetPaymentText(absInvoiceTotal.ToString("0.##", CultureInfo.InvariantCulture)))
                            };
                            if (!isRefund && previousDue > 0m)
                            {
                                chips.Add(UiHelpers.Chip("Total Due",
                                    !string.IsNullOrWhiteSpace(paymentText) && singleTendered == payableTotal,
                                    () => onSetPaymentText(payableTotal.ToString("0.##", CultureInfo.InvariantCulture))));
                            }
                            chips.Add(UiHelpers.Chip("Due ৳0",
                                !string.IsNullOrWhiteSpace(paymentText) && singleTendered == 0m,
                                () => onSetPaymentText("0")));
                            foreach (var billAmt in smartBills)
                            {
                                chips.Add(UiHelpers.Chip(
                                    $"৳{billAmt:N0}",
                                    !string.IsNullOrWhiteSpace(paymentText) && singleTendered == billAmt,
                                    () => onSetPaymentText(billAmt.ToString("0.##", CultureInfo.InvariantCulture))));
                            }
                            if (!string.IsNullOrWhiteSpace(paymentText) && singleTendered > 0m)
                            {
                                chips.Add(UiHelpers.Chip("Clear", false, () => onSetPaymentText("0")));
                            }
                            return chips.ToArray();
                        }))())
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                    // Change Due / Balance Due inset panel
                    Border(
                        Grid("Auto", "*,Auto",
                            Label(isRefund
                                    ? (singleBalance >= 0m ? "REFUND COMPLETE" : "CREDIT TO CUSTOMER")
                                    : (singleBalance >= 0m ? "CHANGE DUE" : "BALANCE DUE"))
                                .TextColor(singleBalance >= 0m ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label(UiHelpers.Money(Math.Abs(singleBalance), currency))
                                .TextColor(singleBalance >= 0m ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg)
                                .FontSize(18)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                        )
                        .Padding(14, 11)
                    )
                    .BackgroundColor(singleBalance >= 0m ? BrandTheme.SuccessSoft : BrandTheme.WarningSoft)
                    .Stroke(singleBalance >= 0m ? BrandTheme.SuccessSoftBorder : BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                )
                : VStack(8,
                    splitRows.Count == 0
                        ? UiHelpers.EmptyState("No split tenders", "Add a payment method below or tap Fill Remaining.")
                        : VStack(8,
                            splitRows.Select(row =>
                                Border(
                                    Grid("Auto", "Auto,*,Auto",
                                        new PillView()
                                            .Text(ShortMethodName(row.Method))
                                            .Type(PillType.Info)
                                            .FontSize(10)
                                            .VCenter()
                                            .GridColumn(0),

                                        new ShinyTextEntry()
                                            .Placeholder("Amount")
                                            .Text(row.AmountText)
                                            .OnTextChanged((_, e) => UpdateSplitRow(row.Id, e.NewTextValue ?? string.Empty))
                                            .HeightRequest(40)
                                            .Margin(8, 0)
                                            .VCenter()
                                            .GridColumn(1),

                                        Border(
                                            Label("×")
                                                .TextColor(BrandTheme.Danger)
                                                .FontSize(15)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HCenter()
                                                .VCenter()
                                        )
                                        .WidthRequest(32)
                                        .HeightRequest(36)
                                        .BackgroundColor(BrandTheme.DangerSoft)
                                        .Stroke(BrandTheme.DangerSoftBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(8))
                                        .OnTapped(() => RemoveSplitRow(row.Id))
                                        .VCenter()
                                        .GridColumn(2)
                                    )
                                    .Padding(8, 6)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
                        ),

                    new ShinyFlexLayout([
                        new ShinyButton()
                            .Text("Fill Remaining")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(32)
                            .OnClicked(FillRemaining),
                        ..availableMethods.Select(m =>
                            UiHelpers.Chip($"+ {m.Label}", false, () => AddSplitRow(m.Method)))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                    // Live Paid / Remaining / Change Due bar
                    Border(
                        Grid("Auto", "*,*,*",
                            VStack(1,
                                Label(isRefund ? "REFUNDED" : "PAID")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(9)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(UiHelpers.Money(splitPaid, currency))
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                            )
                            .GridColumn(0),
                            VStack(1,
                                Label("REMAINING")
                                    .TextColor(splitRemaining > 0m ? BrandTheme.WarningSoftFg : BrandTheme.TextMuted)
                                    .FontSize(9)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(UiHelpers.Money(splitRemaining, currency))
                                    .TextColor(splitRemaining > 0m ? BrandTheme.WarningSoftFg : BrandTheme.TextPrimary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                            )
                            .GridColumn(1),
                            VStack(1,
                                Label(isRefund ? "OVER" : "CHANGE DUE")
                                    .TextColor(splitChange > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextMuted)
                                    .FontSize(9)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(UiHelpers.Money(splitChange, currency))
                                    .TextColor(splitChange > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextPrimary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                            )
                            .GridColumn(2)
                        )
                        .ColumnSpacing(8)
                        .Padding(12, 9)
                    )
                    .BackgroundColor(splitRemaining > 0m ? BrandTheme.WarningSoft : BrandTheme.SuccessSoft)
                    .Stroke(splitRemaining > 0m ? BrandTheme.WarningSoftBorder : BrandTheme.SuccessSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                )
        );
    }
}
