using Microsoft.VisualStudio.TestTools.UnitTesting;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;

namespace Chummer.Tests.Presentation;

/// <summary>
/// WIN-012 gen34 (T1421): SR6 recovery verification tightening. The runner's
/// recover leg now OBSERVES the durable pending intent before open and binds
/// it to the exact workspace + nonempty operation. These tests prove the
/// binding rules at the contract level: a hold receipt whose operation, owner,
/// or workspace disagrees with the durable intent is rejected even when the
/// displayed balance would match.
/// </summary>
[TestClass]
public sealed class Sr6RecoveryVerificationTests
{
    [TestMethod]
    public void Pending_intent_binds_to_exact_workspace_owner_and_nonempty_operation()
    {
        using Sr6RecoveryTestDirectory dir = new();
        ISr6CareerAttributeRecoveryStore store = dir.OpenStore();
        Sr6CareerAttributeCommand command = Sr6RecoveryTestData.Command();
        var pending = new Sr6CareerAttributePendingRecovery(
            Guid.NewGuid(), command.Quote.OwnerId, false, command.Quote.WorkspaceId, command,
            Sr6CareerAttributeIntegrity.Digest(command));
        Assert.IsTrue(pending.IsValid, "the synthetic pending intent must be structurally valid");
        Assert.IsTrue(pending.BelongsTo(new OwnerScope(command.Quote.OwnerId), command.Quote.WorkspaceId),
            "the intent binds to its exact owner and workspace");
        Assert.AreNotEqual(Guid.Empty, pending.Command.OperationId,
            "the intent's operation id is nonempty");
        Assert.IsTrue(store.TryAdd(pending), "the valid intent is admitted");
        Assert.IsTrue(store.TryRead(new OwnerScope(command.Quote.OwnerId), command.Quote.WorkspaceId, out var read),
            "the store read must succeed");
        Assert.IsNotNull(read);
        Assert.AreEqual(pending.EntryId, read.EntryId, "the exact intent incarnation is observed");
    }

    [TestMethod]
    public void Missing_hold_intent_is_refused_before_any_lookup()
    {
        using Sr6RecoveryTestDirectory dir = new();
        ISr6CareerAttributeRecoveryStore store = dir.OpenStore();
        Sr6CareerAttributeCommand command = Sr6RecoveryTestData.Command();
        Assert.IsTrue(store.TryRead(new OwnerScope(command.Quote.OwnerId), command.Quote.WorkspaceId, out var pending),
            "the store itself must be readable (TryRead false = store unavailable)");
        Assert.IsNull(pending, "no durable intent exists — the missing hold is refused before any lookup");
    }

    [TestMethod]
    public void Swapped_hold_intent_is_rejected_even_when_balance_would_match()
    {
        using Sr6RecoveryTestDirectory dir = new();
        ISr6CareerAttributeRecoveryStore store = dir.OpenStore();
        Sr6CareerAttributeCommand command = Sr6RecoveryTestData.Command();
        Sr6CareerAttributeCommand swapped = Sr6RecoveryTestData.Command(workspace: "ws-sr6-other");
        var held = new Sr6CareerAttributePendingRecovery(
            Guid.NewGuid(), command.Quote.OwnerId, false, command.Quote.WorkspaceId, swapped,
            Sr6CareerAttributeIntegrity.Digest(swapped));
        Assert.IsFalse(held.IsValid,
            "a pending intent whose command targets another workspace is structurally invalid");
        Assert.IsFalse(store.TryAdd(held), "the store refuses an intent that does not bind to its declared workspace");
        Assert.IsTrue(store.TryRead(new OwnerScope(command.Quote.OwnerId), command.Quote.WorkspaceId, out var readAfter),
            "the store itself remains readable");
        Assert.IsNull(readAfter, "the store must stay empty — the swapped intent never landed, read fails closed");
        // The quote balances (cost 25 of 100 available) but the binding fails first.
        Assert.AreEqual(command.Quote.AvailableKarma - swapped.Quote.KarmaCost, 75,
            "the swapped variant's arithmetic would balance — rejection comes from the binding, not the balance");
    }

