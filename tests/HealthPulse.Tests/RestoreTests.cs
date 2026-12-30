using HealthPulse.Models;
using HealthPulse.Services;

namespace HealthPulse.Tests;

/// <summary>Restoring an export on a new phone: what goes in, and that nothing is doubled or overwritten.</summary>
public sealed class RestoreTests : IAsyncLifetime
{
    readonly string oldPath = Path.Combine(Path.GetTempPath(), $"restore-old-{Guid.NewGuid():N}.db3");
    readonly string newPath = Path.Combine(Path.GetTempPath(), $"restore-new-{Guid.NewGuid():N}.db3");
    LocalTrackerStore oldStore = null!;
    LocalMigraineService oldMigraines = null!;
    LocalTrackerStore newStore = null!;
    LocalMigraineService newMigraines = null!;

    static readonly DateOnly From = new(2026, 11, 23);
    static readonly DateOnly To = new(2026, 11, 29);

    public Task InitializeAsync()
    {
        oldStore = new LocalTrackerStore(oldPath);
        oldMigraines = new LocalMigraineService(oldPath);
        newStore = new LocalTrackerStore(newPath);
        newMigraines = new LocalMigraineService(newPath);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await oldStore.Database.CloseAsync();
        await oldMigraines.Database.CloseAsync();
        await newStore.Database.CloseAsync();
        await newMigraines.Database.CloseAsync();
        File.Delete(oldPath);
        File.Delete(newPath);
    }

    async Task FillOldPhoneAsync()
    {
        await oldStore.SaveCheckInAsync(new DailyCheckIn
        {
            Date = "2026-11-24", CaffeineCups = 2, LastCaffeineTime = new TimeSpan(13, 5, 0), WaterGlasses = 5, WaterOunces = 40,
            FirstMealTime = new TimeSpan(8, 30, 0), AlcoholDrinks = 1, Stress = 3, Riboflavin = true, BComplex = true,
            CoQ10Morning = true, MagnesiumMorning = true, MagnesiumEvening = true, ProteinGrams = 120, MobilityDone = false, Jublia = true, Notes = "Long day"
        });
        // Saved before ounces existed: only glasses.
        await oldStore.SaveCheckInAsync(new DailyCheckIn { Date = "2026-11-25", WaterGlasses = 6 });

        var meal = new FoodEntry
        {
            Time = new DateTime(2026, 11, 24, 12, 30, 0), Text = "Clementines", Count = 3, ProteinGrams = 1,
            Portion = "Medium bowl", PhotoPath = "/old/phone/photo.jpg", PhotoDriveId = "drive-photo-1"
        };
        meal.IngredientList = ["Fruit", "Citrus"];
        meal.PhotoName = FoodLog.PhotoName(meal, ".jpg");
        await oldStore.SaveFoodAsync(meal);
        await oldStore.SaveFoodAsync(new FoodEntry { Time = new DateTime(2026, 11, 24, 18, 0, 0), Text = "Salmon and farro", ProteinGrams = 35 });

        await oldStore.SaveWorkoutAsync(new WorkoutSession
        {
            Id = "manual-1", Date = new DateTime(2026, 11, 23, 7, 0, 0), SessionType = WorkoutPlan.StrengthA,
            DurationMinutes = 30, Notes = "Felt good",
            Sets =
            [
                new WorkoutSet { Exercise = "Goblet squat", Reps = 10, WeightLbs = 25, RepsInReserve = 2 },
                new WorkoutSet { Exercise = "Plank", Seconds = 40 },
            ]
        });
        await oldStore.SaveWorkoutAsync(new WorkoutSession
        {
            Id = "watch-1", Date = new DateTime(2026, 11, 25, 15, 0, 31), SessionType = WorkoutPlan.StrengthB,
            Source = WorkoutSession.HealthConnectSource, ExternalId = "hc-old-phone", ExerciseType = "strength_training",
            AvgHeartRate = 90, MaxHeartRate = 108, DurationMinutes = 17, Notes = "Weights"
        });

        await oldStore.SaveMeasurementAsync(new BodyMeasurement { Date = new DateTime(2026, 11, 23, 7, 9, 43), WaistInches = 36 });
        await oldStore.SaveFitnessTestAsync(new FitnessTest { Date = new DateTime(2026, 11, 23, 8, 0, 0), PushUps = 20, PlankSeconds = 45 });
        await oldStore.SaveWeatherAsync([new WeatherDay { Date = "2026-11-24", PressureMeanHpa = 1012.5, PressureMaxDrop6hHpa = 3.1, Hours = 24 }]);
        await oldStore.SavePlanSwapsAsync(WorkoutPlan.Swap(new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 26), []));

