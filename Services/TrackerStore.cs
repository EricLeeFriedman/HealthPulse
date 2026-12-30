using HealthPulse.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SQLite;

namespace HealthPulse.Services;

/// <summary>Check-ins, workouts, measurements, fitness tests and weather, stored on the phone.</summary>
public interface ITrackerStore
{
    Task<DailyCheckIn> GetCheckInAsync(DateOnly date);
    Task<List<DailyCheckIn>> GetCheckInsAsync(DateOnly from, DateOnly to);
    /// <summary>
    /// Saves a check-in. When it was edited on screen, <paramref name="loaded"/> is the check-in the edit started from:
    /// anything added to the day since then (through Gemini, say) is merged into <paramref name="checkIn"/>, not lost.
    /// </summary>
    Task SaveCheckInAsync(DailyCheckIn checkIn, DailyCheckIn? loaded = null);

    /// <summary>Workouts in the range, without ones the user deleted.</summary>
    Task<List<WorkoutSession>> GetWorkoutsAsync(DateOnly from, DateOnly to);
    /// <summary>Workouts in the range including deleted (hidden) detected ones, for importing.</summary>
    Task<List<WorkoutSession>> GetAllWorkoutsAsync(DateOnly from, DateOnly to);
    Task<WorkoutSession?> GetWorkoutAsync(string id);
    Task SaveWorkoutAsync(WorkoutSession session);
    Task DeleteWorkoutAsync(string id);

    Task<List<BodyMeasurement>> GetMeasurementsAsync(DateOnly from, DateOnly to);
    Task SaveMeasurementAsync(BodyMeasurement measurement);
    Task DeleteMeasurementAsync(string id);

    Task<List<FitnessTest>> GetFitnessTestsAsync(DateOnly from, DateOnly to);
    Task SaveFitnessTestAsync(FitnessTest test);
    Task DeleteFitnessTestAsync(string id);

    Task<List<WeatherDay>> GetWeatherAsync(DateOnly from, DateOnly to);
    Task SaveWeatherAsync(IEnumerable<WeatherDay> days);

    Task<List<FoodEntry>> GetFoodAsync(DateOnly from, DateOnly to);
    Task SaveFoodAsync(FoodEntry entry);
    Task DeleteFoodAsync(string id);

    /// <summary>
    /// Adds an entry logged through Gemini to the day of <paramref name="time"/> (local).
    /// CoQ10 and magnesium tick the dose for that time of day, or every dose with <paramref name="wholeDay"/>.
    /// Returns false, changing nothing, when that entry was added before.
    /// </summary>
    Task<bool> AddRemoteEntryAsync(RemoteEntry entry, DateTime time, bool wholeDay = false);

    /// <summary>Day swaps with dates in the range.</summary>
    Task<List<PlanSwap>> GetPlanSwapsAsync(DateOnly from, DateOnly to);
    Task SavePlanSwapsAsync(IEnumerable<PlanSwap> swaps);
    Task DeletePlanSwapsAsync(IEnumerable<string> dates);
}

public class LocalTrackerStore : ITrackerStore
{
    public SQLiteAsyncConnection Database;
    public ILogger<LocalTrackerStore> Logger;
    readonly SemaphoreSlim initLock = new(1, 1);
    bool initialized;

    public LocalTrackerStore(string dbPath, ILogger<LocalTrackerStore>? logger = null)
    {
        Logger = logger ?? NullLogger<LocalTrackerStore>.Instance;
        SQLitePCL.Batteries_V2.Init();
        Database = new SQLiteAsyncConnection(dbPath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex);
    }

    async Task InitAsync()
    {
        if (initialized) return;
        await initLock.WaitAsync();
        try
        {
            if (initialized) return;
            await Database.CreateTableAsync<DailyCheckIn>();
            await SplitDosesAsync();
            await Database.CreateTableAsync<WorkoutSession>();
            await Database.CreateTableAsync<WorkoutSet>();
            await Database.CreateTableAsync<BodyMeasurement>();
            await Database.CreateTableAsync<FitnessTest>();
            await Database.CreateTableAsync<WeatherDay>();
            await Database.CreateTableAsync<FoodEntry>();
            await Database.CreateTableAsync<PlanSwap>();
            await Database.CreateTableAsync<CollectedEntry>();
            initialized = true;
        }
        finally
        {
            initLock.Release();
        }
    }

