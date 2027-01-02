using MauiReactor;
using static MauiReactor.Component;
using POSApp.Maui.Resources.Styles;
using POSApp.Shared.DTOs;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components;

/// <summary>
/// Unified reusable supplier selector wrapping <see cref="SearchablePicker{T}"/>.
/// </summary>
public sealed class SupplierPicker : HookComponent
{
    private IReadOnlyList<SupplierOption> _items = [];
    private int? _selectedId;
    private string? _label;
    private string _placeholder = "Select supplier…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private string _currency = "BDT";
    private Func<SupplierOption, int>? _keySelector;
    private Action<int?>? _onSelectedId;
    private Action<SupplierOption?>? _onSelectedItem;

    public SupplierPicker Items(IReadOnlyList<SupplierOption> items) { _items = items; return this; }
    public SupplierPicker SelectedId(int? id) { _selectedId = id; return this; }
    public SupplierPicker Label(string? label) { _label = label; return this; }
    public SupplierPicker Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public SupplierPicker AllLabel(string? label) { _allLabel = label; return this; }
    public SupplierPicker AllowClear(bool allow = true) { _allowClear = allow; return this; }
    public SupplierPicker Compact(bool compact = true) { _compact = compact; return this; }
    public SupplierPicker Currency(string currency) { _currency = currency; return this; }
    public SupplierPicker KeySelector(Func<SupplierOption, int> selector) { _keySelector = selector; return this; }
    public SupplierPicker OnSelectedId(Action<int?> callback) { _onSelectedId = callback; return this; }
    public SupplierPicker OnSelectedItem(Action<SupplierOption?> callback) { _onSelectedItem = callback; return this; }

    public override VisualNode Render()
    {
        var picker = new SearchablePicker<SupplierOption>()
            .Items(_items)
            .IdSelector(_keySelector ?? (s => s.Id))
            .LabelSelector(s => s.Name)
            .SubtitleSelector(s => s.Balance != 0m
                ? $"#{s.Id} · Due {UiHelpers.Money(s.Balance, _currency)}"
                : $"#{s.Id}")
            .SelectedId(_selectedId)
            .Title(_label ?? _placeholder)
            .Placeholder(_placeholder)
            .SearchPlaceholder("Search suppliers…")
            .AllLabel(_allLabel)
            .AllowClear(_allowClear)
            .Compact(_compact);

        if (_onSelectedId is not null) picker.OnSelectedId(_onSelectedId);
        if (_onSelectedItem is not null) picker.OnSelectedItem(_onSelectedItem);

        return WrapWithLabel(_label, picker);
    }

    internal static VisualNode WrapWithLabel(string? label, VisualNode control) =>
        string.IsNullOrWhiteSpace(label)
            ? control
            : VStack(4,
                MauiReactor.Component.Label(label!)
                    .TextColor(BrandTheme.TextSecondary)
                    .FontSize(11)
                    .FontAttributes(FontAttributes.Bold),
                control
            );
}

/// <summary>
/// Unified reusable customer selector wrapping <see cref="SearchablePicker{T}"/>.
/// </summary>
public sealed class CustomerPicker : HookComponent
{
    private IReadOnlyList<CustomerOption> _items = [];
    private int? _selectedId;
    private string? _label;
    private string _placeholder = "Select customer…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private string _currency = "BDT";
    private Func<CustomerOption, int>? _keySelector;
    private Action<int?>? _onSelectedId;
    private Action<CustomerOption?>? _onSelectedItem;