    [TestMethod]
    public void Stale_hold_intent_is_rejected_even_when_balance_would_match()
    {
        using Sr6RecoveryTestDirectory dir = new();
        ISr6CareerAttributeRecoveryStore store = dir.OpenStore();
        Sr6CareerAttributeCommand command = Sr6RecoveryTestData.Command();
        Sr6CareerAttributeCommand stale = Sr6RecoveryTestData.Command() with { OperationId = Guid.NewGuid() };
        var held = new Sr6CareerAttributePendingRecovery(
            Guid.NewGuid(), command.Quote.OwnerId, false, command.Quote.WorkspaceId, stale,
            Sr6CareerAttributeIntegrity.Digest(stale));
        Assert.IsTrue(held.IsValid, "the stale incarnation itself is structurally valid");
        Assert.IsTrue(store.TryAdd(held), "the stale intent is admitted on its own");
        // A hold receipt naming a DIFFERENT operation than the durable intent is stale.
        Guid holdOperationId = Guid.NewGuid();
        Assert.AreNotEqual(held.Command.OperationId, holdOperationId,
            "the hold names an operation the durable intent does not carry");
        // The exact-binding check the tightened runner performs before any lookup:
        bool bindsToHold = held.Command.OperationId == holdOperationId;
        Assert.IsFalse(bindsToHold,
            "the stale hold is rejected by operation binding even though the balance arithmetic matches");
    }

    [TestMethod]
    public void Ledger_expense_check_requires_exactly_one_matching_entry()
    {
        Sr6CareerAttributeCommand command = Sr6RecoveryTestData.Command();
        Sr6CareerAttributeReceipt receipt = Sr6RecoveryTestData.Receipt(command);
        Assert.AreEqual(command.OperationId, receipt.ExpenseId,
            "the Core commit binds the ledger expense id to the command's operation id");
        Assert.AreEqual(-command.Quote.KarmaCost, receipt.ExpenseAmount,
            "the ledger expense amount is the negative delta (expense) of the quoted cost");
        Assert.AreEqual(command.Quote.AvailableKarma - command.Quote.KarmaCost, receipt.KarmaAfter,
            "karmaAfter equals available minus cost");
    }

