using SQLite;

namespace HealthPulse.Models;

/// <summary>One row per calendar day: the 30-second daily check-in.</summary>
public class DailyCheckIn
{
    /// <summary>Local date, yyyy-MM-dd.</summary>
    [PrimaryKey]
    public string Date { get; set; } = "";

    public int CaffeineCups { get; set; }
    /// <summary>Local time of the last caffeinated drink.</summary>
    public TimeSpan? LastCaffeineTime { get; set; }

    /// <summary>Water as 8 oz glasses. Kept in step with <see cref="WaterOunces"/> (rounded) for older readers.</summary>
    public int WaterGlasses { get; set; }

    /// <summary>Water in fluid ounces; null for days saved before ounces were tracked (count 8 oz per glass).</summary>
    public int? WaterOunces { get; set; }

    /// <summary>Local time of the first meal or snack of the day.</summary>
    public TimeSpan? FirstMealTime { get; set; }

    public int AlcoholDrinks { get; set; }

    /// <summary>Stress 1 (calm) to 5 (very stressed); null when not rated.</summary>
    public int? Stress { get; set; }

    public bool Riboflavin { get; set; }
    public bool BComplex { get; set; }
    public bool CoQ10Morning { get; set; }
    public bool CoQ10Evening { get; set; }
    public bool MagnesiumMorning { get; set; }
    public bool MagnesiumAfternoon { get; set; }
    public bool MagnesiumEvening { get; set; }

    /// <summary>The whole day's CoQ10 was taken.</summary>
    [Ignore]
    public bool CoQ10 => CoQ10Morning && CoQ10Evening;

    /// <summary>The whole day's magnesium was taken.</summary>
    [Ignore]
    public bool Magnesium => MagnesiumMorning && MagnesiumAfternoon && MagnesiumEvening;

    /// <summary>Rough protein estimate in grams.</summary>
    public int? ProteinGrams { get; set; }

    /// <summary>The mobility routine (planned for Sunday) was done today.</summary>
    public bool MobilityDone { get; set; }

    /// <summary>Jublia was applied today. A standalone daily item, not one of the migraine supplements.</summary>
    public bool Jublia { get; set; }

