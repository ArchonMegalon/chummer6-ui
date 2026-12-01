using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceTransferHttpRetryTests
{
    [TestMethod]
    public async Task Resumes_after_a_completed_rate_limit_response()
    {
        int calls = 0;
        TimeSpan? wait = null;
        using var accepted = new HttpResponseMessage(HttpStatusCode.Created);

        using HttpResponseMessage result = await WorkspaceTransferHttpRetry.SendAsync(_ =>
        {
            if (++calls == 1)
            {
                var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return Task.FromResult(busy);
            }

            return Task.FromResult(accepted);
        }, CancellationToken.None, delay => wait = delay);

        Assert.AreSame(accepted, result);
        Assert.AreEqual(2, calls);
        Assert.AreEqual(TimeSpan.FromSeconds(1), wait);
    }

    [TestMethod]
    public async Task Preserves_the_original_failure_when_a_write_response_is_lost()
    {
        int calls = 0;
        var failure = new IOException("Synthetic transport interruption");

        IOException observed = await Assert.ThrowsExactlyAsync<IOException>(() =>
            WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                calls++;
                return Task.FromException<HttpResponseMessage>(failure);
            }, CancellationToken.None));

        Assert.AreSame(failure, observed);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task Cancellation_while_waiting_prevents_another_dispatch()
    {
        int calls = 0;
        using var stop = new CancellationTokenSource();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            }, stop.Token, _ => stop.Cancel()));

        Assert.AreEqual(1, calls);
    }
}
