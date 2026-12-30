using System.Globalization;
using System.Text.Json;
using HealthPulse.Models;

namespace HealthPulse.Services;

/// <summary>What a HealthPulse export holds that can be put back on a phone.</summary>
public class ExportBackup
{
    public DateTime? ExportedAtUtc { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public List<DailyCheckIn> CheckIns { get; } = [];
    public List<FoodEntry> Food { get; } = [];
    public List<WeatherDay> Weather { get; } = [];
    public List<PlanSwap> Swaps { get; } = [];
    public List<WorkoutSession> Workouts { get; } = [];
    public List<MigraineEntry> Migraines { get; } = [];
    public List<BodyMeasurement> Measurements { get; } = [];
    public List<FitnessTest> FitnessTests { get; } = [];

    /// <summary>Entries the person logged (weather and swaps aside, which only come along with them).</summary>
    public int LoggedCount => CheckIns.Count + Food.Count + Workouts.Count + Migraines.Count
                              + Measurements.Count + FitnessTests.Count;

    public bool IsEmpty => LoggedCount == 0;

    /// <summary>A short description such as "14 check-ins, 70 meals, 6 workouts".</summary>
    public string Describe() => ExportRestore.Describe(
        (CheckIns.Count, "check-in"), (Food.Count, "meal"), (Workouts.Count, "workout"),
        (Migraines.Count, "migraine"), (Measurements.Count, "measurement"), (FitnessTests.Count, "fitness test"));
}

/// <summary>How a restore went: what was added and what was already on the phone.</summary>
public class RestoreResult
{
    public int CheckIns { get; set; }
    public int Food { get; set; }
    public int Workouts { get; set; }
    public int Migraines { get; set; }
    public int Measurements { get; set; }
    public int FitnessTests { get; set; }
    public int Weather { get; set; }
    public int Swaps { get; set; }
    public int Photos { get; set; }
    /// <summary>Entries skipped because the phone already had them.</summary>
    public int AlreadyThere { get; set; }
    public List<string> Problems { get; } = [];

    public int Added => CheckIns + Food + Workouts + Migraines + Measurements + FitnessTests;

    public string Summary()
    {
        var added = ExportRestore.Describe((CheckIns, "check-in"), (Food, "meal"), (Workouts, "workout"),
            (Migraines, "migraine"), (Measurements, "measurement"), (FitnessTests, "fitness test"));
        var text = Added == 0 ? "Nothing new to add." : $"Added {added}.";
        if (Photos > 0) text += $" Brought back {Photos} meal photo{(Photos == 1 ? "" : "s")} from Drive.";
        if (AlreadyThere > 0) text += $" {AlreadyThere} already on this phone were kept as they are.";
        if (Problems.Count > 0) text += $" {Problems.Count} couldn't be added: {string.Join("; ", Problems.Take(3))}";
        return text;
    }
}

/// <summary>
/// Reads a HealthPulse export (healthpulse-export.json) back into the phone's storage, for a new
/// phone or a reinstall. Health Connect data (sleep, steps, heart rate) isn't restored: the app reads
/// it again from Health Connect. Progress photos never leave the phone, so they can't come back.
/// Restoring only adds: anything already on the phone stays as it is, so restoring twice is harmless.
/// </summary>
public static class ExportRestore
{
    const string DateFormat = "yyyy-MM-dd";

    internal static string Describe(params (int Count, string Noun)[] parts)
    {
        var shown = parts.Where(p => p.Count > 0).Select(p => $"{p.Count} {p.Noun}{(p.Count == 1 ? "" : "s")}").ToList();
        return shown.Count == 0 ? "nothing" : string.Join(", ", shown);
    }

    /// <summary>Reads an export. Throws <see cref="FormatException"/> when it isn't one.</summary>
    public static ExportBackup Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException exception)
        {
            throw new FormatException("This file isn't a HealthPulse export (it isn't valid JSON).", exception);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("days", out var days)
                || days.ValueKind != JsonValueKind.Array)
                throw new FormatException("This file isn't a HealthPulse export (it has no days).");

