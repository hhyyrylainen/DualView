namespace DualView.Client.Services;

public class ClipboardService
{
    private readonly ScriptModule module;
    private readonly IDialogService dialogs;

    public ClipboardService(ScriptLoader scripts, IDialogService dialogs)
    {
        this.dialogs = dialogs;
        module = scripts.Get("./js/clipboard.js");
    }

    /// <summary>
    ///   Copies text to the clipboard. Shows a message if it fails.
    /// </summary>
    public async Task<bool> CopyAsync(string text)
    {
        if (await module.InvokeVoidAsync("copyText", text))
            return true;

        dialogs.ShowNotice($"The browser didn't allow copying this text:\n{text}", "Failed to copy");
        return false;
    }
}
