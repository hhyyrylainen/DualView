namespace DualView.Client.Components.Uploads;

/// <summary>
///   A file the user has given to the page. The actual file stays in the browser, see Uploader.razor.js.
/// </summary>
/// <param name="Id">Identifies the file in the script</param>
/// <param name="Name">File name, browsers don't give the full path</param>
/// <param name="Size">Size in bytes</param>
/// <param name="LastModified">Milliseconds since the Unix epoch</param>
/// <param name="Url">Object URL of the file. Works until the file is released.</param>
public sealed record ChosenFile(long Id, string Name, long Size, long LastModified, string Url);
