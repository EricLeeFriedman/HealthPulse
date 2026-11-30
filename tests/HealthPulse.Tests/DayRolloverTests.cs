using HealthPulse.Services;

namespace HealthPulse.Tests;

public class DayRolloverTests
{
    static readonly DateTime SundayNight = new(2026, 11, 29, 22, 15, 0);
    static readonly DateTime MondayMorning = new(2026, 11, 30, 7, 5, 0);

    [Fact]
    public void Same_day_keeps_the_day_shown()
    {
        var rollover = new DayRollover(SundayNight.AddHours(-10));
        Assert.Equal(SundayNight.Date, rollover.DayToShow(SundayNight.Date, SundayNight));
    }

    [Fact]
    public void Opening_the_next_morning_moves_to_the_new_day()
    {
        var rollover = new DayRollover(SundayNight);
        Assert.Equal(MondayMorning.Date, rollover.DayToShow(SundayNight.Date, MondayMorning));
    }

    [Fact]
    public void Just_after_local_midnight_counts_as_the_new_day()
    {
        var rollover = new DayRollover(new DateTime(2026, 11, 29, 23, 59, 0));
        var justAfter = new DateTime(2026, 11, 30, 0, 1, 0);
        Assert.Equal(justAfter.Date, rollover.DayToShow(new DateTime(2026, 11, 29), justAfter));
    }

    [Fact]
    public void Browsing_an_earlier_day_is_kept_until_the_day_changes()
    {
        var rollover = new DayRollover(MondayMorning);
        var friday = new DateTime(2026, 11, 27);
        Assert.Equal(friday, rollover.DayToShow(friday, MondayMorning.AddHours(3)));
        Assert.Equal(new DateTime(2026, 12, 1), rollover.DayToShow(friday, new DateTime(2026, 12, 1, 6, 0, 0)));
    }

    [Fact]
    public void Rolls_over_only_once_per_new_day()
    {
        var rollover = new DayRollover(SundayNight);
        Assert.Equal(MondayMorning.Date, rollover.DayToShow(SundayNight.Date, MondayMorning));
        var saturday = new DateTime(2026, 11, 28);
        Assert.Equal(saturday, rollover.DayToShow(saturday, MondayMorning.AddHours(1)));
    }

    [Fact]
    public void Several_days_away_lands_on_today()
    {
        var rollover = new DayRollover(SundayNight);
        var thursday = new DateTime(2026, 12, 3, 8, 0, 0);
        Assert.Equal(thursday.Date, rollover.DayToShow(SundayNight.Date, thursday));
    }
}