        var migraine = new MigraineEntry
        {
            Id = "migraine-1", StartTime = new DateTime(2026, 11, 26, 14, 0, 0), EndTime = new DateTime(2026, 11, 26, 20, 30, 0),
            PeakSeverity = 7, Aura = true, Nausea = true, TriptanTaken = true, TriptanTime = new DateTime(2026, 11, 26, 14, 20, 0),
            TriptanRelief = "Partial", OtherMeds = "Ibuprofen", Notes = "After a bad night"
        };
        migraine.TriggerList = ["Poor sleep", "Weather change"];
        await oldMigraines.SaveEntryAsync(migraine);
    }

    async Task<string> ExportOldPhoneAsync()
    {
        var trackers = new TrackerExport(
            await oldStore.GetCheckInsAsync(From, To), await oldStore.GetWorkoutsAsync(From, To),
            await oldStore.GetMeasurementsAsync(From, To), await oldStore.GetFitnessTestsAsync(From, To),
            await oldStore.GetWeatherAsync(From, To), await oldStore.GetFoodAsync(From, To),
            await oldStore.GetPlanSwapsAsync(From, To));
        return HealthExportService.BuildJson(new DateTime(2026, 12, 3, 7, 46, 49, DateTimeKind.Utc), "America/Los_Angeles",
            From, To, [], await oldMigraines.GetEntriesForRangeAsync(From, To), trackers: trackers);
    }

    [Fact]
    public async Task ExportRestoresEverythingTheOldPhoneLogged()
    {
        await FillOldPhoneAsync();
        var backup = ExportRestore.Parse(await ExportOldPhoneAsync());
        Assert.Equal(new DateTime(2026, 12, 3, 7, 46, 49, DateTimeKind.Utc), backup.ExportedAtUtc);
        Assert.Equal(From, backup.From);

        Assert.False(await ExportRestore.HasLoggedDataAsync(newStore, newMigraines, To));
        var fetched = new List<string>();
        var result = await ExportRestore.RestoreAsync(newStore, newMigraines, backup, entry =>
        {
            fetched.Add(entry.PhotoDriveId!);
            return Task.FromResult<string?>("/new/phone/photo.jpg");
        });
        Assert.Empty(result.Problems);
        Assert.Equal(2, result.CheckIns);
        Assert.Equal(2, result.Food);
        Assert.Equal(2, result.Workouts);
        Assert.Equal(1, result.Migraines);
        Assert.Equal(1, result.Measurements);
        Assert.Equal(1, result.FitnessTests);
        Assert.Equal(1, result.Photos);
        Assert.Equal(["drive-photo-1"], fetched);
        Assert.True(await ExportRestore.HasLoggedDataAsync(newStore, newMigraines, To));

        var checkIn = await newStore.GetCheckInAsync(new DateOnly(2026, 11, 24));
        Assert.Equal(2, checkIn.CaffeineCups);
        Assert.Equal(new TimeSpan(13, 5, 0), checkIn.LastCaffeineTime);
        Assert.Equal(40, checkIn.WaterOunces);
        Assert.Equal(new TimeSpan(8, 30, 0), checkIn.FirstMealTime);
        Assert.Equal(1, checkIn.AlcoholDrinks);
        Assert.Equal(3, checkIn.Stress);
        Assert.True(checkIn.Riboflavin && checkIn.BComplex && checkIn.CoQ10Morning && checkIn.MagnesiumMorning && checkIn.MagnesiumEvening);
        Assert.False(checkIn.CoQ10Evening || checkIn.MagnesiumAfternoon);
        Assert.Equal(120, checkIn.ProteinGrams);
        Assert.True(checkIn.Jublia);
        Assert.Equal("Long day", checkIn.Notes);
        Assert.Equal(48, WaterLog.Ounces(await newStore.GetCheckInAsync(new DateOnly(2026, 11, 25))));

        var food = await newStore.GetFoodAsync(From, To);
        var clementines = Assert.Single(food, f => f.Text == "Clementines");
        Assert.Equal(3, clementines.Count);
        Assert.Equal(1, clementines.ProteinGrams);
        Assert.Equal(3, clementines.TotalProteinGrams);
        Assert.Equal("Medium bowl", clementines.Portion);
        Assert.Equal(["Fruit", "Citrus"], clementines.IngredientList);
        Assert.Equal(new DateTime(2026, 11, 24, 12, 30, 0), clementines.Time);
        Assert.Equal("drive-photo-1", clementines.PhotoDriveId);
        Assert.Equal("/new/phone/photo.jpg", clementines.PhotoPath);
        var oldMeal = Assert.Single(await oldStore.GetFoodAsync(From, To), f => f.Text == "Clementines");
        Assert.Equal(oldMeal.Id, clementines.Id);
        Assert.Equal(oldMeal.PhotoName, clementines.PhotoName);

        var workouts = await newStore.GetWorkoutsAsync(From, To);
        var strength = Assert.Single(workouts, w => w.Id == "manual-1");
        Assert.Equal(new DateTime(2026, 11, 23, 7, 0, 0), strength.Date);
        Assert.Equal(2, strength.Sets.Count);
        Assert.Equal("Goblet squat", strength.Sets[0].Exercise);
        Assert.Equal(25, strength.Sets[0].WeightLbs);
        Assert.Equal(2, strength.Sets[0].RepsInReserve);
        Assert.Equal(40, strength.Sets[1].Seconds);
        Assert.Equal("Felt good", strength.Notes);
        var watch = Assert.Single(workouts, w => w.Id == "watch-1");
        Assert.True(watch.IsDetected);
        Assert.Null(watch.ExternalId); // re-linked by the importer on the new phone
        Assert.Equal(90, watch.AvgHeartRate);

        var migraine = Assert.Single(await newMigraines.GetEntriesAsync());
        Assert.Equal("migraine-1", migraine.Id);
        Assert.Equal(new DateTime(2026, 11, 26, 20, 30, 0), migraine.EndTime);
        Assert.Equal(7, migraine.PeakSeverity);
        Assert.True(migraine.Aura && migraine.Nausea && migraine.TriptanTaken);
        Assert.Equal(new DateTime(2026, 11, 26, 14, 20, 0), migraine.TriptanTime);
        Assert.Equal("Partial", migraine.TriptanRelief);
        Assert.Equal(["Poor sleep", "Weather change"], migraine.TriggerList);

        Assert.Equal(36, Assert.Single(await newStore.GetMeasurementsAsync(From, To)).WaistInches);
        Assert.Equal(20, Assert.Single(await newStore.GetFitnessTestsAsync(From, To)).PushUps);
        Assert.Equal(3.1, Assert.Single(await newStore.GetWeatherAsync(From, To)).PressureMaxDrop6hHpa);

        var swaps = await newStore.GetPlanSwapsAsync(From, To);
        Assert.Equal(2, swaps.Count);
        Assert.Equal(WorkoutPlan.Run, WorkoutPlan.PlannedFor(new DateOnly(2026, 11, 25), swaps));
        Assert.Equal(WorkoutPlan.StrengthB, WorkoutPlan.PlannedFor(new DateOnly(2026, 11, 26), swaps));
        Assert.Equal("2026-11-26", swaps.Single(s => s.Date == "2026-11-25").SwappedWith);
    }

    [Fact]
    public async Task RestoringTwiceAddsNothing()
    {
        await FillOldPhoneAsync();
        var backup = ExportRestore.Parse(await ExportOldPhoneAsync());
        await ExportRestore.RestoreAsync(newStore, newMigraines, backup);

        var again = await ExportRestore.RestoreAsync(newStore, newMigraines, ExportRestore.Parse(await ExportOldPhoneAsync()));
        Assert.Equal(0, again.Added);
        Assert.Equal(backup.LoggedCount, again.AlreadyThere);
        Assert.Equal(2, (await newStore.GetFoodAsync(From, To)).Count);
        Assert.Equal(2, (await newStore.GetWorkoutsAsync(From, To)).Count);
    }

    [Fact]
    public async Task WhatTheNewPhoneAlreadyHasIsKept()
    {
        await FillOldPhoneAsync();
        var json = await ExportOldPhoneAsync();

        // Logged on the new phone before restoring: a check-in for the same day, and the watch
        // workout imported again with a new Health Connect id.
        await newStore.SaveCheckInAsync(new DailyCheckIn { Date = "2026-11-24", CaffeineCups = 5 });
        await newStore.SaveWorkoutAsync(new WorkoutSession
        {
            Date = new DateTime(2026, 11, 25, 15, 0, 31), SessionType = WorkoutPlan.StrengthB,
            Source = WorkoutSession.HealthConnectSource, ExternalId = "hc-new-phone", DurationMinutes = 17
        });

        var result = await ExportRestore.RestoreAsync(newStore, newMigraines, ExportRestore.Parse(json));
        Assert.Empty(result.Problems);
        Assert.Equal(5, (await newStore.GetCheckInAsync(new DateOnly(2026, 11, 24))).CaffeineCups);
        var strengthB = Assert.Single(await newStore.GetWorkoutsAsync(From, To), w => w.SessionType == WorkoutPlan.StrengthB);
        Assert.Equal("hc-new-phone", strengthB.ExternalId);
        Assert.Equal("Weights", strengthB.Notes); // the old notes are brought over
    }

    [Fact]
    public async Task RestoredWatchWorkoutIsLinkedNotDuplicatedByTheImporter()
    {
        await FillOldPhoneAsync();
        await ExportRestore.RestoreAsync(newStore, newMigraines, ExportRestore.Parse(await ExportOldPhoneAsync()));

        var created = await WorkoutImporter.ImportAsync(newStore,
        [
            new ExerciseSummary
            {
                Id = "hc-new-phone", Type = "strength_training", Title = "Weights",
                Start = new DateTime(2026, 11, 25, 15, 0, 31), Minutes = 17
            }
        ]);
        Assert.Equal(0, created);
        var strengthB = Assert.Single(await newStore.GetWorkoutsAsync(From, To), w => w.SessionType == WorkoutPlan.StrengthB);
        Assert.Equal("hc-new-phone", strengthB.ExternalId);
    }

    [Fact]
    public void ReadsOlderExportsWithoutIdsOrOunces()
    {
        const string json = """
            {
              "exportedAt": "2026-11-19T07:46:15.4978156Z",
              "from": "2026-11-17", "to": "2026-11-18",
              "days": [
                { "date": "2026-11-17", "plannedSession": "Strength A" },
                { "date": "2026-11-18", "plannedSession": "Strength B",
                  "checkIn": { "caffeineCups": 2, "lastCaffeine": "23:19", "waterGlasses": 3, "firstMeal": "08:23",
                               "alcoholDrinks": 0, "supplements": { "riboflavin": true, "bComplex": true, "coQ10": true, "magnesium": true },
                               "allSupplements": true, "mobilityDone": false },
                  "meals": [ { "time": "08:23", "text": "latte" }, { "time": "12:25", "text": "baked ziti", "proteinGrams": 24 } ] }
              ],
              "workouts": [ { "id": "w1", "start": "2026-11-17T11:59:06", "type": "Strength A", "source": "watch",
                              "watchExerciseType": "strength_training", "durationMinutes": 18, "notes": "Weights" } ]
            }
            """;
        var backup = ExportRestore.Parse(json);
        var checkIn = Assert.Single(backup.CheckIns);
        Assert.Equal(3, checkIn.WaterGlasses);
        Assert.Null(checkIn.WaterOunces);
        Assert.Equal(24, WaterLog.Ounces(checkIn));
        Assert.True(checkIn.AllSupplementsTaken);
        Assert.Equal(2, backup.Food.Count);
        Assert.Null(backup.Food[0].Quantity);
        Assert.Equal(24, backup.Food[1].ProteinGrams);
        Assert.Equal(new DateTime(2026, 11, 17, 11, 59, 6), Assert.Single(backup.Workouts).Date);
        Assert.Equal("1 check-in, 2 meals, 1 workout", backup.Describe());
    }

    [Fact]
    public void RejectsFilesThatArentExports()
    {
        Assert.Throws<FormatException>(() => ExportRestore.Parse("not json"));
        Assert.Throws<FormatException>(() => ExportRestore.Parse("""{"hello": 1}"""));
        Assert.True(ExportRestore.Parse("""{"days": []}""").IsEmpty);
    }
}
