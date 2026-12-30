using System.Diagnostics.CodeAnalysis;
using System.Net;
using DualView.Client.Components.Dialogs;
using Microsoft.AspNetCore.Components;

namespace DualView.Client.Services;

public class DialogService : IDialogService
{
    private readonly ILogger<DialogService> logger;
    private readonly List<DialogReference> openDialogs = new();

    private DialogReference? errorDialog;
    private string? errorTitle;
    private int errorCount;

    public DialogService(ILogger<DialogService> logger)
    {
        this.logger = logger;
    }

    public event Action? OnChanged;

    /// <summary>
    ///   The currently open dialogs, the last one is on top
    /// </summary>
    public IReadOnlyList<DialogReference> OpenDialogs => openDialogs;

    public void ShowError(string title, Exception exception)
    {
        // The login screen is already shown for these
        if (exception is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized })
            return;

        logger.LogError(exception, "Showing error: {Title}", title);

        var parameters = new Dictionary<string, object?> { [nameof(ErrorDialog.Exception)] = exception };

        if (errorDialog is { IsClosed: false })
        {
            errorCount = errorTitle == title ? errorCount + 1 : 1;
            errorTitle = title;
            errorDialog.Title = errorCount > 1 ? $"{title} ({errorCount})" : title;
            errorDialog.UpdateParameters(parameters);
            return;
        }

        errorTitle = title;
        errorCount = 1;
        errorDialog = Show<ErrorDialog>(title, parameters);
    }

    public void ShowNotice(string message, string title = "Information")
    {
        Show<NoticeDialog>(title, new Dictionary<string, object?> { [nameof(NoticeDialog.Message)] = message });
    }

    public async Task<bool?> ShowConfirmation(string title, string question, bool allowCancel = false)
    {
        var result = await Show<ConfirmationDialog>(title, new Dictionary<string, object?>
        {
            [nameof(ConfirmationDialog.Question)] = question,
            [nameof(ConfirmationDialog.AllowCancel)] = allowCancel,
        }).Result;

        return result as bool?;
    }

    public async Task<string?> ShowTextInput(string title, string explanation, string? initialValue,
        Func<string, Task<string?>> onAccept, string? placeholder = null)
    {
        return await Show<TextInputDialog>(title, new Dictionary<string, object?>
        {
            [nameof(TextInputDialog.Explanation)] = explanation,
            [nameof(TextInputDialog.InitialValue)] = initialValue,
            [nameof(TextInputDialog.OnAccept)] = onAccept,
            [nameof(TextInputDialog.Placeholder)] = placeholder,
        }).Result as string;
    }

    public async Task<string?> ShowRename(string originalName, Func<string, Task<string?>> validate,
        Func<string, Task> apply)
    {
        return await Show<TextInputDialog>("Rename Item", new Dictionary<string, object?>
        {
            [nameof(TextInputDialog.InitialValue)] = originalName,
            [nameof(TextInputDialog.Validate)] = validate,
            [nameof(TextInputDialog.OnAccept)] = new Func<string, Task<string?>>(async name =>
            {
                await apply(name);
                return null;
            }),
            [nameof(TextInputDialog.Placeholder)] = "Enter new name...",
            [nameof(TextInputDialog.AcceptText)] = "Apply",
        }).Result as string;
    }

    public DialogReference Show<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>(
        string title, Dictionary<string, object?>? parameters = null, DialogSize size = DialogSize.Normal)
        where TComponent : IComponent
    {
        var dialog = new DialogReference(title, typeof(TComponent), parameters, size, OnDialogChanged);
        openDialogs.Add(dialog);
        OnChanged?.Invoke();
        return dialog;
    }

    private void OnDialogChanged(DialogReference dialog)
    {
        if (dialog.IsClosed)
            openDialogs.Remove(dialog);

        OnChanged?.Invoke();
    }
}
