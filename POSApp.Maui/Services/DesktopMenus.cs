using MauiReactor;
using Microsoft.Maui.Controls;
using ContentPage = Microsoft.Maui.Controls.ContentPage;
using KeyboardAccelerator = Microsoft.Maui.Controls.KeyboardAccelerator;
using KeyboardAcceleratorModifiers = Microsoft.Maui.KeyboardAcceleratorModifiers;
using MenuBarItem = Microsoft.Maui.Controls.MenuBarItem;
using MenuFlyout = Microsoft.Maui.Controls.MenuFlyout;
using MenuFlyoutItem = Microsoft.Maui.Controls.MenuFlyoutItem;
using MenuFlyoutSeparator = Microsoft.Maui.Controls.MenuFlyoutSeparator;

namespace POSApp.Maui.Services;

public sealed record ContextMenuAction(
    string Text,
    Action OnClick,
    bool IsEnabled = true,
    bool IsSeparatorBefore = false);

/// <summary>
/// Helpers for attaching native MAUI right-click context menus (<see cref="FlyoutBase.ContextFlyoutProperty"/>,
/// rendered by Platform.Maui.Skia as <c>SkiaMenu</c> on secondary click) and building the native desktop
/// menu bar (<see cref="Microsoft.Maui.Controls.Page.MenuBarItems"/>, routed to <c>MacMenuBar</c> / <c>WindowsMenuBar</c>).
/// </summary>
public static class DesktopMenus
{
    public static T WithContextMenu<T>(this T node, params ContextMenuAction[] actions) where T : VisualNode
    {
#if ANDROID || IOS
        return node;
#else
        if (actions.Length == 0)
        {
            return node;
        }

        var flyout = BuildFlyout(actions);
        node.SetProperty(FlyoutBase.ContextFlyoutProperty, flyout);
        return node;
#endif
    }

    public static void AttachContextMenu(BindableObject target, params ContextMenuAction[] actions)
    {
#if ANDROID || IOS
        return;
#else
        if (actions.Length == 0)
        {
            FlyoutBase.SetContextFlyout(target, null);
            return;
        }

        FlyoutBase.SetContextFlyout(target, BuildFlyout(actions));
#endif
    }

    public static MenuFlyout BuildFlyout(IReadOnlyList<ContextMenuAction> actions)
    {
        var flyout = new MenuFlyout();
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            if (action.IsSeparatorBefore && i > 0)
            {
                flyout.Add(new MenuFlyoutSeparator());
            }

            var item = new MenuFlyoutItem
            {
                Text = action.Text,
                IsEnabled = action.IsEnabled
            };
            var callback = action.OnClick;
            item.Clicked += (_, _) => callback();
            flyout.Add(item);
        }

