using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Desktop.Runtime;
using Chummer.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceTransferCompatibilityTests
{
    [TestMethod]
    public async Task OriginalTransfer_CompletesWithThePreparedBudgetAndExistingDesktopOverload()
    {
        using var budget = new DesktopWorkspaceRoamingBudget(TimeSpan.FromSeconds(10));
        CancellationToken validationToken = budget.Token;
        // The adapter enters this stage only after durable custody and owner/CAS checks.
        budget.BeginOriginalTransfer();
        int sends = 0;
        using var expected = new HttpResponseMessage(HttpStatusCode.OK);
        var actual = await WorkspaceTransferHttpRetry.SendAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            sends++;
            return Task.FromResult(expected);
        }, budget.Token, waiting: null, timeProvider: null);
        Assert.AreSame(expected, actual);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(validationToken, budget.Token);
        Assert.IsFalse(budget.Token.IsCancellationRequested);
    }

    [TestMethod]
    public async Task OriginalTransfer_CompletedRejectionIsRecordedBeforeResendingTheSameOperation()
    {
        using var budget = new DesktopWorkspaceRoamingBudget(TimeSpan.FromSeconds(10));
        budget.BeginOriginalTransfer();
        int sends = 0, rejections = 0;
        string state = "prepared";
        var operation = Guid.NewGuid();
        byte[] body = [1, 2, 3];
        var originalBody = body;
        var originalOperation = operation;
        using var response = await WorkspaceTransferHttpRetry.SendAsync(token =>
        {
            token.ThrowIfCancellationRequested();
            Assert.AreEqual(sends == 0 ? "prepared" : "rejected-before-admission", state);
            Assert.AreSame(originalBody, body);
            Assert.AreEqual(originalOperation, operation);
            state = "uncertain"; // A caller durably fences each dispatched attempt.
            return Task.FromResult(++sends == 1 ? Busy() : new HttpResponseMessage(HttpStatusCode.OK));
        }, budget.Token, waiting: _ => Assert.AreEqual("rejected-before-admission", state),
            timeProvider: null, rejectedBeforeAdmission: delay =>
            {
                Assert.AreEqual(TimeSpan.FromSeconds(1), delay);
                Assert.AreEqual("uncertain", state);
                state = "rejected-before-admission";
                rejections++;
            });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual(2, sends);
        Assert.AreEqual(1, rejections);
        // Only the adapter's verified publication receipt can clear the final fence.
        Assert.AreEqual("uncertain", state);
    }

    [TestMethod]
    public async Task LostOrCancelledResult_RetainsOriginalCustodyAndIsNeverReplayed()
    {
        foreach (Exception failure in new Exception[] { new IOException("lost result"),
                     new HttpRequestException("connection lost"), new OperationCanceledException() })
        {
            using var budget = new DesktopWorkspaceRoamingBudget(TimeSpan.FromSeconds(10));
            budget.BeginOriginalTransfer();
            int sends = 0, rejections = 0;
            string state = "prepared";
            var caught = await Failure(async () =>
            {
                using var response = await WorkspaceTransferHttpRetry.SendAsync(_ =>
                {
                    sends++;
                    state = "uncertain";
                    return Task.FromException<HttpResponseMessage>(failure);
                }, budget.Token, null, null, _ => { rejections++; state = "rejected"; });
            });
            Assert.AreSame(failure, caught);
            Assert.AreEqual(1, sends);
            Assert.AreEqual(0, rejections);
            Assert.AreEqual("uncertain", state);
        }
    }

    [TestMethod]
    public async Task NonRateLimitResults_AreReturnedWithoutReplayOrRejectionReceipt()
    {
        foreach (var status in new[] { HttpStatusCode.OK, HttpStatusCode.Accepted,
                     HttpStatusCode.Conflict, HttpStatusCode.Unauthorized, HttpStatusCode.InternalServerError,
                     HttpStatusCode.ServiceUnavailable, HttpStatusCode.RequestTimeout })
        {
            int sends = 0, rejections = 0;
            using var expected = new HttpResponseMessage(status);
            var actual = await WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                sends++;
                return Task.FromResult(expected);
            }, CancellationToken.None, null, null, _ => rejections++);
            Assert.AreSame(expected, actual);
            Assert.AreEqual(1, sends);
            Assert.AreEqual(0, rejections);
        }
    }

    [TestMethod]
    public async Task RejectionReceiptFailure_StopsBeforeWaitingOrResendAndDisposesResponse()
    {
        int sends = 0, waits = 0;
        using var rejected = Busy();
        var content = new TrackedContent();
        rejected.Content = content;
        var failure = new IOException("durable journal unavailable");
        var caught = await Failure(async () =>
        {
            using var response = await WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                sends++;
                return Task.FromResult(rejected);
            }, CancellationToken.None, _ => waits++, null, _ => throw failure);
        });
        Assert.AreSame(failure, caught);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(0, waits);
        Assert.IsTrue(content.Disposed);
    }

    [TestMethod]
    public async Task CancellationAfterCompletedRejection_RecordsItWithoutAnotherSend()
    {
        using var cancellation = new CancellationTokenSource();
        int sends = 0, rejections = 0;
        var caught = await Failure(async () =>
        {
            using var response = await WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                sends++;
                cancellation.Cancel();
                return Task.FromResult(Busy());
            }, cancellation.Token, null, null, _ => rejections++);
        });
        Assert.IsInstanceOfType<OperationCanceledException>(caught);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(1, rejections);
    }

    [TestMethod]
    public async Task OwnerChangeAfterRejection_MustPassTheCallerAuthorityCheckAgain()
    {
        bool originalOwner = true;
        int attempts = 0, dispatches = 0;
        var caught = await Failure(async () =>
        {
            using var response = await WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                attempts++;
                if (!originalOwner) throw new UnauthorizedAccessException();
                dispatches++;
                return Task.FromResult(Busy());
            }, CancellationToken.None, null, null, _ => originalOwner = false);
        });
        Assert.IsInstanceOfType<UnauthorizedAccessException>(caught);
        Assert.AreEqual(2, attempts);
        Assert.AreEqual(1, dispatches);
    }

    [TestMethod]
    public async Task OversizedServerDelay_IsRecordedButNeverShortenedToFitTheBudget()
    {
        int sends = 0, rejections = 0;
        TimeSpan delay = WorkspaceTransferHttpRetry.RequestBudget + TimeSpan.FromMinutes(1);
        var caught = await Failure(async () =>
        {
            using var response = await WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                sends++;
                var busy = Busy();
                busy.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
                return Task.FromResult(busy);
            }, CancellationToken.None, null, null, actual =>
            {
                Assert.AreEqual(delay, actual);
                rejections++;
            });
        });
        Assert.IsInstanceOfType<IOException>(caught);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(1, rejections);
    }

    [TestMethod]
    public async Task RetryLimit_RecordsTheFinalRejectionAndKeepsFeedbackNonAuthoritative()
    {
        int sends = 0, rejections = 0;
        var caught = await Failure(async () =>
        {
            using var response = await WorkspaceTransferHttpRetry.SendAsync(_ =>
            {
                sends++;
                return Task.FromResult(Busy());
            }, CancellationToken.None, _ => throw new InvalidOperationException("feedback failed"),
                null, _ => rejections++);
        });
        Assert.IsInstanceOfType<IOException>(caught);
        Assert.AreEqual(5, sends);
        Assert.AreEqual(5, rejections);
    }

    [TestMethod]
    public void ServerDateAndFallbackDelays_PreserveTheExistingPolicy()
    {
        var serverTime = DateTimeOffset.FromUnixTimeSeconds(1000);
        using var response = Busy();
        response.Headers.Date = serverTime;
        response.Headers.RetryAfter = new RetryConditionHeaderValue(serverTime.AddSeconds(90));
        Assert.AreEqual(TimeSpan.FromSeconds(90), WorkspaceTransferHttpRetry.RetryDelay(response, 0, serverTime.AddHours(1)));
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
        Assert.AreEqual(TimeSpan.FromSeconds(1), WorkspaceTransferHttpRetry.RetryDelay(response, 0, serverTime));
        response.Headers.RetryAfter = null;
        Assert.AreEqual(TimeSpan.FromSeconds(60), WorkspaceTransferHttpRetry.RetryDelay(response, 0, serverTime));
        Assert.AreEqual(TimeSpan.FromSeconds(120), WorkspaceTransferHttpRetry.RetryDelay(response, 4, serverTime));
    }

    [TestMethod]
    public async Task Budget_RejectsRenewalAndExpiredValidation()
    {
        using var budget = new DesktopWorkspaceRoamingBudget(TimeSpan.FromSeconds(10));
        budget.BeginOriginalTransfer();
        Assert.IsInstanceOfType<InvalidOperationException>(await Failure(() =>
        {
            budget.BeginOriginalTransfer();
            return Task.CompletedTask;
        }));
        using var expired = new DesktopWorkspaceRoamingBudget(TimeSpan.FromMilliseconds(20));
        await Failure(() => Task.Delay(TimeSpan.FromSeconds(5), expired.Token));
        Assert.IsTrue(expired.Token.IsCancellationRequested);
        Assert.IsInstanceOfType<OperationCanceledException>(await Failure(() =>
        {
            expired.BeginOriginalTransfer();
            return Task.CompletedTask;
        }));
    }

    [TestMethod]
    public async Task Budget_TransferStageExpiresAndCannotBeRenewed()
    {
        using var budget = new DesktopWorkspaceRoamingBudget(TimeSpan.FromSeconds(1));
        budget.BeginOriginalTransfer();
        var caught = await Failure(() => Task.Delay(TimeSpan.FromSeconds(5), budget.Token));
        Assert.IsInstanceOfType<OperationCanceledException>(caught);
        Assert.IsTrue(budget.Token.IsCancellationRequested);
    }

    [TestMethod]
    public async Task Budget_InvalidBoundsAreRejected()
    {
        foreach (TimeSpan timeout in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1),
                     TimeSpan.FromMilliseconds(uint.MaxValue) })
        {
            Assert.IsInstanceOfType<ArgumentOutOfRangeException>(await Failure(() =>
            {
                using var budget = new DesktopWorkspaceRoamingBudget(timeout);
                return Task.CompletedTask;
            }));
        }
    }

    private static HttpResponseMessage Busy()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
        return response;
    }

    private static async Task<Exception> Failure(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { return error; }
        Assert.Fail("Expected a failure.");
        throw new InvalidOperationException();
    }

    private sealed class TrackedContent() : ByteArrayContent([])
    {
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
