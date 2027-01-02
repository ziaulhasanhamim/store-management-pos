using System.Globalization;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Shared.Services;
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

public sealed class PayrollViewState
{
    public string SubTab { get; set; } = "payouts";
    public DateOnly SelectedMonth { get; set; } = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    public int PageNum { get; set; } = 1;
    public string SearchText { get; set; } = string.Empty;
    public PayrollBoardData? Board { get; set; }
    public bool Loading { get; set; }
    public bool Saving { get; set; }
    public int? EditingPayrollId { get; set; }
    public string? Error { get; set; }

    // Employee editor state
    public int? EditEmpId { get; set; }
    public string EmpName { get; set; } = string.Empty;
    public string EmpPhone { get; set; } = string.Empty;
    public string EmpSalary { get; set; } = string.Empty;

    // Monthly salary override state
    public int? SalaryEmpId { get; set; }
    public string SalaryAmount { get; set; } = string.Empty;
    public string SalaryNotes { get; set; } = string.Empty;

    // Payout state
    public int? PayEmpId { get; set; }
    public PayrollKind PayKind { get; set; } = PayrollKind.Salary;
    public PaymentMethod PayMethod { get; set; } = PaymentMethod.Cash;
    public string PayAmount { get; set; } = string.Empty;
    public string PayNotes { get; set; } = string.Empty;
}

