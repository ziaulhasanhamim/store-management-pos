using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Security;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class UsersRolesView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public UsersRolesView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var adminClient = Component.Services.GetRequiredService<IAdminClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (subTab, setSubTab) = UseState("users");
        var (usersPage, setUsersPage) = UseState<PagedResult<UserListItem>?>(null);
        var (pageNum, setPageNum) = UseState(1);
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (matrix, setMatrix) = UseState<IReadOnlyList<RolePermissionMatrixRow>>([]);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        // User form state
        var (editingUserId, setEditingUserId) = UseState<int?>(null);
        var (username, setUsername) = UseState(string.Empty);
        var (password, setPassword) = UseState(string.Empty);
        var (role, setRole) = UseState(AppRoles.SalesAssociate);
        var (cashLocId, setCashLocId) = UseState<int?>(null);
        var (mustChangePwd, setMustChangePwd) = UseState(false);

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

        async Task LoadUsersAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            SafeSet(() => { setLoading(true); setError(null); });
            try
            {
                var uTask = adminClient.GetUsersAsync(page: pageNum, pageSize: 30, ct: CancellationToken.None);
                var lTask = adminClient.GetSellingLocationsAsync(CancellationToken.None);
                await Task.WhenAll(uTask, lTask);
                if (ct.IsCancellationRequested) return;
                SafeSet(() =>
                {
                    setUsersPage(uTask.Result);
                    setLocations(lTask.Result);
                });
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load users. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        async Task LoadMatrixAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            SafeSet(() => { setLoading(true); setError(null); });
            try
            {
                var rows = await adminClient.GetRolePermissionsAsync(CancellationToken.None);
                if (!ct.IsCancellationRequested) SafeSet(() => setMatrix(rows));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load permissions matrix. {ex.Message}"));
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
            if (subTab == "matrix") _ = LoadMatrixAsync();
            else _ = LoadUsersAsync();
        }, [subTab, pageNum]);

        void ResetUserForm()
        {
            setEditingUserId(null);
            setUsername(string.Empty);
            setPassword(string.Empty);
            setRole(AppRoles.SalesAssociate);
            setCashLocId(null);
            setMustChangePwd(false);
        }

        async Task SaveUserAsync()
        {
            if (saving) return;
            var u = username.Trim();
            if (string.IsNullOrWhiteSpace(u))
            {
                SafeSet(() => setError("Enter a username."));
                return;
            }
            if (!editingUserId.HasValue && string.IsNullOrWhiteSpace(password))
            {
                SafeSet(() => setError("Password is required when creating a new user."));
                return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                var input = new AdminUserInput(
                    u,
                    string.IsNullOrWhiteSpace(password) ? null : password,
                    role,
                    mustChangePwd,
                    cashLocId);
                if (editingUserId.HasValue)
                {
                    await adminClient.UpdateUserAsync(editingUserId.Value, input, CancellationToken.None);
                    if (toaster is not null) await toaster.SuccessAsync($"Updated user \"{u}\".");
                }
                else
                {
                    await adminClient.CreateUserAsync(input, CancellationToken.None);
                    if (toaster is not null) await toaster.SuccessAsync($"Created user \"{u}\".");
                }
                essentials.HapticClick();
                SafeSet(ResetUserForm);
                await LoadUsersAsync();
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        void TogglePermission(string policyName, string roleName)
        {
            setMatrix(matrix.Select(row =>
            {
                if (row.PolicyName != policyName) return row;
                return roleName switch
                {
                    AppRoles.InventoryManager => row with { CashierGranted = !row.CashierGranted },
                    AppRoles.SalesAssociate => row with { SalesAssociateGranted = !row.SalesAssociateGranted },
                    AppRoles.InventoryViewer => row with { InventoryViewerGranted = !row.InventoryViewerGranted },
                    _ => row
                };
            }).ToArray());
        }

        async Task SaveMatrixAsync()
        {
            if (saving) return;
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                var granted = new List<RolePermissionEntry>();
                foreach (var row in matrix)
                {
                    if (row.CashierGranted) granted.Add(new RolePermissionEntry(AppRoles.InventoryManager, row.PolicyName));
                    if (row.SalesAssociateGranted) granted.Add(new RolePermissionEntry(AppRoles.SalesAssociate, row.PolicyName));
                    if (row.InventoryViewerGranted) granted.Add(new RolePermissionEntry(AppRoles.InventoryViewer, row.PolicyName));
                }
                await adminClient.SaveRolePermissionsAsync(new SaveRolePermissionsInput(granted), CancellationToken.None);
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync("Role permissions saved.");
                await LoadMatrixAsync();
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        var pInfo = usersPage?.Pagination;

        return ScrollView(
            VStack(14,
                new ShinyFlexLayout([
                    UiHelpers.SegmentedTabs(
                        [("users", "Users"), ("matrix", "Role Permissions Matrix")],
                        subTab,
                        setSubTab),
                    new ShinyButton()
                        .Text(loading ? "Loading…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loading)
                        .HeightRequest(36)
                        .OnClicked(() => { if (subTab == "matrix") _ = LoadMatrixAsync(); else _ = LoadUsersAsync(); })
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(10).RowSpacing(8),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                subTab == "matrix"
                    ? UiHelpers.Card(
                        VStack(10,
                            Grid("Auto", "*,Auto",
                                VStack(2,
                                    Label("Role Permissions Matrix").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                    Label("Admins always hold all permissions. Toggle policies below for Cashier, Sales Associate, and Viewer.")
                                        .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap)
                                ).GridColumn(0),
                                new ShinyButton()
                                    .Text(saving ? "Saving…" : "Save Matrix")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(36)
                                    .OnClicked(SaveMatrixAsync)
                                    .GridColumn(1)
                            ),

                            matrix.Count == 0
                                ? UiHelpers.EmptyState(loading ? "Loading permissions…" : "No permissions found", "Click Refresh to retry.")
                                : VStack(8,
                                    matrix.Select(row =>
                                        Border(
                                            VStack(6,
                                                VStack(1,
                                                    Label(row.Title).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                                    Label(row.Description).TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap)
                                                ),
                                                new ShinyFlexLayout([
                                                    UiHelpers.Chip($"Cashier: {(row.CashierGranted ? "ON" : "OFF")}", row.CashierGranted, () => TogglePermission(row.PolicyName, AppRoles.InventoryManager)),
                                                    UiHelpers.Chip($"Sales: {(row.SalesAssociateGranted ? "ON" : "OFF")}", row.SalesAssociateGranted, () => TogglePermission(row.PolicyName, AppRoles.SalesAssociate)),
                                                    UiHelpers.Chip($"Viewer: {(row.InventoryViewerGranted ? "ON" : "OFF")}", row.InventoryViewerGranted, () => TogglePermission(row.PolicyName, AppRoles.InventoryViewer))
                                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                                            ).Padding(10, 8)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                )
                        ),
                        padding: 16)
                    : VStack(14,
                        UiHelpers.Card(
                            VStack(10,
                                Grid("Auto", "*,Auto",
                                    Label(editingUserId.HasValue ? $"Edit User (#{editingUserId})" : "Create User")
                                        .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                                    editingUserId.HasValue
                                        ? new ShinyButton().Text("Cancel Edit").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).OnClicked(ResetUserForm).GridColumn(1)
                                        : null
                                ),
                                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                                    new ShinyTextEntry().Placeholder("Username *").Text(username).OnTextChanged((_, e) => setUsername(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                    new ShinyTextEntry().Placeholder(editingUserId.HasValue ? "New password (leave blank to keep)" : "Password *").IsPassword(true).Text(password).OnTextChanged((_, e) => setPassword(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                                ).ColumnSpacing(8).RowSpacing(8),

                                Label("Role").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                new ShinyFlexLayout(
                                    AppRoles.All.Select(r => (VisualNode)UiHelpers.Chip(AppRoles.DisplayName(r), role == r, () => setRole(r))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                                locations.Count > 0
                                    ? VStack(4,
                                        Label("Default Cash Location").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                        new ShinyFlexLayout([
                                            UiHelpers.Chip("None", !cashLocId.HasValue, () => setCashLocId(null)),
                                            ..locations.Select(l => (VisualNode)UiHelpers.Chip(l.Name, cashLocId == l.Id, () => setCashLocId(l.Id)))
                                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                                    )
                                    : null,

                                new ShinyFlexLayout([
                                    UiHelpers.Chip(mustChangePwd ? "Force Password Change: YES" : "Force Password Change: NO", mustChangePwd, () => setMustChangePwd(!mustChangePwd))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                                new ShinyButton()
                                    .Text(saving ? "Saving…" : editingUserId.HasValue ? "Update User" : "Create User")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(40)
                                    .HStart()
                                    .OnClicked(SaveUserAsync)
                            ),
                            padding: 16),

                        UiHelpers.Card(
                            VStack(8,
                                Label($"Users ({pInfo?.Total ?? usersPage?.Items.Count ?? 0})")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                usersPage is null || usersPage.Items.Count == 0
                                    ? UiHelpers.EmptyState(loading ? "Loading users…" : "No users found", "Create your first staff account above.")
                                    : VStack(6,
                                        usersPage.Items.Select(u =>
                                            Border(
                                                Grid("Auto", "*,Auto",
                                                    VStack(2,
                                                        new ShinyFlexLayout([
                                                            Label(u.Username).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).VCenter(),
                                                            ..u.Roles.Select(r => (VisualNode)new PillView().Text(AppRoles.DisplayName(r)).Type(r == AppRoles.Admin ? PillType.Critical : PillType.Info).FontSize(10))
                                                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                                                        Label($"{(u.CashLocationName is not null ? $"Location: {u.CashLocationName}" : "No default location")}{(u.MustChangePassword ? " · Must change password" : "")}")
                                                            .TextColor(BrandTheme.TextMuted).FontSize(11)
                                                    ).GridColumn(0),
                                                    new ShinyButton()
                                                        .Text("Edit")
                                                        .Type(ButtonType.Secondary)
                                                        .Appearance(ButtonAppearance.Tonal)
                                                        .HeightRequest(32)
                                                        .VCenter()
                                                        .OnClicked(() =>
                                                        {
                                                            setEditingUserId(u.Id);
                                                            setUsername(u.Username);
                                                            setPassword(string.Empty);
                                                            setRole(u.Roles.FirstOrDefault() ?? AppRoles.SalesAssociate);
                                                            setCashLocId(u.CashLocationId);
                                                            setMustChangePwd(u.MustChangePassword);
                                                        })
                                                        .GridColumn(1)
                                                ).Padding(10, 8)
                                            )
                                            .BackgroundColor(editingUserId == u.Id ? BrandTheme.PrimarySoft : BrandTheme.CardElevated)
                                            .Stroke(editingUserId == u.Id ? BrandTheme.Primary : BrandTheme.CardBorder)
                                            .StrokeThickness(editingUserId == u.Id ? 1.5 : 1)
                                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                    ),
                                pInfo is not null && pInfo.Pages > 1
                                    ? HStack(8,
                                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(pageNum > 1).OnClicked(() => setPageNum(Math.Max(1, pageNum - 1))),
                                        Label($"Page {pInfo.Number} of {pInfo.Pages}").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(pageNum < pInfo.Pages).OnClicked(() => setPageNum(pageNum + 1))
                                    ).HCenter()
                                    : null
                            ),
                            padding: 16)
                    )
            ).Padding(pad)
        );
    }
}