    public string? Notes { get; set; }
    /// <summary>UTC time of the last save; DateTime.MinValue for a day with no check-in yet.</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [Ignore]
    public DateOnly DateValue => DateOnly.ParseExact(Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public DailyCheckIn Copy() => (DailyCheckIn)MemberwiseClone();

    [Ignore]
    public bool AllSupplementsTaken => Riboflavin && BComplex && CoQ10 && Magnesium;

    public static string Key(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A strength, run or mobility session.</summary>
public class WorkoutSession
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Local start time.</summary>
    [Indexed]
    public DateTime Date { get; set; } = DateTime.Now;

    /// <summary>One of WorkoutPlan.SessionTypes.</summary>
    public string SessionType { get; set; } = "";

    public int? DurationMinutes { get; set; }
    public double? DistanceMiles { get; set; }
    public string? Notes { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>"manual" or "health_connect".</summary>
    public string Source { get; set; } = ManualSource;

    /// <summary>Health Connect exercise session id for detected workouts.</summary>
    [Indexed]
    public string? ExternalId { get; set; }

    /// <summary>The watch's exercise type, e.g. running or strength_training.</summary>
    public string? ExerciseType { get; set; }
    public double? AvgHeartRate { get; set; }
    public double? MaxHeartRate { get; set; }

    /// <summary>A detected workout the user deleted; kept so it isn't imported again.</summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// How the session was done when not as planned, e.g. "Treadmill" for a run on a rainy day.
    /// It still counts as the planned session.
    /// </summary>
    public string? Alternative { get; set; }

    public const string ManualSource = "manual";
    public const string HealthConnectSource = "health_connect";

    [Ignore]
    public bool IsDetected => Source == HealthConnectSource;

    [Ignore]
    public List<WorkoutSet> Sets { get; set; } = [];

    [Ignore]
    public string DisplayDate => Date.ToString("ddd MMM d");

    [Ignore]
    public string Summary
    {
        get
        {
            var name = string.IsNullOrEmpty(Alternative) ? SessionType : $"{SessionType} ({Alternative.ToLowerInvariant()})";
            var parts = new List<string> { IsDetected ? $"⌚ {name}" : name };
            if (DurationMinutes.HasValue) parts.Add($"{DurationMinutes} min");
            if (DistanceMiles.HasValue) parts.Add($"{DistanceMiles:0.##} mi");
            if (AvgHeartRate.HasValue) parts.Add($"avg {AvgHeartRate:0} bpm");
            var exercises = Sets.Select(s => s.Exercise).Distinct().Count();
            if (exercises > 0) parts.Add($"{exercises} exercises, {Sets.Count} sets");
            return string.Join(" • ", parts);
        }
    }
}

/// <summary>
/// One side of a swap between two days of the same week: on <see cref="Date"/> the plan
/// becomes <see cref="SessionType"/> ("" for a rest day). Swaps are saved in pairs.
/// </summary>
public class PlanSwap
{
    /// <summary>Local date, yyyy-MM-dd.</summary>
    [PrimaryKey]
    public string Date { get; set; } = "";

    /// <summary>The session planned for this date after the swap, or "" for rest.</summary>
    public string SessionType { get; set; } = "";

    /// <summary>The other day of the swap, yyyy-MM-dd.</summary>
    public string SwappedWith { get; set; } = "";

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One set of one exercise in a workout.</summary>
public class WorkoutSet
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Indexed]
    public string SessionId { get; set; } = "";

    public int Order { get; set; }
    public string Exercise { get; set; } = "";
    public int? Reps { get; set; }
    public double? WeightLbs { get; set; }
    public int? Seconds { get; set; }

    /// <summary>
    /// Effort as reps in reserve: how many more good reps (or, for a timed hold, about how many
    /// more 5-second chunks) were left at the end of the set. 0 = nothing left, 3 = 3 or more.
    /// Null when not rated.
    /// </summary>
    public int? RepsInReserve { get; set; }
}

/// <summary>Waist, weight and optional progress photos (photos stay on the phone).</summary>
public class BodyMeasurement
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Indexed]
    public DateTime Date { get; set; } = DateTime.Now;

    public double? WaistInches { get; set; }
    public double? WeightLbs { get; set; }

    /// <summary>Local file paths of progress photos, separated by "|". Never exported.</summary>
    public string PhotoPaths { get; set; } = "";

    public string? Notes { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [Ignore]
    public IReadOnlyList<string> PhotoList
    {
        get => PhotoPaths.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        set => PhotoPaths = string.Join("|", value.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()));
    }
}

