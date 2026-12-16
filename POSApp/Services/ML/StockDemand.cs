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

        Span<Day> days = stackalloc Day[HistoryDays];
        Span<decimal> stock = locations.Count <= 32
            ? stackalloc decimal[locations.Count]
            : new decimal[locations.Count];

        // Work backward from current stock, including the partial current day and
        // any future-dated postings already reflected in the stored balance.
        var allOut = true;
        for (var i = 0; i < locations.Count; i++)
        {
            var cur = locations[i].CurrentStock;
            if (cur > 0) allOut = false;
            foreach (var kv in locations[i].Movements)
            {
                if (kv.Key >= today) cur -= kv.Value;
            }
            stock[i] = cur;
        }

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

        int observedDays = 0, stockoutDays = 0, eligible = 0, salesDays = 0;
        decimal sold90 = 0m, sold30 = 0m;
        for (var i = 0; i < days.Length; i++)
        {
            ref readonly var day = ref days[i];
            if (day.Observed)
            {
                observedDays++;
                if (!day.Available) stockoutDays++;
            }
            if (day.Exposed) eligible++;
            if (day.Sold > 0) salesDays++;
            sold90 += day.Sold;
            if (i >= days.Length - 30) sold30 += day.Sold;
        }

        var currentStockoutDays = 0;
        if (allOut)
        {
            for (var i = days.Length - 1; i >= 0; i--)
            {
                if (!days[i].Observed) continue;
                if (days[i].Available) break;
                currentStockoutDays++;
            }
        }

        if (eligible < 7)
        {
            var rate = salesDays == 0 ? 0m : sold90 / HistoryDays;
            return new(observedDays, stockoutDays, currentStockoutDays, sold30, sold90, rate,
                salesDays == 0 ? "Insufficient history" : "Limited history · observed sales", null);
        }

        // Compare models on forward 7-day blocks with zero-allocation Span<Day> slices.
        ReadOnlySpan<int> windows = [90, 28, 14];
        var bestWindow = windows[0];
        decimal? bestError = null;
        foreach (var window in windows)
        {
            decimal error = 0;
            var blocks = 0;
            for (var split = 34; split <= days.Length - 7; split += 7)
            {
                var start = Math.Max(0, split - window);
                var training = days.Slice(start, split - start);
                var valSlice = days.Slice(split, 7);

                var trainExposed = 0;
                for (var t = 0; t < training.Length; t++)
                {
                    if (training[t].Exposed) trainExposed++;
                }
                if (trainExposed < 7) continue;

                var valExposed = 0;
                decimal valSold = 0m;
                for (var v = 0; v < valSlice.Length; v++)
                {
                    if (valSlice[v].Exposed)
                    {
                        valExposed++;
                        valSold += valSlice[v].Sold;
                    }
                }
                if (valExposed < 3) continue;

                error += Math.Abs(valSold - Rate(training) * valExposed);
                blocks++;
            }
            if (blocks >= 3 && (bestError is null || error / blocks < bestError))
            {
                bestError = error / blocks;
                bestWindow = window;
            }
        }

        var recent = days.Slice(Math.Max(0, days.Length - bestWindow));
        var recentExposed = 0;
        for (var i = 0; i < recent.Length; i++)
        {
            if (recent[i].Exposed) recentExposed++;
        }
        if (recentExposed < 7)
        {
            recent = days;
            bestWindow = 90;
            bestError = null;
        }
        return new(observedDays, stockoutDays, currentStockoutDays, sold30, sold90, Rate(recent),
            $"{bestWindow}-day in-stock average", bestError);
    }

    private static decimal Rate(ReadOnlySpan<Day> days)
    {
        var count = 0;
        decimal sum = 0m;
        for (var i = 0; i < days.Length; i++)
        {
            if (days[i].Exposed)
            {
                count++;
                sum += days[i].Sold;
            }
        }
        return count == 0 ? 0m : sum / count;
    }

    private readonly record struct Day(bool Observed, bool Available, bool Exposed, decimal Sold);
}