    public CustomerPicker Items(IReadOnlyList<CustomerOption> items) { _items = items; return this; }
    public CustomerPicker SelectedId(int? id) { _selectedId = id; return this; }
    public CustomerPicker Label(string? label) { _label = label; return this; }
    public CustomerPicker Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public CustomerPicker AllLabel(string? label) { _allLabel = label; return this; }
    public CustomerPicker AllowClear(bool allow = true) { _allowClear = allow; return this; }
    public CustomerPicker Compact(bool compact = true) { _compact = compact; return this; }
    public CustomerPicker Currency(string currency) { _currency = currency; return this; }
    public CustomerPicker KeySelector(Func<CustomerOption, int> selector) { _keySelector = selector; return this; }
    public CustomerPicker OnSelectedId(Action<int?> callback) { _onSelectedId = callback; return this; }
    public CustomerPicker OnSelectedItem(Action<CustomerOption?> callback) { _onSelectedItem = callback; return this; }

    public override VisualNode Render()
    {
        var picker = new SearchablePicker<CustomerOption>()
            .Items(_items)
            .IdSelector(_keySelector ?? (c => c.Id))
            .LabelSelector(c => c.Name)
            .SubtitleSelector(c =>
            {
                var idPart = !string.IsNullOrWhiteSpace(c.Phone) ? $"#{c.Id} · {c.Phone}" : $"#{c.Id}";
                return c.Balance != 0m
                    ? $"{idPart} · Due {UiHelpers.Money(c.Balance, _currency)}"
                    : idPart;
            })
            .SelectedId(_selectedId)
            .Title(_label ?? _placeholder)
            .Placeholder(_placeholder)
            .SearchPlaceholder("Search customers…")
            .AllLabel(_allLabel)
            .AllowClear(_allowClear)
            .Compact(_compact);

        if (_onSelectedId is not null) picker.OnSelectedId(_onSelectedId);
        if (_onSelectedItem is not null) picker.OnSelectedItem(_onSelectedItem);

        return SupplierPicker.WrapWithLabel(_label, picker);
    }
}

/// <summary>
/// Unified reusable product category selector wrapping <see cref="SearchablePicker{T}"/>.
/// </summary>
public sealed class CategoryPicker : HookComponent
{
    private IReadOnlyList<ProductCategoryRow> _items = [];
    private int? _selectedId;
    private string? _label;
    private string _placeholder = "Select category…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private Func<ProductCategoryRow, int>? _keySelector;
    private Action<int?>? _onSelectedId;
    private Action<ProductCategoryRow?>? _onSelectedItem;

    public CategoryPicker Items(IReadOnlyList<ProductCategoryRow> items) { _items = items; return this; }
    public CategoryPicker SelectedId(int? id) { _selectedId = id; return this; }
    public CategoryPicker Label(string? label) { _label = label; return this; }
    public CategoryPicker Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public CategoryPicker AllLabel(string? label) { _allLabel = label; return this; }
    public CategoryPicker AllowClear(bool allow = true) { _allowClear = allow; return this; }
    public CategoryPicker Compact(bool compact = true) { _compact = compact; return this; }
    public CategoryPicker KeySelector(Func<ProductCategoryRow, int> selector) { _keySelector = selector; return this; }
    public CategoryPicker OnSelectedId(Action<int?> callback) { _onSelectedId = callback; return this; }
    public CategoryPicker OnSelectedItem(Action<ProductCategoryRow?> callback) { _onSelectedItem = callback; return this; }

    public override VisualNode Render()
    {
        var picker = new SearchablePicker<ProductCategoryRow>()
            .Items(_items)
            .IdSelector(_keySelector ?? (c => c.Id))
            .LabelSelector(c => c.Name)
            .SubtitleSelector(c => c.ProductCount > 0
                ? $"#{c.Id} · {c.ProductCount} item(s)"
                : c.Description)
            .SelectedId(_selectedId)
            .Title(_label ?? _placeholder)
            .Placeholder(_placeholder)
            .SearchPlaceholder("Search categories…")
            .AllLabel(_allLabel)
            .AllowClear(_allowClear)
            .Compact(_compact);

        if (_onSelectedId is not null) picker.OnSelectedId(_onSelectedId);
        if (_onSelectedItem is not null) picker.OnSelectedItem(_onSelectedItem);

        return SupplierPicker.WrapWithLabel(_label, picker);
    }
}