/// <summary>Monthly fitness test: toe-touch reach, push-ups and plank.</summary>
public class FitnessTest
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [Indexed]
    public DateTime Date { get; set; } = DateTime.Now;

    /// <summary>Reach relative to the toes with straight legs: negative = short of the toes, 0 = touching, positive = past.</summary>
    public double? ToeTouchInches { get; set; }
    public int? PushUps { get; set; }
    public int? PlankSeconds { get; set; }
    public string? Notes { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Daily weather summary for the phone's coarse location.</summary>
public class WeatherDay
{
    /// <summary>Local date, yyyy-MM-dd.</summary>
    [PrimaryKey]
    public string Date { get; set; } = "";

    /// <summary>Sea-level pressure (hPa).</summary>
    public double? PressureMeanHpa { get; set; }
    public double? PressureMinHpa { get; set; }
    public double? PressureMaxHpa { get; set; }
    /// <summary>Mean pressure minus the previous day's mean.</summary>
    public double? PressureChangeHpa { get; set; }
    /// <summary>Largest fall over any 6 hours ending on this day (positive number = a drop).</summary>
    public double? PressureMaxDrop6hHpa { get; set; }
    public double? TempMaxF { get; set; }
    public double? TempMinF { get; set; }
    public double? HumidityMeanPct { get; set; }
    /// <summary>Hours of data behind the summary (24 for a full day).</summary>
    public int Hours { get; set; }
    public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>The id of an entry already picked up from the Gemini log server, so it's never added twice.</summary>
public class CollectedEntry
{
    [PrimaryKey]
    public string Id { get; set; } = "";
}

/// <summary>A free-text meal or snack entry, e.g. "3 eggs, toast, big latte".</summary>
public class FoodEntry
{
    [PrimaryKey]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Local time eaten.</summary>
    [Indexed]
    public DateTime Time { get; set; } = DateTime.Now;

    /// <summary>What was eaten, with rough portions.</summary>
    public string Text { get; set; } = "";

    /// <summary>Optional protein estimate in grams, for one of <see cref="Count"/>.</summary>
    public int? ProteinGrams { get; set; }

    /// <summary>How many were eaten, e.g. 2 clementines. Null on entries logged before counts existed.</summary>
    public int? Quantity { get; set; }

    /// <summary>How many were eaten, at least 1; entries without a count count as 1.</summary>
    [Ignore]
    public int Count
    {
        get => Quantity is > 0 ? Quantity.Value : 1;
        set => Quantity = value;
    }

    /// <summary>Protein for the whole entry (the estimate times the count), or null without an estimate.</summary>
    [Ignore]
    public int? TotalProteinGrams => ProteinGrams * Count;

    /// <summary>
    /// For a drink logged through Gemini, the caffeine cups in one of it (1, or 0 without caffeine); null for food.
    /// Its caffeine and alcohol are already in the day's check-in, and it doesn't count as a meal.
    /// </summary>
    public int? CaffeineCups { get; set; }

    /// <summary>For a drink logged through Gemini, the alcoholic drinks in one of it (1 or 0); null for food.</summary>
    public int? AlcoholDrinks { get; set; }

    [Ignore]
    public bool IsDrink => CaffeineCups.HasValue;

    /// <summary>Caffeine cups for the whole entry.</summary>
    [Ignore]
    public int TotalCaffeineCups => (CaffeineCups ?? 0) * Count;

    /// <summary>Alcoholic drinks for the whole entry.</summary>
    [Ignore]
    public int TotalAlcoholDrinks => (AlcoholDrinks ?? 0) * Count;

    [Ignore]
    string Icon => !IsDrink ? "" : AlcoholDrinks is > 0 ? "🍷 " : CaffeineCups is > 0 ? "☕ " : "🥤 ";

    /// <summary>Optional rough portion, one of <c>FoodLog.Portions</c> (e.g. "Medium bowl").</summary>
    public string? Portion { get; set; }

    /// <summary>Optional main ingredients, separated by "|" (e.g. "Beans|Cheese|Pasta").</summary>
    public string Ingredients { get; set; } = "";

    [Ignore]
    public IReadOnlyList<string> IngredientList
    {
        get => Ingredients.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        set => Ingredients = string.Join("|", value
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Local path of the optional meal photo, in the app's private storage.</summary>
    public string? PhotoPath { get; set; }

    /// <summary>File name of the photo in My Drive/HealthPulse/meal-photos, set when the photo is attached.</summary>
    public string? PhotoName { get; set; }

    /// <summary>Drive file id once the photo has been uploaded; null while it waits for the next export.</summary>
    public string? PhotoDriveId { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [Ignore]
    public bool HasPhoto => !string.IsNullOrEmpty(PhotoPath);

    [Ignore]
    public string DisplayTime => Time.ToString("h:mm tt");

    [Ignore]
    public string Display
    {
        get
        {
            var parts = new List<string> { Icon + (Count > 1 ? $"{Count} × {Text}" : Text) };
            if (!string.IsNullOrWhiteSpace(Portion)) parts.Add(Portion!);
            if (IngredientList.Count > 0) parts.Add(string.Join(", ", IngredientList));
            if (ProteinGrams.HasValue) parts.Add($"{TotalProteinGrams} g protein");
            if (HasPhoto) parts.Add("📷");
            return string.Join("  •  ", parts);
        }
    }
}
