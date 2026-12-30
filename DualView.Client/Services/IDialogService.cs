using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;

namespace DualView.Client.Services;

/// <summary>
///   Shows dialogs on top of the current page. This is the web equivalent of the window service of the desktop app.
/// </summary>
public interface IDialogService
{
    /// <summary>
    ///   Shows an error message. Further errors while one is still visible replace it instead of adding more dialogs.
    /// </summary>
    /// <param name="title">Short description of what went wrong</param>
    /// <param name="exception">Exception with extended info</param>
    public void ShowError(string title, Exception exception);

    /// <summary>
    ///   Shows a non-error message with an OK button
    /// </summary>
    public void ShowNotice(string message, string title = "Information");

    /// <summary>
    ///   Asks a yes / no question
    /// </summary>
    /// <param name="title">Title of the dialog</param>
    /// <param name="question">The question to ask</param>
    /// <param name="allowCancel">When true also shows a cancel button</param>
    /// <returns>True if accepted, false if rejected, and null if canceled (or closed without answering)</returns>
    public Task<bool?> ShowConfirmation(string title, string question, bool allowCancel = false);

    /// <summary>
    ///   Asks the user to write some text
    /// </summary>
    /// <param name="title">Title of the dialog</param>
    /// <param name="explanation">Text shown above the input</param>
    /// <param name="initialValue">Text initially in the input</param>
    /// <param name="onAccept">
    ///   Called with the text when it is accepted. The dialog stays open and shows the message if this returns one or
    ///   throws. When this returns null, the dialog closes.
    /// </param>
    /// <param name="placeholder">Text shown when the input is empty</param>
    /// <returns>The accepted text or null if canceled</returns>
    public Task<string?> ShowTextInput(string title, string explanation, string? initialValue,
        Func<string, Task<string?>> onAccept, string? placeholder = null);

    /// <summary>
    ///   Asks for a new name for something
    /// </summary>
    /// <param name="originalName">The current name</param>
    /// <param name="validate">
    ///   Checks the name each time it changes. Returns a message about the problem or null if the name is good.
    /// </param>
    /// <param name="apply">Performs the renaming</param>
    /// <returns>The new name or null if canceled</returns>
    public Task<string?> ShowRename(string originalName, Func<string, Task<string?>> validate,
        Func<string, Task> apply);

    /// <summary>
    ///   Shows a component in a dialog. The component can get the <see cref="DialogReference"/> as a cascading
    ///   parameter to close itself.
    /// </summary>
    /// <param name="title">Title of the dialog</param>
    /// <param name="parameters">Parameters for the component</param>
    /// <param name="size">How much space the dialog uses</param>
    public DialogReference Show<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>(
        string title, Dictionary<string, object?>? parameters = null, DialogSize size = DialogSize.Normal)
        where TComponent : IComponent;
}

public enum DialogSize
{
    Normal,
    Large,

    /// <summary>
    ///   Uses the whole browser window, without margins around the contents
    /// </summary>
    FullScreen,
}
