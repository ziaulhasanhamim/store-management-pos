using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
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

public sealed class LoginView : HookComponent
{
    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var connection = Component.Services.GetRequiredService<ConnectionStore>();
        var session = Component.Services.GetRequiredService<SessionController>();

        var mustChangePassword = session.MustChangePassword;

        var (username, setUsername) = UseState(string.Empty);
        var (password, setPassword) = UseState(string.Empty);
        var (currentPassword, setCurrentPassword) = UseState(string.Empty);
        var (newPassword, setNewPassword) = UseState(string.Empty);
        var (confirmPassword, setConfirmPassword) = UseState(string.Empty);
        var (busy, setBusy) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var mountedRef = UseRef(true);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
            };
        }, []);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current)
                {
                    update();
                }
            });
        }

        async Task HandleLoginAsync()
        {
            if (busy) return;
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                SafeSet(() => setError("Enter both username and password."));
                return;
            }

            SafeSet(() =>
            {
                setBusy(true);
                setError(null);
            });
            try
            {
                await session.LoginAsync(username, password);
                SafeSet(() => setPassword(string.Empty));
            }
            catch (InventoryRequestException ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to reach {connection.ServerHost}. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusy(false));
            }
        }

        async Task HandleChangePasswordAsync()
        {
            if (busy) return;
            if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword))
            {
                SafeSet(() => setError("Enter your current and new password."));
                return;
            }

            if (newPassword.Length < 6)
            {
                SafeSet(() => setError("New password must be at least 6 characters."));
                return;
            }

            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                SafeSet(() => setError("New passwords do not match."));
                return;
            }

            SafeSet(() =>
            {
                setBusy(true);
                setError(null);
            });
            try
            {
                await session.ChangePasswordAsync(currentPassword, newPassword);
                SafeSet(() =>
                {
                    setCurrentPassword(string.Empty);
                    setNewPassword(string.Empty);
                    setConfirmPassword(string.Empty);
                });
            }
            catch (InventoryRequestException ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Could not update password. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setBusy(false));
            }
        }

        return new Grid("*", "*")
        {
            new ScrollView
            {
                new VStack(spacing: 16)
                {
                    new Border
                    {
                        new VStack(spacing: 18)
                        {
                            // Brand header
                            new VStack(spacing: 10)
                            {
                                new Border
                                {
                                    new Image("app_logo.png")
                                        .Aspect(Aspect.AspectFill)
                                        .WidthRequest(44)
                                        .HeightRequest(44)
                                }
                                .StrokeShape(new RoundRectangle().CornerRadius(14))
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .BackgroundColor(BrandTheme.SidebarBackground)
                                .WidthRequest(56)
                                .HeightRequest(56)
                                .HCenter(),

                                new VStack(spacing: 2)
                                {
                                    new Label(brand.AppName)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(22)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HCenter(),
                                    new Label(mustChangePassword
                                            ? "Update your password to continue"
                                            : "Sign in to your store command terminal")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(13)
                                        .HorizontalTextAlignment(TextAlignment.Center)
                                        .HCenter()
                                },

                                // Locked read-only server badge (Sky soft semantic pair)
                                new Border
                                {
                                    new HStack(spacing: 6)
                                    {
                                        new BoxView()
                                            .WidthRequest(7)
                                            .HeightRequest(7)
                                            .CornerRadius(4)
                                            .Color(BrandTheme.SkySoftFg)
                                            .VCenter(),
                                        new Label($"Locked · {connection.ServerHost}")
                                            .TextColor(BrandTheme.SkySoftFg)
                                            .FontSize(11)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                            .VCenter()
                                    }
                                    .Padding(11, 5)
                                }
                                .BackgroundColor(BrandTheme.SkySoft)
                                .Stroke(BrandTheme.SkySoftBorder)
                                .StrokeThickness(1)
                                .StrokeShape(new RoundRectangle().CornerRadius(99))
                                .HCenter()
                            },

                            mustChangePassword
                                ? new VStack(spacing: 12)
                                {
                                    new TextEntry()
                                        .Placeholder("Current password")
                                        .IsPassword(true)
                                        .Text(currentPassword)
                                        .OnTextChanged((_, e) => setCurrentPassword(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    new TextEntry()
                                        .Placeholder("New password")
                                        .IsPassword(true)
                                        .Text(newPassword)
                                        .OnTextChanged((_, e) => setNewPassword(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    new TextEntry()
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
                                        .OnClicked(() => _ = session.LogoutAsync())
                                }
                                : new VStack(spacing: 12)
                                {
                                    new TextEntry()
                                        .Placeholder("Username")
                                        .Text(username)
                                        .OnTextChanged((_, e) => setUsername(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(48),

                                    new TextEntry()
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
                                },

                            new HStack(spacing: 8)
                            {
                                new PillView().Text(brand.BadgeText).Type(PillType.Info).FontSize(10).VCenter(),
                                new Label("Your session persists securely on this device.")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                                    .VCenter()
                            }
                            .HCenter()
                        }
                        .Padding(28)
                    }
                    .BackgroundColor(BrandTheme.CardSurface)
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.CardRadius))
                    .MaximumWidthRequest(420)
                    .HCenter()
                }
                .Padding(20, 40)
                .VCenter()
            }
        }
        .BackgroundColor(BrandTheme.WindowBackground);
    }
}
