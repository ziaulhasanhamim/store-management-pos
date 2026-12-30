using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class StoreSettingsView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public StoreSettingsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var adminClient = Component.Services.GetRequiredService<IAdminClient>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (hasOverrides, setHasOverrides) = UseState(false);

        var (storeName, setStoreName) = UseState(string.Empty);
        var (storeSubtitle, setStoreSubtitle) = UseState(string.Empty);
        var (storeAddress, setStoreAddress) = UseState(string.Empty);
        var (storeCity, setStoreCity) = UseState(string.Empty);
        var (storePhone, setStorePhone) = UseState(string.Empty);
        var (storeEmail, setStoreEmail) = UseState(string.Empty);
        var (storeWebsite, setStoreWebsite) = UseState(string.Empty);
        var (invoiceFooter, setInvoiceFooter) = UseState(string.Empty);
        var (currencyCode, setCurrencyCode) = UseState("BDT");
        var (timeZone, setTimeZone) = UseState("Asia/Dhaka");
        var (onlineDelivery, setOnlineDelivery) = UseState(false);
        var (defaultDeliveryCharge, setDefaultDeliveryCharge) = UseState("0");
        var (showPaymentBreakdown, setShowPaymentBreakdown) = UseState(true);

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

        void ApplySettings(AppCustomizationSettings s)
        {
            setStoreName(s.StoreName);
            setStoreSubtitle(s.StoreSubtitle);
            setStoreAddress(s.StoreAddress);
            setStoreCity(s.StoreCity);
            setStorePhone(s.StorePhone);
            setStoreEmail(s.StoreEmail);
            setStoreWebsite(s.StoreWebsite);
            setInvoiceFooter(s.InvoiceFooter);
            setCurrencyCode(s.CurrencyCode);
            setTimeZone(s.BusinessTimeZone);
            setOnlineDelivery(s.OnlineDeliveryEnabled);
            setDefaultDeliveryCharge(s.DefaultDeliveryCharge.ToString("0.##", CultureInfo.InvariantCulture));
            setShowPaymentBreakdown(s.ShowPaymentBreakdownOnBill);
            setHasOverrides(s.HasCustomOverrides);
        }

        async Task LoadAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            SafeSet(() => { setLoading(true); setError(null); });
            try
            {
                var res = await adminClient.GetSettingsAsync(CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                SafeSet(() => ApplySettings(res));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load store settings. {ex.Message}"));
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
            _ = LoadAsync();
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        async Task SaveAsync()
        {
            if (saving) return;
            if (!decimal.TryParse(defaultDeliveryCharge, NumberStyles.Any, CultureInfo.InvariantCulture, out var charge) || charge < 0)
            {
                SafeSet(() => setError("Enter a valid default delivery charge (0 or greater)."));
                return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                var updated = await adminClient.SaveSettingsAsync(new AppCustomizationInput
                {
                    StoreName = storeName.Trim(),
                    StoreSubtitle = storeSubtitle.Trim(),
                    StoreAddress = storeAddress.Trim(),
                    StoreCity = storeCity.Trim(),
                    StorePhone = storePhone.Trim(),
                    StoreEmail = storeEmail.Trim(),
                    StoreWebsite = storeWebsite.Trim(),
                    InvoiceFooter = invoiceFooter.Trim(),
                    CurrencyCode = currencyCode.Trim().ToUpperInvariant(),
                    BusinessTimeZone = timeZone.Trim(),
                    OnlineDeliveryEnabled = onlineDelivery,
                    DefaultDeliveryCharge = charge,
                    ShowPaymentBreakdownOnBill = showPaymentBreakdown
                }, CancellationToken.None);
                SafeSet(() => ApplySettings(updated));
                await session.ValidateSessionAsync();
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync("Store settings saved.");
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        async Task ResetAsync()
        {
            if (saving) return;
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Reset Store Settings",
                    "Reset all store customization settings back to server defaults?",
                    "Reset",
                    "Cancel");
                if (!ok) return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                var reset = await adminClient.ResetSettingsAsync(CancellationToken.None);
                SafeSet(() => ApplySettings(reset));
                await session.ValidateSessionAsync();
                essentials.HapticLongPress();
                if (toaster is not null) await toaster.InfoAsync("Store settings reset to defaults.");
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        VisualNode Field(string label, string placeholder, string value, Action<string> setter) =>
            VStack(4,
                Label(label).TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                new ShinyTextEntry()
                    .Placeholder(placeholder)
                    .Text(value)
                    .OnTextChanged((_, e) => setter(e.NewTextValue ?? string.Empty))
                    .HeightRequest(40));

        return ScrollView(
            VStack(14,
                Grid("Auto", "*,Auto,Auto",
                    new ShinyFlexLayout([
                        Label("Store Settings")
                            .TextColor(BrandTheme.TextPrimary).FontSize(17).FontAttributes(FontAttributes.Bold).VCenter(),
                        new PillView()
                            .Text(hasOverrides ? "Custom overrides" : "Defaults")
                            .Type(hasOverrides ? PillType.Info : PillType.Success)
                            .FontSize(10).VCenter()
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(4).GridColumn(0),
                    new ShinyButton().Text(loading ? "Loading…" : "Reload").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).IsBusy(loading).HeightRequest(36).Margin(0, 0, 8, 0).OnClicked(LoadAsync).GridColumn(1),
                    new ShinyButton().Text("Reset Defaults").Type(ButtonType.Critical).Appearance(ButtonAppearance.Outlined).HeightRequest(36).IsEnabled(!saving).OnClicked(ResetAsync).GridColumn(2)
                ),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                UiHelpers.Card(
                    VStack(10,
                        Label("Business Identity").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                            Field("Store Name", "My Store", storeName, setStoreName).GridRow(0).GridColumn(0),
                            Field("Subtitle", "Tagline or branch", storeSubtitle, setStoreSubtitle).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(10).RowSpacing(10),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                            Field("Address", "Street address", storeAddress, setStoreAddress).GridRow(0).GridColumn(0),
                            Field("City", "City / area", storeCity, setStoreCity).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(10).RowSpacing(10),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                            Field("Phone", "+880...", storePhone, setStorePhone).GridRow(0).GridColumn(0),
                            Field("Email", "store@example.com", storeEmail, setStoreEmail).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            Field("Website", "https://...", storeWebsite, setStoreWebsite).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(10).RowSpacing(10),
                        Field("Invoice Footer", "Thank you for shopping with us!", invoiceFooter, setInvoiceFooter)
                    ),
                    padding: 16),

                UiHelpers.Card(
                    VStack(10,
                        Label("Locale, Delivery & Receipt Options").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                            Field("Currency Code", "BDT", currencyCode, setCurrencyCode).GridRow(0).GridColumn(0),
                            Field("Business Time Zone", "Asia/Dhaka", timeZone, setTimeZone).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(10).RowSpacing(10),

                        new ShinyFlexLayout([
                            UiHelpers.Chip(onlineDelivery ? "Online Delivery: ON" : "Online Delivery: OFF", onlineDelivery, () => setOnlineDelivery(!onlineDelivery)),
                            UiHelpers.Chip(showPaymentBreakdown ? "Bill Payment Breakdown: ON" : "Bill Payment Breakdown: OFF", showPaymentBreakdown, () => setShowPaymentBreakdown(!showPaymentBreakdown))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                        onlineDelivery
                            ? Field("Default Delivery Charge", "0", defaultDeliveryCharge, setDefaultDeliveryCharge)
                            : null,

                        new ShinyButton()
                            .Text(saving ? "Saving…" : "Save Store Settings")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(42)
                            .HStart()
                            .OnClicked(SaveAsync)
                    ),
                    padding: 16)
            ).Padding(pad)
        );
    }
}
