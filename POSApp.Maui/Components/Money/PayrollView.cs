using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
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

public sealed partial class PayrollView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;

    public PayrollView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var defaultMonth = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1);

        var (subTab, setSubTab) = UseState("payouts");
        var (monthText, setMonthText) = UseState(defaultMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        var (pageNum, setPageNum) = UseState(1);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (board, setBoard) = UseState<PayrollBoardData?>(_cache.Get<PayrollBoardData>("money:payroll"));
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (editingPayrollId, setEditingPayrollId) = UseState<int?>(null);
        var (error, setError) = UseState<string?>(null);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        // Employee editor state
        var (editEmpId, setEditEmpId) = UseState<int?>(null);
        var (empName, setEmpName) = UseState(string.Empty);
        var (empPhone, setEmpPhone) = UseState(string.Empty);
        var (empSalary, setEmpSalary) = UseState(string.Empty);

        // Monthly salary override state
        var (salaryEmpId, setSalaryEmpId) = UseState<int?>(null);
        var (salaryAmount, setSalaryAmount) = UseState(string.Empty);
        var (salaryNotes, setSalaryNotes) = UseState(string.Empty);

        // Payout state
        var (payEmpId, setPayEmpId) = UseState<int?>(null);
        var (payKind, setPayKind) = UseState(PayrollKind.Salary);
        var (payMethod, setPayMethod) = UseState(PaymentMethod.Cash);
        var (payAmount, setPayAmount) = UseState(string.Empty);
        var (payNotes, setPayNotes) = UseState(string.Empty);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        DateOnly ParseMonth() =>
            DateOnly.TryParseExact(monthText.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)
                ? m
                : defaultMonth;

        async Task LoadAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true);
            setError(null);
            try
            {
                var month = ParseMonth();
                var res = await _financeClient.GetPayrollBoardAsync(
                    period: "month",
                    month: month,
                    page: pageNum,
                    pageSize: 30,
                    search: string.IsNullOrWhiteSpace(searchText) ? null : searchText.Trim(),
                    ct: CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                _cache.Set("money:payroll", res);
                setBoard(res);
                var allEmps = res.Setup.AllEmployees ?? res.Setup.Employees;
                if (!payEmpId.HasValue && allEmps.FirstOrDefault() is { } first)
                {
                    setPayEmpId(first.Id);
                }
                if (!salaryEmpId.HasValue && allEmps.FirstOrDefault() is { } firstSal)
                {
                    setSalaryEmpId(firstSal.Id);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) setError(ex.Message);
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) setError($"Unable to load payroll. {ex.Message}");
            }
            finally
            {
                if (!ct.IsCancellationRequested) setLoading(false);
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [pageNum]);

        async Task SaveEmployeeAsync()
        {
            if (saving) return;
            var name = empName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter an employee name.");
                return;
            }
            if (!decimal.TryParse(empSalary, NumberStyles.Any, CultureInfo.InvariantCulture, out var monthly) || monthly < 0)
            {
                setError("Enter a valid monthly salary (0 or greater).");
                return;
            }
            setSaving(true);
            setError(null);
            try
            {
                await _financeClient.SaveEmployeeAsync(new EmployeeInput
                {
                    Id = editEmpId,
                    Name = name,
                    Phone = string.IsNullOrWhiteSpace(empPhone) ? null : empPhone.Trim(),
                    MonthlySalary = monthly
                });
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync(editEmpId.HasValue ? "Employee updated." : "Employee added.");
                CacheInvalidator.InvalidateMoney(_cache);
                setEditEmpId(null);
                setEmpName(string.Empty);
                setEmpPhone(string.Empty);
                setEmpSalary(string.Empty);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        async Task SaveMonthlySalaryAsync()
        {
            if (saving) return;
            if (!salaryEmpId.HasValue)
            {
                setError("Select an employee for the monthly salary setup.");
                return;
            }
            if (!decimal.TryParse(salaryAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                setError("Enter a salary amount greater than 0.");
                return;
            }
            setSaving(true);
            setError(null);
            try
            {
                await _financeClient.CreateSalaryAsync(new SalaryInput
                {
                    EmployeeId = salaryEmpId.Value,
                    Month = ParseMonth(),
                    Amount = amount,
                    Notes = salaryNotes.Trim()
                });
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"Monthly salary set · {UiHelpers.Money(amount, currency)}");
                CacheInvalidator.InvalidateMoney(_cache);
                setSalaryAmount(string.Empty);
                setSalaryNotes(string.Empty);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        async Task PostPayoutAsync()
        {
            if (saving) return;
            if (!payEmpId.HasValue)
            {
                setError("Select an employee.");
                return;
            }
            if (!decimal.TryParse(payAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                setError("Enter a payout amount greater than 0.");
                return;
            }
            setSaving(true);
            setError(null);
            try
            {
                var month = ParseMonth();
                var today = DateOnly.FromDateTime(DateTime.Today);
                await _financeClient.AddPayrollAsync(new PayrollInput
                {
                    RequestId = Guid.NewGuid(),
                    WorkingDate = today,
                    Date = today,
                    Month = month,
                    EmployeeId = payEmpId.Value,
                    Kind = payKind,
                    Amount = amount,
                    Method = payMethod,
                    Notes = payNotes.Trim()
                });
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"{payKind} payout recorded · {UiHelpers.Money(amount, currency)}");
                CacheInvalidator.InvalidateMoney(_cache);
                setPayAmount(string.Empty);
                setPayNotes(string.Empty);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        IReadOnlyList<DataGridColumn> BuildPayrollColumns() =>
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

        IReadOnlyList<DataGridColumn> BuildEmployeeColumns() =>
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

        var employees = board?.Setup.Employees ?? [];
        var allEmployees = board?.Setup.AllEmployees ?? employees;
        var pagination = subTab == "employees" ? board?.Setup.Pagination : board?.Finance.PayrollPagination;

        if (editingPayrollId.HasValue)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("payroll")
                    .RecordId(editingPayrollId.Value)
                    .Tier(_tier)
                    .OnClose(() => setEditingPayrollId(null))
                    .OnChanged(_result => _ = LoadAsync())
            ).Padding(pad).WithKey($"payroll:admin-edit:{editingPayrollId.Value}");
        }

        return Grid("Auto,Auto,Auto,*,Auto", "*",
            Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,Auto,Auto,Auto",
                UiHelpers.SegmentedTabs(
                    [("payouts", "Payouts & History"), ("employees", "Employees & Salaries")],
                    subTab,
                    key => { setSubTab(key); setPageNum(1); })
                .GridRow(0)
                .GridColumn(0),
                new ShinyTextEntry()
                    .Placeholder("YYYY-MM")
                    .Text(monthText)
                    .OnTextChanged((_, e) => setMonthText(e.NewTextValue ?? string.Empty))
                    .WidthRequest(110)
                    .HeightRequest(36)
                    .GridRow(compact ? 1 : 0)
                    .GridColumn(compact ? 0 : 1),
                new ShinyButton()
                    .Text(loading ? "Loading…" : "Load")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .IsBusy(loading)
                    .HeightRequest(36)
                    .OnClicked(LoadAsync)
                    .GridRow(compact ? 1 : 0)
                    .GridColumn(compact ? 0 : 2),
                canManageUsers && board?.Finance.Payroll.FirstOrDefault() is { } latestPay
                    ? new ShinyButton()
                        .Text("Edit / Void Record")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(36)
                        .OnClicked(() => setEditingPayrollId(latestPay.Id))
                        .GridRow(compact ? 2 : 0)
                        .GridColumn(compact ? 0 : 3)
                    : null
            ).ColumnSpacing(8).RowSpacing(8).GridRow(0),

            VStack(10,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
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

            subTab == "employees"
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            Label(editEmpId.HasValue ? "Edit Employee" : "Add Employee")
                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            editEmpId.HasValue
                                ? new ShinyButton().Text("Cancel Edit").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30)
                                    .OnClicked(() => { setEditEmpId(null); setEmpName(string.Empty); setEmpPhone(string.Empty); setEmpSalary(string.Empty); })
                                    .GridColumn(1)
                                : null
                        ),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                            new ShinyTextEntry().Placeholder("Employee name *").Text(empName).OnTextChanged((_, e) => setEmpName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Phone").Text(empPhone).OnTextChanged((_, e) => setEmpPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyTextEntry().Placeholder("Monthly salary").Text(empSalary).OnTextChanged((_, e) => setEmpSalary(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8),
                        new ShinyButton()
                            .Text(saving ? "Saving…" : editEmpId.HasValue ? "Update Employee" : "Save Employee")
                            .Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(saving).HeightRequest(38).HStart()
                            .OnClicked(SaveEmployeeAsync),
                        BoxView().HeightRequest(1).Color(BrandTheme.CardBorder).HFill(),
                        Label($"Set Monthly Salary for {ParseMonth():MMM yyyy}")
                            .TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                        allEmployees.Count > 0
                            ? new ShinyFlexLayout(
                                allEmployees.Select(emp => (VisualNode)UiHelpers.Chip(emp.Name, salaryEmpId == emp.Id, () => setSalaryEmpId(emp.Id))).ToArray()
                            ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : Label("Add an employee first.").TextColor(BrandTheme.TextMuted).FontSize(11),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1*,1.5*,Auto",
                            new ShinyTextEntry().Placeholder("Salary amount").Text(salaryAmount).OnTextChanged((_, e) => setSalaryAmount(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Notes (optional)").Text(salaryNotes).OnTextChanged((_, e) => setSalaryNotes(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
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
                                    payEmpId == emp.Id,
                                    () => setPayEmpId(emp.Id))).ToArray()
                            ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : Label("No employees configured yet. Switch to Employees & Salaries to add staff.").TextColor(BrandTheme.TextMuted).FontSize(12),
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Salary", payKind == PayrollKind.Salary, () => setPayKind(PayrollKind.Salary)),
                            UiHelpers.Chip("Advance", payKind == PayrollKind.Advance, () => setPayKind(PayrollKind.Advance)),
                            UiHelpers.Chip("Bonus", payKind == PayrollKind.Bonus, () => setPayKind(PayrollKind.Bonus)),
                            UiHelpers.Chip("Cash", payMethod == PaymentMethod.Cash, () => setPayMethod(PaymentMethod.Cash)),
                            UiHelpers.Chip("Bank", payMethod == PaymentMethod.BankTransfer, () => setPayMethod(PaymentMethod.BankTransfer)),
                            UiHelpers.Chip("Wallet", payMethod == PaymentMethod.MobileWallet, () => setPayMethod(PaymentMethod.MobileWallet))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1*,1.6*,Auto",
                            new ShinyTextEntry().Placeholder("Amount").Text(payAmount).OnTextChanged((_, e) => setPayAmount(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Notes (optional)").Text(payNotes).OnTextChanged((_, e) => setPayNotes(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyButton()
                                .Text(saving ? "Posting…" : "Post Payout")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .IsEnabled(payEmpId.HasValue && !saving)
                                .HeightRequest(40)
                                .OnClicked(PostPayoutAsync)
                                .GridRow(compact ? 2 : 0)
                                .GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8)
                    ),
                    padding: 14
                ).GridRow(2),

            subTab == "employees"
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
                            setEditEmpId(row.Id);
                            setEmpName(row.Name);
                            setEmpPhone(row.Phone ?? string.Empty);
                            setEmpSalary(row.MonthlySalary.ToString("0.##", CultureInfo.InvariantCulture));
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
                    new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum > 1).OnClicked(() => setPageNum(Math.Max(1, pageNum - 1))),
                    Label($"Page {pagination.Number} of {pagination.Pages} ({pagination.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                    new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(pageNum < pagination.Pages).OnClicked(() => setPageNum(pageNum + 1))
                ).HCenter().GridRow(4)
                : BoxView().HeightRequest(0).GridRow(4)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