public sealed partial class PayrollView : Component<PayrollViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _loadCts = new(null);

    public PayrollView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool Compact => _tier == LayoutTier.Phone;
    private bool CanManageUsers => _session.CurrentSession?.HasPermission("ManageUsers") == true;
    private static DateOnly DefaultMonth => new(DateTime.Today.Year, DateTime.Today.Month, 1);

    private DateOnly ParseMonth() => State.SelectedMonth;

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;

        var cached = _cache.Get<PayrollBoardData>("money:payroll");
        if (cached is not null)
        {
            SetState(s => s.Board = cached);
        }

        _ = LoadAsync();
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_loadCts);
        base.OnWillUnmount();
    }

    private async Task LoadAsync(int? overridePage = null, DateOnly? overrideMonth = null)
    {
        var cts = RequestCancellation.Replace(_loadCts, out var ct);
        var pageNum = overridePage ?? State.PageNum;
        var searchText = State.SearchText;
        var month = overrideMonth ?? ParseMonth();

        SetState(s =>
        {
            s.Loading = true;
            s.Error = null;
        });

        var res = await _financeClient.GetPayrollBoardAsync(
            period: "month",
            month: month,
            page: pageNum,
            pageSize: 30,
            search: string.IsNullOrWhiteSpace(searchText) ? null : searchText.Trim(),
            ct: CancellationToken.None).ToResultAsync(ct);

        if (_mounted && !ct.IsCancellationRequested)
        {
            SetState(s =>
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage("Unable to load payroll.");
                }
                else if (res.TryGetOk(out var data) && data is not null)
                {
                    _cache.Set("money:payroll", data);
                    s.Board = data;
                    var allEmps = data.Setup.AllEmployees ?? data.Setup.Employees;
                    if (!s.PayEmpId.HasValue && allEmps.FirstOrDefault() is { } first)
                    {
                        s.PayEmpId = first.Id;
                    }
                    if (!s.SalaryEmpId.HasValue && allEmps.FirstOrDefault() is { } firstSal)
                    {
                        s.SalaryEmpId = firstSal.Id;
                    }
                }
                s.Loading = false;
            });
        }

        RequestCancellation.ReleaseOwned(_loadCts, cts);
    }

    private async Task SaveEmployeeAsync()
    {
        if (State.Saving) return;
        var name = State.EmpName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter an employee name.");
            return;
        }
        if (!decimal.TryParse(State.EmpSalary, NumberStyles.Any, CultureInfo.InvariantCulture, out var monthly) || monthly < 0)
        {
            SetState(s => s.Error = "Enter a valid monthly salary (0 or greater).");
            return;
        }

        var editEmpId = State.EditEmpId;
        var phone = string.IsNullOrWhiteSpace(State.EmpPhone) ? null : State.EmpPhone.Trim();

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });

        var res = await _financeClient.SaveEmployeeAsync(new EmployeeInput
        {
            Id = editEmpId,
            Name = name,
            Phone = phone,
            MonthlySalary = monthly
        }).ToResultAsync();

        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Saving = false;
                });
            }
            return;
        }

        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync(editEmpId.HasValue ? "Employee updated." : "Employee added.");
        CacheInvalidator.InvalidateMoney(_cache);
        if (_mounted)
        {
            SetState(s =>
            {
                s.EditEmpId = null;
                s.EmpName = string.Empty;
                s.EmpPhone = string.Empty;
                s.EmpSalary = string.Empty;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private async Task SaveMonthlySalaryAsync()
    {
        if (State.Saving) return;
        if (!State.SalaryEmpId.HasValue)
        {
            SetState(s => s.Error = "Select an employee for the monthly salary setup.");
            return;
        }
        if (!decimal.TryParse(State.SalaryAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            SetState(s => s.Error = "Enter a salary amount greater than 0.");
            return;
        }

        var salaryEmpId = State.SalaryEmpId.Value;
        var salaryNotes = State.SalaryNotes.Trim();
        var month = ParseMonth();
        var currency = Currency;

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });

        var res = await _financeClient.CreateSalaryAsync(new SalaryInput
        {
            EmployeeId = salaryEmpId,
            Month = month,
            Amount = amount,
            Notes = salaryNotes
        }).ToResultAsync();

        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Saving = false;
                });
            }
            return;
        }

        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync($"Monthly salary set · {UiHelpers.Money(amount, currency)}");
        CacheInvalidator.InvalidateMoney(_cache);
        if (_mounted)
        {
            SetState(s =>
            {
                s.SalaryAmount = string.Empty;
                s.SalaryNotes = string.Empty;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private async Task PostPayoutAsync()
    {
        if (State.Saving) return;
        if (!State.PayEmpId.HasValue)
        {
            SetState(s => s.Error = "Select an employee.");
            return;
        }
        if (!decimal.TryParse(State.PayAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            SetState(s => s.Error = "Enter a payout amount greater than 0.");
            return;
        }

        var payEmpId = State.PayEmpId.Value;
        var payKind = State.PayKind;
        var payMethod = State.PayMethod;
        var payNotes = State.PayNotes.Trim();
        var month = ParseMonth();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var currency = Currency;

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });

        var res = await _financeClient.AddPayrollAsync(new PayrollInput
        {
            RequestId = Guid.NewGuid(),
            WorkingDate = today,
            Date = today,
            Month = month,
            EmployeeId = payEmpId,
            Kind = payKind,
            Amount = amount,
            Method = payMethod,
            Notes = payNotes
        }).ToResultAsync();

        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Saving = false;
                });
            }
            return;
        }

        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync($"{payKind} payout recorded · {UiHelpers.Money(amount, currency)}");
        CacheInvalidator.InvalidateMoney(_cache);
        if (_mounted)
        {
            SetState(s =>
            {
                s.PayAmount = string.Empty;
                s.PayNotes = string.Empty;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private IReadOnlyList<DataGridColumn> BuildPayrollColumns()
    {
        var currency = Currency;
        return
        [
            new()
            {
                Title = "Date",
                PropertyName = nameof(PayrollRow.At),
                Width = new GridLength(0.9, GridUnitType.Star),
                ValueGetter = x => ((PayrollRow)x).At,
                TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d") : "—"
            },
            new()
            {
                Title = "Employee",
                PropertyName = nameof(PayrollRow.Employee),
                Width = new GridLength(1.4, GridUnitType.Star),
                ValueGetter = x => ((PayrollRow)x).Employee
            },
            new()
            {
                Title = "Kind",
                PropertyName = nameof(PayrollRow.Kind),
                Width = new GridLength(0.85, GridUnitType.Star),
                ValueGetter = x => ((PayrollRow)x).Kind.ToString()
            },
            new()
            {
                Title = "Month",
                PropertyName = nameof(PayrollRow.Month),
                Width = new GridLength(0.8, GridUnitType.Star),
                ValueGetter = x => ((PayrollRow)x).Month.ToString("MMM yyyy")
            },
            new()
            {
                Title = "Paid",
                PropertyName = nameof(PayrollRow.Paid),
                Width = new GridLength(1.0, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((PayrollRow)x).Paid,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.Danger, FontAttributes = FontAttributes.Bold }
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(PayrollRow.Method),
                Width = new GridLength(0.85, GridUnitType.Star),
                ValueGetter = x => ((PayrollRow)x).Method.ToString()
            }
        ];
    }

    private IReadOnlyList<DataGridColumn> BuildEmployeeColumns()
    {
        var currency = Currency;
        return
        [
            new()
            {
                Title = "Employee",
                PropertyName = nameof(EmployeeRow.Name),
                Width = new GridLength(1.5, GridUnitType.Star),
                ValueGetter = x => ((EmployeeRow)x).Name
            },
            new()
            {
                Title = "Phone",
                PropertyName = nameof(EmployeeRow.Phone),
                Width = new GridLength(1.0, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((EmployeeRow)x).Phone
            },
            new()
            {
                Title = "Base Salary",
                PropertyName = nameof(EmployeeRow.MonthlySalary),
                Width = new GridLength(1.0, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((EmployeeRow)x).MonthlySalary,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Paid",
                PropertyName = nameof(EmployeeRow.Paid),
                Width = new GridLength(0.95, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((EmployeeRow)x).Paid,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Remaining",
                PropertyName = nameof(EmployeeRow.Remaining),
                Width = new GridLength(1.0, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((EmployeeRow)x).Remaining,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is EmployeeRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Remaining > 0 ? BrandTheme.Warning : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var compact = Compact;
        var pad = new Thickness(compact ? 14 : 20);
        var canManageUsers = CanManageUsers;
        var board = State.Board;
        var loading = State.Loading;
        var saving = State.Saving;

        var employees = board?.Setup.Employees ?? [];
        var allEmployees = board?.Setup.AllEmployees ?? employees;
        var pagination = State.SubTab == "employees" ? board?.Setup.Pagination : board?.Finance.PayrollPagination;

        if (State.EditingPayrollId is { } editingPayrollId)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("payroll")
                    .RecordId(editingPayrollId)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.EditingPayrollId = null))
                    .OnChanged(_result => _ = LoadAsync())
            ).Padding(pad).WithKey($"payroll:admin-edit:{editingPayrollId}");
        }

        return Grid("Auto,Auto,Auto,*,Auto", "*",
            Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,Auto,Auto,Auto",
                UiHelpers.SegmentedTabs(
                    [("payouts", "Payouts & History"), ("employees", "Employees & Salaries")],
                    State.SubTab,
                    key =>
                    {
                        SetState(s =>
                        {
                            s.SubTab = key;
                            s.PageNum = 1;
                        });
                        _ = LoadAsync(1);
                    })
                .GridRow(0)
                .GridColumn(0),
                Border(
                    HStack(4,
                        new ShinyButton()
                            .Text("←")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .WidthRequest(34)
                            .OnClicked(() =>
                            {
                                var next = State.SelectedMonth.AddMonths(-1);
                                SetState(s => { s.SelectedMonth = next; s.PageNum = 1; });
                                _ = LoadAsync(1, next);
                            }),
                        Label(State.SelectedMonth.ToString("MMMM yyyy", CultureInfo.InvariantCulture))
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(12)
                            .FontAttributes(FontAttributes.Bold)
                            .WidthRequest(116)
                            .HorizontalTextAlignment(TextAlignment.Center)
                            .VCenter(),
                        new ShinyButton()
                            .Text("→")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .WidthRequest(34)
                            .OnClicked(() =>
                            {
                                var next = State.SelectedMonth.AddMonths(1);
                                SetState(s => { s.SelectedMonth = next; s.PageNum = 1; });
                                _ = LoadAsync(1, next);
                            })
                    ).Padding(4, 2)
                )
                .BackgroundColor(BrandTheme.SurfaceSubtle)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                .GridRow(compact ? 1 : 0)
                .GridColumn(compact ? 0 : 1),
                new ShinyButton()
                    .Text(loading ? "Loading…" : "Load")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .IsBusy(loading)
                    .HeightRequest(36)
                    .OnClicked(() => LoadAsync())
                    .GridRow(compact ? 1 : 0)
                    .GridColumn(compact ? 0 : 2),
                canManageUsers && board?.Finance.Payroll.FirstOrDefault() is { } latestPay
                    ? new ShinyButton()
                        .Text("Edit / Void Record")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(36)
                        .OnClicked(() => SetState(s => s.EditingPayrollId = latestPay.Id))
                        .GridRow(compact ? 2 : 0)
                        .GridColumn(compact ? 0 : 3)
                    : null
            ).ColumnSpacing(8).RowSpacing(8).GridRow(0),

            VStack(10,
                State.Error is not null ? UiHelpers.ErrorBanner(State.Error) : null,
                board is not null
                    ? (compact
                        ? Grid("Auto,Auto", "*,*",
                            UiHelpers.KpiTile("Salaries", UiHelpers.ShortMoney(board.Finance.Salaries, currency), "Month total", BrandTheme.Primary, true).GridRow(0).GridColumn(0),
                            UiHelpers.KpiTile("Advances", UiHelpers.ShortMoney(board.Finance.AdvancesPaid, currency), "Paid out", BrandTheme.Warning, true).GridRow(0).GridColumn(1),
                            UiHelpers.KpiTile("Total Outflow", UiHelpers.ShortMoney(board.Finance.PayrollOutflow, currency), $"{board.Finance.Payroll.Count} entries", BrandTheme.Danger, true).GridRow(1).GridColumnSpan(2)
                        ).RowSpacing(8).ColumnSpacing(8)
                        : Grid("Auto", "*,*,*",
                            UiHelpers.KpiTile("Salaries", UiHelpers.ShortMoney(board.Finance.Salaries, currency), "Scheduled / paid", BrandTheme.Primary).GridColumn(0),
                            UiHelpers.KpiTile("Advances Paid", UiHelpers.ShortMoney(board.Finance.AdvancesPaid, currency), "Staff advances", BrandTheme.Warning).GridColumn(1),
                            UiHelpers.KpiTile("Total Outflow", UiHelpers.ShortMoney(board.Finance.PayrollOutflow, currency), $"{board.Finance.Payroll.Count} payout rows", BrandTheme.Danger).GridColumn(2)
                        ).ColumnSpacing(12))
                    : null
            ).GridRow(1),

            State.SubTab == "employees"
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            Label(State.EditEmpId.HasValue ? "Edit Employee" : "Add Employee")
                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            State.EditEmpId.HasValue
                                ? new ShinyButton().Text("Cancel Edit").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30)
                                    .OnClicked(() => SetState(s =>
                                    {
                                        s.EditEmpId = null;
                                        s.EmpName = string.Empty;
                                        s.EmpPhone = string.Empty;
                                        s.EmpSalary = string.Empty;
                                    }))
                                    .GridColumn(1)
                                : null
                        ),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                            new ShinyTextEntry().Placeholder("Employee name *").Text(State.EmpName).OnTextChanged((_, e) => SetState(s => s.EmpName = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Phone").Text(State.EmpPhone).OnTextChanged((_, e) => SetState(s => s.EmpPhone = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyTextEntry().Placeholder("Monthly salary").Text(State.EmpSalary).OnTextChanged((_, e) => SetState(s => s.EmpSalary = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8),
                        new ShinyButton()
                            .Text(saving ? "Saving…" : State.EditEmpId.HasValue ? "Update Employee" : "Save Employee")
                            .Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(saving).HeightRequest(38).HStart()
                            .OnClicked(SaveEmployeeAsync),
                        BoxView().HeightRequest(1).Color(BrandTheme.CardBorder).HFill(),
                        Label($"Set Monthly Salary for {ParseMonth():MMM yyyy}")
                            .TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                        allEmployees.Count > 0
                            ? new ShinyFlexLayout(
                                allEmployees.Select(emp => (VisualNode)UiHelpers.Chip(emp.Name, State.SalaryEmpId == emp.Id, () => SetState(s => s.SalaryEmpId = emp.Id))).ToArray()
                            ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : Label("Add an employee first.").TextColor(BrandTheme.TextMuted).FontSize(11),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1*,1.5*,Auto",
                            new ShinyTextEntry().Placeholder("Salary amount").Text(State.SalaryAmount).OnTextChanged((_, e) => SetState(s => s.SalaryAmount = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Notes (optional)").Text(State.SalaryNotes).OnTextChanged((_, e) => SetState(s => s.SalaryNotes = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyButton().Text("Set Salary").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).IsBusy(saving).HeightRequest(40).OnClicked(SaveMonthlySalaryAsync).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8)
                    ),
                    padding: 14
                ).GridRow(2)
                : UiHelpers.Card(
                    VStack(8,
                        Label("Record Payroll Payout")
                            .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        allEmployees.Count > 0
                            ? new ShinyFlexLayout(
                                allEmployees.Select(emp => (VisualNode)UiHelpers.Chip(
                                    $"{emp.Name} (rem {UiHelpers.ShortMoney(emp.Remaining, currency)})",
                                    State.PayEmpId == emp.Id,
                                    () => SetState(s => s.PayEmpId = emp.Id))).ToArray()
                            ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : Label("No employees configured yet. Switch to Employees & Salaries to add staff.").TextColor(BrandTheme.TextMuted).FontSize(12),
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Salary", State.PayKind == PayrollKind.Salary, () => SetState(s => s.PayKind = PayrollKind.Salary)),
                            UiHelpers.Chip("Advance", State.PayKind == PayrollKind.Advance, () => SetState(s => s.PayKind = PayrollKind.Advance)),
                            UiHelpers.Chip("Bonus", State.PayKind == PayrollKind.Bonus, () => SetState(s => s.PayKind = PayrollKind.Bonus)),
                            UiHelpers.Chip("Cash", State.PayMethod == PaymentMethod.Cash, () => SetState(s => s.PayMethod = PaymentMethod.Cash)),
                            UiHelpers.Chip("Bank", State.PayMethod == PaymentMethod.BankTransfer, () => SetState(s => s.PayMethod = PaymentMethod.BankTransfer)),
                            UiHelpers.Chip("Wallet", State.PayMethod == PaymentMethod.MobileWallet, () => SetState(s => s.PayMethod = PaymentMethod.MobileWallet))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1*,1.6*,Auto",
                            new ShinyTextEntry().Placeholder("Amount").Text(State.PayAmount).OnTextChanged((_, e) => SetState(s => s.PayAmount = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Notes (optional)").Text(State.PayNotes).OnTextChanged((_, e) => SetState(s => s.PayNotes = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyButton()
                                .Text(saving ? "Posting…" : "Post Payout")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .IsEnabled(State.PayEmpId.HasValue && !saving)
                                .HeightRequest(40)
                                .OnClicked(PostPayoutAsync)
                                .GridRow(compact ? 2 : 0)
                                .GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8)
                    ),
                    padding: 14
                ).GridRow(2),

            State.SubTab == "employees"
                ? new ShinyDataGrid<EmployeeRow>()
                    .ItemsSource(employees)
                    .Columns($"emp:{currency}:{BrandTheme.IsDark}", BuildEmployeeColumns)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No employees found")
                    .OnItemSelected(row =>
                    {
                        if (row is not null)
                        {
                            SetState(s =>
                            {
                                s.EditEmpId = row.Id;
                                s.EmpName = row.Name;
                                s.EmpPhone = row.Phone ?? string.Empty;
                                s.EmpSalary = row.MonthlySalary.ToString("0.##", CultureInfo.InvariantCulture);
                            });
                        }
                    })
                    .GridRow(3)
                : new ShinyDataGrid<PayrollRow>()
                    .ItemsSource(board?.Finance.Payroll ?? [])
                    .Columns($"pay:{currency}:{BrandTheme.IsDark}", BuildPayrollColumns)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No payroll payouts for this month")
                    .GridRow(3),

            pagination is not null && pagination.Pages > 1
                ? HStack(8,
                    new ShinyButton()
                        .Text("← Prev")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .IsEnabled(State.PageNum > 1)
                        .OnClicked(() =>
                        {
                            var next = Math.Max(1, State.PageNum - 1);
                            SetState(s => s.PageNum = next);
                            _ = LoadAsync(next);
                        }),
                    Label($"Page {pagination.Number} of {pagination.Pages} ({pagination.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                    new ShinyButton()
                        .Text("Next →")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .IsEnabled(State.PageNum < pagination.Pages)
                        .OnClicked(() =>
                        {
                            var next = State.PageNum + 1;
                            SetState(s => s.PageNum = next);
                            _ = LoadAsync(next);
                        })
                ).HCenter().GridRow(4)
                : BoxView().HeightRequest(0).GridRow(4)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
