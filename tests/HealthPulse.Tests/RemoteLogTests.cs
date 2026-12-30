using System.Net;
using System.Text;
using System.Text.Json;
using HealthPulse.Models;
using HealthPulse.Services;

namespace HealthPulse.Tests;

/// <summary>The log server's two app endpoints, in memory.</summary>
sealed class FakeLogServer : HttpMessageHandler
{
    public const string Key = "abcd-efgh-jkmn-pqrs";
    public List<object> Waiting = [];
    public List<string> Removed = [];
    public bool Offline;
    public bool RemoveFails;
    public string? Body;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Offline) throw new HttpRequestException("No connection");
        Assert.Equal("https://log.example.dev", request.RequestUri!.GetLeftPart(UriPartial.Authority));
        if (request.Headers.Authorization?.Parameter != Key) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (request.RequestUri.AbsolutePath == "/entries")
        {
            Assert.Contains("jublia", request.RequestUri.Query);
            return Json(Body ?? JsonSerializer.Serialize(new { entries = Waiting }));
        }
        Assert.Equal("/entries/collected", request.RequestUri.AbsolutePath);
        if (RemoveFails) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        Removed.AddRange(sent.RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!));
        Waiting.Clear();
        return Json("{}");
    }

    static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

public sealed class RemoteLogTests : IAsyncLifetime
{
    static readonly DateOnly Day = new(2026, 12, 25);
    readonly string path = Path.Combine(Path.GetTempPath(), $"remote-{Guid.NewGuid():N}.db3");
    readonly string errorPath = Path.Combine(Path.GetTempPath(), $"remote-{Guid.NewGuid():N}.log");
    readonly FakeLogServer server = new();
    readonly InMemorySettingsStore settings = new();
    LocalTrackerStore store = null!;
    ErrorLog errors = null!;
    RemoteLog log = null!;
    int addedEvents;

    public Task InitializeAsync()
    {
        store = new LocalTrackerStore(path);
        errors = new ErrorLog(errorPath);
        log = new RemoteLog(new HttpClient(server), store, settings, errors) { Zone = TimeZoneInfo.Utc };
        log.Added += () => addedEvents++;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await store.Database.CloseAsync();
        File.Delete(path);
        File.Delete(errorPath);
    }

    static object Entry(string id, string kind, int amount = 1, string? text = null, string? time = null, string? date = null) =>
        new { id, kind, text, amount, date, time, loggedAt = "2026-12-25T18:30:00.000Z" };

    Task<int> ConnectAsync() => log.ConnectAsync("log.example.dev/mcp", $" {FakeLogServer.Key} ");

    [Fact]
    public async Task Entries_AreAddedToWhatTheDayAlreadyHas()
    {
        await store.SaveCheckInAsync(new DailyCheckIn
        {
            Date = "2026-12-25", CaffeineCups = 1, LastCaffeineTime = new TimeSpan(9, 0, 0), WaterOunces = 40, WaterGlasses = 5,
            Stress = 2, MagnesiumMorning = true,
        });
        server.Waiting =
        [
            Entry("a", "food", 2, "egg", "08:05"), Entry("b", "caffeine", text: "americano", time: "06:30"), Entry("c", "water", 16),
            Entry("d", "water", 8, date: "2026-12-24"),
        ];

        Assert.Equal(4, await ConnectAsync());

        var day = await store.GetCheckInAsync(Day);
        Assert.Equal(2, day.CaffeineCups);
        Assert.Equal(new TimeSpan(9, 0, 0), day.LastCaffeineTime);
        Assert.Equal(56, day.WaterOunces);
        Assert.Equal(7, day.WaterGlasses);
        Assert.Equal(new TimeSpan(8, 5, 0), day.FirstMealTime);
        Assert.Equal(2, day.Stress);
        Assert.True(day.MagnesiumMorning);
        Assert.Equal(8, (await store.GetCheckInAsync(Day.AddDays(-1))).WaterOunces);
        var foods = await store.GetFoodAsync(Day, Day);
        Assert.Equal("☕ americano", foods[0].Display);
        Assert.Equal(new DateTime(2026, 12, 25, 6, 30, 0), foods[0].Time);
        var egg = Assert.Single(foods, f => !f.IsDrink);
        Assert.Equal(("egg", 2, new DateTime(2026, 12, 25, 8, 5, 0)), (egg.Text, egg.Count, egg.Time));
        Assert.Equal(["a", "b", "c", "d"], server.Removed);
        Assert.Equal(1, addedEvents);
        Assert.StartsWith("Connected. Last entry", log.Status);
    }