/// <summary>
/// Unified reusable location selector wrapping <see cref="SearchablePicker{T}"/>.
/// </summary>
public sealed class LocationPicker : HookComponent
{
    private IReadOnlyList<Lookup> _items = [];
    private int? _selectedId;
    private string? _label;
    private string _placeholder = "Select location…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private Func<Lookup, int>? _keySelector;
    private Action<int?>? _onSelectedId;
    private Action<Lookup?>? _onSelectedItem;

    public LocationPicker Items(IReadOnlyList<Lookup> items) { _items = items; return this; }
    public LocationPicker StockLocations(IReadOnlyList<StockLocationOption> items)
    {
        _items = items.Select(l => new Lookup(l.Id, l.Name)).ToList();
        return this;
    }
    public LocationPicker CashLocations(IReadOnlyList<CashLocationRow> items)
    {
        _items = items.Select(l => new Lookup(l.Id, l.Name)).ToList();
        return this;
    }
    public LocationPicker DebtLocations(IReadOnlyList<DebtLocation> items)
    {
        _items = items.Select(l => new Lookup(l.Id, l.Name)).ToList();
        return this;
    }
    public LocationPicker SelectedId(int? id) { _selectedId = id; return this; }
    public LocationPicker Label(string? label) { _label = label; return this; }
    public LocationPicker Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public LocationPicker AllLabel(string? label) { _allLabel = label; return this; }
    public LocationPicker AllowClear(bool allow = true) { _allowClear = allow; return this; }
    public LocationPicker Compact(bool compact = true) { _compact = compact; return this; }
    public LocationPicker KeySelector(Func<Lookup, int> selector) { _keySelector = selector; return this; }
    public LocationPicker OnSelectedId(Action<int?> callback) { _onSelectedId = callback; return this; }
    public LocationPicker OnSelectedItem(Action<Lookup?> callback) { _onSelectedItem = callback; return this; }

    public override VisualNode Render()
    {
        var picker = new SearchablePicker<Lookup>()
            .Items(_items)
            .IdSelector(_keySelector ?? (l => l.Id))
            .LabelSelector(l => l.Name)
            .SubtitleSelector(l => $"#{l.Id}")
            .SelectedId(_selectedId)
            .Title(_label ?? _placeholder)
            .Placeholder(_placeholder)
            .SearchPlaceholder("Search locations…")
            .AllLabel(_allLabel)
            .AllowClear(_allowClear)
            .Compact(_compact);

        if (_onSelectedId is not null) picker.OnSelectedId(_onSelectedId);
        if (_onSelectedItem is not null) picker.OnSelectedItem(_onSelectedItem);

        return SupplierPicker.WrapWithLabel(_label, picker);
    }
}

/// <summary>
/// Unified reusable lender selector wrapping <see cref="SearchablePicker{T}"/>.
/// </summary>
public sealed class LenderPicker : HookComponent
{
    private IReadOnlyList<LenderRow> _items = [];
    private int? _selectedId;
    private string? _label;
    private string _placeholder = "Select lender…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private string _currency = "BDT";
    private Func<LenderRow, int>? _keySelector;
    private Action<int?>? _onSelectedId;
    private Action<LenderRow?>? _onSelectedItem;

    public LenderPicker Items(IReadOnlyList<LenderRow> items) { _items = items; return this; }
    public LenderPicker SelectedId(int? id) { _selectedId = id; return this; }
    public LenderPicker Label(string? label) { _label = label; return this; }
    public LenderPicker Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public LenderPicker AllLabel(string? label) { _allLabel = label; return this; }
    public LenderPicker AllowClear(bool allow = true) { _allowClear = allow; return this; }
    public LenderPicker Compact(bool compact = true) { _compact = compact; return this; }
    public LenderPicker Currency(string currency) { _currency = currency; return this; }
    public LenderPicker KeySelector(Func<LenderRow, int> selector) { _keySelector = selector; return this; }
    public LenderPicker OnSelectedId(Action<int?> callback) { _onSelectedId = callback; return this; }
    public LenderPicker OnSelectedItem(Action<LenderRow?> callback) { _onSelectedItem = callback; return this; }

