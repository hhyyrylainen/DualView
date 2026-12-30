using System.Net;

namespace DualView.Client.Utilities;

public static class Requests
{
    /// <summary>
    ///   Many of the APIs respond with not found, which the database service turns into an exception, instead of
    ///   returning null like its interface says
    /// </summary>
    public static async Task<T?> GetOrNullAsync<T>(Func<Task<T?>> get) where T : class
    {
        try
        {
            return await get();
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
