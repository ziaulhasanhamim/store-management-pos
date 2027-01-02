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

        var usernameRef = UseRef(string.Empty);
        var passwordRef = UseRef(string.Empty);
        var currentPasswordRef = UseRef(string.Empty);
        var newPasswordRef = UseRef(string.Empty);
        var confirmPasswordRef = UseRef(string.Empty);

        var usernameEntryRef = UseRef<Microsoft.Maui.Controls.Entry?>(null);
        var passwordEntryRef = UseRef<Microsoft.Maui.Controls.Entry?>(null);
        var currentPwdEntryRef = UseRef<Microsoft.Maui.Controls.Entry?>(null);
        var newPwdEntryRef = UseRef<Microsoft.Maui.Controls.Entry?>(null);
        var confirmPwdEntryRef = UseRef<Microsoft.Maui.Controls.Entry?>(null);

        var (busy, setBusy) = UseState(false);
        var (browserWaiting, setBrowserWaiting) = UseState(false);
        var (showPasswordForm, setShowPasswordForm) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var mountedRef = UseRef(true);
        var loginCtsRef = UseRef<CancellationTokenSource?>(null);
        var busyRef = UseRef(false);
        busyRef.Current = busy;

        void DismissFocus()
        {
            usernameEntryRef.Current?.Unfocus();
            passwordEntryRef.Current?.Unfocus();
            currentPwdEntryRef.Current?.Unfocus();
            newPwdEntryRef.Current?.Unfocus();
            confirmPwdEntryRef.Current?.Unfocus();
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loginCtsRef);
            };
        }, []);

        async Task HandleBrowserLoginAsync()
        {
            if (busyRef.Current) return;

            DismissFocus();

            var cts = RequestCancellation.Replace(loginCtsRef, out var ct);
            busyRef.Current = true;
            setBusy(true);
            setBrowserWaiting(true);
            setError(null);
            var res = await _session.LoginWithBrowserAsync(ct).ToResultAsync(ct);
            if (mountedRef.Current && !ct.IsCancellationRequested)
            {
                if (res.IsFailure && !res.IsCanceled())
                {
                    var prefix = res.TryGetError(out var fault) && fault is BetterErrors.UnavailableError
                        ? $"Unable to reach {_connection.ServerHost}. "
                        : string.Empty;
                    setError($"{prefix}{res.UserMessage("Browser sign-in failed. Please try again.")}");
                }
                busyRef.Current = false;
                setBusy(false);
                setBrowserWaiting(false);
            }
            RequestCancellation.ReleaseOwned(loginCtsRef, cts);
        }

        void HandleCancelBrowserLogin()
        {
            RequestCancellation.CancelSlot(loginCtsRef);
            busyRef.Current = false;
            setBusy(false);
            setBrowserWaiting(false);
            setError(null);
        }

        async Task HandleLoginAsync()
        {
            if (busyRef.Current) return;
            var user = usernameEntryRef.Current?.Text ?? usernameRef.Current;
            var pass = passwordEntryRef.Current?.Text ?? passwordRef.Current;
            usernameRef.Current = user;
            passwordRef.Current = pass;

            DismissFocus();

            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(pass))
            {
                setError("Enter both username and password.");
                return;
            }

            var cts = RequestCancellation.Replace(loginCtsRef, out var ct);
            busyRef.Current = true;
            setBusy(true);
            setError(null);
            var res = await _session.LoginAsync(user, pass, ct).ToResultAsync(ct);
            if (mountedRef.Current && !ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled())
                    {
                        var prefix = res.TryGetError(out var fault) && fault is BetterErrors.UnavailableError
                            ? $"Unable to reach {_connection.ServerHost}. "
                            : string.Empty;
                        setError($"{prefix}{res.UserMessage()}");
                    }
                }
                else
                {
                    passwordRef.Current = string.Empty;
                    if (passwordEntryRef.Current is { } pe)
                    {
                        pe.Text = string.Empty;
                    }
                }
                busyRef.Current = false;
                setBusy(false);
            }
            RequestCancellation.ReleaseOwned(loginCtsRef, cts);
        }

        async Task HandleChangePasswordAsync()
        {
            if (busyRef.Current) return;
            var cur = currentPwdEntryRef.Current?.Text ?? currentPasswordRef.Current;
            var next = newPwdEntryRef.Current?.Text ?? newPasswordRef.Current;
            var confirm = confirmPwdEntryRef.Current?.Text ?? confirmPasswordRef.Current;
            currentPasswordRef.Current = cur;
            newPasswordRef.Current = next;
            confirmPasswordRef.Current = confirm;

            DismissFocus();

            if (string.IsNullOrEmpty(cur) || string.IsNullOrEmpty(next))
            {
                setError("Enter your current and new password.");
                return;
            }

            if (next.Length < 6)
            {
                setError("New password must be at least 6 characters.");
                return;
            }

            if (!string.Equals(next, confirm, StringComparison.Ordinal))
            {
                setError("New passwords do not match.");
                return;
            }

            var cts = RequestCancellation.Replace(loginCtsRef, out var ct);
            busyRef.Current = true;
            setBusy(true);
            setError(null);
            var res = await _session.ChangePasswordAsync(cur, next, ct).ToResultAsync(ct);
            if (mountedRef.Current && !ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled())
                    {
                        setError(res.UserMessage("Could not update password."));
                    }
                }
                else
                {
                    currentPasswordRef.Current = string.Empty;
                    newPasswordRef.Current = string.Empty;
                    confirmPasswordRef.Current = string.Empty;
                    if (currentPwdEntryRef.Current is { } ce) ce.Text = string.Empty;
                    if (newPwdEntryRef.Current is { } ne) ne.Text = string.Empty;
                    if (confirmPwdEntryRef.Current is { } cf) cf.Text = string.Empty;
                }
                busyRef.Current = false;
                setBusy(false);
            }
            RequestCancellation.ReleaseOwned(loginCtsRef, cts);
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
                                        .ReturnType(ReturnType.Next)
                                        .OnEntryAttached(e => currentPwdEntryRef.Current = e)
                                        .OnTextChanged((_, e) => currentPasswordRef.Current = e.NewTextValue ?? string.Empty)
                                        .OnCompleted(() => newPwdEntryRef.Current?.Focus())
                                        .HeightRequest(48)
                                        .WithKey("login:pwd-current"),

                                    new ShinyTextEntry()
                                        .Placeholder("New password")
                                        .IsPassword(true)
                                        .ReturnType(ReturnType.Next)
                                        .OnEntryAttached(e => newPwdEntryRef.Current = e)
                                        .OnTextChanged((_, e) => newPasswordRef.Current = e.NewTextValue ?? string.Empty)
                                        .OnCompleted(() => confirmPwdEntryRef.Current?.Focus())
                                        .HeightRequest(48)
                                        .WithKey("login:pwd-new"),

                                    new ShinyTextEntry()
                                        .Placeholder("Confirm new password")
                                        .IsPassword(true)
                                        .ReturnType(ReturnType.Go)
                                        .OnEntryAttached(e => confirmPwdEntryRef.Current = e)
                                        .OnTextChanged((_, e) => confirmPasswordRef.Current = e.NewTextValue ?? string.Empty)
                                        .OnCompleted(() => _ = HandleChangePasswordAsync())
                                        .HeightRequest(48)
                                        .WithKey("login:pwd-confirm"),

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
                                        .OnClicked(HandleChangePasswordAsync)
                                        .WithKey("login:pwd-submit"),

                                    new ShinyButton()
                                        .Text("Sign Out")
                                        .Type(ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(44)
                                        .HFill()
                                        .OnClicked(() => _ = _session.LogoutAsync())
                                )
                                : VStack(12,
                                    new ShinyButton()
                                        .Text(browserWaiting ? "Waiting for browser sign-in…" : "Sign in with Browser")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(browserWaiting)
                                        .IsEnabled(!busy || browserWaiting)
                                        .HeightRequest(48)
                                        .HFill()
                                        .OnClicked(HandleBrowserLoginAsync)
                                        .WithKey("login:browser"),

                                    browserWaiting
                                        ? VStack(8,
                                            Label("Waiting for browser sign-in…")
                                                .TextColor(BrandTheme.TextSecondary)
                                                .FontSize(12)
                                                .HorizontalTextAlignment(TextAlignment.Center)
                                                .HCenter(),
                                            new ShinyButton()
                                                .Text("Cancel")
                                                .Type(ButtonType.Secondary)
                                                .Appearance(ButtonAppearance.Outlined)
                                                .HeightRequest(40)
                                                .HFill()
                                                .OnClicked(HandleCancelBrowserLogin)
                                                .WithKey("login:browser-cancel")
                                        )
                                        : null,

                                    error is not null && !showPasswordForm
                                        ? UiHelpers.ErrorBanner(error)
                                        : null,

                                    Grid("Auto", "*,Auto,*",
                                        BoxView()
                                            .HeightRequest(1)
                                            .Color(BrandTheme.CardBorder)
                                            .VCenter(),
                                        Label("OR")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(10)
                                            .FontAttributes(FontAttributes.Bold)
                                            .Margin(10, 0)
                                            .GridColumn(1)
                                            .VCenter(),
                                        BoxView()
                                            .HeightRequest(1)
                                            .Color(BrandTheme.CardBorder)
                                            .GridColumn(2)
                                            .VCenter()
                                    )
                                    .Margin(0, 4),

                                    new ShinyButton()
                                        .Text(showPasswordForm ? "Hide username & password" : "Or sign in with username & password")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .IsEnabled(!browserWaiting)
                                        .HeightRequest(40)
                                        .HFill()
                                        .OnClicked(() =>
                                        {
                                            setShowPasswordForm(!showPasswordForm);
                                            setError(null);
                                        })
                                        .WithKey("login:toggle-password"),

                                    showPasswordForm
                                        ? VStack(12,
                                            new ShinyTextEntry()
                                                .Placeholder("Username")
                                                .ReturnType(ReturnType.Next)
                                                .OnEntryAttached(e => usernameEntryRef.Current = e)
                                                .OnTextChanged((_, e) => usernameRef.Current = e.NewTextValue ?? string.Empty)
                                                .OnCompleted(() => passwordEntryRef.Current?.Focus())
                                                .HeightRequest(48)
                                                .WithKey("login:user"),

                                            new ShinyTextEntry()
                                                .Placeholder("Password")
                                                .IsPassword(true)
                                                .ReturnType(ReturnType.Go)
                                                .OnEntryAttached(e => passwordEntryRef.Current = e)
                                                .OnTextChanged((_, e) => passwordRef.Current = e.NewTextValue ?? string.Empty)
                                                .OnCompleted(() => _ = HandleLoginAsync())
                                                .HeightRequest(48)
                                                .WithKey("login:pass"),

                                            error is not null
                                                ? UiHelpers.ErrorBanner(error)
                                                : null,

                                            new ShinyButton()
                                                .Text(busy && !browserWaiting ? "Signing in…" : "Sign In")
                                                .Type(ButtonType.Primary)
                                                .Appearance(ButtonAppearance.Filled)
                                                .IsBusy(busy && !browserWaiting)
                                                .IsEnabled(!browserWaiting)
                                                .HeightRequest(48)
                                                .HFill()
                                                .Margin(0, 4, 0, 0)
                                                .OnClicked(HandleLoginAsync)
                                                .WithKey("login:submit")
                                        )
                                        : null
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