    [Fact]
    public async Task EntryPickedUpADayLate_LandsOnItsOwnDay()
    {
        // What the first voice test sent: 1 drink, no name, for 9 AM.
        server.Waiting = [Entry("a", "caffeine", time: "09:00")];
        await ConnectAsync();
        var day = await store.GetCheckInAsync(Day);
        Assert.Equal((1, new TimeSpan(9, 0, 0)), (day.CaffeineCups, day.LastCaffeineTime!.Value));
        Assert.Null(day.FirstMealTime);
        Assert.Equal(FoodLog.UnnamedDrink, Assert.Single(await store.GetFoodAsync(Day, Day)).Text);
    }

    [Fact]
    public async Task SavingAScreenOpenedBeforeTheEntriesCame_KeepsBoth()
    {
        var loaded = await store.GetCheckInAsync(Day);
        server.Waiting = [Entry("a", "caffeine", time: "09:00"), Entry("b", "water", 16), Entry("c", "food", text: "egg", time: "08:00")];
        await ConnectAsync();

        var edited = loaded.Copy();
        edited.MagnesiumMorning = true;
        WaterLog.Set(edited, 8);
        await store.SaveCheckInAsync(edited, loaded);

        var day = await store.GetCheckInAsync(Day);
        Assert.True(day.MagnesiumMorning);
        Assert.Equal(1, day.CaffeineCups);
        Assert.Equal(new TimeSpan(9, 0, 0), day.LastCaffeineTime);
        Assert.Equal(24, day.WaterOunces);
        Assert.Equal(new TimeSpan(8, 0, 0), day.FirstMealTime);

        // Saving again from what is now on screen adds nothing twice, and lowering a count works.
        var again = day.Copy();
        again.CaffeineCups = 0;
        await store.SaveCheckInAsync(again, day);
        day = await store.GetCheckInAsync(Day);
        Assert.Equal((0, 24), (day.CaffeineCups, day.WaterOunces!.Value));
    }

    [Fact]
    public async Task DrinksPreventativesAndJublia_GoWhereTheyBelong()
    {
        server.Waiting =
        [
            Entry("a", "alcohol", 2, "beer"), Entry("b", "caffeine_alcohol", text: "espresso martini"), Entry("c", "drink", text: "decaf"),
            Entry("d", "preventatives", 4, "riboflavin,b_complex,coq10,magnesium"), Entry("e", "jublia"),
            Entry("f", "preventatives", 1, "coq10", date: "2026-12-24"),
        ];
        Assert.Equal(6, await ConnectAsync());

        var day = await store.GetCheckInAsync(Day);
        Assert.Equal((3, 1), (day.AlcoholDrinks, day.CaffeineCups));
        // Said at 18:30, so the evening doses.
        Assert.True(day.Riboflavin && day.BComplex && day.CoQ10Evening && day.MagnesiumEvening);
        Assert.False(day.CoQ10Morning || day.MagnesiumMorning || day.MagnesiumAfternoon);
        Assert.True(day.Jublia);
        Assert.Null(day.FirstMealTime);
        var foods = (await store.GetFoodAsync(Day, Day)).Select(f => f.Display).ToHashSet();
        Assert.True(foods.SetEquals(["🍷 2 × beer", "🍷 espresso martini", "🥤 decaf"]), string.Join("; ", foods));
        var before = await store.GetCheckInAsync(Day.AddDays(-1));
        // Said about an earlier day as a whole, so every dose.
        Assert.True(before.CoQ10);
        Assert.False(before.MagnesiumMorning || before.MagnesiumAfternoon || before.MagnesiumEvening);
    }

