using System.Globalization;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using FlexWrap = Microsoft.Maui.Layouts.FlexWrap;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components.Reports;

internal static class ReportPageChrome
{
    public const int DefaultPageSize = 30;

    public static double EstimateDataGridHeight(int rowCount, bool dense = false, bool hasSummary = false)
    {
        if (rowCount <= 0) return 180;
        var headerHeight = 40;
        var rowHeight = dense ? 38 : 44;
        var summaryHeight = hasSummary ? 42 : 0;
        return headerHeight + (rowCount * rowHeight) + summaryHeight + 12;
    }

    public static readonly (string Key, string Label)[] Periods =
    [
        ("today", "Today"),
        ("week", "7 Days"),
        ("month", "This Month"),
        ("lastmonth", "Last Month"),
        ("year", "This Year"),
        ("custom", "Custom")
    ];

    public static bool TryParseDate(string? raw, out DateOnly date) =>
        DateOnly.TryParseExact(
            raw?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    public static (DateOnly Start, DateOnly End) ResolveDateRange(
        string period,
        DateOnly? customStart = null,
        DateOnly? customEnd = null)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var first = new DateOnly(today.Year, today.Month, 1);

        if (period == "custom")
        {
            var s = customStart ?? first;
            var e = customEnd ?? today;
            return s <= e ? (s, e) : (e, s);
        }

        return period switch
        {
            "today" => (today, today),
            "week" => (today.AddDays(-6), today),
            "lastmonth" => (first.AddMonths(-1), first.AddDays(-1)),
            "year" => (new DateOnly(today.Year, 1, 1), today),
            _ => (first, today)
        };
    }

    public static string PeriodLabel(
        string period,
        DateOnly? customStart = null,
        DateOnly? customEnd = null)
    {
        if (period == "custom")
        {
            var (s, e) = ResolveDateRange("custom", customStart, customEnd);
            return $"{s:MMM d, yyyy} – {e:MMM d, yyyy}";
        }

        foreach (var (key, label) in Periods)
        {
            if (key == period) return label;
        }
        return "This Month";
    }

