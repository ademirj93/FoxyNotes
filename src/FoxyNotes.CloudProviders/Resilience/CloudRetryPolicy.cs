using System.Net;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.CloudProviders.Resilience;

public static class CloudRetryPolicy
{
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        Func<Exception, TimeSpan?> transientDelayExtractor,
        ILogger logger,
        int maxAttempts = 4,
        CancellationToken ct = default)
    {
        Exception? lastException = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await operation(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                lastException = ex;
                TimeSpan? customDelay = transientDelayExtractor(ex);
                if (customDelay is null || attempt == maxAttempts)
                {
                    throw;
                }

                TimeSpan backoff = customDelay.Value > TimeSpan.Zero
                    ? customDelay.Value
                    : ComputeExponentialJitterDelay(attempt);

                logger.LogWarning(
                    "Transient cloud error on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs} ms. ({ExceptionType})",
                    attempt,
                    maxAttempts,
                    (int)backoff.TotalMilliseconds,
                    ex.GetType().Name);

                await Task.Delay(backoff, ct).ConfigureAwait(false);
            }
        }

        throw lastException!;
    }

    public static Task ExecuteAsync(
        Func<CancellationToken, Task> operation,
        Func<Exception, TimeSpan?> transientDelayExtractor,
        ILogger logger,
        int maxAttempts = 4,
        CancellationToken ct = default) =>
        ExecuteAsync(async token =>
        {
            await operation(token).ConfigureAwait(false);
            return true;
        }, transientDelayExtractor, logger, maxAttempts, ct);

    public static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.TooManyRequests ||
        statusCode == HttpStatusCode.RequestTimeout ||
        (int)statusCode >= 500;

    private static TimeSpan ComputeExponentialJitterDelay(int attempt)
    {
        double baseMs = 400 * Math.Pow(2, attempt - 1);
        double jitterMs = Random.Shared.Next(50, 250);
        return TimeSpan.FromMilliseconds(Math.Min(baseMs + jitterMs, 15_000));
    }
}