    [Theory]
    [InlineData(8, true, false, true, false, false)]
    [InlineData(14, true, false, false, true, false)]
    [InlineData(21, false, true, false, false, true)]
    public async Task Preventatives_TickTheDoseForTheTimeOfDay(int hour, bool coQ10Morning, bool coQ10Evening,
        bool magnesiumMorning, bool magnesiumAfternoon, bool magnesiumEvening)
    {
        var entry = new RemoteEntry { Id = "a", Kind = RemoteEntry.Preventatives, Text = "coq10,magnesium", Amount = 2 };
        Assert.True(await store.AddRemoteEntryAsync(entry, Day.ToDateTime(new TimeOnly(hour, 0))));
        var day = await store.GetCheckInAsync(Day);
        Assert.Equal((coQ10Morning, coQ10Evening), (day.CoQ10Morning, day.CoQ10Evening));
        Assert.Equal((magnesiumMorning, magnesiumAfternoon, magnesiumEvening),
            (day.MagnesiumMorning, day.MagnesiumAfternoon, day.MagnesiumEvening));
    }

    [Fact]
    public async Task KindFromANewerServer_StaysThereForAnAppThatKnowsIt()
    {
        server.Waiting = [Entry("a", "workout"), Entry("b", "water", 8)];
        Assert.Equal(1, await ConnectAsync());
        Assert.Equal(["b"], server.Removed);
        Assert.Empty(errors.Entries);
    }

    [Fact]
    public void Merge_KeepsTicksFromBothSides()
    {
        var loaded = new DailyCheckIn { Date = "2026-12-25", MagnesiumMorning = true, AlcoholDrinks = 1 };
        var latest = loaded.Copy();
        latest.Jublia = latest.CoQ10Morning = true;
        latest.AlcoholDrinks = 2;
        var edited = loaded.Copy();
        edited.MagnesiumMorning = false;
        edited.Riboflavin = true;
        TrackerRules.MergeAdded(edited, loaded, latest);
        Assert.True(edited.Jublia && edited.CoQ10Morning && edited.Riboflavin);
        Assert.False(edited.MagnesiumMorning);
        Assert.Equal(2, edited.AlcoholDrinks);
    }

    [Fact]
    public void RemovingADrink_TakesItsCaffeineAlong()
    {
        TimeSpan? nine = new TimeSpan(9, 0, 0);
        Assert.Equal((1, nine), FoodLog.ChangeCaffeine(2, nine, -1));
        Assert.Equal((0, (TimeSpan?)null), FoodLog.ChangeCaffeine(1, nine, -1));
        Assert.Equal((2, nine), FoodLog.ChangeCaffeine(1, nine, 1));
        Assert.Empty(FrequentFoods.Build([new FoodEntry { Text = "americano", CaffeineCups = 1 }]));
    }

    [Fact]
    public async Task EntryTheServerCouldntRemove_IsNotAddedAgain()
    {
        await ConnectAsync();
        server.Waiting = [Entry("a", "water", 16), Entry("b", "food", text: "toast")];
        server.RemoveFails = true;
        Assert.Equal(2, await log.CollectAsync());
        Assert.Contains("500", log.LastError);

        // Deleting the food in the app must stick even though the server still has it.
        await store.DeleteFoodAsync("b");
        server.RemoveFails = false;
        Assert.Equal(0, await log.CollectAsync());

        Assert.Equal(16, (await store.GetCheckInAsync(Day)).WaterOunces);
        Assert.Empty(await store.GetFoodAsync(Day, Day));
        Assert.Equal(["a", "b"], server.Removed);
        Assert.Null(log.LastError);
        Assert.Equal(1, addedEvents);
    }

    [Fact]
    public async Task UnusableEntry_IsNotedAndDoesntBlockTheRest()
    {
        server.Waiting = [Entry("a", "food", 100, "eggs"), Entry("b", "food", text: " "), Entry("c", "caffeine", 20), Entry("d", "caffeine", 5)];
        Assert.Equal(2, await ConnectAsync());
        Assert.Equal(20, (await store.GetCheckInAsync(Day)).CaffeineCups);
        Assert.Equal(2, errors.Entries.Count);
        Assert.Equal(4, server.Removed.Count);
    }

