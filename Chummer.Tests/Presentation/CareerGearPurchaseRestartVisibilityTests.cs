using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

/// <summary>
/// Gen40 item 1, gen43 item 1: interrupted-purchase restart visibility. The
/// pending intent survives restart and owner transitions; the on-open probe
/// shows an unresolved purchase only when a durable intent exists; clearing
/// is allowed only with exact matching evidence (digest-bound receipt, or
/// proven pre-dispatch cancellation bound to the creating attempt's custody
/// and a declared refusal outcome, via read-only Lookup NotFound); a
/// duplicate admission never clears nor dispatches; uncertain
/// (UnknownOutcome) and older entries are preserved; a second deliberate
/// purchase is admitted once the intent resolved; nothing ever replays a
/// mutation.
/// </summary>
[TestClass]
public sealed class CareerGearPurchaseRestartVisibilityTests
{
    private static CareerGearPurchasePendingRecovery Pending(Guid? sourceId = null)
    {
        var owner = new OwnerScope("gear-owner");
        var ws = new CharacterWorkspaceId("gear-workspace");
        var digest = new string('a', 64);
        var request = new CharacterCareerGearPurchaseRequest(ws, sourceId ?? Guid.NewGuid(), Guid.NewGuid(), 0, 1m,
            new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Unspecified));
        var binding = new CharacterCareerGearPurchaseBinding(owner.NormalizedValue, ws, 1, digest, digest, digest, digest);
        var command = new CharacterCareerGearPurchaseCommand(request, binding, true, digest);
        return new CareerGearPurchasePendingRecovery(Guid.NewGuid(), owner.NormalizedValue, false, ws,
            command, CharacterCareerGearPurchaseTransaction.CommandDigest(command));
    }

    [TestMethod]
    public void Restart_preserves_intent_and_probe_sees_it_without_replaying()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None, out _).Outcome);

            // Restart: a fresh coordinator over the same path must observe the
            // durable intent read-only, and a pre-dispatch Lookup of a never-
            // dispatched op proves NotFound without any mutation.
            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var peeked));
            Assert.IsNotNull(peeked);
            Assert.IsTrue(peeked.IsValid);
            Assert.IsTrue(peeked.BelongsTo(owner.Owner, pending.WorkspaceId));
            Assert.AreEqual(pending.CommandDigest, peeked.CommandDigest);
            Assert.AreEqual(1, service.Commits, "peek must never replay a commit");
            var lookup = restarted.Recover(owner, pending.WorkspaceId);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.NotFound, lookup.Outcome);
            Assert.AreEqual(1, service.Commits, "probe must never replay a commit");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Proven_pre_dispatch_cancellation_clears_and_admits_second_purchase()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            // Gen43 item 1: the creating attempt cancels its OWN entry only
            // when the dispatch returned a DECLARED refusal (here: Conflict)
            // and a read-only Lookup proves the Core write never landed.
            service.ThrowOnCommit = false;
            service.CommitResult = new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "declined");
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Conflict, first.Commit(owner, pending.Command, CancellationToken.None, out var custody).Outcome);

            Assert.IsFalse(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, custody, CharacterCareerGearPurchaseOutcome.Canceled));
            Assert.IsFalse(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, custody! with { }, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.IsFalse(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, Pending().Command, custody, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.AreEqual(0, service.Lookups);
            Assert.IsTrue(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, custody, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.IsTrue(first.TryPeekPendingIntent(owner, pending.WorkspaceId, out var afterClear));
            Assert.IsNull(afterClear, "the proven-cancelled intent must be gone");
            Assert.AreEqual(1, service.Commits, "clearing must never replay a commit");

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));

            // Second deliberate purchase is admitted after resolution: restore
            // the stub's lost-response mode so the second commit is genuinely
            // dispatched and pauses as UnknownOutcome.
            service.ThrowOnCommit = true;
            var second = Pending();
            var secondResult = restarted.Commit(owner, second.Command, CancellationToken.None, out _);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, secondResult.Outcome);
            Assert.AreEqual(2, service.Commits);
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var secondPending));
            Assert.IsNotNull(secondPending);
            Assert.AreEqual(second.CommandDigest, secondPending.CommandDigest);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Unproven_clear_keeps_intent_durable_and_blocks_second_purchase()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None, out _).Outcome);

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            // Gen43 item 1: a restarted coordinator holds no admission custody
            // for an entry it never created, so clearing is refused BEFORE any
            // Lookup (fail-closed on instance custody - exactly the
            // controller's 'older entries preserved'). The unproven ledger
            // state below stays equally durable.
            Assert.IsFalse(restarted.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, null, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.AreEqual(0, service.Lookups, "custody-less clear must not even Lookup");
            // Lookup reports the op as unknown (an unresolved ledger state, not
            // proven absence): the intent stays durable.
            service.LookupResult = new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "ledger unknown");
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var stillThere));
            Assert.IsNotNull(stillThere);

            // A second purchase must stay blocked while the first intent is
            // unresolved and unproven.
            var second = Pending();
            var blocked = restarted.Commit(owner, second.Command, CancellationToken.None, out _);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Unavailable, blocked.Outcome);
            Assert.AreEqual("gear_intent_unavailable", blocked.Error);
            Assert.AreEqual(1, service.Commits, "blocked admission must not dispatch");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Digest_mismatch_refuses_proven_cancellation()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var store = new FileCareerGearPurchaseRecoveryStore(path);
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), store);
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None, out _).Outcome);

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), store);
            var forged = Pending();
            // Forged command: a different digest never matches the stored intent.
            // Gen43 item 1: the restarted instance also holds no custody - both
            // gates refuse before any Lookup.
            Assert.IsFalse(restarted.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, forged.Command, null, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var stillThere));
            Assert.IsNotNull(stillThere);
            Assert.AreEqual(0, service.Lookups, "a digest-mismatched clear must not even Lookup");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Owner_isolation_keeps_foreign_intents_invisible_and_untouched()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var coordinator = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var ownerA = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, coordinator.Commit(ownerA, pending.Command, CancellationToken.None, out var custodyA).Outcome);
            // Gen43 item 1: owner A's own coordinator holds custody.

            // A different owner observes no pending entry (the store filters
            // by owner in the out param) and cannot clear owner A's intent.
            var ownerB = new OwnerContextStamp(new OwnerScope("gear-owner-b"), "test-authority", 0);
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerB, pending.WorkspaceId, out var foreignPeek));
            Assert.IsNull(foreignPeek, "a foreign owner must observe no pending entry");
            Assert.IsFalse(coordinator.TryClearIfPreDispatchCancelled(ownerB, pending.WorkspaceId, pending.Command, null, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerA, pending.WorkspaceId, out var stillThere));
            Assert.IsNotNull(stillThere, "owner B must not clear owner A's intent");

            // A missing receipt cannot turn the lost response into a refusal,
            // even with the original object and a forged outcome.
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.NotFound, coordinator.Recover(ownerA, pending.WorkspaceId).Outcome);
            Assert.IsFalse(coordinator.TryClearIfPreDispatchCancelled(ownerA, pending.WorkspaceId, pending.Command, custodyA, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerA, pending.WorkspaceId, out var retained));
            Assert.AreEqual(custodyA!.EntryId, retained!.EntryId);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Receipt_bound_completion_clears_via_recover()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var coordinator = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, coordinator.Commit(owner, pending.Command, CancellationToken.None, out _).Outcome);

            var source = new CharacterCareerGearPurchaseSource(pending.Command.Request.SourceId, "Gear", "Gear", "0", "Gear", "d", "d");
            var quote = new CharacterCareerGearPurchaseQuote(source, "", "", 100m, 1m, 1m, 99m, 0, "", Guid.NewGuid(), Guid.NewGuid(), "");
            var receipt = new CharacterCareerGearPurchaseReceipt(pending.Command, quote, pending.CommandDigest, 2, "", "", "");
            receipt = receipt with { ReceiptDigest = CharacterCareerGearPurchaseTransaction.ReceiptDigest(receipt) };
            service.LookupResult = new(CharacterCareerGearPurchaseOutcome.Replayed, receipt);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Replayed, coordinator.Recover(owner, pending.WorkspaceId).Outcome);
            Assert.IsTrue(coordinator.TryPeekPendingIntent(owner, pending.WorkspaceId, out var cleared));
            Assert.IsNull(cleared, "receipt-bound completion clears the intent");
            Assert.AreEqual(1, service.Commits, "receipt recovery must never replay a commit");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Duplicate_identical_command_admission_preserves_original_entry()
    {
        // Gen43 item 1, controller repro: the original commit is paused after
        // dispatch (UnknownOutcome); a second coordinator on the same store
        // tries the IDENTICAL command. Admission is correctly refused
        // (gear_intent_unavailable) and the duplicate's failure branch must
        // never clear the original entry: it holds no custody, and a missing
        // receipt alone cannot establish that the first writer never
        // dispatched.
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None, out _).Outcome);
            Assert.AreEqual(1, service.Commits);

            var second = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            Assert.IsTrue(second.TryPeekPendingIntent(owner, pending.WorkspaceId, out var before));
            Assert.IsNotNull(before, "the original entry must be present before the duplicate attempt");
            var blocked = second.Commit(owner, pending.Command, CancellationToken.None, out var duplicateCustody);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Unavailable, blocked.Outcome);
            Assert.AreEqual("gear_intent_unavailable", blocked.Error);
            Assert.IsNull(duplicateCustody, "a refused admission holds no custody");
            Assert.AreEqual(1, service.Commits, "the duplicate admission must not dispatch");

            // Failure-branch posture: declared refusal outcome + no custody.
            // Refused before any Lookup; the store is never mutated here.
            int lookupsBefore = service.Lookups;
            Assert.IsFalse(second.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, duplicateCustody, CharacterCareerGearPurchaseOutcome.Unavailable));
            Assert.AreEqual(lookupsBefore, service.Lookups, "a custody-less refusal must not even Lookup");
            Assert.IsTrue(second.TryPeekPendingIntent(owner, pending.WorkspaceId, out var still));
            Assert.IsNotNull(still, "the original entry must survive the duplicate attempt");
            Assert.AreEqual(pending.CommandDigest, still.CommandDigest);
            Assert.AreEqual(1, service.Commits);

            // The durable intent still resolves read-only: Lookup proves the
            // write never landed and the entry stays durable for review.
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.NotFound, second.Recover(owner, pending.WorkspaceId).Outcome);
            Assert.IsTrue(second.TryPeekPendingIntent(owner, pending.WorkspaceId, out var durable));
            Assert.IsNotNull(durable, "recovery must stay read-only on NotFound");
            Assert.AreEqual(1, service.Commits);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Unknown_outcome_never_authorizes_cancellation()
    {
        // Gen43 item 1: a missing receipt alone cannot establish that the
        // first writer never dispatched. The attempt's own UnknownOutcome
        // never authorizes cancellation, even with full custody and a
        // Lookup that would report NotFound.
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None, out var custody).Outcome);
            Assert.IsNotNull(custody);
            Assert.AreEqual(1, service.Commits);

            int lookupsBefore = service.Lookups;
            Assert.IsFalse(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, custody, CharacterCareerGearPurchaseOutcome.UnknownOutcome));
            Assert.AreEqual(lookupsBefore, service.Lookups, "an ambiguous outcome must not even Lookup");
            Assert.IsTrue(first.TryPeekPendingIntent(owner, pending.WorkspaceId, out var still));
            Assert.IsNotNull(still, "an uncertain outcome keeps the intent durable");
            Assert.AreEqual(1, service.Commits);

            // The durable intent still resolves read-only without clearing.
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.NotFound, first.Recover(owner, pending.WorkspaceId).Outcome);
            Assert.IsTrue(first.TryPeekPendingIntent(owner, pending.WorkspaceId, out var durable));
            Assert.IsNotNull(durable);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Different_command_duplicate_never_dispatches_and_preserves_original()
    {
        // Gen43 item 1, controller's different-command control: a second
        // coordinator's DIFFERENT command is also admission-blocked by the
        // original intent, dispatches nothing, and preserves the original.
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None, out _).Outcome);
            Assert.AreEqual(1, service.Commits);

            var other = Pending();
            var second = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var blocked = second.Commit(owner, other.Command, CancellationToken.None, out var duplicateCustody);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Unavailable, blocked.Outcome);
            Assert.AreEqual("gear_intent_unavailable", blocked.Error);
            Assert.IsNull(duplicateCustody);
            Assert.AreEqual(1, service.Commits, "the blocked different-command attempt must not dispatch");
            Assert.IsFalse(second.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, other.Command, duplicateCustody, CharacterCareerGearPurchaseOutcome.Unavailable));
            Assert.IsTrue(second.TryPeekPendingIntent(owner, pending.WorkspaceId, out var still));
            Assert.IsNotNull(still);
            Assert.AreEqual(pending.CommandDigest, still.CommandDigest, "the ORIGINAL entry survives, not the duplicate's");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Restarted_coordinator_with_the_real_custody_token_is_refused()
    {
        // Gen43 item 1: admission custody is instance-bound. Even the genuine
        // custody token cannot authorize a clear from a coordinator instance
        // that never admitted the entry (a restarted process posture).
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            service.ThrowOnCommit = false;
            service.CommitResult = new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "declined");
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Conflict, first.Commit(owner, pending.Command, CancellationToken.None, out var custody).Outcome);
            Assert.IsNotNull(custody);

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            int lookupsBefore = service.Lookups;
            Assert.IsFalse(restarted.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, custody, CharacterCareerGearPurchaseOutcome.Conflict));
            Assert.AreEqual(lookupsBefore, service.Lookups, "a foreign instance must not even Lookup");
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var still));
            Assert.IsNotNull(still, "the older entry is preserved for receipt-bound recovery");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Cancel_before_dispatch_never_calls_service_and_clears_only_admitted_entry()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService();
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            var result = first.Commit(owner, pending.Command, new CancellationToken(true), out var token);
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Canceled, result.Outcome);
            Assert.AreEqual(0, service.Commits);
            Assert.IsTrue(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, token, result.Outcome));
            Assert.IsTrue(first.TryPeekPendingIntent(owner, pending.WorkspaceId, out var after));
            Assert.IsNull(after);
            Assert.AreEqual(1, service.Lookups);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public async Task Duplicate_during_dispatch_preserves_the_original_intent_across_restart()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-restart-" + Guid.NewGuid().ToString("N"));
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var pending = Pending();
            var service = new StubPurchaseService { OnCommit = () => {
                entered.TrySetResult(true);
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            } };
            var owner = new OwnerContextStamp(new OwnerScope(pending.OriginalOwnerId), "test-authority", 0);
            var first = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            var original = Task.Run(() => first.Commit(owner, pending.Command, CancellationToken.None, out _));
            Guid id;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(first.TryPeekPendingIntent(owner, pending.WorkspaceId, out var before));
                id = before!.EntryId;
                var blocked = first.Commit(owner, pending.Command, CancellationToken.None, out var token);
                Assert.IsNull(token);
                Assert.AreEqual(CharacterCareerGearPurchaseOutcome.Unavailable, blocked.Outcome);
                Assert.IsFalse(first.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command, before, CharacterCareerGearPurchaseOutcome.Conflict));
                Assert.AreEqual(0, service.Lookups);
                Assert.IsFalse(original.IsCompleted);
            }
            finally
            {
                release.Set();
                await original;
            }
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, (await original).Outcome);
            var reopened = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.NotFound, reopened.Recover(owner, pending.WorkspaceId).Outcome);
            Assert.IsTrue(reopened.TryPeekPendingIntent(owner, pending.WorkspaceId, out var after));
            Assert.AreEqual(id, after!.EntryId);
            Assert.AreEqual(pending.CommandDigest, after.CommandDigest);
            Assert.AreEqual(1, service.Commits);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    private sealed class StubScope(ICharacterCareerGearPurchaseService service) : ICareerGearPurchaseOwnerScope
    {
        public T Run<T>(OwnerContextStamp expected, Func<ICharacterCareerGearPurchaseService, T> action) => action(service);
    }

    private sealed class StubPurchaseService : ICharacterCareerGearPurchaseService
    {
        public int Commits;
        public Action? OnCommit;
        public int Lookups;
        public CharacterCareerGearPurchaseResult? LookupResult;
        public CharacterCareerGearPurchaseCatalogResult QueryCatalog(OwnerScope owner, CharacterCareerGearPurchaseCatalogQuery query) => throw new NotSupportedException();
        public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request, CharacterCareerGearPurchaseCatalogSelection selection) => throw new NotSupportedException();
        public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request) => throw new NotSupportedException();
        public bool ThrowOnCommit = true;
        public CharacterCareerGearPurchaseResult? CommitResult;

        public CharacterCareerGearPurchaseResult Commit(OwnerScope owner, CharacterCareerGearPurchaseCommand command, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Commits);
            OnCommit?.Invoke();
            if (ThrowOnCommit) throw new IOException("lost response");
            return CommitResult ?? new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "stub-refused");
        }
        public CharacterCareerGearPurchaseResult Lookup(OwnerScope owner, CharacterWorkspaceId workspaceId, Guid operationId, string commandDigest)
        {
            Lookups++;
            return LookupResult ?? new(CharacterCareerGearPurchaseOutcome.NotFound);
        }
    }
}