    /// <summary>
    /// CoQ10 and magnesium used to be one checkbox each. Days ticked then count as fully taken, except today,
    /// where the tick is the morning dose and the later ones are still to come.
    /// </summary>
    async Task SplitDosesAsync()
    {
        var columns = await Database.GetTableInfoAsync(nameof(DailyCheckIn));
        if (!columns.Any(c => c.Name == "Magnesium")) return; // a database made after the split
        // The new columns are empty only on rows saved before the split.
        await Database.ExecuteAsync("""
            UPDATE DailyCheckIn SET
                CoQ10Morning = COALESCE(CoQ10, 0),
                CoQ10Evening = CASE WHEN Date < ?1 THEN COALESCE(CoQ10, 0) ELSE 0 END,
                MagnesiumMorning = COALESCE(Magnesium, 0),
                MagnesiumAfternoon = CASE WHEN Date < ?1 THEN COALESCE(Magnesium, 0) ELSE 0 END,
                MagnesiumEvening = CASE WHEN Date < ?1 THEN COALESCE(Magnesium, 0) ELSE 0 END
            WHERE MagnesiumMorning IS NULL
            """, DailyCheckIn.Key(DateOnly.FromDateTime(DateTime.Now)));
    }

    static DateTime Start(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);
    static DateTime End(DateOnly date) => date.AddDays(1).ToDateTime(TimeOnly.MinValue);

    public async Task<DailyCheckIn> GetCheckInAsync(DateOnly date)
    {
        await InitAsync();
        var key = DailyCheckIn.Key(date);
        return await Database.Table<DailyCheckIn>().Where(c => c.Date == key).FirstOrDefaultAsync()
            ?? new DailyCheckIn { Date = key, UpdatedAt = DateTime.MinValue };
    }

