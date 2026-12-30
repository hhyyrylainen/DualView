namespace DualView.Client.Components.Import.Sections;

/// <summary>
///   Runs only one load at a time. Any number of requests during a load cause just one more load after it, so many
///   updates in a row don't start as many loads, and older data can't replace newer.
/// </summary>
public sealed class LatestLoader(Func<Task> load)
{
    private Task? current;
    private bool loadAgain;

    public bool IsLoading => current is { IsCompleted: false };

    /// <summary>
    ///   Completes once there is data that was requested after this call
    /// </summary>
    public Task LoadAsync()
    {
        if (IsLoading)
        {
            loadAgain = true;
            return current!;
        }

        current = RunAsync();
        return current;
    }

    private async Task RunAsync()
    {
        do
        {
            loadAgain = false;

            try
            {
                await load();
            }
            catch (Exception) when (loadAgain)
            {
                // Only the result of the last load matters
            }
        } while (loadAgain);
    }
}
