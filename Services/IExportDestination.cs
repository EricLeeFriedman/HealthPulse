namespace HealthPulse.Services;

/// <summary>Where the export is written (a fixed file in the user's Google Drive on Android).</summary>
public interface IExportDestination
{
    bool HasDestination { get; }
    string? DestinationName { get; }
    Task<bool> ChooseDestinationAsync(string suggestedFileName);
    Task WriteAsync(string content);
    void Disconnect();

    /// <summary>Whether meal photos can be copied next to the export.</summary>
    bool CanUploadPhotos => false;

    /// <summary>Copies a meal photo into the export's photo folder (once per name). Returns its file id.</summary>
    Task<string> UploadPhotoAsync(string name, byte[] content, string mimeType) =>
        throw new NotSupportedException("This export destination can't store photos.");

    /// <summary>The export already at the destination (from another phone, say), or null when there is none.</summary>
    Task<string?> ReadExportAsync() => Task.FromResult<string?>(null);

    /// <summary>Downloads a file the app stored next to the export (a meal photo); null when it's gone.</summary>
    Task<byte[]?> DownloadAsync(string fileId) => Task.FromResult<byte[]?>(null);
}

public class UnsupportedExportDestination : IExportDestination
{
    public bool HasDestination => false;
    public string? DestinationName => null;
    public Task<bool> ChooseDestinationAsync(string suggestedFileName) => Task.FromResult(false);
    public void Disconnect() { }
    public Task WriteAsync(string content) =>
        throw new PlatformNotSupportedException("Export destinations are only available on Android.");
}
