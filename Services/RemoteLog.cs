using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HealthPulse.Models;

namespace HealthPulse.Services;

/// <summary>Something logged by voice through Gemini, waiting on the log server.</summary>
public class RemoteEntry
{
    public const string Food = "food";
    public const string Water = "water";
    /// <summary>Drinks, by what's in them.</summary>
    public const string Caffeine = "caffeine";
    public const string Alcohol = "alcohol";
    public const string CaffeineAlcohol = "caffeine_alcohol";
    public const string Drink = "drink";
    /// <summary>The migraine supplements; Text lists which, separated by commas.</summary>
    public const string Preventatives = "preventatives";
    public const string Jublia = "jublia";

    /// <summary>Everything this version can add. The server keeps any other kind until the app is updated.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
        [Food, Water, Caffeine, Alcohol, CaffeineAlcohol, Drink, Preventatives, Jublia];

    public string Id { get; set; } = "";
    /// <summary>One of the constants above.</summary>
    public string Kind { get; set; } = "";
    /// <summary>What it was; for food, drinks and preventatives.</summary>
    public string? Text { get; set; }
    /// <summary>How many of the food or drink, or ounces of water.</summary>
    public int Amount { get; set; } = 1;
    /// <summary>Local date yyyy-MM-dd and time HH:mm, when they were said.</summary>
    public string? Date { get; set; }
    public string? Time { get; set; }
    public DateTimeOffset LoggedAt { get; set; }

    /// <summary>
    /// The phone's local time the entry is for: what was said, filled in from when it was logged.
    /// Just after midnight a late time without a date means the evening before.
    /// </summary>
    public DateTime LocalTime(TimeZoneInfo zone)
    {
        var logged = TimeZoneInfo.ConvertTime(LoggedAt, zone).DateTime;
        logged = new DateTime(logged.Year, logged.Month, logged.Day, logged.Hour, logged.Minute, 0);
        TimeSpan? time = TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToTimeSpan() : null;
        if (DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            // A day that hasn't come yet is a misheard date; keep the entry where it will be seen.
            var day = date.ToDateTime(TimeOnly.MinValue);
            return (day > logged.Date ? logged.Date : day) + (time ?? logged.TimeOfDay);
        }
        if (time == null) return logged;
        var saidLastNight = logged.Hour < 4 && time.Value - logged.TimeOfDay > TimeSpan.FromHours(6);
        return (saidLastNight ? logged.Date.AddDays(-1) : logged.Date) + time.Value;
    }

    /// <summary>It's for a day before the one it was said on, with no time of day given.</summary>
    public bool IsForWholeEarlierDay(TimeZoneInfo zone) =>
        string.IsNullOrEmpty(Time) && LocalTime(zone).Date < TimeZoneInfo.ConvertTime(LoggedAt, zone).Date;
}

/// <summary>
/// Collects entries logged through Gemini from the log server (see server/README.md) into the daily log.
/// Each entry is added exactly once, and leaves the server once it's saved here.
/// </summary>
public class RemoteLog(HttpClient http, ITrackerStore store, ISettingsStore settings, ErrorLog errors)
{
    const string AddressKey = "remote_log_address";
    const string SecretKey = "remote_log_key";
    const string CollectedKey = "remote_log_last_collected";
    const string HiddenKey = "remote_log_notice_hidden";

    readonly SemaphoreSlim gate = new(1, 1);

    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    /// <summary>Raised, on any thread, after entries were added to the store.</summary>
    public event Action? Added;

    /// <summary>Raised, on any thread, when <see cref="Notice"/> may have changed.</summary>
    public event Action? StateChanged;

    /// <summary>What the Today screen should say when Gemini's entries can't get here, or null when all is well.</summary>
    public string? Notice =>
        IsConnected
            ? LastError is { } error ? $"Gemini entries aren't coming in. {error}" : null
            : settings.GetString(HiddenKey) == null
                ? "This phone isn't connected to your log server, so what you log by talking to Gemini won't show up here."
                : null;

    /// <summary>For someone who doesn't use Gemini logging. Connecting brings notices back.</summary>
    public void HideNotice()
    {
        settings.SetString(HiddenKey, "1");
        StateChanged?.Invoke();
    }

    public string? Address => settings.GetString(AddressKey);
    public bool IsConnected => Address != null && settings.GetString(SecretKey) != null;

    /// <summary>Why the last check failed, or null.</summary>
    public string? LastError { get; private set; }

