namespace POSApp.Services.ML;

internal sealed record StockHistoryLocation(
    int LocationId, decimal CurrentStock, DateOnly? FirstTrackedDate,
    IReadOnlyDictionary<DateOnly, decimal> Movements,
    IReadOnlyDictionary<DateOnly, decimal> Sales);

internal sealed record StockDemand(
    int ObservedDays, int StockoutDays, int CurrentStockoutDays,
    decimal Sold30, decimal Sold90, decimal DailyDemand,
    string Method, decimal? BacktestError)
{
    public const int HistoryDays = 90;

    public static StockDemand Analyze(
        DateOnly today,
        IReadOnlyList<StockHistoryLocation> locations,
        IReadOnlySet<(DateOnly Date, int? LocationId)> closedDays)
    {
        if (locations.Count == 0)
            return new(0, 0, 0, 0, 0, 0, "Insufficient history", null);

        var days = new Day[HistoryDays];
        var stock = locations.Select(location => location.CurrentStock).ToArray();

        // Work backward from current stock, including the partial current day and
        // any future-dated postings already reflected in the stored balance.
        for (var i = 0; i < locations.Count; i++)
            stock[i] -= locations[i].Movements.Where(m => m.Key >= today).Sum(m => m.Value);

        for (var index = days.Length - 1; index >= 0; index--)
        {
            var date = today.AddDays(index - days.Length);
            bool observed = false, available = false, exposed = false;
            decimal sold = 0;
            for (var i = 0; i < locations.Count; i++)
            {
                var location = locations[i];
                var end = stock[i];
                stock[i] -= location.Movements.GetValueOrDefault(date);
                sold += location.Sales.GetValueOrDefault(date);
                if (location.FirstTrackedDate is not { } first || date < first
                    || closedDays.Contains((date, null)) || closedDays.Contains((date, location.LocationId)))
                    continue;
                observed = true;
                available |= end > 0;
                exposed |= end > 0 || stock[i] > 0;
            }
            days[index] = new(observed, available, exposed, sold);
        }

        var observedDays = days.Count(day => day.Observed);
        var stockoutDays = days.Count(day => day.Observed && !day.Available);
        var currentStockoutDays = 0;
        if (locations.All(location => location.CurrentStock <= 0))
        {
            foreach (var day in days.Reverse())
            {
                if (!day.Observed) continue;
                if (day.Available) break;
                currentStockoutDays++;
            }
        }

        var sold90 = days.Sum(day => day.Sold);
        var sold30 = days.TakeLast(30).Sum(day => day.Sold);
        var eligible = days.Count(day => day.Exposed);
        if (eligible < 7)
        {
            var salesDays = days.Count(day => day.Sold > 0);
            var rate = salesDays == 0 ? 0m : sold90 / HistoryDays;
            return new(observedDays, stockoutDays, currentStockoutDays, sold30, sold90, rate,
                salesDays == 0 ? "Insufficient history" : "Limited history · observed sales", null);
        }

        // Compare models on forward 7-day blocks. Score volume error on days with
        // stock exposure so intermittent sales and genuine zero-sales days count.
        var windows = new[] { 90, 28, 14 };
        var bestWindow = windows[0];
        decimal? bestError = null;
        foreach (var window in windows)
        {
            decimal error = 0;
            var blocks = 0;
            for (var split = 34; split <= days.Length - 7; split += 7)
            {
                var training = days[Math.Max(0, split - window)..split];
                var validation = days[split..(split + 7)].Where(day => day.Exposed).ToArray();
                if (training.Count(day => day.Exposed) < 7 || validation.Length < 3) continue;
                error += Math.Abs(validation.Sum(day => day.Sold) - Rate(training) * validation.Length);
                blocks++;
            }
            if (blocks >= 3 && (bestError is null || error / blocks < bestError))
            {
                bestError = error / blocks;
                bestWindow = window;
            }
        }

        var recent = days.TakeLast(bestWindow).ToArray();
        if (recent.Count(day => day.Exposed) < 7)
        {
            recent = days;
            bestWindow = 90;
            bestError = null;
        }
        return new(observedDays, stockoutDays, currentStockoutDays, sold30, sold90, Rate(recent),
            $"{bestWindow}-day in-stock average", bestError);
    }

    private static decimal Rate(IEnumerable<Day> days)
    {
        var eligible = days.Where(day => day.Exposed).ToArray();
        return eligible.Length == 0 ? 0 : eligible.Sum(day => day.Sold) / eligible.Length;
    }

    private readonly record struct Day(bool Observed, bool Available, bool Exposed, decimal Sold);
}
