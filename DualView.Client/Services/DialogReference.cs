using System.Diagnostics.CodeAnalysis;

namespace DualView.Client.Services;

/// <summary>
///   A currently open dialog
/// </summary>
public sealed class DialogReference
{
    private readonly TaskCompletionSource<object?> completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Action<DialogReference> onChanged;

    public DialogReference(string title,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type componentType,
        Dictionary<string, object?>? parameters, DialogSize size, Action<DialogReference> onChanged)
    {
        // This needs to be first as setting the title already uses it
        this.onChanged = onChanged;
        Title = title;
        ComponentType = componentType;
        Parameters = parameters;
        Size = size;
    }

    public string Title
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            onChanged(this);
        }
    }

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    public Type ComponentType { get; }

    public Dictionary<string, object?>? Parameters { get; private set; }

    public DialogSize Size { get; }

    /// <summary>
    ///   Set to false to prevent the user from closing the dialog, for example while something is being saved
    /// </summary>
    public bool CanBeCanceled { get; set; } = true;

    public bool IsClosed => completion.Task.IsCompleted;

    /// <summary>
    ///   Completes when the dialog is closed. Has the value given to <see cref="Close"/>, which is null if the user
    ///   just closed the dialog.
    /// </summary>
    public Task<object?> Result => completion.Task;

    public void Close(object? result = null)
    {
        if (completion.TrySetResult(result))
            onChanged(this);
    }

    public void UpdateParameters(Dictionary<string, object?> parameters)
    {
        Parameters = parameters;
        onChanged(this);
    }
}