        return flyout;
    }

    public static MenuFlyoutItem Item(string text, Action onClick, bool isEnabled = true, KeyboardAcceleratorModifiers? modifiers = null, string? key = null)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            IsEnabled = isEnabled
        };
        if (modifiers is { } m && !string.IsNullOrEmpty(key))
        {
            item.KeyboardAccelerators.Add(new KeyboardAccelerator
            {
                Modifiers = m,
                Key = key
            });
        }
        item.Clicked += (_, _) => onClick();
        return item;
    }

    public static void SyncAppMenuBar(
        ContentPage page,
        string appName,
        bool isAuthenticated,
        bool canManageUsers,
        string themeMode,
        string posMode,
        string billFormat,
        bool autoOpenBill,
        Action<string> navigate,
        Action printActive,
        Action<string> setTheme,
        Action toggleTheme,
        Action<string> setPosMode,
        Action<string> setBillFormat,
        Action toggleAutoOpenBill,
        Action openCommandPalette,
        Action copyServerUrl,
        Action openWebApp,
        Action signOut,
        Action showShortcuts)
    {
        page.MenuBarItems.Clear();

#if ANDROID || IOS
        // Never display a desktop menu bar on mobile / tablet OSes.
        return;
#endif

        if (!isAuthenticated)
        {
            var helpOnly = new MenuBarItem { Text = "Help" };
            helpOnly.Add(Item("Copy Server URL", copyServerUrl));
            helpOnly.Add(Item("Open Web App", openWebApp));
            page.MenuBarItems.Add(helpOnly);
            return;
        }

        // File
        var fileMenu = new MenuBarItem { Text = "File" };
        fileMenu.Add(Item("Print Active View…", printActive, modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "P"));
        fileMenu.Add(new MenuFlyoutSeparator());
        fileMenu.Add(Item("New Sale (POS)", () => navigate("pos"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "N"));
        fileMenu.Add(Item("New Purchase / Receiving", () => navigate("receiving")));
        fileMenu.Add(Item("Stock Ops (Takes / Waste / Adj.)", () => navigate("stock")));
        fileMenu.Add(new MenuFlyoutSeparator());
        fileMenu.Add(Item("Sign Out", signOut));
        page.MenuBarItems.Add(fileMenu);

        // Go
        var goMenu = new MenuBarItem { Text = "Go" };
        goMenu.Add(Item("Command Palette…", openCommandPalette, modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "K"));
        goMenu.Add(new MenuFlyoutSeparator());
        goMenu.Add(Item("Pulse", () => navigate("pulse"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "1"));
        goMenu.Add(Item("Express POS", () => navigate("pos"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "2"));
        goMenu.Add(Item("Catalog & Items", () => navigate("catalog"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "3"));
        goMenu.Add(Item("Receiving & Purchases", () => navigate("receiving"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "4"));
        goMenu.Add(Item("Stock Ops", () => navigate("stock"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "5"));
        goMenu.Add(Item("Cash & Finance", () => navigate("money"), modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "6"));
        goMenu.Add(new MenuFlyoutSeparator());
        goMenu.Add(Item("Customers", () => navigate("customers")));
        goMenu.Add(Item("Suppliers", () => navigate("suppliers")));
        goMenu.Add(Item("Reports", () => navigate("reports")));
        if (canManageUsers)
        {
            goMenu.Add(Item("Administration", () => navigate("admin")));
        }
        goMenu.Add(new MenuFlyoutSeparator());
        goMenu.Add(Item("Account & Settings", () => navigate("account")));
        page.MenuBarItems.Add(goMenu);

        // POS Preferences
        var posMenu = new MenuBarItem { Text = "POS" };
        posMenu.Add(Item(posMode == PosPreferences.ModeExpress ? "✓ Super-Shop Express Mode" : "   Super-Shop Express Mode",
            () => setPosMode(PosPreferences.ModeExpress)));
        posMenu.Add(Item(posMode == PosPreferences.ModeStandard ? "✓ Web-Style Standard Mode" : "   Web-Style Standard Mode",
            () => setPosMode(PosPreferences.ModeStandard)));
        posMenu.Add(new MenuFlyoutSeparator());
        posMenu.Add(Item(billFormat == PosPreferences.FormatA4 ? "✓ Default Bill: A4 Invoice" : "   Default Bill: A4 Invoice",
            () => setBillFormat(PosPreferences.FormatA4)));
        posMenu.Add(Item(billFormat == PosPreferences.FormatThermal ? "✓ Default Bill: Thermal (80mm)" : "   Default Bill: Thermal (80mm)",
            () => setBillFormat(PosPreferences.FormatThermal)));
        posMenu.Add(new MenuFlyoutSeparator());
        posMenu.Add(Item(autoOpenBill ? "✓ Auto-Open Bill After Sale" : "   Auto-Open Bill After Sale", toggleAutoOpenBill));
        page.MenuBarItems.Add(posMenu);

        // View
        var viewMenu = new MenuBarItem { Text = "View" };
        viewMenu.Add(Item(themeMode == "light" ? "✓ Light Theme" : "   Light Theme", () => setTheme("light")));
        viewMenu.Add(Item(themeMode == "dark" ? "✓ Dark Theme" : "   Dark Theme", () => setTheme("dark")));
        viewMenu.Add(Item(themeMode == "system" ? "✓ Follow System Theme" : "   Follow System Theme", () => setTheme("system")));
        viewMenu.Add(new MenuFlyoutSeparator());
        viewMenu.Add(Item("Toggle Dark / Light", toggleTheme, modifiers: KeyboardAcceleratorModifiers.Ctrl, key: "T"));
        viewMenu.Add(new MenuFlyoutSeparator());
        viewMenu.Add(Item("Open Web App in Browser", openWebApp));
        page.MenuBarItems.Add(viewMenu);

        // Help
        var helpMenu = new MenuBarItem { Text = "Help" };
        helpMenu.Add(Item($"About {appName}", showShortcuts));
        helpMenu.Add(Item("Keyboard Shortcuts", showShortcuts));
        helpMenu.Add(new MenuFlyoutSeparator());
        helpMenu.Add(Item("Copy Server URL", copyServerUrl));
        page.MenuBarItems.Add(helpMenu);
    }
}
