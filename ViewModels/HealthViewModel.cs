using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HealthPulse.Models;
using HealthPulse.Services;

namespace HealthPulse.ViewModels;

public partial class HealthViewModel : ObservableObject
{
    public IHealthDataService HealthData;
    public IExportDestination Destination;
    public HealthExportService Exporter;
    public ErrorLog Errors;
    public ITrackerStore Trackers;
    public IMigraineService Migraines;
    public RemoteLog RemoteLog;

    public HealthViewModel(IHealthDataService healthData, IExportDestination destination,
        HealthExportService exporter, ErrorLog errors, ITrackerStore trackers, IMigraineService migraines,
        RemoteLog remoteLog)
    {
        HealthData = healthData;
        Destination = destination;
        Exporter = exporter;
        Errors = errors;
        Trackers = trackers;
        Migraines = migraines;
        RemoteLog = remoteLog;
        Exporter.StatusChanged += status => MainThread.BeginInvokeOnMainThread(() =>
        {
            ProgressText = status;
            if (status.Length == 0) RefreshExportStatus();
        });
    }

    /// <summary>How long the Health tab waits for Health Connect before showing an error.</summary>
    public static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(150);

    [ObservableProperty] public partial string ConnectionStatus { get; set; } = "";
    [ObservableProperty] public partial bool CanConnect { get; set; }
    [ObservableProperty] public partial string ExportStatus { get; set; } = "";
    [ObservableProperty] public partial string DriveText { get; set; } = "";
    [ObservableProperty] public partial bool IsSignedIn { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string ErrorText { get; set; } = "";
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial bool HasErrors { get; set; }
    [ObservableProperty] public partial ObservableCollection<DailyHealthSummary> Days { get; set; } = [];

    public bool IsSignedOut => !IsSignedIn;
    partial void OnIsSignedInChanged(bool value) => OnPropertyChanged(nameof(IsSignedOut));

    [ObservableProperty] public partial string GeminiStatus { get; set; } = "";
    [ObservableProperty] public partial string GeminiAddress { get; set; } = "";
    [ObservableProperty] public partial string GeminiKey { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeminiDisconnected))]
    public partial bool IsGeminiConnected { get; set; }
    public bool IsGeminiDisconnected => !IsGeminiConnected;

    void RefreshGemini()
    {
        IsGeminiConnected = RemoteLog.IsConnected;
        GeminiStatus = IsGeminiConnected
            ? RemoteLog.Status
            : "Log food, drinks, preventatives and Jublia by talking to Gemini. This phone isn't connected yet: enter your log server's address and the key you gave Gemini.";
    }

    [RelayCommand]
    Task ConnectGeminiAsync() => UiActions.RunAsync(Errors, "Connecting to the log server", async () =>
    {
        try
        {
            await RemoteLog.ConnectAsync(GeminiAddress, GeminiKey);
            GeminiKey = "";
        }
        finally
        {
            RefreshGemini();
        }
    });

    [RelayCommand]
    async Task CheckGeminiAsync()
    {
        GeminiStatus = "Checking…";
        var added = await RemoteLog.CollectAsync();
        RefreshGemini();
        if (RemoteLog.LastError == null)
            GeminiStatus = added == 0 ? "Connected. Nothing new." : $"Added {added} {(added == 1 ? "entry" : "entries")} to your log.";
    }

    [RelayCommand]
    async Task DisconnectGeminiAsync()
    {
        if (!await Shell.Current.DisplayAlertAsync("Disconnect Gemini logging?",
                "The app stops picking up entries. What's already in your log stays.", "Disconnect", "Cancel")) return;
        RemoteLog.Disconnect();
        RefreshGemini();
    }

    public async Task LoadAsync()
    {
        RefreshGemini();
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            RefreshExportStatus();
            await RefreshConnectionAsync();
            if (!CanConnect && HealthData.GetAvailability() == HealthDataAvailability.Available)
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                var days = await Timeouts.Limit(HealthData.GetDailySummariesAsync(today.AddDays(-13), today),
                    LoadTimeout, "Reading Health Connect");
                Days = new ObservableCollection<DailyHealthSummary>(days.OrderByDescending(d => d.Date));
            }
        }
        catch (Exception exception)
        {
            Errors.Record("Loading health data", exception);
            ConnectionStatus = $"Couldn't read Health Connect: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshErrors();
        }
    }

    /// <summary>The same policy the Play listing links to; Google Play wants it reachable from the app.</summary>
    const string PrivacyPolicyUrl = "https://github.com/EricLeeFriedman/HealthPulse/blob/main/docs/privacy.md";

    [RelayCommand]
    Task OpenPrivacyPolicyAsync() => RunAsync("Opening the privacy policy",
        () => Browser.Default.OpenAsync(new Uri(PrivacyPolicyUrl), BrowserLaunchMode.SystemPreferred));

    async Task RefreshConnectionAsync()
    {
        switch (HealthData.GetAvailability())
        {
            case HealthDataAvailability.NotSupported:
                ConnectionStatus = "Health Connect isn't available on this device.";
                CanConnect = false;
                return;
            case HealthDataAvailability.NeedsInstallOrUpdate:
                ConnectionStatus = "Health Connect needs to be installed or updated from the Play Store.";
                CanConnect = false;
                return;
        }

        var granted = await HealthData.HasPermissionsAsync();
        CanConnect = !granted;
        ConnectionStatus = granted
            ? "Connected. Pixel Watch data arrives once the Fitbit app syncs it to Health Connect."
            : "Not connected yet. Tap Connect and allow all the data types, including \"access data in the background\" for the nightly export.";
    }

    void RefreshExportStatus()
    {
        IsSignedIn = Destination.HasDestination;
        DriveText = IsSignedIn
            ? $"Exports to {Destination.DestinationName}"
            : $"Sign in with Google to export to {DriveExportDestination.DrivePath}.";
        var last = Exporter.LastExportUtc;
        var warning = Exporter.LastError == null && Exporter.LastWarning is { } w ? $" Some data was missing: {w}" : "";
        var next = NightlySchedule.NextRun(DateTime.Now, NightlySchedule.ExportTime);
        ExportStatus = (Exporter.LastError is { } error
                ? $"Last export failed: {error}"
                : last.HasValue ? $"Last exported {last.Value.ToLocalTime():ddd MMM d, h:mm tt}.{warning}" : "Not exported yet.")
            + $" Next nightly export: {next:ddd h:mm tt}. It also updates when you open the app and after each migraine change.";
    }

    void RefreshErrors()
    {
        var entries = Errors.Recent(DateTime.Now);
        HasErrors = entries.Count > 0;
        ErrorText = string.Join("\n\n", entries.Take(3));
    }

    async Task RunAsync(string what, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // User backed out of a system screen.
        }
        catch (Exception exception)
        {
            Errors.Record(what, exception);
            await Shell.Current.DisplayAlertAsync($"{what} failed", exception.Message, "OK");
        }
        finally
        {
            RefreshExportStatus();
            RefreshErrors();
        }
    }

    [RelayCommand]
    Task ConnectAsync() => RunAsync("Connecting Health Connect", async () =>
    {
        await HealthData.RequestPermissionsAsync();
        await LoadAsync();
        _ = Exporter.ExportIfDueAsync(force: true);
    });

    [RelayCommand]
    Task SignInAsync() => RunAsync("Google sign-in", async () =>
    {
        IsBusy = true;
        try
        {
            if (await Destination.ChooseDestinationAsync(HealthExportService.FileName))
            {
                // On a new phone the Drive export still holds the old phone's history: offer it
                // before the first export from this phone replaces the file.
                await OfferDriveRestoreAsync();
                var error = await Exporter.ExportNowAsync();
                if (error != null)
                    await Shell.Current.DisplayAlertAsync("Export failed", error, "OK");
            }
        }
        finally
        {
            IsBusy = false;
        }
    });

    [RelayCommand]
    Task SignOutAsync() => RunAsync("Signing out", () =>
    {
        Destination.Disconnect();
        return Task.CompletedTask;
    });

    [RelayCommand]
    Task ExportNowAsync() => RunAsync("Export", async () =>
    {
        IsBusy = true;
        try
        {
            var error = await Exporter.ExportNowAsync();
            if (error != null)
                await Shell.Current.DisplayAlertAsync("Export failed", error, "OK");
            else if (Exporter.LastWarning is { } warning)
                await Shell.Current.DisplayAlertAsync("Exported, with gaps", warning, "OK");
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }
    });

    [RelayCommand]
    Task ShareExportAsync() => RunAsync("Sharing export", async () =>
    {
        var json = await Exporter.BuildJsonAsync(DateOnly.FromDateTime(DateTime.Today));
        var path = Path.Combine(FileSystem.CacheDirectory, HealthExportService.FileName);
        await File.WriteAllTextAsync(path, json);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = "Health Pulse export",
            File = new ShareFile(path)
        });
    });

    /// <summary>Restores from the Drive export (when signed in) or from a file the person picks.</summary>
    [RelayCommand]
    Task RestoreAsync() => RunAsync("Restore", async () =>
    {
        const string fromDrive = "My Drive export";
        const string fromFile = "Pick a file…";
        var source = fromFile;
        if (IsSignedIn)
        {
            var choice = await Shell.Current.DisplayActionSheetAsync("Restore history from", "Cancel", null, fromDrive, fromFile);
            if (choice is not (fromDrive or fromFile)) return;
            source = choice;
        }

        string? json;
        string name;
        if (source == fromDrive)
        {
            IsBusy = true;
            try { json = await Destination.ReadExportAsync(); }
            finally { IsBusy = false; }
            name = "your Drive export";
            if (json == null)
            {
                await Shell.Current.DisplayAlertAsync("No export found",
                    $"There's no {DriveExportDestination.DrivePath} in this Google account.", "OK");
                return;
            }
        }
        else
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Pick a Health Pulse export (.json)" });
            if (file == null) return;
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            json = await reader.ReadToEndAsync();
            name = file.FileName;
        }
        await ConfirmAndRestoreAsync(json, name);
    });

    async Task OfferDriveRestoreAsync()
    {
        try
        {
            var json = await Destination.ReadExportAsync();
            if (json == null) return;
            if (await ExportRestore.HasLoggedDataAsync(Trackers, Migraines, DateOnly.FromDateTime(DateTime.Today))) return;
            await ConfirmAndRestoreAsync(json, "your Drive export",
                declineNote: "\n\nIf you skip it, this phone's first export replaces that file. Drive keeps earlier versions for 30 days.");
        }
        catch (FormatException)
        {
            // Not an export this version can read; the sign-in goes on as before.
        }
    }

    async Task ConfirmAndRestoreAsync(string json, string name, string declineNote = "")
    {
        var backup = ExportRestore.Parse(json);
        if (backup.IsEmpty)
        {
            if (!string.IsNullOrEmpty(declineNote)) return;
            await Shell.Current.DisplayAlertAsync("Nothing to restore", $"{name} has no check-ins, meals, workouts or migraines.", "OK");
            return;
        }
        var when = backup.ExportedAtUtc is { } at ? $" from {at.ToLocalTime():ddd MMM d, h:mm tt}" : "";
        var range = backup.From is { } from && backup.To is { } to ? $" ({from:MMM d} to {to:MMM d})" : "";
        if (!await Shell.Current.DisplayAlertAsync("Restore your history?",
                $"{char.ToUpper(name[0])}{name[1..]}{when} has {backup.Describe()}{range}. Add them to this phone? "
                + "Anything already on this phone stays as it is. Sleep, steps and heart rate come from Health Connect, "
                + "and progress photos stay on the old phone." + declineNote,
                "Restore", "Skip"))
            return;

        IsBusy = true;
        ProgressText = "Restoring…";
        RestoreResult result;
        try
        {
            result = await ExportRestore.RestoreAsync(Trackers, Migraines, backup,
                Destination.HasDestination ? FetchMealPhotoAsync : null);
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }
        foreach (var problem in result.Problems)
            Errors.Record("Restore", new InvalidOperationException(problem));
        await Shell.Current.DisplayAlertAsync("Restored", result.Summary(), "OK");
    }

    async Task<string?> FetchMealPhotoAsync(FoodEntry entry)
    {
        var bytes = await Destination.DownloadAsync(entry.PhotoDriveId!);
        if (bytes == null || bytes.Length == 0) return null;
        Directory.CreateDirectory(TodayViewModel.MealPhotoFolder);
        var extension = Path.GetExtension(entry.PhotoName ?? "");
        var path = Path.Combine(TodayViewModel.MealPhotoFolder,
            $"{Guid.NewGuid():N}{(string.IsNullOrEmpty(extension) ? ".jpg" : extension.ToLowerInvariant())}");
        await File.WriteAllBytesAsync(path, bytes);
        return path;
    }

    [RelayCommand]
    void ClearErrors()
    {
        Errors.Clear();
        RefreshErrors();
    }
}
