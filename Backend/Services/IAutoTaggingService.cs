using DualView.Shared.Requests;
using DualView.Shared.Responses;

namespace Backend.Services;

/// <summary>
///   Result of an automatic tagging service operation, carrying HTTP status and error info.
/// </summary>
public sealed class AutoTagOperationResult<T>
{
    public bool Success { get; init; }
    public int StatusCode { get; init; }
    public T? Value { get; init; }
    public string? ErrorMessage { get; init; }

    public static AutoTagOperationResult<T> Ok(T value, int statusCode = 200)
    {
        return new AutoTagOperationResult<T>
        {
            Success = true,
            StatusCode = statusCode,
            Value = value,
        };
    }

    public static AutoTagOperationResult<T> Fail(int statusCode, string errorMessage)
    {
        return new AutoTagOperationResult<T>
        {
            Success = false,
            StatusCode = statusCode,
            ErrorMessage = errorMessage,
        };
    }
}

/// <summary>
///   Communicates with AIRunManager's External API for image tagging jobs and parses returned tags.
/// </summary>
public interface IAutoTaggingService
{
    public Task<AutoTagOperationResult<AutoTagJobSubmissionResponse>> SubmitImageTaggingAsync(
        AutoTagSubmitRequest request,
        CancellationToken cancellationToken = default);

    public Task<AutoTagOperationResult<AutoTagJobStatusResponse>> GetJobStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default);
}