    [Fact]
    public async Task Offline_KeepsEntriesForNextTime()
    {
        await ConnectAsync();
        server.Waiting = [Entry("a", "water", 8)];
        server.Offline = true;
        Assert.Equal(0, await log.CollectAsync());
        Assert.Contains("Couldn't reach", log.Status);
        Assert.Empty(errors.Entries);
        server.Offline = false;
        Assert.Equal(1, await log.CollectAsync());
    }

    [Fact]
    public async Task Connect_SavesOnlyDetailsThatWork()
    {
        var wrong = await Assert.ThrowsAsync<HttpRequestException>(() => log.ConnectAsync("log.example.dev", "wrong"));
        Assert.Contains("key", wrong.Message);
        server.Body = "<html>";
        await Assert.ThrowsAsync<HttpRequestException>(ConnectAsync);
        await Assert.ThrowsAsync<ArgumentException>(() => log.ConnectAsync("log.example.dev", " "));
        await Assert.ThrowsAsync<ArgumentException>(() => log.ConnectAsync("log.example.dev", "ab–cd"));
        Assert.False(log.IsConnected);
        Assert.Equal(0, await log.CollectAsync());

        server.Body = null;
        await ConnectAsync();
        Assert.True(log.IsConnected);
        log.Disconnect();
        Assert.False(log.IsConnected);
    }

    [Fact]
    public async Task Notice_ShowsWhenEntriesCantArrive()
    {
        var changes = 0;
        log.StateChanged += () => changes++;
        Assert.Contains("isn't connected", log.Notice);
        log.HideNotice();
        Assert.Null(log.Notice);

        await ConnectAsync();
        Assert.Null(log.Notice);
        server.Offline = true;
        await log.CollectAsync();
        Assert.Contains("Couldn't reach", log.Notice);
        // Hiding the setup notice doesn't silence a connection that stops working.
        log.HideNotice();
        Assert.NotNull(log.Notice);
        server.Offline = false;
        await log.CollectAsync();
        Assert.Null(log.Notice);
        log.Disconnect();
        Assert.Null(log.Notice);
        Assert.Equal(6, changes);
    }

    [Theory]
    [InlineData("healthpulse-log.eric.workers.dev", "https://healthpulse-log.eric.workers.dev")]
    [InlineData(" https://healthpulse-log.eric.workers.dev/mcp ", "https://healthpulse-log.eric.workers.dev")]
    public void Address_IsTidied(string typed, string expected) => Assert.Equal(expected, RemoteLog.ParseAddress(typed));

    [Theory]
    [InlineData("")]
    [InlineData("http://healthpulse-log.eric.workers.dev")]
    [InlineData("nonsense")]
    public void Address_MustBeHttps(string typed) => Assert.Throws<ArgumentException>(() => RemoteLog.ParseAddress(typed));

    [Theory]
    // Logged at 18:30 UTC, which is 13:30 in the zone below.
    [InlineData("2026-12-25T18:30:45Z", null, null, "2026-12-25 13:30")]
    [InlineData("2026-12-25T18:30:00Z", "08:00", null, "2026-12-25 08:00")]
    [InlineData("2026-12-25T18:30:00Z", "14:00", null, "2026-12-25 14:00")]
    [InlineData("2026-12-25T18:30:00Z", "19:00", "2026-12-24", "2026-12-24 19:00")]
    [InlineData("2026-12-25T18:30:00Z", "09:00", "2027-12-25", "2026-12-25 09:00")]
    // 11:30 PM in the zone, already tomorrow in UTC.
    [InlineData("2026-12-26T04:30:00Z", null, null, "2026-12-25 23:30")]
    // Half past midnight: "at 9 PM" was last night, "at midnight" was today.
    [InlineData("2026-12-26T05:30:00Z", "21:00", null, "2026-12-25 21:00")]
    [InlineData("2026-12-26T05:30:00Z", "00:00", null, "2026-12-26 00:00")]
    public void LocalTime_UsesThePhonesDay(string loggedAt, string? time, string? date, string expected)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), "test", "test");
        var entry = new RemoteEntry { LoggedAt = DateTimeOffset.Parse(loggedAt), Time = time, Date = date };
        Assert.Equal(expected, entry.LocalTime(zone).ToString("yyyy-MM-dd HH:mm"));
    }
}