    public string Status
    {
        get
        {
            if (!IsConnected) return "Not connected.";
            if (LastError != null) return LastError;
            return DateTime.TryParse(settings.GetString(CollectedKey), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? $"Connected. Last entry picked up {at.ToLocalTime():ddd MMM d, h:mm tt}."
                : "Connected. Nothing logged through Gemini yet.";
        }
    }

    /// <summary>The server's base address from what was typed or pasted, which may be Gemini's /mcp address.</summary>
    public static string ParseAddress(string? text)
    {
        var typed = (text ?? "").Trim();
        if (!typed.Contains("://")) typed = "https://" + typed;
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Contains('.'))
            throw new ArgumentException("Enter the server's https address, e.g. healthpulse-log.yourname.workers.dev.");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Checks the address and key, saves them if they work, and picks up anything waiting.</summary>
    public async Task<int> ConnectAsync(string? address, string? key)
    {
        var parsed = ParseAddress(address);
        key = (key ?? "").Trim();
        if (key.Length == 0) throw new ArgumentException("Enter your key.");
        // The key goes in a header, which only takes plain characters.
        if (key.Any(c => c is <= ' ' or > '~')) throw new ArgumentException("The key can't have spaces or special characters.");
        await FetchAsync(parsed, key);
        settings.SetString(AddressKey, parsed);
        settings.SetString(SecretKey, key);
        settings.SetString(HiddenKey, null);
        return await CollectAsync();
    }

    public void Disconnect()
    {
        settings.SetString(AddressKey, null);
        settings.SetString(SecretKey, null);
        settings.SetString(CollectedKey, null);
        LastError = null;
        // They chose this, so there is nothing to warn about.
        HideNotice();
    }

    /// <summary>Picks up waiting entries and returns how many were added. Never throws: problems go to <see cref="LastError"/>.</summary>
    public async Task<int> CollectAsync()
    {
        await gate.WaitAsync();
        var added = 0;
        try
        {
            if (Address is not { } address || settings.GetString(SecretKey) is not { } key) return 0;
            var entries = await FetchAsync(address, key);
            var done = new List<string>();
            foreach (var entry in entries.Where(e => RemoteEntry.Kinds.Contains(e.Kind)))
            {
                try
                {
                    if (await store.AddRemoteEntryAsync(entry, entry.LocalTime(Zone), entry.IsForWholeEarlierDay(Zone))) added++;
                }
                catch (ArgumentException exception)
                {
                    // It would fail the same way every time, so note it (with its text) and move on.
                    errors.Record("Gemini entry", new InvalidOperationException(
                        $"Couldn't add {entry.Kind} \"{entry.Text}\" ({entry.Amount}): {exception.Message}"));
                }
                done.Add(entry.Id);
            }
            if (added > 0) settings.SetString(CollectedKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            // If this fails the entries come back next time, and the store skips the ones it already has.
            if (done.Count > 0) await SendAsync(HttpMethod.Post, address, "/entries/collected", key, JsonContent.Create(new { ids = done }));
            LastError = null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            // Offline or a slow server is ordinary; the entries keep until next time.
            LastError = exception is HttpRequestException { StatusCode: not null }
                ? exception.Message : "Couldn't reach the server. It will try again next time you open the app.";
        }
        catch (Exception exception)
        {
            LastError = $"Couldn't pick up entries: {exception.Message}";
            errors.Record("Gemini log", exception);
        }
        finally
        {
            gate.Release();
        }
        if (added > 0) Added?.Invoke();
        StateChanged?.Invoke();
        return added;
    }

    async Task<List<RemoteEntry>> FetchAsync(string address, string key)
    {
        using var response = await SendAsync(HttpMethod.Get, address, "/entries?kinds=" + string.Join(",", RemoteEntry.Kinds), key);
        try
        {
            return (await response.Content.ReadFromJsonAsync<EntryList>())?.Entries ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            throw new HttpRequestException("That address isn't a HealthPulse log server.", null, response.StatusCode);
        }
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, string path, string key, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, address + path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request);
        }
        catch (OperationCanceledException exception)
        {
            throw new HttpRequestException("The server took too long to answer.", exception);
        }
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException(status switch
        {
            HttpStatusCode.Unauthorized => "The server didn't accept the key.",
            HttpStatusCode.NotFound => "That address isn't a HealthPulse log server.",
            HttpStatusCode.ServiceUnavailable => "The server doesn't have its key yet.",
            _ => $"The server answered with an error ({(int)status})."
        }, null, status);
    }

    class EntryList
    {
        public List<RemoteEntry> Entries { get; set; } = [];
    }
}