            var backup = new ExportBackup
            {
                ExportedAtUtc = DateValue(root, "exportedAt"),
                From = Day(Str(root, "from")),
                To = Day(Str(root, "to")),
            };

            foreach (var day in days.EnumerateArray())
            {
                if (Day(Str(day, "date")) is not { } date) continue;
                var key = DailyCheckIn.Key(date);
                if (Obj(day, "checkIn") is { } c) backup.CheckIns.Add(ReadCheckIn(key, c));
                if (Arr(day, "meals") is { } meals)
                    foreach (var meal in meals.EnumerateArray())
                        if (ReadMeal(date, meal) is { } food) backup.Food.Add(food);
                if (Obj(day, "weather") is { } w) backup.Weather.Add(ReadWeather(key, w));
                if (ReadSwap(date, day) is { } swap) backup.Swaps.Add(swap);
            }

            if (Arr(root, "workouts") is { } workouts)
                foreach (var w in workouts.EnumerateArray())
                    if (ReadWorkout(w) is { } session) backup.Workouts.Add(session);
            if (Arr(root, "migraines") is { } migraines)
                foreach (var m in migraines.EnumerateArray())
                    if (ReadMigraine(m) is { } entry) backup.Migraines.Add(entry);
            if (Arr(root, "measurements") is { } measurements)
                foreach (var m in measurements.EnumerateArray())
                    if (ReadMeasurement(m) is { } measurement) backup.Measurements.Add(measurement);
            if (Arr(root, "fitnessTests") is { } tests)
                foreach (var t in tests.EnumerateArray())
                    if (ReadFitnessTest(t) is { } test) backup.FitnessTests.Add(test);
            return backup;
        }
    }

    /// <summary>Whether the phone already has anything the person logged (not just weather).</summary>
    public static async Task<bool> HasLoggedDataAsync(ITrackerStore store, IMigraineService migraines, DateOnly today)
    {
        var from = today.AddYears(-5);
        var to = today.AddDays(1);
        return (await store.GetCheckInsAsync(from, to)).Count > 0
               || (await store.GetFoodAsync(from, to)).Count > 0
               || (await store.GetWorkoutsAsync(from, to)).Any(w => !w.IsDetected || w.Sets.Count > 0)
               || (await store.GetMeasurementsAsync(from, to)).Count > 0
               || (await store.GetFitnessTestsAsync(from, to)).Count > 0
               || (await migraines.GetEntriesAsync()).Count > 0;
    }

    /// <summary>
    /// Adds what the export holds to the phone, keeping anything already there.
    /// <paramref name="fetchPhoto"/> brings back a meal photo from Drive (it gets the entry, whose
    /// PhotoDriveId is set) and returns its local path, or null when it can't.
    /// </summary>
    public static async Task<RestoreResult> RestoreAsync(ITrackerStore store, IMigraineService migraines,
        ExportBackup backup, Func<FoodEntry, Task<string?>>? fetchPhoto = null)
    {
        var result = new RestoreResult();
        var dates = backup.CheckIns.Select(c => c.DateValue)
            .Concat(backup.Food.Select(f => DateOnly.FromDateTime(f.Time)))
            .Concat(backup.Workouts.Select(w => DateOnly.FromDateTime(w.Date)))
            .Concat(backup.Measurements.Select(m => DateOnly.FromDateTime(m.Date)))
            .Concat(backup.FitnessTests.Select(t => DateOnly.FromDateTime(t.Date)))
            .Concat(backup.Weather.Select(w => DayOrMin(w.Date)))
            .Concat(backup.Swaps.Select(s => DayOrMin(s.Date)))
            .Where(d => d != DateOnly.MinValue)
            .ToList();
        var from = dates.Count > 0 ? dates.Min() : DateOnly.FromDateTime(DateTime.Today);
        var to = dates.Count > 0 ? dates.Max() : from;

        async Task Try(string what, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                result.Problems.Add($"{what}: {exception.Message}");
            }
        }

        // Check-ins: one per day; a day already checked in on this phone wins.
        var checkIns = (await store.GetCheckInsAsync(from, to)).Select(c => c.Date).ToHashSet();
        foreach (var checkIn in backup.CheckIns)
        {
            if (checkIns.Contains(checkIn.Date)) { result.AlreadyThere++; continue; }
            await Try($"Check-in {checkIn.Date}", async () =>
            {
                await store.SaveCheckInAsync(checkIn);
                result.CheckIns++;
            });
        }

        // Meals: the same id, or the same food at the same minute, is already there.
        var food = await store.GetFoodAsync(from, to);
        foreach (var entry in backup.Food)
        {
            if (food.Any(f => f.Id == entry.Id || SameMeal(f, entry))) { result.AlreadyThere++; continue; }
            await Try($"Meal {entry.Time:MMM d h:mm tt}", async () =>
            {
                if (fetchPhoto != null && !string.IsNullOrEmpty(entry.PhotoDriveId))
                {
                    try
                    {
                        entry.PhotoPath = await fetchPhoto(entry);
                        if (entry.PhotoPath != null) result.Photos++;
                    }
                    catch
                    {
                        // The meal matters more than its photo; the photo stays in Drive either way.
                        entry.PhotoPath = null;
                    }
                }
                await store.SaveFoodAsync(entry);
                food.Add(entry);
                result.Food++;
            });
        }

        // Workouts: the same id is already there; a workout of the same kind that day (say the watch
        // workout imported again on this phone) gets the sets and notes if it has none of its own.
        var workouts = await store.GetAllWorkoutsAsync(from, to);
        foreach (var session in backup.Workouts)
        {
            if (workouts.Any(w => w.Id == session.Id)) { result.AlreadyThere++; continue; }
            var sameDay = workouts.FirstOrDefault(w => !w.Hidden && w.SessionType == session.SessionType
                && DateOnly.FromDateTime(w.Date) == DateOnly.FromDateTime(session.Date));
            if (sameDay != null)
            {
                if (sameDay.Sets.Count > 0 || (session.Sets.Count == 0 && string.IsNullOrEmpty(session.Notes)))
                {
                    result.AlreadyThere++;
                    continue;
                }
                await Try($"Workout {session.Date:MMM d}", async () =>
                {
                    if (sameDay.Sets.Count == 0) sameDay.Sets = session.Sets;
                    if (string.IsNullOrEmpty(sameDay.Notes)) sameDay.Notes = session.Notes;
                    sameDay.Alternative ??= session.Alternative;
                    await store.SaveWorkoutAsync(sameDay);
                    result.Workouts++;
                });
                continue;
            }
            await Try($"Workout {session.Date:MMM d}", async () =>
            {
                await store.SaveWorkoutAsync(session);
                workouts.Add(session);
                result.Workouts++;
            });
        }

        var measurements = await store.GetMeasurementsAsync(from, to);
        foreach (var measurement in backup.Measurements)
        {
            if (measurements.Any(m => m.Id == measurement.Id || SameMinute(m.Date, measurement.Date))) { result.AlreadyThere++; continue; }
            await Try($"Measurement {measurement.Date:MMM d}", async () =>
            {
                await store.SaveMeasurementAsync(measurement);
                result.Measurements++;
            });
        }

        var tests = await store.GetFitnessTestsAsync(from, to);
        foreach (var test in backup.FitnessTests)
        {
            if (tests.Any(t => t.Id == test.Id || SameMinute(t.Date, test.Date))) { result.AlreadyThere++; continue; }
            await Try($"Fitness test {test.Date:MMM d}", async () =>
            {
                await store.SaveFitnessTestAsync(test);
                result.FitnessTests++;
            });
        }

        var migraineIds = (await migraines.GetEntriesAsync()).Select(m => m.Id).ToHashSet();
        foreach (var entry in backup.Migraines)
        {
            if (migraineIds.Contains(entry.Id)) { result.AlreadyThere++; continue; }
            await Try($"Migraine {entry.StartTime:MMM d}", async () =>
            {
                await migraines.SaveEntryAsync(entry);
                result.Migraines++;
            });
        }

        // Weather fills only days the phone hasn't fetched.
        var weatherDays = (await store.GetWeatherAsync(from, to)).Select(w => w.Date).ToHashSet();
        var newWeather = backup.Weather.Where(w => !weatherDays.Contains(w.Date)).ToList();
        if (newWeather.Count > 0)
            await Try("Weather", async () =>
            {
                await store.SaveWeatherAsync(newWeather);
                result.Weather = newWeather.Count;
            });

        // Plan swaps come back only where neither day has been swapped on this phone.
        var swapped = (await store.GetPlanSwapsAsync(from.AddDays(-7), to.AddDays(7))).Select(s => s.Date).ToHashSet();
        var newSwaps = backup.Swaps
            .Where(s => !swapped.Contains(s.Date) && (s.SwappedWith.Length == 0 || !swapped.Contains(s.SwappedWith)))
            .ToList();
        if (newSwaps.Count > 0)
            await Try("Plan swaps", async () =>
            {
                await store.SavePlanSwapsAsync(newSwaps);
                result.Swaps = newSwaps.Count;
            });

        return result;
    }

    static bool SameMinute(DateTime a, DateTime b) =>
        a.Date == b.Date && a.Hour == b.Hour && a.Minute == b.Minute;

    static bool SameMeal(FoodEntry a, FoodEntry b) =>
        SameMinute(a.Time, b.Time) && string.Equals(a.Text.Trim(), b.Text.Trim(), StringComparison.OrdinalIgnoreCase);

    static DateOnly DayOrMin(string key) => Day(key) ?? DateOnly.MinValue;

    static DailyCheckIn ReadCheckIn(string key, JsonElement c)
    {
        var checkIn = new DailyCheckIn
        {
            Date = key,
            CaffeineCups = Int(c, "caffeineCups") ?? 0,
            LastCaffeineTime = Clock(Str(c, "lastCaffeine")),
            WaterGlasses = Int(c, "waterGlasses") ?? 0,
            WaterOunces = Int(c, "waterOunces"),
            FirstMealTime = Clock(Str(c, "firstMeal")),
            AlcoholDrinks = Int(c, "alcoholDrinks") ?? 0,
            Stress = Int(c, "stress"),
            ProteinGrams = Int(c, "proteinGrams"),
            MobilityDone = Bool(c, "mobilityDone") ?? false,
            Jublia = Bool(c, "jubliaApplied") ?? false,
            Notes = Str(c, "notes"),
        };
        if (Obj(c, "supplements") is { } s)
        {
            checkIn.Riboflavin = Bool(s, "riboflavin") ?? false;
            checkIn.BComplex = Bool(s, "bComplex") ?? false;
            // Exports from before the doses were split only say whether the day's CoQ10 and magnesium were taken.
            var coQ10 = Bool(s, "coQ10") ?? false;
            checkIn.CoQ10Morning = Bool(s, "coQ10Morning") ?? coQ10;
            checkIn.CoQ10Evening = Bool(s, "coQ10Evening") ?? coQ10;
            var magnesium = Bool(s, "magnesium") ?? false;
            checkIn.MagnesiumMorning = Bool(s, "magnesiumMorning") ?? magnesium;
            checkIn.MagnesiumAfternoon = Bool(s, "magnesiumAfternoon") ?? magnesium;
            checkIn.MagnesiumEvening = Bool(s, "magnesiumEvening") ?? magnesium;
        }
        return checkIn;
    }

    static FoodEntry? ReadMeal(DateOnly date, JsonElement meal)
    {
        var text = Str(meal, "text");
        if (string.IsNullOrWhiteSpace(text) || Clock(Str(meal, "time")) is not { } time) return null;
        var loggedCount = Int(meal, "count");
        var count = Math.Max(1, loggedCount ?? 1);
        // proteinGrams is for the whole entry; the phone keeps the estimate for one.
        var protein = Int(meal, "proteinGramsEach");
        if (protein == null && Int(meal, "proteinGrams") is { } total)
            protein = (int)Math.Round(total / (double)count);
        var entry = new FoodEntry
        {
            Time = date.ToDateTime(TimeOnly.FromTimeSpan(time)),
            Text = text.Trim(),
            ProteinGrams = protein,
            Quantity = loggedCount is > 0 ? count : (int?)null,
            Portion = Str(meal, "portion"),
            CaffeineCups = Int(meal, "caffeineCups") / count,
            AlcoholDrinks = Int(meal, "alcoholDrinks") / count,
            PhotoDriveId = Str(meal, "photoDriveFileId"),
        };
        if (Str(meal, "id") is { Length: > 0 } id) entry.Id = id;
        if (Arr(meal, "ingredients") is { } ingredients)
            entry.IngredientList = ingredients.EnumerateArray()
                .Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToList();
        if (Str(meal, "photo") is { Length: > 0 } photo) entry.PhotoName = Path.GetFileName(photo);
        if (entry.PhotoDriveId != null && entry.PhotoName == null)
            entry.PhotoName = FoodLog.PhotoName(entry, ".jpg");
        return entry;
    }

    static WeatherDay ReadWeather(string key, JsonElement w) => new()
    {
        Date = key,
        PressureMeanHpa = Num(w, "pressureMeanHpa"),
        PressureMinHpa = Num(w, "pressureMinHpa"),
        PressureMaxHpa = Num(w, "pressureMaxHpa"),
        PressureChangeHpa = Num(w, "pressureChangeHpa"),
        PressureMaxDrop6hHpa = Num(w, "pressureMaxDrop6hHpa"),
        TempMaxF = Num(w, "tempMaxF"),
        TempMinF = Num(w, "tempMinF"),
        HumidityMeanPct = Num(w, "humidityPct"),
        Hours = Int(w, "hours") ?? 0,
    };

    /// <summary>
    /// A swapped day reads "Swapped with Thursday (was Run)." with the plan after the swap in
    /// plannedSession; the other day is that weekday of the same week.
    /// </summary>
    internal static PlanSwap? ReadSwap(DateOnly date, JsonElement day)
    {
        var note = Str(day, "planSwap");
        if (string.IsNullOrEmpty(note)) return null;
        var planned = Str(day, "plannedSession");
        var session = planned is null or "Off" or "Rest" ? "" : planned;
        var other = "";
        const string prefix = "Swapped with ";
        if (note.StartsWith(prefix, StringComparison.Ordinal))
        {
            var name = new string(note[prefix.Length..].TakeWhile(char.IsLetter).ToArray());
            if (Enum.TryParse<DayOfWeek>(name, ignoreCase: true, out var weekday))
            {
                var weekStart = WorkoutPlan.WeekStart(date);
                for (var d = weekStart; d < weekStart.AddDays(7); d = d.AddDays(1))
                    if (d.DayOfWeek == weekday && d != date) other = DailyCheckIn.Key(d);
            }
        }
        return new PlanSwap { Date = DailyCheckIn.Key(date), SessionType = session, SwappedWith = other };
    }

    static WorkoutSession? ReadWorkout(JsonElement w)
    {
        var type = Str(w, "type");
        if (string.IsNullOrWhiteSpace(type) || DateValue(w, "start") is not { } start) return null;
        var session = new WorkoutSession
        {
            Date = start,
            SessionType = type,
            Alternative = Str(w, "alternative"),
            // Health Connect ids differ on a new phone; the importer links the watch workout again
            // by day and kind, so it isn't added twice.
            Source = Str(w, "source") == "watch" ? WorkoutSession.HealthConnectSource : WorkoutSession.ManualSource,
            ExerciseType = Str(w, "watchExerciseType"),
            AvgHeartRate = Num(w, "avgHeartRate"),
            MaxHeartRate = Num(w, "maxHeartRate"),
            DurationMinutes = Int(w, "durationMinutes"),
            DistanceMiles = Num(w, "distanceMiles"),
            Notes = Str(w, "notes"),
        };
        if (Str(w, "id") is { Length: > 0 } id) session.Id = id;
        if (Arr(w, "sets") is { } sets)
            session.Sets = sets.EnumerateArray()
                .Where(s => !string.IsNullOrWhiteSpace(Str(s, "exercise")))
                .Select(s => new WorkoutSet
                {
                    Exercise = Str(s, "exercise")!,
                    Reps = Int(s, "reps"),
                    WeightLbs = Num(s, "weightLbs"),
                    Seconds = Int(s, "seconds"),
                    RepsInReserve = Int(s, "rir"),
                })
                .ToList();
        return session;
    }

    static MigraineEntry? ReadMigraine(JsonElement m)
    {
        if (DateValue(m, "start") is not { } start) return null;
        var entry = new MigraineEntry
        {
            StartTime = start,
            EndTime = DateValue(m, "end"),
            PeakSeverity = Int(m, "peakPain") ?? 5,
            Aura = Bool(m, "aura") ?? false,
            Nausea = Bool(m, "nausea") ?? false,
            LightSensitivity = Bool(m, "lightSensitivity") ?? false,
            SoundSensitivity = Bool(m, "soundSensitivity") ?? false,
            TriptanTaken = Bool(m, "triptanTaken") ?? false,
            TriptanTime = DateValue(m, "triptanTime"),
            TriptanRelief = Str(m, "triptanRelief2h"),
            OtherMeds = Str(m, "otherMeds"),
            Notes = Str(m, "notes"),
        };
        if (Str(m, "id") is { Length: > 0 } id) entry.Id = id;
        if (Arr(m, "triggers") is { } triggers)
            entry.TriggerList = triggers.EnumerateArray()
                .Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToList();
        return entry;
    }

    static BodyMeasurement? ReadMeasurement(JsonElement m)
    {
        if (DateValue(m, "date") is not { } date) return null;
        var waist = Num(m, "waistInches");
        var weight = Num(m, "weightLbs");
        // A measurement that was only photos has nothing to bring back: photos stay on the old phone.
        if (waist == null && weight == null) return null;
        var measurement = new BodyMeasurement { Date = date, WaistInches = waist, WeightLbs = weight, Notes = Str(m, "notes") };
        if (Str(m, "id") is { Length: > 0 } id) measurement.Id = id;
        return measurement;
    }

    static FitnessTest? ReadFitnessTest(JsonElement t)
    {
        if (DateValue(t, "date") is not { } date) return null;
        var test = new FitnessTest
        {
            Date = date,
            ToeTouchInches = Num(t, "toeTouchInches"),
            PushUps = Int(t, "pushUps"),
            PlankSeconds = Int(t, "plankSeconds"),
            Notes = Str(t, "notes"),
        };
        if (test.ToeTouchInches == null && test.PushUps == null && test.PlankSeconds == null) return null;
        if (Str(t, "id") is { Length: > 0 } id) test.Id = id;
        return test;
    }

    static JsonElement? Prop(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    static JsonElement? Obj(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.Object } v ? v : null;
    static JsonElement? Arr(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.Array } v ? v : null;
    static string? Str(JsonElement e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static bool? Bool(JsonElement e, string name) => Prop(e, name) is { } v && v.ValueKind is JsonValueKind.True or JsonValueKind.False
        ? v.GetBoolean()
        : null;

    static double? Num(JsonElement e, string name) =>
        Prop(e, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) ? d : null;

    static int? Int(JsonElement e, string name) =>
        Num(e, name) is { } d ? (int)Math.Round(d) : null;

    static DateOnly? Day(string? value) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static TimeSpan? Clock(string? value) =>
        TimeSpan.TryParseExact(value, @"hh\:mm", CultureInfo.InvariantCulture, out var t) ? t : null;

    /// <summary>
    /// Times in the export are local without an offset (e.g. 2026-11-25T15:00:31) and are kept as they
    /// are. One written with an offset is turned into this phone's local time; exportedAt stays UTC.
    /// </summary>
    static DateTime? DateValue(JsonElement e, string name)
    {
        if (Str(e, name) is not { } text) return null;
        var hasOffset = text.EndsWith('Z') || System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d\d:\d\d$");
        if (hasOffset)
        {
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset)) return null;
            return name == "exportedAt"
                ? offset.UtcDateTime
                : DateTime.SpecifyKind(offset.LocalDateTime, DateTimeKind.Unspecified);
        }
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? DateTime.SpecifyKind(local, DateTimeKind.Unspecified)
            : null;
    }
}
