using System.Globalization;
using DualView.Client.Models;
using DualView.Shared.Models.Enums;

namespace DualView.Client.Components.Uploads;

public enum UploadStatus
{
    Pending,
    Uploading,
    Done,
    Failed,
}

/// <summary>
///   A file in the upload list
/// </summary>
public sealed class UploadEntry
{
    /// <summary>
    ///   The server accepts requests of 50 MB, and the request also contains a bit of other data
    /// </summary>
    public const long MaxFileSize = 50 * 1024 * 1024 - 4096;

    public UploadEntry(ChosenFile file, MediaType type)
    {
        File = file;
        Item = MediaItem.FromLocalFile(file.Id, file.Name, type, file.Url);

        if (file.Size == 0)
        {
            SetFailed("File is empty");
        }
        else if (file.Size > MaxFileSize)
        {
            var size = (file.Size / (1024.0 * 1024.0)).ToString("F1", CultureInfo.CurrentCulture);
            SetFailed($"File is too large ({size} MB), the maximum is 50 MB");
        }
    }

    public ChosenFile File { get; }

    public MediaItem Item { get; }

    public UploadStatus Status { get; private set; }

    public string? Error { get; private set; }

    public long Id => File.Id;

    /// <summary>
    ///   Browsers don't tell the path of the file, so this is the closest thing to detect the same file with
    /// </summary>
    public (string Name, long Size, long LastModified) Identity => GetIdentity(File);

    /// <summary>
    ///   True if this can be uploaded, either for the first time or again after an error
    /// </summary>
    public bool CanUpload => Status is UploadStatus.Pending or UploadStatus.Failed && HasValidSize;

    /// <summary>
    ///   Short text to show. Only has the start of long errors, as those may have technical details after the message.
    /// </summary>
    public string StatusText => Status switch
    {
        UploadStatus.Uploading => "Uploading...",
        UploadStatus.Failed => $"Error: {Error?.Trim().Split('\n')[0].TrimEnd()}",
        _ => Status.ToString(),
    };

    private bool HasValidSize => File.Size is > 0 and <= MaxFileSize;

    public static (string Name, long Size, long LastModified) GetIdentity(ChosenFile file)
    {
        return (file.Name, file.Size, file.LastModified);
    }

    /// <summary>
    ///   Gets the format from the file name
    /// </summary>
    /// <returns>Null if the format isn't supported</returns>
    public static MediaType? GetMediaType(string fileName)
    {
        try
        {
            return MediaTypeExtensions.TypeFromExtension(Path.GetExtension(fileName).ToLowerInvariant());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public void SetStatus(UploadStatus status)
    {
        Status = status;
        Error = null;
    }

    public void SetFailed(string error)
    {
        Status = UploadStatus.Failed;
        Error = error;
    }
}