    public async Task<List<DailyCheckIn>> GetCheckInsAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = DailyCheckIn.Key(from);
        var end = DailyCheckIn.Key(to);
        var all = await Database.Table<DailyCheckIn>().ToListAsync();
        // yyyy-MM-dd strings sort in date order.
        return all.Where(c => string.CompareOrdinal(c.Date, start) >= 0 && string.CompareOrdinal(c.Date, end) <= 0)
            .OrderBy(c => c.Date, StringComparer.Ordinal)
            .ToList();
    }

    public async Task SaveCheckInAsync(DailyCheckIn checkIn, DailyCheckIn? loaded = null)
    {
        await InitAsync();
        TrackerRules.Validate(checkIn);
        await Database.RunInTransactionAsync(connection =>
        {
            if (loaded?.Date == checkIn.Date && connection.Find<DailyCheckIn>(checkIn.Date) is { } latest)
                TrackerRules.MergeAdded(checkIn, loaded, latest);
            checkIn.UpdatedAt = DateTime.UtcNow;
            connection.InsertOrReplace(checkIn);
        });
    }

    public async Task<List<WorkoutSession>> GetWorkoutsAsync(DateOnly from, DateOnly to) =>
        (await GetAllWorkoutsAsync(from, to)).Where(s => !s.Hidden).ToList();

    public async Task<List<WorkoutSession>> GetAllWorkoutsAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = Start(from);
        var end = End(to);
        var sessions = await Database.Table<WorkoutSession>()
            .Where(s => s.Date >= start && s.Date < end)
            .ToListAsync();
        foreach (var session in sessions)
            session.Sets = await LoadSetsAsync(session.Id);
        return sessions.OrderBy(s => s.Date).ToList();
    }

    async Task<List<WorkoutSet>> LoadSetsAsync(string sessionId) =>
        (await Database.Table<WorkoutSet>().Where(x => x.SessionId == sessionId).ToListAsync())
            .OrderBy(x => x.Order).ToList();

    public async Task<WorkoutSession?> GetWorkoutAsync(string id)
    {
        await InitAsync();
        var session = await Database.Table<WorkoutSession>().Where(s => s.Id == id).FirstOrDefaultAsync();
        if (session != null) session.Sets = await LoadSetsAsync(session.Id);
        return session;
    }

    public async Task SaveWorkoutAsync(WorkoutSession session)
    {
        await InitAsync();
        TrackerRules.Validate(session);
        session.UpdatedAt = DateTime.UtcNow;
        var sets = session.Sets;
        for (var i = 0; i < sets.Count; i++)
        {
            sets[i].SessionId = session.Id;
            sets[i].Order = i;
        }
        await Database.RunInTransactionAsync(connection =>
        {
            connection.InsertOrReplace(session);
            connection.Execute("DELETE FROM WorkoutSet WHERE SessionId = ?", session.Id);
            foreach (var set in sets) connection.Insert(set);
        });
        Logger.LogInformation("Workout saved");
    }

    public async Task DeleteWorkoutAsync(string id)
    {
        await InitAsync();
        var session = await Database.Table<WorkoutSession>().Where(s => s.Id == id).FirstOrDefaultAsync();
        await Database.RunInTransactionAsync(connection =>
        {
            connection.Execute("DELETE FROM WorkoutSet WHERE SessionId = ?", id);
            if (session?.ExternalId != null)
            {
                // Keep detected workouts as hidden so the next Health Connect sync doesn't bring them back.
                session.Hidden = true;
                session.UpdatedAt = DateTime.UtcNow;
                connection.Update(session);
            }
            else
            {
                connection.Delete<WorkoutSession>(id);
            }
        });
    }

    public async Task<List<BodyMeasurement>> GetMeasurementsAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = Start(from);
        var end = End(to);
        var list = await Database.Table<BodyMeasurement>().Where(m => m.Date >= start && m.Date < end).ToListAsync();
        return list.OrderBy(m => m.Date).ToList();
    }

    public async Task SaveMeasurementAsync(BodyMeasurement measurement)
    {
        await InitAsync();
        TrackerRules.Validate(measurement);
        measurement.UpdatedAt = DateTime.UtcNow;
        await Database.InsertOrReplaceAsync(measurement);
    }

    public async Task DeleteMeasurementAsync(string id)
    {
        await InitAsync();
        await Database.DeleteAsync<BodyMeasurement>(id);
    }

    public async Task<List<FitnessTest>> GetFitnessTestsAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = Start(from);
        var end = End(to);
        var list = await Database.Table<FitnessTest>().Where(t => t.Date >= start && t.Date < end).ToListAsync();
        return list.OrderBy(t => t.Date).ToList();
    }

    public async Task SaveFitnessTestAsync(FitnessTest test)
    {
        await InitAsync();
        TrackerRules.Validate(test);
        test.UpdatedAt = DateTime.UtcNow;
        await Database.InsertOrReplaceAsync(test);
    }

    public async Task DeleteFitnessTestAsync(string id)
    {
        await InitAsync();
        await Database.DeleteAsync<FitnessTest>(id);
    }

    public async Task<List<WeatherDay>> GetWeatherAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = DailyCheckIn.Key(from);
        var end = DailyCheckIn.Key(to);
        var all = await Database.Table<WeatherDay>().ToListAsync();
        return all.Where(w => string.CompareOrdinal(w.Date, start) >= 0 && string.CompareOrdinal(w.Date, end) <= 0)
            .OrderBy(w => w.Date, StringComparer.Ordinal)
            .ToList();
    }

    public async Task SaveWeatherAsync(IEnumerable<WeatherDay> days)
    {
        await InitAsync();
        var list = days.ToList();
        await Database.RunInTransactionAsync(connection =>
        {
            foreach (var day in list) connection.InsertOrReplace(day);
        });
    }

    public async Task<List<FoodEntry>> GetFoodAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = Start(from);
        var end = End(to);
        var list = await Database.Table<FoodEntry>().Where(f => f.Time >= start && f.Time < end).ToListAsync();
        return list.OrderBy(f => f.Time).ToList();
    }

    public async Task SaveFoodAsync(FoodEntry entry)
    {
        await InitAsync();
        FoodLog.Validate(entry);
        entry.Text = entry.Text.Trim();
        entry.UpdatedAt = DateTime.UtcNow;
        await Database.InsertOrReplaceAsync(entry);
    }

    public async Task DeleteFoodAsync(string id)
    {
        await InitAsync();
        await Database.DeleteAsync<FoodEntry>(id);
    }

    public async Task<bool> AddRemoteEntryAsync(RemoteEntry entry, DateTime time, bool wholeDay = false)
    {
        await InitAsync();
        var added = false;
        // All in one transaction: either the log has the entry and remembers it, or neither.
        await Database.RunInTransactionAsync(connection =>
        {
            if (connection.Find<CollectedEntry>(entry.Id) != null) return;
            var date = DateOnly.FromDateTime(time);
            var key = DailyCheckIn.Key(date);
            var checkIn = connection.Find<DailyCheckIn>(key) ?? new DailyCheckIn { Date = key };
            switch (entry.Kind)
            {
                case RemoteEntry.Food:
                    var food = new FoodEntry { Id = entry.Id, Time = time, Text = (entry.Text ?? "").Trim(), Count = entry.Amount };
                    FoodLog.Validate(food);
                    connection.Insert(food);
                    var (start, end) = (Start(date), End(date));
                    FoodLog.ApplyTo(checkIn, connection.Table<FoodEntry>().Where(f => f.Time >= start && f.Time < end).ToList());
                    break;
                case RemoteEntry.Water:
                    WaterLog.Set(checkIn, WaterLog.Add(WaterLog.Ounces(checkIn), entry.Amount));
                    break;
                case RemoteEntry.Caffeine or RemoteEntry.Alcohol or RemoteEntry.CaffeineAlcohol or RemoteEntry.Drink:
                    var caffeine = entry.Kind is RemoteEntry.Caffeine or RemoteEntry.CaffeineAlcohol;
                    var alcohol = entry.Kind is RemoteEntry.Alcohol or RemoteEntry.CaffeineAlcohol;
                    // Listed by name with the day's food, so it's plain what was logged.
                    var drink = new FoodEntry
                    {
                        Id = entry.Id, Time = time, Count = entry.Amount, CaffeineCups = caffeine ? 1 : 0, AlcoholDrinks = alcohol ? 1 : 0,
                        Text = string.IsNullOrWhiteSpace(entry.Text) ? FoodLog.UnnamedDrink : entry.Text.Trim(),
                    };
                    FoodLog.Validate(drink);
                    connection.Insert(drink);
                    if (alcohol)
                        checkIn.AlcoholDrinks = Math.Clamp(checkIn.AlcoholDrinks + entry.Amount, 0, TrackerRules.MaxAlcoholDrinks);
                    if (!caffeine) break;
                    checkIn.CaffeineCups = Math.Clamp(checkIn.CaffeineCups + entry.Amount, 0, TrackerRules.MaxCaffeineCups);
                    if (checkIn.LastCaffeineTime == null || checkIn.LastCaffeineTime < time.TimeOfDay)
                        checkIn.LastCaffeineTime = time.TimeOfDay;
                    break;
                case RemoteEntry.Preventatives:
                    var taken = (entry.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    checkIn.Riboflavin |= taken.Contains("riboflavin");
                    checkIn.BComplex |= taken.Contains("b_complex");
                    var evening = time.Hour >= 17;
                    if (taken.Contains("coq10"))
                    {
                        checkIn.CoQ10Morning |= wholeDay || !evening;
                        checkIn.CoQ10Evening |= wholeDay || evening;
                    }
                    if (taken.Contains("magnesium"))
                    {
                        checkIn.MagnesiumMorning |= wholeDay || time.Hour < 12;
                        checkIn.MagnesiumAfternoon |= wholeDay || (time.Hour >= 12 && !evening);
                        checkIn.MagnesiumEvening |= wholeDay || evening;
                    }
                    break;
                case RemoteEntry.Jublia:
                    checkIn.Jublia = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown kind \"{entry.Kind}\".");
            }
            TrackerRules.Validate(checkIn);
            checkIn.UpdatedAt = DateTime.UtcNow;
            connection.InsertOrReplace(checkIn);
            connection.Insert(new CollectedEntry { Id = entry.Id });
            added = true;
        });
        return added;
    }

    public async Task<List<PlanSwap>> GetPlanSwapsAsync(DateOnly from, DateOnly to)
    {
        await InitAsync();
        var start = DailyCheckIn.Key(from);
        var end = DailyCheckIn.Key(to);
        var all = await Database.Table<PlanSwap>().ToListAsync();
        return all.Where(s => string.CompareOrdinal(s.Date, start) >= 0 && string.CompareOrdinal(s.Date, end) <= 0)
            .OrderBy(s => s.Date, StringComparer.Ordinal)
            .ToList();
    }

    public async Task SavePlanSwapsAsync(IEnumerable<PlanSwap> swaps)
    {
        await InitAsync();
        var list = swaps.ToList();
        foreach (var swap in list) swap.UpdatedAt = DateTime.UtcNow;
        await Database.RunInTransactionAsync(connection =>
        {
            foreach (var swap in list) connection.InsertOrReplace(swap);
        });
    }

    public async Task DeletePlanSwapsAsync(IEnumerable<string> dates)
    {
        await InitAsync();
        var list = dates.ToList();
        await Database.RunInTransactionAsync(connection =>
        {
            foreach (var date in list) connection.Delete<PlanSwap>(date);
        });
    }
}