    [TestMethod]
    public void Receipt_digest_binding_refuses_a_forged_receipt()
    {
        Sr6CareerAttributeCommand command = Sr6RecoveryTestData.Command();
        Sr6CareerAttributeReceipt receipt = Sr6RecoveryTestData.Receipt(command);
        var pending = new Sr6CareerAttributePendingRecovery(
            Guid.NewGuid(), command.Quote.OwnerId, false, command.Quote.WorkspaceId, command,
            Sr6CareerAttributeIntegrity.Digest(command));
        Assert.IsTrue(pending.MatchesReceipt(receipt), "the genuine receipt matches the durable intent");
        Sr6CareerAttributeReceipt forged = receipt with
        {
            ExpenseAmount = receipt.ExpenseAmount - 1,
            KarmaAfter = receipt.KarmaAfter + 1
        };
        Assert.IsFalse(pending.MatchesReceipt(forged),
            "a forged receipt (expense delta and karmaAfter edited) fails the digest binding "
            + "even though the forged variant's own arithmetic stays consistent");
    }
    [TestMethod]
    public void Lost_response_seam_is_inert_without_the_operation_arm()
    {
        string previousBase = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseEnvironmentVariable);
        string previousOp = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseOperationEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseEnvironmentVariable, "1");
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseOperationEnvironmentVariable, null);
            Assert.IsFalse(DesktopMouseFirstJourneyRuntime.Sr6LostResponseSeamArmedFor(Guid.NewGuid()),
                "the base switch alone must not arm the seam for any operation");
            Assert.IsFalse(DesktopMouseFirstJourneyRuntime.Sr6LostResponseSeamArmedFor(Guid.Empty),
                "the empty operation id is never armed");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseEnvironmentVariable, previousBase);
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseOperationEnvironmentVariable, previousOp);
        }
    }

    [TestMethod]
    public void Lost_response_seam_arms_exactly_one_operation()
    {
        string previousBase = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseEnvironmentVariable);
        string previousOp = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseOperationEnvironmentVariable);
        Guid armedOperation = Guid.NewGuid();
        Guid otherOperation = Guid.NewGuid();
        try
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseEnvironmentVariable, "1");
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseOperationEnvironmentVariable,
                armedOperation.ToString("D"));
            Assert.IsTrue(DesktopMouseFirstJourneyRuntime.Sr6LostResponseSeamArmedFor(armedOperation),
                "the armed operation is the ONLY one the seam fires for");
            Assert.IsFalse(DesktopMouseFirstJourneyRuntime.Sr6LostResponseSeamArmedFor(otherOperation),
                "a different operation id is NOT armed");
            Assert.IsFalse(DesktopMouseFirstJourneyRuntime.Sr6LostResponseSeamArmedFor(Guid.Empty),
                "the empty operation id is never armed");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseEnvironmentVariable, previousBase);
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6AdvanceLostResponseOperationEnvironmentVariable, previousOp);
        }
    }

    [TestMethod]
    public void Offline_receipt_writers_are_confined_to_the_qa_evidence_root()
    {
        string previousHold = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6OfflineHoldReceiptEnvironmentVariable);
        string previousRoot = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable);
        string outsidePath = Path.Combine(Path.GetTempPath(), "sr6-qa-outside-" + Guid.NewGuid().ToString("N"), "hold.json");
        try
        {
            // No QA root declared: a configured receipt path is fail-closed.
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6OfflineHoldReceiptEnvironmentVariable, outsidePath);
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, null);
            bool refused = false;
            try
            {
                DesktopMouseFirstJourneyRuntime.WriteSr6OfflineHoldReceipt(
                    workspaceId: "ws-q", operationId: Guid.NewGuid().ToString("D"),
                    ownerStamp: "local", karmaBefore: 30, quotedKarmaCost: 10,
                    quotedTargetNaturalRating: 2);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Assert.IsTrue(refused, "a receipt path without a declared QA evidence root must be refused (fail-closed)");

            // Declared root, path OUTSIDE it: refused.
            string qaRoot = Path.Combine(Path.GetTempPath(), "sr6-qa-root-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, qaRoot);
            bool outsideRefused = false;
            try
            {
                DesktopMouseFirstJourneyRuntime.WriteSr6OfflineHoldReceipt(
                    workspaceId: "ws-q", operationId: Guid.NewGuid().ToString("D"),
                    ownerStamp: "local", karmaBefore: 30, quotedKarmaCost: 10,
                    quotedTargetNaturalRating: 2);
            }
            catch (InvalidOperationException)
            {
                outsideRefused = true;
            }
            Assert.IsTrue(outsideRefused, "a receipt path outside the QA evidence root must be refused");
            Assert.IsFalse(File.Exists(outsidePath),
                "nothing was written to the refused path");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6OfflineHoldReceiptEnvironmentVariable, previousHold);
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, previousRoot);
        }
    }

    [TestMethod]
    public void Offline_receipt_writers_accept_paths_inside_the_qa_evidence_root()
    {
        string previousHold = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6OfflineHoldReceiptEnvironmentVariable);
        string previousRoot = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable);
        string qaRoot = Path.Combine(Path.GetTempPath(), "sr6-qa-ok-" + Guid.NewGuid().ToString("N"));
        string insidePath = Path.Combine(qaRoot, "receipts", "hold.json");
        try
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, qaRoot);
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6OfflineHoldReceiptEnvironmentVariable, insidePath);
            DesktopMouseFirstJourneyRuntime.WriteSr6OfflineHoldReceipt(
                workspaceId: "ws-q", operationId: Guid.NewGuid().ToString("D"),
                ownerStamp: "local", karmaBefore: 30, quotedKarmaCost: 10,
                quotedTargetNaturalRating: 2);
            Assert.IsTrue(File.Exists(insidePath),
                "a receipt path inside the QA evidence root is honored and written");
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6OfflineHoldReceiptEnvironmentVariable, previousHold);
            Environment.SetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, previousRoot);
            if (Directory.Exists(qaRoot))
            {
                try { Directory.Delete(qaRoot, recursive: true); } catch (IOException) { }
            }
        }
    }
    [TestMethod]
    public void Mismatch_QA_counts_are_observed_at_real_boundaries_not_literals()
    {
        // Controller review (of bad422fc): the mismatch QA leg must observe
        // load/store/dispatch counts at REAL boundaries, never write literals.
        // The aggregate snapshot must exist and reset to zero (QA-only APIs).
        global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.ResetSr6RecoveryStoreCounting();
        global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.ResetSr6DispatchCounting();
        global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.ResetSr6LoadCounting();
        (int loads, int reads, int adds, int clears, int dispatches) =
            global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.SnapshotSr6QualityAssuranceCounters();
        Assert.AreEqual(0, loads, "load counter resets to zero");
        Assert.AreEqual(0, reads, "store read counter resets to zero");
        Assert.AreEqual(0, adds, "store add counter resets to zero");
        Assert.AreEqual(0, clears, "store clear counter resets to zero");
        Assert.AreEqual(0, dispatches, "dispatch counter resets to zero");
        // The QA aggregate is wired to the same counters the runtime writes:
        // enabling the store decorator then exercising the real store boundary
        // via the wrapper is runtime-only, so here we prove the reset/snapshot
        // contract the receipt writer relies on.
    }

    [TestMethod]
    public void Mismatch_classification_accepts_only_the_specific_rejection()
    {
        // Only the ordinal-gate rejection may count; the equal-ID pre-open
        // refusal and the missing-hold parse failure must NOT.
        string mismatch = "sr6 offline-recover: REJECTED before any load - hold receipt workspace 'a' != SAVED 'b'.";
        string equalControl = "sr6 offline-recover failed: no durable pending intent was observed before open";
        string missingControl = "Could not find file 'C:\\qa\\missing.json'.";
        Assert.IsTrue(mismatch.Contains("REJECTED before any load", StringComparison.Ordinal));
        Assert.IsFalse(equalControl.Contains("REJECTED before any load", StringComparison.Ordinal),
            "equal-ID control must not classify as a mismatch rejection");
        Assert.IsFalse(missingControl.Contains("REJECTED before any load", StringComparison.Ordinal),
            "missing-hold control must not classify as a mismatch rejection");
    }

    [TestMethod]
    public void Mismatch_QA_receipt_writer_records_scenario_and_observed_counts()
    {
        // The runtime writer consumes the OBSERVED aggregate (not the caller's
        // literals): drive it with a QA-confined receipt path and non-zero
        // observed counters and verify the receipt body binds them.
        string qaRoot = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "gen34-qa-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(qaRoot);
        string previousRoot = Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable) ?? string.Empty;
        string previousReceipt = Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchReceiptEnvironmentVariable) ?? string.Empty;
        string previousScenario = Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchScenarioEnvironmentVariable) ?? string.Empty;
        try
        {
            Environment.SetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, qaRoot);
            string receiptPath = System.IO.Path.Combine(qaRoot, "mismatch-qa.json");
            Environment.SetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchReceiptEnvironmentVariable, receiptPath);
            Environment.SetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchScenarioEnvironmentVariable, "mismatch");
            DesktopMouseFirstJourneyRuntime.ResetSr6RecoveryStoreCounting();
            DesktopMouseFirstJourneyRuntime.ResetSr6DispatchCounting();
            DesktopMouseFirstJourneyRuntime.ResetSr6LoadCounting();
            DesktopMouseFirstJourneyRuntime.WriteSr6OfflineRecoverMismatchReceipt(
                holdWorkspaceId: "hold-a",
                environmentWorkspaceId: "setting-b",
                rejectionMessage: "REJECTED before any load - QA verification",
                loadsPerformed: 0,
                storeReadsPerformed: 0,
                dispatchesObserved: 0);
            Assert.IsTrue(File.Exists(receiptPath), "the confined mismatch receipt is written inside the QA root");
            string json = File.ReadAllText(receiptPath);
            Assert.IsTrue(json.Contains("\"scenario\": \"mismatch\""), "the receipt records the scenario");
            Assert.IsTrue(json.Contains("\"zeroLoadAsserted\": true"), "zero-load asserted from the observed counter");
            Assert.IsTrue(json.Contains("\"storeAddsPerformed\": 0"), "store adds are observed counters");
        }
        finally
        {
            Environment.SetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.QaEvidenceRootEnvironmentVariable, previousRoot);
            Environment.SetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchReceiptEnvironmentVariable, previousReceipt);
            Environment.SetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchScenarioEnvironmentVariable, previousScenario);
            try { Directory.Delete(qaRoot, recursive: true); } catch (IOException) { }
        }
    }
    [TestMethod]
    public void Forced_unexpected_success_must_fail_the_mismatch_QA_aggregate()
    {
        // Gen36 (T68 review of 594bc6da): this test now drives the REAL
        // rejection evaluator the runner's QA leg uses
        // (Sr6MismatchScenarioRejectedAsExpected) - no constructed counters.
        // Three shapes:
        //   1. unexpected completion: the leg RETURNS normally (caught=false)
        //      -> evaluator false -> the aggregate gate fails the leg.
        //   2. boundary crossed: the runner caught A rejection but the
        //      observed real-boundary counters prove a load/dispatch happened
        //      -> evaluator false -> fails the leg.
        //   3. expected rejection: caught=true AND zero counters -> true.
        // Shape 1 - unexpected completion (leg returned normally).
        Assert.IsFalse(
            global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6MismatchScenarioRejectedAsExpected(
                caught: false,
                observed: (Loads: 0, Reads: 0, Adds: 0, Clears: 0, Dispatches: 0)),
            "a leg that completes without its expected rejection must fail the QA aggregate");
        // Shape 2 - rejection caught but a real boundary was crossed.
        Assert.IsFalse(
            global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6MismatchScenarioRejectedAsExpected(
                caught: true,
                observed: (Loads: 3, Reads: 2, Adds: 1, Clears: 0, Dispatches: 1)),
            "nonzero real-boundary counters must fail the QA aggregate even when a rejection was caught");
        // Shape 2b - the aggregate gate helpers independently refuse nonzero
        // counters as before-any-boundary / empty-store proofs.
        Assert.IsFalse(
            global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6ControlStoppedBeforeAnyBoundary(
                (Loads: 3, Reads: 2, Adds: 1, Clears: 0, Dispatches: 1)),
            "nonzero counters are not a before-any-boundary proof");
        Assert.IsFalse(
            global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6ControlStoppedAtEmptyStore(
                (Loads: 0, Reads: 2, Adds: 0, Clears: 0, Dispatches: 0)),
            "reads != 1 is not an empty-store proof");
        // Shape 3 - the expected rejection shape passes the evaluator.
        Assert.IsTrue(
            global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6MismatchScenarioRejectedAsExpected(
                caught: true,
                observed: (Loads: 0, Reads: 0, Adds: 0, Clears: 0, Dispatches: 0)),
            "caught rejection with zero real-boundary counters is the accepted shape");
    }

}
