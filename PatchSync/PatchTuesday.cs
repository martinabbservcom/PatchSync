namespace PatchSync;

public static class PatchTuesday
{
    /// <summary>Second Tuesday of the given month.</summary>
    public static DateTime Of(int year, int month)
    {
        var d = new DateTime(year, month, 1);
        while (d.DayOfWeek != DayOfWeek.Tuesday) d = d.AddDays(1);
        return d.AddDays(7);
    }

    /// <summary>Most recent Patch Tuesday on or before <paramref name="today"/>.</summary>
    public static DateTime Last(DateTime today)
    {
        var pt = Of(today.Year, today.Month);
        if (today.Date >= pt) return pt;
        var prev = today.AddMonths(-1);
        return Of(prev.Year, prev.Month);
    }

    /// <summary>Next Patch Tuesday strictly after <paramref name="today"/>.</summary>
    public static DateTime Next(DateTime today)
    {
        var pt = Of(today.Year, today.Month);
        if (today.Date < pt) return pt;
        var next = today.AddMonths(1);
        return Of(next.Year, next.Month);
    }

    public static string CycleMonth(DateTime today) => Last(today).ToString("yyyy-MM");
}
