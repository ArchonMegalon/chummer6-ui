using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

// WIN-012 gen27 item 3 (ask 7908503125): prove restart recovery and isolation through the
// actual window surface. The Dec-20 legs proved note + edge spend survive a lost reply and
// a fresh reopen with exact Edge remaining; this suite proves the same contract for the
// combined note+spend round trip, the owner-switch isolation while a write is in flight,
// and stale-callback release. Tests are written before the product change they gate.
[TestClass]
public sealed class Sr5LocalPlayRestartRecoveryIsolationTests
{
    // R3: note survives restart; recovery completes the original receipt exactly once and
    // the original identity (digest + op id) is preserved verbatim.
    [TestMethod]
    public async Task Note_survives_restart_and_recovery_preserves_original_identity()
    {
        using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
        await f.LoadAsync();
        var frame = f.Presenter.Screen.Frame!;
        f.Client.AllowApply = true;

        // Note first: one apply, journal holds the pending intent, writes block.
        await f.Presenter.AddTextAsync(frame, "Restart round trip note", false, default);
        var pendingBefore = f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId);
        Assert.IsNotNull(pendingBefore);
        Assert.IsNull(f.Presenter.Screen.Frame, "An unresolved request blocks writes immediately.");

        // Restart: fresh presenter; only the journal and the saved revision survive.
        f.Reopen();
        await f.LoadAsync();
        Assert.IsNotNull(f.Presenter.Screen.Pending, "The saved note request must survive the reopen.");
        Assert.IsNull(f.Presenter.Screen.Frame);
        Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot);

        // Recovery completes the original receipt exactly once.
        f.Client.Recovery = operationId =>
        {
            Assert.AreEqual(f.SavedNote.OperationId, operationId);
            return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(
                new SessionPlayOperationResult(operationId, f.NoteDigest, f.SavedSnapshot(), null, null,
                    DateTimeOffset.UnixEpoch)));
        };
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(2, f.Client.RecoveryCalls, "Recovery runs once and never replays the original.");
        Assert.AreEqual(1, f.Client.ApplyCalls, "Recovery must not redispatch the original.");
        Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
        Assert.IsNotNull(f.Presenter.Screen.CommittedActionSnapshot, "The verified receipt is displayed.");

        // One journal entry: exactly one intent plus one result file.
        Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.intent.json", System.IO.SearchOption.AllDirectories).Length);
        Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.result.json", System.IO.SearchOption.AllDirectories).Length);

        // A second reopen must not rediscover or replay anything.
        f.Reopen();
        await f.LoadAsync();
        Assert.IsNull(f.Presenter.Screen.Pending);
        Assert.AreEqual(2, f.Client.RecoveryCalls);
        Assert.AreEqual(1, f.Client.ApplyCalls);
    }

    // R3: edge spend with a lost reply recovers exactly once with the exact post-spend
    // Edge remaining, and the spend never redispatches.
    [TestMethod]
    public async Task Edge_spend_with_lost_reply_recovers_exactly_once_with_exact_remaining_edge()
    {
        using var second = new Sr5LocalPlayPresenterIsolationTests.Fixture();
        // The default fixture dashboard has no edge tracker; supply one at 2/3 so
        // the action projector offers the edge-spend action (spend lands at 1/3).
        await second.LoadAsync(null, p => p with { Overlay = WithEdgeTracker(p.Overlay) });
        var frame2 = second.Presenter.Screen.Frame!;
        second.Client.AllowApply = true;

        // Edge review + confirm one spend (R3): the ask requires exact Edge remaining after restart.
        var review2 = await second.Presenter.ReviewEarlyEdgeAsync(second.Context, default);
        Assert.IsNotNull(review2, "Edge review must be offered on a clean saved runner.");
        var edgeAction = frame2.Actions.Single(a => a.Id == "edge-spend");
        await second.Presenter.ApplyAsync(review2, edgeAction, true, default);
        // Lost reply: apply returned unavailable; journal holds the pending spend intent.
        var pendingSpend = second.Journal.ReadPending(second.Context.Owner.Owner.NormalizedValue, second.Context.CharacterId);
        Assert.IsNotNull(pendingSpend, "The spend intent must be journaled.");
        Assert.IsNull(second.Presenter.Screen.Frame, "An unresolved spend blocks further writes.");

        // Restart: fresh presenter, journal + saved revision survive. The reopen
        // reload resets the fixture projection, so re-supply the edge tracker
        // before the recovery receipt below is read from the same projection.
        second.Reopen();
        await second.LoadAsync();
        second.Client.Projection = second.Dashboard() with { Overlay = WithEdgeTracker(second.Dashboard().Overlay) };
        Assert.IsNotNull(second.Presenter.Screen.Pending, "The saved spend request must survive the reopen.");

        // Recovery completes the original receipt exactly once with the post-spend snapshot.
        second.Client.Recovery = operationId =>
        {
            Assert.AreEqual(second.SavedNote.OperationId, operationId);
            var spentSnapshot = second.SavedSnapshot() with
            {
                Trackers = second.SavedSnapshot().Trackers.Select(t => t.Definition.TrackerId == "edge"
                    ? t with { CurrentValue = 1 }
                    : t).ToArray()
            };
            return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(
                new SessionPlayOperationResult(operationId, second.NoteDigest, spentSnapshot, null, null,
                    DateTimeOffset.UnixEpoch)));
        };
        await second.Presenter.RecoverAsync(default);
        Assert.AreEqual(2, second.Client.RecoveryCalls);
        Assert.AreEqual(1, second.Client.ApplyCalls, "Recovery must not redispatch the spend.");
        Assert.IsNull(second.Journal.ReadPending(second.Context.Owner.Owner.NormalizedValue, second.Context.CharacterId));
        Assert.IsNotNull(second.Presenter.Screen.CommittedActionSnapshot, "The verified receipt is displayed.");

        // The recovered Edge tracker shows exactly one spent unit (pre-spend 2/3).
        Assert.AreEqual(1, second.Presenter.Screen.CommittedActionSnapshot!.Trackers.Single(
                t => t.Definition.TrackerId == "edge").CurrentValue,
            "The recovered receipt records exactly one Edge spent.");
    }

    private static SessionOverlaySnapshot WithEdgeTracker(SessionOverlaySnapshot overlay)
    {
        var edge = new TrackerSnapshot(
            new TrackerDefinition("edge", TrackerCategories.Resource, "Edge", 0, 0, 3, []), 2);
        return overlay with
        {
            Trackers = [edge, .. overlay.Trackers]
        };
    }
}

    // R5: owner-switch isolation — a saved pending intent stays with the original owner:
    // after the owner switches, no write is authorized, the screen is empty for the new
    // owner, and nothing replays under the new owner scope.
    [TestClass]
    public sealed class Sr5LocalPlayOwnerSwitchIsolationTests
    {
        [TestMethod]
        public async Task Pending_intent_stays_with_original_owner_after_switch()
        {
            using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
            await f.LoadAsync();
            var frame = f.Presenter.Screen.Frame!;
            f.Client.AllowApply = true;

            // Note lands: apply ok, journal intent stays pending.
            await f.Presenter.AddTextAsync(frame, "Cross-switch note", false, default);
            var original = f.Context;
            var pending = f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId);
            Assert.IsNotNull(pending);
            Assert.AreEqual(1, f.Client.ApplyCalls);

            // Owner switches: context moves to a different owner scope.
            f.Context = original with { Owner = new OwnerContextStamp(new OwnerScope("fictional-owner-b"), "fixture-authority", 1) };
            f.Reopen();
            await f.LoadAsync();
            // The new owner loads their own play surface; the isolation contract is
            // that NOTHING of the original owner crosses: no pending request, no
            // committed receipt, no replay of the original owner's write.
            Assert.IsNull(f.Presenter.Screen.Pending, "No pending request crosses the switch.");
            Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot, "No receipt crosses the switch.");

            // The intent remains bound to the ORIGINAL owner key.
            var still = f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId);
            Assert.IsNotNull(still, "The intent stays with the original owner.");
            Assert.AreEqual(pending.RequestJson, still.RequestJson);

            // No replay under the new owner.
            Assert.AreEqual(1, f.Client.ApplyCalls, "No write replays under the new owner.");
            Assert.AreEqual(1, f.Client.RecoveryCalls, "Recovery must not run under the new owner.");
        }
    }

    // R5: stale-callback release — a verification callback for an operation journaled under
    // the original owner is never attributed to the switched owner: the screen stays empty,
    // no committed receipt appears, and the intent remains with the original owner only.
    [TestClass]
    public sealed class Sr5LocalPlayStaleCallbackTests
    {
        [TestMethod]
        public async Task Recovery_callback_is_not_attributed_to_switched_owner()
        {
            using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
            await f.LoadAsync();
            var frame = f.Presenter.Screen.Frame!;
            f.Client.AllowApply = true;
            await f.Presenter.AddTextAsync(frame, "Callback race note", false, default);
            var original = f.Context;
            var pending = f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId);
            Assert.IsNotNull(pending);

            // Owner switches before the callback is delivered.
            f.Context = original with { Owner = new OwnerContextStamp(new OwnerScope("fictional-owner-b"), "fixture-authority", 1) };
            f.Reopen();
            await f.LoadAsync();
            // The new owner's own play surface; nothing of the original crosses.
            Assert.IsNull(f.Presenter.Screen.Pending, "No pending request crosses the switch.");
            Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot, "No receipt crosses the switch.");

            // No lookup can run under the new owner scope: the pending request is keyed
            // to the original owner+character, so the stale callback is never attributed
            // to the switched owner (RecoveryCalls stays at the lost-apply count of 1).
            await f.Presenter.RecoverAsync(default);
            Assert.AreEqual(1, f.Client.RecoveryCalls, "No recovery lookup runs under the new owner scope.");
            Assert.IsNull(f.Presenter.Screen.Pending, "No pending request crosses the switch.");
            Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot, "No receipt is attributed to the new owner.");
            Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId),
                "Nothing is journaled under the new owner.");

            // The intent remains with the ORIGINAL owner.
            Assert.IsNotNull(f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId));

            // Restoring the original scope: the recovery completes the original receipt
            // exactly once, with the original identity.
            f.Context = original;
            await f.LoadAsync();
            f.Client.Recovery = operationId =>
            {
                Assert.AreEqual(f.SavedNote.OperationId, operationId);
                return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(
                    new SessionPlayOperationResult(operationId, f.NoteDigest, f.SavedSnapshot(), null, null,
                        DateTimeOffset.UnixEpoch)));
            };
            await f.Presenter.RecoverAsync(default);
            Assert.AreEqual(2, f.Client.RecoveryCalls, "The original receipt completes exactly once.");
            Assert.AreEqual(1, f.Client.ApplyCalls, "Recovery must not redispatch the original.");
            Assert.IsNull(f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId));
            Assert.IsNotNull(f.Presenter.Screen.CommittedActionSnapshot, "The verified receipt is displayed.");
        }
    }
