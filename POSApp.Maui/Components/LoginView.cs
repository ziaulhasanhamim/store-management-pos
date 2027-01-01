using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.Services;
using Aspect = Microsoft.Maui.Aspect;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class LoginView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] ConnectionStore _connection;
    [Inject] SessionController _session;

    public override VisualNode Render()
    {

        var mustChangePassword = _session.MustChangePassword;

        var (username, setUsername) = UseState(string.Empty);
        var (password, setPassword) = UseState(string.Empty);
        var (currentPassword, setCurrentPassword) = UseState(string.Empty);
        var (newPassword, setNewPassword) = UseState(string.Empty);
        var (confirmPassword, setConfirmPassword) = UseState(string.Empty);
        var (busy, setBusy) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var mountedRef = UseRef(true);
        var loginCtsRef = UseRef<CancellationTokenSource?>(null);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loginCtsRef);
            };
        }, []);

        async Task HandleLoginAsync()
        {
            if (busy) return;
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                setError("Enter both username and password.");
                return;
            }

            var cts = RequestCancellation.Replace(loginCtsRef, out var ct);
            setBusy(true);
            setError(null);
            try
            {
                await _session.LoginAsync(username, password, ct);
                if (mountedRef.Current) setPassword(string.Empty);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setError(ex.Message);
            }
            catch (Exception ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setError($"Unable to reach {_connection.ServerHost}. {ex.Message}");
            }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setBusy(false);
                RequestCancellation.ReleaseOwned(loginCtsRef, cts);
            }
        }

        async Task HandleChangePasswordAsync()
        {
            if (busy) return;
            if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword))
            {
                setError("Enter your current and new password.");
                return;
            }

            if (newPassword.Length < 6)
            {
                setError("New password must be at least 6 characters.");
                return;
            }

            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                setError("New passwords do not match.");
                return;
            }

            var cts = RequestCancellation.Replace(loginCtsRef, out var ct);
            setBusy(true);
            setError(null);
            try
            {
                await _session.ChangePasswordAsync(currentPassword, newPassword, ct);
                if (mountedRef.Current)
                {
                    setCurrentPassword(string.Empty);
                    setNewPassword(string.Empty);
                    setConfirmPassword(string.Empty);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setError(ex.Message);
            }
            catch (Exception ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setError($"Could not update password. {ex.Message}");
            }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setBusy(false);
                RequestCancellation.ReleaseOwned(loginCtsRef, cts);
            }
        }

        return Grid("*", "*",
            ScrollView(
                VStack(16,
                    Border(
                        VStack(18,
                            // Brand header
                            VStack(10,
                                Border(
                                    Image("app_logo.png")
                                        .Aspect(Aspect.AspectFill)
                                        .WidthRequest(44)
                                        .HeightRequest(44)
                                )
                                .StrokeShape(RoundRectangle().CornerRadius(14))
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .BackgroundColor(BrandTheme.SidebarBackground)
                                .WidthRequest(56)
                                .HeightRequest(56)
                                .HCenter(),

                                VStack(2,
                                    Label(_brand.AppName)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(22)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HCenter(),
                                    Label(mustChangePassword
                                            ? "Update your password to continue"
                                            : "Sign in to your store command terminal")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(13)
                                        .HorizontalTextAlignment(TextAlignment.Center)
                                        .HCenter()
                                ),

                                // Locked read-only server badge (Sky soft semantic pair)
                                Border(
                                    HStack(6,
                                        BoxView()
                                            .WidthRequest(7)
                                            .HeightRequest(7)
                                            .CornerRadius(4)
                                            .Color(BrandTheme.SkySoftFg)
                                            .VCenter(),
                                        Label($"Locked · {_connection.ServerHost}")
                                            .TextColor(BrandTheme.SkySoftFg)
                                            .FontSize(11)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                            .VCenter()
                                    )
                                    .Padding(11, 5)
                                )
                                .BackgroundColor(BrandTheme.SkySoft)
                                .Stroke(BrandTheme.SkySoftBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(99))
                                .HCenter()
                            ),

                            mustChangePassword
                                ? VStack(12,
                                    new ShinyTextEntry()
                                        .Placeholder("Current password")
                                        .IsPassword(true)
                                        .Text(currentPassword)
                                        .OnTextChanged((_, e) => setCurrentPassword(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    new ShinyTextEntry()
                                        .Placeholder("New password")
                                        .IsPassword(true)
                                        .Text(newPassword)
                                        .OnTextChanged((_, e) => setNewPassword(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    new ShinyTextEntry()
                                        .Placeholder("Confirm new password")
                                        .IsPassword(true)
                                        .Text(confirmPassword)
                                        .OnTextChanged((_, e) => setConfirmPassword(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    error is not null
                                        ? UiHelpers.ErrorBanner(error)
                                        : null,

                                    new ShinyButton()
                                        .Text(busy ? "Updating…" : "Update Password")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(busy)
                                        .HeightRequest(48)
                                        .HFill()
                                        .OnClicked(HandleChangePasswordAsync),

                                    new ShinyButton()
                                        .Text("Sign Out")
                                        .Type(ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(44)
                                        .HFill()
                                        .OnClicked(() => _ = _session.LogoutAsync())
                                )
                                : VStack(12,
                                    new ShinyTextEntry()
                                        .Placeholder("Username")
                                        .Text(username)
                                        .OnTextChanged((_, e) => setUsername(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    new ShinyTextEntry()
                                        .Placeholder("Password")
                                        .IsPassword(true)
                                        .Text(password)
                                        .OnTextChanged((_, e) => setPassword(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    error is not null
                                        ? UiHelpers.ErrorBanner(error)
                                        : null,

                                    new ShinyButton()
                                        .Text(busy ? "Signing in…" : "Sign In")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(busy)
                                        .HeightRequest(48)
                                        .HFill()
                                        .Margin(0, 4, 0, 0)
                                        .OnClicked(HandleLoginAsync)
                                ),

                            HStack(8,
                                new PillView().Text(_brand.BadgeText).Type(PillType.Info).FontSize(10).VCenter(),
                                Label("Your session persists securely on this device.")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                                    .VCenter()
                            )
                            .HCenter()
                        )
                        .Padding(28)
                    )
                    .BackgroundColor(BrandTheme.CardSurface)
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
                    .MaximumWidthRequest(420)
                    .HCenter()
                )
                .Padding(20, 40)
                .VCenter()
            )
        )
        .BackgroundColor(BrandTheme.WindowBackground);
    }
}
