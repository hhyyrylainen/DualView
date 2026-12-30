using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;

namespace DualView.Client.Services;

/// <summary>
///   Gives access to JavaScript modules
/// </summary>
public class ScriptLoader
{
    private readonly IJSRuntime javaScript;
    private readonly ILogger<ScriptLoader> logger;

    public ScriptLoader(IJSRuntime javaScript, ILogger<ScriptLoader> logger)
    {
        this.javaScript = javaScript;
        this.logger = logger;
    }

    /// <summary>
    ///   Creates access to a module. The module is loaded when it is first used.
    /// </summary>
    /// <param name="path">For example "./Components/Shared/MediaGrid.razor.js"</param>
    public ScriptModule Get(string path)
    {
        return new ScriptModule(javaScript, logger, path);
    }
}

/// <summary>
///   A JavaScript module (or an object from one). Problems in scripts are logged instead of being thrown as scripts are
///   mostly used for making things nicer, and an exception from the life cycle methods would break the whole page.
/// </summary>
public sealed class ScriptModule : IAsyncDisposable
{
    private readonly ILogger logger;
    private readonly string name;
    private readonly Func<Task<IJSObjectReference>> load;

    private Task<IJSObjectReference>? loaded;
    private bool disposed;

    // The callers of the load functions handle the exceptions
#pragma warning disable BL0016
    internal ScriptModule(IJSRuntime javaScript, ILogger logger, string path) : this(logger, path,
        () => javaScript.InvokeAsync<IJSObjectReference>("import", path).AsTask())
    {
    }
#pragma warning restore BL0016

    private ScriptModule(ILogger logger, string name, Func<Task<IJSObjectReference>> load)
    {
        this.logger = logger;
        this.name = name;
        this.load = load;
    }

    /// <summary>
    ///   Calls a function without needing its result
    /// </summary>
    /// <returns>True if successful</returns>
    public async Task<bool> InvokeVoidAsync(string function, params object?[] arguments)
    {
        try
        {
            if (disposed)
                return false;

            var module = await LoadAsync();

            if (disposed)
                return false;

            await module.InvokeVoidAsync(function, arguments);
            return true;
        }
        catch (Exception e) when (e is JSException or ObjectDisposedException)
        {
            LogProblem(e, function);
            return false;
        }
    }

    /// <summary>
    ///   Calls a function and gets its result
    /// </summary>
    /// <returns>The result or the default value if the call failed</returns>
    public async Task<TResult?> InvokeAsync<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors |
            DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties)]
        TResult>(string function, params object?[] arguments)
    {
        try
        {
            if (disposed)
                return default;

            var module = await LoadAsync();

            if (disposed)
                return default;

            return await module.InvokeAsync<TResult>(function, arguments);
        }
        catch (Exception e) when (e is JSException or ObjectDisposedException)
        {
            LogProblem(e, function);
            return default;
        }
    }

    /// <summary>
    ///   Gets access to an object that a function returns. The function is called when the object is first used.
    /// </summary>
    public ScriptModule GetObject(string function, params object?[] arguments)
    {
#pragma warning disable BL0016
        return new ScriptModule(logger, $"{name} {function}", async () =>
        {
            var module = await LoadAsync();
            return await module.InvokeAsync<IJSObjectReference>(function, arguments);
        });
#pragma warning restore BL0016
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;

        disposed = true;

        if (loaded == null)
            return;

        try
        {
            await (await loaded).DisposeAsync();
        }
        catch (JSException)
        {
            // Never loaded so there is nothing to dispose
        }
    }

    private Task<IJSObjectReference> LoadAsync()
    {
        // Loading may fail due to a temporary network problem, so that needs to be possible to try again
        if (loaded == null || loaded.IsFaulted || loaded.IsCanceled)
            loaded = load();

        return loaded;
    }

    private void LogProblem(Exception e, string function)
    {
        if (!disposed)
            logger.LogError(e, "Script function {Function} of {Module} failed", function, name);
    }
}
