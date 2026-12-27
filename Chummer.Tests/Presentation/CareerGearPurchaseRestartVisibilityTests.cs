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
/// Gen40 item 1: interrupted-purchase restart visibility. The pending intent
/// survives restart and owner transitions; the on-open probe shows an
/// unresolved purchase only when a durable intent exists; clearing is allowed
/// only with exact matching evidence (digest-bound receipt, or proven
/// pre-dispatch cancellation via read-only Lookup NotFound); a second
/// deliberate purchase is admitted once the intent resolved; nothing ever
/// replays a mutation.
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
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None).Outcome);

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
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None).Outcome);

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            // Proven cancellation: digest-bound command + read-only Lookup NotFound.
            Assert.IsTrue(restarted.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command));
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var afterClear));
            Assert.IsNull(afterClear, "the proven-cancelled intent must be gone");
            Assert.AreEqual(1, service.Commits, "clearing must never replay a commit");

            // Second deliberate purchase is admitted after resolution.
            var second = Pending();
            var secondResult = restarted.Commit(owner, second.Command, CancellationToken.None);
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
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None).Outcome);

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), new FileCareerGearPurchaseRecoveryStore(path));
            // Lookup reports the op as Replayed (an unresolved ledger state, not
            // proven absence): clearing must be refused and the intent durable.
            service.LookupResult = new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "ledger unknown");
            Assert.IsFalse(restarted.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, pending.Command));
            Assert.IsTrue(restarted.TryPeekPendingIntent(owner, pending.WorkspaceId, out var stillThere));
            Assert.IsNotNull(stillThere);

            // A second purchase must stay blocked while the first intent is
            // unresolved and unproven.
            var second = Pending();
            var blocked = restarted.Commit(owner, second.Command, CancellationToken.None);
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
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, first.Commit(owner, pending.Command, CancellationToken.None).Outcome);

            var restarted = new CareerGearPurchaseCoordinator(new StubScope(service), store);
            var forged = Pending();
            // Forged command: a different digest never matches the stored intent.
            Assert.IsFalse(restarted.TryClearIfPreDispatchCancelled(owner, pending.WorkspaceId, forged.Command));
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
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, coordinator.Commit(ownerA, pending.Command, CancellationToken.None).Outcome);

            // A different owner observes no pending entry (the store filters
            // by owner in the out param) and cannot clear owner A's intent.
            var ownerB = new OwnerContextStamp(new OwnerScope("gear-owner-b"), "test-authority", 0);
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerB, pending.WorkspaceId, out var foreignPeek));
            Assert.IsNull(foreignPeek, "a foreign owner must observe no pending entry");
            Assert.IsFalse(coordinator.TryClearIfPreDispatchCancelled(ownerB, pending.WorkspaceId, pending.Command));
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerA, pending.WorkspaceId, out var stillThere));
            Assert.IsNotNull(stillThere, "owner B must not clear owner A's intent");

            // Returning to the original owner: the intent is still visible and
            // still resolvable with proven evidence.
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.NotFound, coordinator.Recover(ownerA, pending.WorkspaceId).Outcome);
            Assert.IsTrue(coordinator.TryClearIfPreDispatchCancelled(ownerA, pending.WorkspaceId, pending.Command));
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerA, pending.WorkspaceId, out var cleared));
            Assert.IsNull(cleared);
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
            Assert.AreEqual(CharacterCareerGearPurchaseOutcome.UnknownOutcome, coordinator.Commit(owner, pending.Command, CancellationToken.None).Outcome);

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

    private sealed class StubScope(ICharacterCareerGearPurchaseService service) : ICareerGearPurchaseOwnerScope
    {
        public T Run<T>(OwnerContextStamp expected, Func<ICharacterCareerGearPurchaseService, T> action) => action(service);
    }

    private sealed class StubPurchaseService : ICharacterCareerGearPurchaseService
    {
        public int Commits;
        public int Lookups;
        public CharacterCareerGearPurchaseResult? LookupResult;
        public CharacterCareerGearPurchaseCatalogResult QueryCatalog(OwnerScope owner, CharacterCareerGearPurchaseCatalogQuery query) => throw new NotSupportedException();
        public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request, CharacterCareerGearPurchaseCatalogSelection selection) => throw new NotSupportedException();
        public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request) => throw new NotSupportedException();
        public CharacterCareerGearPurchaseResult Commit(OwnerScope owner, CharacterCareerGearPurchaseCommand command, CancellationToken cancellationToken = default)
        {
            Commits++;
            throw new IOException("lost response");
        }
        public CharacterCareerGearPurchaseResult Lookup(OwnerScope owner, CharacterWorkspaceId workspaceId, Guid operationId, string commandDigest)
        {
            Lookups++;
            return LookupResult ?? new(CharacterCareerGearPurchaseOutcome.NotFound);
        }
    }
}