    public override VisualNode Render()
    {
        var picker = new SearchablePicker<LenderRow>()
            .Items(_items)
            .IdSelector(_keySelector ?? (l => l.Id))
            .LabelSelector(l => l.Name)
            .SubtitleSelector(l =>
            {
                var idPart = !string.IsNullOrWhiteSpace(l.Phone) ? $"#{l.Id} · {l.Phone}" : $"#{l.Id}";
                return l.Balance != 0m
                    ? $"{idPart} · Due {UiHelpers.Money(l.Balance, _currency)}"
                    : idPart;
            })
            .SelectedId(_selectedId)
            .Title(_label ?? _placeholder)
            .Placeholder(_placeholder)
            .SearchPlaceholder("Search lenders…")
            .AllLabel(_allLabel)
            .AllowClear(_allowClear)
            .Compact(_compact);

        if (_onSelectedId is not null) picker.OnSelectedId(_onSelectedId);
        if (_onSelectedItem is not null) picker.OnSelectedItem(_onSelectedItem);

        return SupplierPicker.WrapWithLabel(_label, picker);
    }
}

/// <summary>
/// Unified reusable expense category selector wrapping <see cref="SearchablePicker{T}"/>.
/// </summary>
public sealed class ExpenseCategoryPicker : HookComponent
{
    private IReadOnlyList<ExpenseCategoryOption> _items = [];
    private int? _selectedId;
    private string? _label;
    private string _placeholder = "Select expense category…";
    private string? _allLabel;
    private bool _allowClear;
    private bool _compact;
    private Func<ExpenseCategoryOption, int>? _keySelector;
    private Action<int?>? _onSelectedId;
    private Action<ExpenseCategoryOption?>? _onSelectedItem;

    public ExpenseCategoryPicker Items(IReadOnlyList<ExpenseCategoryOption> items) { _items = items; return this; }
    public ExpenseCategoryPicker SelectedId(int? id) { _selectedId = id; return this; }
    public ExpenseCategoryPicker Label(string? label) { _label = label; return this; }
    public ExpenseCategoryPicker Placeholder(string placeholder) { _placeholder = placeholder; return this; }
    public ExpenseCategoryPicker AllLabel(string? label) { _allLabel = label; return this; }
    public ExpenseCategoryPicker AllowClear(bool allow = true) { _allowClear = allow; return this; }
    public ExpenseCategoryPicker Compact(bool compact = true) { _compact = compact; return this; }
    public ExpenseCategoryPicker KeySelector(Func<ExpenseCategoryOption, int> selector) { _keySelector = selector; return this; }
    public ExpenseCategoryPicker OnSelectedId(Action<int?> callback) { _onSelectedId = callback; return this; }
    public ExpenseCategoryPicker OnSelectedItem(Action<ExpenseCategoryOption?> callback) { _onSelectedItem = callback; return this; }

    public override VisualNode Render()
    {
        var picker = new SearchablePicker<ExpenseCategoryOption>()
            .Items(_items)
            .IdSelector(_keySelector ?? (c => c.Id))
            .LabelSelector(c => c.Name)
            .SubtitleSelector(c => c.IsArchived ? $"#{c.Id} · Archived" : $"#{c.Id}")
            .SelectedId(_selectedId)
            .Title(_label ?? _placeholder)
            .Placeholder(_placeholder)
            .SearchPlaceholder("Search categories…")
            .AllLabel(_allLabel)
            .AllowClear(_allowClear)
            .Compact(_compact);

        if (_onSelectedId is not null) picker.OnSelectedId(_onSelectedId);
        if (_onSelectedItem is not null) picker.OnSelectedItem(_onSelectedItem);

        return SupplierPicker.WrapWithLabel(_label, picker);
    }
}
