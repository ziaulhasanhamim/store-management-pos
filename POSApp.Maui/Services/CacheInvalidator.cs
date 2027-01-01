namespace POSApp.Maui.Services;

/// <summary>
/// Centralized cache invalidation helper so mutations across POS, stock, money, and admin views
/// immediately clear dependent cached slices (dashboard, catalog, drawer, reports, store profile).
/// </summary>
public static class CacheInvalidator
{
    public static void InvalidateSale(AppDataCache cache)
    {
        cache.Remove("dashboard");
        cache.Remove("month_pace");
        cache.Remove("money:drawer");
        cache.Remove("money:summary");
        cache.Remove("stock:page1");
        cache.RemoveByPrefix("pos:");
        cache.RemoveByPrefix("reports:");
    }

    public static void InvalidateStock(AppDataCache cache)
    {
        cache.Remove("dashboard");
        cache.Remove("month_pace");
        cache.Remove("stock:page1");
        cache.Remove("stock:categories");
        cache.RemoveByPrefix("pos:");
        cache.RemoveByPrefix("reports:");
    }

    public static void InvalidatePurchase(AppDataCache cache)
    {
        InvalidateStock(cache);
        cache.Remove("money:drawer");
        cache.Remove("money:summary");
    }

    public static void InvalidateMoney(AppDataCache cache)
    {
        cache.Remove("dashboard");
        cache.Remove("month_pace");
        cache.Remove("money:drawer");
        cache.Remove("money:expenses");
        cache.Remove("money:summary");
        cache.RemoveByPrefix("reports:");
    }

    public static void InvalidateParties(AppDataCache cache)
    {
        cache.Remove("dashboard");
        cache.Remove("money:drawer");
        cache.Remove("money:summary");
        cache.RemoveByPrefix("pos:");
        cache.RemoveByPrefix("reports:");
    }

    public static void InvalidateStoreProfile(AppDataCache cache)
    {
        cache.Remove("store:profile");
        cache.Remove("dashboard");
    }

    public static void InvalidateAll(AppDataCache cache)
    {
        InvalidateSale(cache);
        InvalidateStock(cache);
        InvalidateMoney(cache);
        InvalidateParties(cache);
        InvalidateStoreProfile(cache);
    }
}
