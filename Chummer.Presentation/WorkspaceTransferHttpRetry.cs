using System.Net;
using System.Net.Http;

namespace Chummer.Presentation;

/// <summary>Retry only a completed Hub rate-limit rejection, before admission.
/// Never replay a timeout, lost response, 5xx, or a possibly committed operation.
/// Callers retain the exact operation/body and recheck owner authority on each send.</summary>
public static class WorkspaceTransferHttpRetry
{
    public static readonly TimeSpan TransferBudget = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan RequestBudget = TimeSpan.FromMinutes(5);
    private const int MaximumRetries = 4;

    public static Task<HttpResponseMessage> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken, Action<TimeSpan>? waiting = null,
        TimeProvider? timeProvider = null)
        => SendAsync(send, cancellationToken, waiting, timeProvider, null);

    public static async Task<HttpResponseMessage> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken, Action<TimeSpan>? waiting,
        TimeProvider? timeProvider, Action<TimeSpan>? rejectedBeforeAdmission)
    {
        ArgumentNullException.ThrowIfNull(send);
        TimeProvider clock = timeProvider ?? TimeProvider.System;
        using var deadline = new CancellationTokenSource(RequestBudget, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        long start = clock.GetTimestamp();
        for (int retry = 0; ; retry++)
        {
            linked.Token.ThrowIfCancellationRequested();
            // Deliberately no exception catch/retry. The caller's existing durable
            // journal/status protocol owns every uncertain dispatch.
            var response = await send(linked.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;
            TimeSpan delay;
            try
            {
                delay = RetryDelay(response, retry, clock.GetUtcNow());
                // Durable outcome, not presentation feedback. Record even if cancellation
                // or the retry budget will stop us below; a failure must prevent a resend.
                rejectedBeforeAdmission?.Invoke(delay);
            }
            finally { response.Dispose(); }
            if (retry >= MaximumRetries || delay >= RequestBudget - clock.GetElapsedTime(start))
                throw new IOException("Hub is busy. Sync remains pending; your local runner is saved.");
            // Feedback must not change the dispatch outcome or expose response data.
            try { waiting?.Invoke(delay); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            await Task.Delay(delay, clock, linked.Token).ConfigureAwait(false);
        }
    }

    public static TimeSpan RetryDelay(HttpResponseMessage response, int retry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(response);
        var after = response.Headers.RetryAfter;
        TimeSpan delay = after?.Delta
            ?? (after?.Date is { } date ? date - (response.Headers.Date ?? now)
                : TimeSpan.FromSeconds(60 * (1 << Math.Clamp(retry, 0, 1))));
        // Never shorten a server's positive delay. Even a stale date/zero value
        // must not produce a hot loop. Oversized waits fail at the deadline.
        return delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay;
    }
}
