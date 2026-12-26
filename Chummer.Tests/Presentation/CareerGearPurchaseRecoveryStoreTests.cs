using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class CareerGearPurchaseRecoveryStoreTests
{
    private static CareerGearPurchasePendingRecovery Pending()
    {
        var owner = new OwnerScope("gear-owner");
        var ws = new CharacterWorkspaceId("gear-workspace");
        var digest = new string('a', 64);
        var request = new CharacterCareerGearPurchaseRequest(ws, Guid.NewGuid(), Guid.NewGuid(), 0, 1m,
            new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Unspecified));
        var binding = new CharacterCareerGearPurchaseBinding(owner.NormalizedValue, ws, 1, digest, digest, digest, digest);
        var command = new CharacterCareerGearPurchaseCommand(request, binding, true, digest);
        return new CareerGearPurchasePendingRecovery(Guid.NewGuid(), owner.NormalizedValue, false, ws,
            command, CharacterCareerGearPurchaseTransaction.CommandDigest(command));
    }

    [TestMethod]
    public void Restart_retains_intent_and_stale_clear_does_not_remove_successor()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var first = new FileCareerGearPurchaseRecoveryStore(path);
            Assert.IsTrue(first.TryAdd(pending));
            var restarted = new FileCareerGearPurchaseRecoveryStore(path);
            Assert.IsTrue(restarted.TryRead(new OwnerScope(pending.OriginalOwnerId), pending.WorkspaceId, out var loaded));
            Assert.IsNotNull(loaded);
            Assert.AreEqual(pending.CommandDigest, loaded.CommandDigest);
            Assert.IsFalse(restarted.TryAdd(pending with { EntryId = Guid.NewGuid() }));
            Assert.IsTrue(restarted.TryClear(loaded));
            var successor = pending with { EntryId = Guid.NewGuid() };
            Assert.IsTrue(restarted.TryAdd(successor));
            Assert.IsFalse(first.TryClear(pending));
            Assert.IsTrue(first.TryRead(new OwnerScope(pending.OriginalOwnerId), pending.WorkspaceId, out var found));
            Assert.AreEqual(successor.EntryId, found!.EntryId);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Corrupt_ledger_refuses_reads_and_writes()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var store = new FileCareerGearPurchaseRecoveryStore(path);
            Assert.IsTrue(store.TryAdd(pending));
            string file = Directory.GetFiles(path, "*.json").Single();
            File.WriteAllText(file, "{truncated");
            Assert.IsFalse(store.TryRead(new OwnerScope(pending.OriginalOwnerId), pending.WorkspaceId, out _));
            Assert.IsFalse(store.TryAdd(pending));
            Assert.IsFalse(store.TryClear(pending));
            Assert.AreEqual("{truncated", File.ReadAllText(file));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public void Tampered_command_and_foreign_owner_cannot_clear_pending_intent()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pending = Pending();
            var store = new FileCareerGearPurchaseRecoveryStore(path);
            Assert.IsTrue(store.TryAdd(pending));
            var tampered = pending with { CommandDigest = new string('b', 64) };
            Assert.IsFalse(tampered.IsValid);
            Assert.IsFalse(store.TryClear(tampered));
            Assert.IsTrue(store.TryRead(new OwnerScope("another-owner"), pending.WorkspaceId, out var foreign));
            Assert.IsNull(foreign);
            Assert.IsTrue(store.TryRead(new OwnerScope(pending.OriginalOwnerId), pending.WorkspaceId, out var current));
            Assert.AreEqual(pending.EntryId, current!.EntryId);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [TestMethod]
    public async Task Concurrent_writers_cannot_replace_an_unresolved_intent()
    {
        string path = Path.Combine(Path.GetTempPath(), "gear-recovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = Pending();
            var second = Pending();
            bool[] result = await Task.WhenAll(
                Task.Run(() => new FileCareerGearPurchaseRecoveryStore(path).TryAdd(first)),
                Task.Run(() => new FileCareerGearPurchaseRecoveryStore(path).TryAdd(second)));
            Assert.AreEqual(1, result.Count(x => x));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