    public static async Task ExportAsync(
        IReportsClient reportsClient,
        DeviceEssentials essentials,
        IToaster? toaster,
        string kind,
        string format,
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        int? supplierId = null,
        int? categoryId = null,
        string? search = null,
        string? sort = null,
        int? id = null,
        bool includeVoided = false,
        string? reason = null,
        IReadOnlyList<string>? columns = null)
    {
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var effectivePeriod = period == "custom" ? null : period;
            var (bytes, fileName) = await reportsClient.DownloadExportAsync(
                kind: kind,
                period: effectivePeriod,
                start: start,
                end: end,
                locationId: locationId,
                supplierId: supplierId,
                categoryId: categoryId,
                search: string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                sort: sort,
                format: format,
                id: id,
                includeVoided: includeVoided,
                columns: columns,
                reason: reason,
                ct: CancellationToken.None);

            if (bytes.Length == 0)
            {
                if (toaster is not null) await toaster.InfoAsync("Export returned no data.");
                return;
            }

            var safeName = string.IsNullOrWhiteSpace(fileName)
                ? $"{kind}.{format}"
                : fileName;

            var shared = await essentials.SaveAndShareFileAsync(safeName, bytes, $"Export {safeName}");
            if (toaster is not null)
            {
                await toaster.InfoAsync(shared ? $"Exported {safeName}" : $"{safeName} copied to clipboard");
            }
        });
        if (res.IsFailure && !res.IsCanceled() && toaster is not null)
        {
            await toaster.DangerAsync($"Export failed: {res.UserMessage()}");
        }
    }

    public static async Task PrintPdfAsync(
        NativePrintService printer,
        AppDataCache cache,
        AppBrandConfig brand,
        IToaster? toaster,
        ReportPrintDocument doc,
        string fileStem)
    {
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var profile = cache.Get<AppCustomizationSettings>("store:profile");
            var pdfBytes = InvoicePdfRenderer.RenderReportTablePdf(doc, profile, brand);
            var safeStem = string.Concat(fileStem.Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_'));
            var fileName = $"{safeStem}_{DateTime.Now:yyyyMMdd_HHmm}.pdf";
            var ok = await printer.PrintPdfAsync(pdfBytes, fileName, doc.Title);
            if (toaster is not null)
            {
                if (ok) await toaster.SuccessAsync($"Opened print dialog for {doc.Title}");
                else await toaster.InfoAsync("Print cancelled or unavailable");
            }
        });
        if (res.IsFailure && !res.IsCanceled() && toaster is not null)
        {
            await toaster.DangerAsync($"Print PDF failed: {res.UserMessage()}");
        }
    }

    public static VisualNode Header(
        string title,
        string subtitle,
        Action onBack,
        Func<Task> onRefresh,
        Func<Task>? onShare,
        bool loading,
        string refreshLabel = "Refresh",
        Func<Task>? onExportCsv = null,
        Func<Task>? onExportJson = null,
        bool exporting = false,
        LayoutTier tier = LayoutTier.Desktop,
        Func<Task>? onPrintPdf = null,
        bool printing = false)
    {
        var actions = new List<VisualNode>
        {
            new ShinyButton()
                .Text(refreshLabel)
                .Type(ButtonType.Secondary)
                .Appearance(ButtonAppearance.Outlined)
                .HeightRequest(36)
                .IsBusy(loading)
                .OnClicked(async () => await onRefresh())
        };

        if (onPrintPdf is not null)
        {
            actions.Add(
                new ShinyButton()
                    .Text(printing ? "Printing…" : "Print PDF (⌘P)")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Filled)
                    .HeightRequest(36)
                    .IsBusy(printing)
                    .OnClicked(async () => await onPrintPdf()));
        }

        if (onExportCsv is not null)
        {
            actions.Add(
                new ShinyButton()
                    .Text("CSV")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Tonal)
                    .HeightRequest(36)
                    .IsBusy(exporting)
                    .OnClicked(async () => await onExportCsv()));
        }

        if (onExportJson is not null)
        {
            actions.Add(
                new ShinyButton()
                    .Text("JSON")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Tonal)
                    .HeightRequest(36)
                    .IsBusy(exporting)
                    .OnClicked(async () => await onExportJson()));
        }

        if (onShare is not null)
        {
            actions.Add(
                new ShinyButton()
                    .Text("Share")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .HeightRequest(36)
                    .OnClicked(async () => await onShare()));
        }

        var actionBar = new ShinyFlexLayout(actions.ToArray())
            .Wrap(FlexWrap.Wrap)
            .ColumnSpacing(6)
            .RowSpacing(6);

        var titleBlock = Component.VStack(2,
            Component.Label(title)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(tier == LayoutTier.Phone ? 18 : 20)
                .FontAttributes(FontAttributes.Bold)
                .LineBreakMode(LineBreakMode.TailTruncation),
            Component.Label(subtitle)
                .TextColor(BrandTheme.TextMuted)
                .FontSize(12)
                .LineBreakMode(LineBreakMode.TailTruncation)
        );

        var backBtn = new ShinyButton()
            .Text("← Reports")
            .Type(ButtonType.Secondary)
            .Appearance(ButtonAppearance.Tonal)
            .HeightRequest(36)
            .OnClicked(onBack)
            .VCenter();

        if (tier == LayoutTier.Phone)
        {
            return Component.VStack(8,
                Component.Grid("Auto", "Auto,*",
                    backBtn.Margin(0, 0, 10, 0).GridColumn(0),
                    titleBlock.VCenter().GridColumn(1)
                ),
                actionBar
            );
        }

        return Component.Grid("Auto", "Auto,*,Auto",
            backBtn.Margin(0, 0, 12, 0).GridColumn(0),
            titleBlock.VCenter().GridColumn(1),
            actionBar.VCenter().Margin(12, 0, 0, 0).GridColumn(2)
        );
    }

    public static ScrollView PeriodBar(string period, Action<string> onChanged)
    {
        var idx = Math.Max(0, Array.FindIndex(Periods, p => p.Key == period));
        return Component.HScrollView(
            new ButtonGroup(
                Periods.Select(p =>
                    new ShinyButton()
                        .Text(p.Label)
                        .HeightRequest(36)
                        .FontSize(12)
                ).ToArray()
            )
            .SelectionMode(ButtonGroupSelectionMode.Single)
            .SelectedIndex(idx)
            .SelectedAppearance(ButtonAppearance.Filled)
            .UnselectedAppearance(ButtonAppearance.Outlined)
            .CornerRadius(10)
            .OnSelectionChanged(e =>
            {
                if (e.SelectedIndex >= 0 && e.SelectedIndex < Periods.Length)
                {
                    var next = Periods[e.SelectedIndex].Key;
                    if (next != period) onChanged(next);
                }
            })
        );
    }

    public static VisualNode CustomDateBar(
        string startText,
        string endText,
        Action<string> onStartChanged,
        Action<string> onEndChanged,
        Action onApply,
        string? validationError = null,
        LayoutTier tier = LayoutTier.Desktop)
    {
        DateOnly? parsedStart = TryParseDate(startText, out var sVal) ? sVal : null;
        DateOnly? parsedEnd = TryParseDate(endText, out var eVal) ? eVal : null;

        var startInput = new AppDatePicker()
            .Label("Start Date")
            .Value(parsedStart)
            .MaxDate(parsedEnd)
            .Compact()
            .OnDateChanged(d => onStartChanged(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

        var endInput = new AppDatePicker()
            .Label("End Date")
            .Value(parsedEnd)
            .MinDate(parsedStart)
            .Compact()
            .OnDateChanged(d => onEndChanged(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

        var applyBtn = new ShinyButton()
            .Text("Apply")
            .Type(ButtonType.Primary)
            .Appearance(ButtonAppearance.Filled)
            .HeightRequest(38)
            .OnClicked(onApply);

        VisualNode row = tier == LayoutTier.Phone
            ? Component.VStack(8,
                Component.Grid("Auto", "*,*",
                    startInput.GridColumn(0),
                    endInput.GridColumn(1)
                ).ColumnSpacing(8),
                applyBtn.HStart())
            : Component.Grid("Auto", "200,200,Auto",
                startInput.GridColumn(0),
                endInput.GridColumn(1),
                applyBtn.VEnd().GridColumn(2)
            ).ColumnSpacing(10);

        return Component.Border(
            Component.VStack(6,
                row,
                !string.IsNullOrWhiteSpace(validationError)
                    ? Component.Label(validationError)
                        .TextColor(BrandTheme.DangerSoftFg)
                        .FontSize(11)
                    : null
            )
            .Padding(12, 10)
        )
        .BackgroundColor(BrandTheme.CardElevated)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
    }

    public static (string Key, bool Desc) ParseSort(string? sort, string defaultKey = "date", bool defaultDesc = true)
    {
        if (string.IsNullOrWhiteSpace(sort)) return (defaultKey, defaultDesc);
        var trimmed = sort.Trim();
        if (trimmed.EndsWith("-desc", StringComparison.OrdinalIgnoreCase))
            return (trimmed[..^5], true);
        if (trimmed.EndsWith("_desc", StringComparison.OrdinalIgnoreCase))
            return (trimmed[..^5], true);
        return (trimmed, false);
    }

    public static string BuildSort(string key, bool desc) =>
        desc ? $"{key}-desc" : key;

    public static VisualNode ExportColumnsPanel(
        string title,
        IReadOnlyList<string> allColumns,
        IReadOnlySet<string> selectedColumns,
        Action<HashSet<string>> onSelectionChanged,
        Func<Task> onExportCsv,
        Func<Task> onExportJson,
        bool exporting)
    {
        return Component.Border(
            Component.VStack(8,
                Component.Grid("Auto", "*,Auto",
                    Component.Label(title)
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(11)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter()
                        .GridColumn(0),
                    Component.HStack(6,
                        UiHelpers.Chip("All", selectedColumns.Count == 0 || selectedColumns.Count == allColumns.Count, () =>
                            onSelectionChanged([])),
                        selectedColumns.Count > 0
                            ? UiHelpers.Chip($"{selectedColumns.Count} selected", true, () => { })
                            : null
                    ).GridColumn(1)
                ),
                new ShinyFlexLayout([
                    ..allColumns.Select(col =>
                    {
                        var isChecked = selectedColumns.Count == 0 || selectedColumns.Contains(col);
                        return UiHelpers.Chip(isChecked ? $"☑ {col}" : $"☐ {col}", isChecked, () =>
                        {
                            var next = selectedColumns.Count == 0
                                ? new HashSet<string>(allColumns, StringComparer.OrdinalIgnoreCase)
                                : new HashSet<string>(selectedColumns, StringComparer.OrdinalIgnoreCase);
                            if (next.Contains(col))
                            {
                                if (next.Count > 1) next.Remove(col);
                            }
                            else
                            {
                                next.Add(col);
                            }
                            onSelectionChanged(next.Count == allColumns.Count ? [] : next);
                        });
                    })
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),
                Component.HStack(8,
                    new ShinyButton()
                        .Text(exporting ? "Exporting…" : "Download CSV")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .HeightRequest(34)
                        .IsBusy(exporting)
                        .OnClicked(async () => await onExportCsv()),
                    new ShinyButton()
                        .Text("Download JSON")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(34)
                        .IsBusy(exporting)
                        .OnClicked(async () => await onExportJson())
                )
            )
            .Padding(12, 10)
        )
        .BackgroundColor(BrandTheme.CardElevated)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
    }

    public static VisualNode RowItemsModal(
        string title,
        string subtitle,
        IReadOnlyList<(string Name, string Meta, string RightTop, string? RightBottom)> items,
        Action onClose,
        string? primaryActionText = null,
        Action? onPrimaryAction = null) =>
        Component.Grid("*", "*",
            Component.BoxView()
                .Color(Color.FromArgb("#80000000"))
                .OnTapped(onClose),
            Component.Border(
                Component.VStack(10,
                    Component.Grid("Auto", "*,Auto",
                        Component.VStack(2,
                            Component.Label(title)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.TailTruncation),
                            Component.Label(subtitle)
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        ).GridColumn(0),
                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .OnClicked(onClose)
                            .GridColumn(1)
                    ),
                    Component.BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),
                    items.Count == 0
                        ? UiHelpers.EmptyState("No line items", "This record has no item breakdown.")
                        : Component.ScrollView(
                            Component.VStack(6,
                                items.Select(it =>
                                    Component.Border(
                                        Component.Grid("Auto", "*,Auto",
                                            Component.VStack(2,
                                                Component.Label(it.Name)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .LineBreakMode(LineBreakMode.WordWrap),
                                                Component.Label(it.Meta)
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(10)
                                                    .LineBreakMode(LineBreakMode.WordWrap)
                                            ).GridColumn(0),
                                            Component.VStack(1,
                                                Component.Label(it.RightTop)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HorizontalTextAlignment(TextAlignment.End),
                                                !string.IsNullOrWhiteSpace(it.RightBottom)
                                                    ? Component.Label(it.RightBottom!)
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .HorizontalTextAlignment(TextAlignment.End)
                                                    : null
                                            ).VCenter().Margin(8, 0, 0, 0).GridColumn(1)
                                        ).Padding(10, 8)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                            )
                        ).MaximumHeightRequest(340),
                    primaryActionText is not null && onPrimaryAction is not null
                        ? new ShinyButton()
                            .Text(primaryActionText)
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(38)
                            .HFill()
                            .OnClicked(onPrimaryAction)
                        : null
                ).Padding(14)
            )
            .MaximumWidthRequest(540)
            .HFill()
            .VCenter()
            .Margin(16)
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.CardRadius))
        );

    public static VisualNode LocationChips(
        IReadOnlyList<Lookup> locations,
        int? selectedLocationId,
        Action<int?> onChanged)
    {
        if (locations.Count == 0)
        {
            return Component.BoxView().WidthRequest(0).HeightRequest(0);
        }

        var chips = new List<VisualNode>
        {
            UiHelpers.Chip("All Locations", !selectedLocationId.HasValue, () => onChanged(null))
        };

        foreach (var loc in locations)
        {
            var locId = loc.Id;
            chips.Add(UiHelpers.Chip(loc.Name, selectedLocationId == locId, () => onChanged(locId)));
        }

        return new ShinyFlexLayout(chips.ToArray())
            .Wrap(FlexWrap.Wrap)
            .ColumnSpacing(6)
            .RowSpacing(6);
    }

    public static VisualNode LocationChips(
        IReadOnlyList<StockLocationOption> locations,
        int? selectedLocationId,
        Action<int?> onChanged) =>
        LocationChips(
            locations.Select(l => new Lookup(l.Id, l.Name)).ToList(),
            selectedLocationId,
            onChanged);

    public static VisualNode SearchBar(
        string text,
        string placeholder,
        Action<string> onChanged) =>
        new ShinyTextEntry()
            .Placeholder(placeholder)
            .Text(text)
            .HeightRequest(40)
            .OnTextChanged((_, e) => onChanged(e.NewTextValue ?? string.Empty));

    public static Border PaginationFooter(
        int page,
        int totalCount,
        int pageSize,
        Action<int> onPageChanged,
        bool loading = false)
    {
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)Math.Max(1, pageSize)));
        var safePage = Math.Clamp(page, 1, totalPages);

        return Component.Border(
            Component.Grid("Auto", "Auto,*,Auto",
                new ShinyButton()
                    .Text("← Prev")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(34)
                    .IsEnabled(!loading && safePage > 1)
                    .OnClicked(() =>
                    {
                        if (safePage > 1) onPageChanged(safePage - 1);
                    })
                    .GridColumn(0),

                Component.Label($"Page {safePage} of {totalPages} · {totalCount:N0} rows")
                    .TextColor(BrandTheme.TextSecondary)
                    .FontSize(12)
                    .FontAttributes(FontAttributes.Bold)
                    .HorizontalTextAlignment(TextAlignment.Center)
                    .VCenter()
                    .GridColumn(1),

                new ShinyButton()
                    .Text("Next →")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(34)
                    .IsEnabled(!loading && safePage < totalPages)
                    .OnClicked(() =>
                    {
                        if (safePage < totalPages) onPageChanged(safePage + 1);
                    })
                    .GridColumn(2)
            )
            .Padding(10, 8)
        )
        .BackgroundColor(BrandTheme.CardElevated)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
    }

    public static VisualNode KpiGrid(LayoutTier tier, params VisualNode[] tiles)
    {
        var valid = tiles.Where(t => t is not null).ToArray();
        if (valid.Length == 0)
        {
            return Component.BoxView().WidthRequest(0).HeightRequest(0);
        }

        if (tier == LayoutTier.Phone && valid.Length > 2)
        {
            var rows = new List<VisualNode>();
            for (var i = 0; i < valid.Length; i += 2)
            {
                var left = valid[i].GridColumn(0);
                VisualNode right = i + 1 < valid.Length
                    ? valid[i + 1].GridColumn(1)
                    : Component.BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1);
                rows.Add(Component.Grid("Auto", "*,*", left, right).ColumnSpacing(8));
            }
            return Component.VStack(8, rows.ToArray());
        }

        if (tier == LayoutTier.Tablet && valid.Length >= 4)
        {
            var rows = new List<VisualNode>();
            for (var i = 0; i < valid.Length; i += 2)
            {
                var left = valid[i].GridColumn(0);
                VisualNode right = i + 1 < valid.Length
                    ? valid[i + 1].GridColumn(1)
                    : Component.BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1);
                rows.Add(Component.Grid("Auto", "*,*", left, right).ColumnSpacing(10));
            }
            return Component.VStack(10, rows.ToArray());
        }

        var colsSpec = string.Join(",", Enumerable.Repeat("*", valid.Length));
        return Component.Grid("Auto", colsSpec,
            valid.Select((t, i) => t.GridColumn(i)).ToArray())
            .ColumnSpacing(tier == LayoutTier.Phone ? 8 : 10);
    }

    public static VisualNode HorizontalBarRow(
        string label,
        string valueText,
        double fraction,
        Color barColor,
        string? subtitle = null)
    {
        var clamped = Math.Clamp(fraction, 0.0, 1.0);
        var pctText = $"{clamped * 100:0.#}%";
        var filledStars = Math.Max(clamped > 0 ? 0.03 : 0.0, clamped);
        var restStars = Math.Max(0.001, 1.0 - filledStars);

        return Component.VStack(4,
            Component.Grid("Auto", "*,Auto",
                Component.VStack(1,
                    Component.Label(label)
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(12)
                        .FontAttributes(FontAttributes.Bold)
                        .LineBreakMode(LineBreakMode.TailTruncation),
                    !string.IsNullOrWhiteSpace(subtitle)
                        ? Component.Label(subtitle)
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(10)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                        : null
                ).GridColumn(0),
                Component.Label(valueText)
                    .TextColor(BrandTheme.TextSecondary)
                    .FontSize(12)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(1)
            ),
            Component.Border(
                Component.Grid("Auto", $"{filledStars.ToString("0.000", CultureInfo.InvariantCulture)}*,{restStars.ToString("0.000", CultureInfo.InvariantCulture)}*",
                    Component.BoxView()
                        .HeightRequest(8)
                        .Color(barColor)
                        .CornerRadius(4)
                        .GridColumn(0),
                    Component.BoxView()
                        .HeightRequest(8)
                        .Color(Colors.Transparent)
                        .GridColumn(1)
                )
            )
            .BackgroundColor(BrandTheme.SurfaceSubtle)
            .StrokeThickness(0)
            .StrokeShape(new RoundRectangle().CornerRadius(4))
            .AutomationId($"bar:{label}:{pctText}")
        );
    }

    public static Border ErrorBanner(string error, Action onRetry) =>
        Component.Border(
            Component.Grid("Auto", "*,Auto",
                Component.VStack(2,
                    Component.Label("Unable to load report")
                        .TextColor(BrandTheme.DangerSoftFg)
                        .FontSize(12)
                        .FontAttributes(FontAttributes.Bold),
                    Component.Label(error)
                        .TextColor(BrandTheme.DangerSoftFg)
                        .FontSize(12)
                        .LineBreakMode(LineBreakMode.WordWrap)
                )
                .VCenter()
                .GridColumn(0),
                new ShinyButton()
                    .Text("Retry")
                    .Type(ButtonType.Critical)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(34)
                    .Margin(12, 0, 0, 0)
                    .OnClicked(onRetry)
                    .VCenter()
                    .GridColumn(1)
            )
            .Padding(14, 10)
        )
        .BackgroundColor(BrandTheme.DangerSoft)
        .Stroke(BrandTheme.DangerSoftBorder)
        .StrokeThickness(1)
        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
}
