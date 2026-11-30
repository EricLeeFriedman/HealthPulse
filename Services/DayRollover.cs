namespace HealthPulse.Services;

/// <summary>
/// Keeps the Today tab on the current calendar day. The tab's view model lives as long as the app process,
/// and Android keeps that process alive in the background for days, so a date picked once at start-up goes stale
/// overnight. Each time the tab loads or the app comes back, ask this which day to show: once the local calendar
/// day has moved on since the last check, it answers the new today; otherwise it keeps the day already shown
/// (so browsing back to an earlier day still works). Past days' entries are stored per day and are untouched.
/// </summary>
public sealed class DayRollover
{
    DateTime lastToday;

    public DayRollover(DateTime now) => lastToday = now.Date;

    /// <summary>The day the Today tab should show at <paramref name="now"/> (local time).</summary>
    public DateTime DayToShow(DateTime shown, DateTime now)
    {
        var today = now.Date;
        if (today == lastToday) return shown.Date;
        lastToday = today;
        return today;
    }
}
