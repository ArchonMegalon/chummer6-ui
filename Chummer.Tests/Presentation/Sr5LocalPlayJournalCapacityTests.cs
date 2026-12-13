using System;
using System.Collections.Generic;
using System.IO;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class Sr5LocalPlayJournalCapacityTests
{
    [TestMethod]
    public void Missing_reads_leave_capacity_for_a_different_owners_first_request()
    {
        WithJournal((directory, journal) =>
        {
            for (int i = 0; i < 2048; i++)
                Assert.IsNull(journal.ReadPending("previous-owner", $"missing-{i}"));

            Assert.AreEqual(0, Directory.GetDirectories(directory).Length);
            var request = Request("current-owner", "runner");
            var pending = journal.Prepare("current-owner", "runner", request);
            var reopened = new Sr5LocalPlayJournal(directory);
            Assert.AreEqual(pending, reopened.ReadPending("current-owner", "runner"));
            Assert.IsNull(reopened.ReadPending("previous-owner", "runner"));
            Assert.AreEqual(1, Directory.GetDirectories(directory).Length);
        });
    }

    [TestMethod]
    public void Rejected_first_prepare_and_completion_of_an_absent_intent_allocate_no_scope()
    {
        WithJournal((directory, journal) =>
        {
            var request = Request("current-owner", "runner");
            Assert.ThrowsExactly<InvalidDataException>(() => journal.Prepare("different-owner", "runner", request));
            var pending = new Sr5LocalPlayPending("current-owner", "runner", request.OperationId!,
                "", "", DateTimeOffset.UnixEpoch);
            Assert.ThrowsExactly<FileNotFoundException>(() => journal.Complete(pending, null!));
            Assert.AreEqual(0, Directory.GetDirectories(directory).Length);
        });
    }

    [TestMethod]
    public void A_full_store_can_report_an_absent_scope_and_reopen_its_existing_intent()
    {
        WithJournal((directory, journal) =>
        {
            var pending = journal.Prepare("owner", "existing", Request("owner", "existing"));
            for (int i = 1; i < 1024; i++)
                Directory.CreateDirectory(Path.Combine(directory, $"occupied-{i}"));

            Assert.IsNull(journal.ReadPending("owner", "new"));
            Assert.ThrowsExactly<IOException>(() => journal.Prepare("owner", "new", Request("owner", "new")));
            Assert.AreEqual(pending, new Sr5LocalPlayJournal(directory).ReadPending("owner", "existing"));
            Assert.AreEqual(1024, Directory.GetDirectories(directory).Length);
        });
    }

    [TestMethod]
    public void Missing_reads_obey_the_shared_lock_and_reject_a_damaged_character_path()
    {
        WithJournal((directory, journal) =>
        {
            Assert.IsNull(journal.ReadPending("owner", "runner"));
            using (new FileStream(Path.Combine(directory, "store.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.ThrowsExactly<IOException>(() => journal.ReadPending("owner", "runner"));
            Assert.IsNull(journal.ReadPending("owner", "runner"));

            var pending = journal.Prepare("owner", "runner", Request("owner", "runner"));
            var scope = Directory.GetDirectories(directory)[0];
            var retained = scope + ".retained";
            Directory.Move(scope, retained);
            File.WriteAllText(scope, "unexpected file");
            Assert.ThrowsExactly<IOException>(() => journal.ReadPending("owner", "runner"));
            Assert.AreEqual("unexpected file", File.ReadAllText(scope));
            File.Delete(scope);
            Directory.Move(retained, scope);
            Assert.AreEqual(pending, journal.ReadPending("owner", "runner"));
        });
    }

    private static SessionPatchRequest Request(string owner, string runner)
    {
        var version = new CharacterVersionReference(runner, "1", "sr5", "runtime");
        return new("overlay", version, [new("event", "overlay", version, "device", owner, 1,
            SessionEventTypes.ResourceSpend, new Dictionary<string, RulesetCapabilityValue>
            { ["trackerId"] = new("string", StringValue: "edge"), ["amount"] = new("integer", IntegerValue: 1) },
            DateTimeOffset.UnixEpoch)]) { OperationId = Guid.NewGuid().ToString("N") };
    }

    private static void WithJournal(Action<string, Sr5LocalPlayJournal> test)
    {
        var directory = Directory.CreateTempSubdirectory("chummer-play-journal-");
        try { test(directory.FullName, new Sr5LocalPlayJournal(directory.FullName)); }
        finally { directory.Delete(recursive: true); }
    }
}
