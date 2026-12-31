#nullable enable annotations

using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System;
using System.Globalization;
using System.Xml.Linq;
using System.Reflection;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Campaign.Contracts;
using Chummer.Desktop.Runtime;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Application.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Api;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Chummer.Run.Contracts.Billing;
using Chummer.Presentation.Shell;
using Chummer.Rulesets.Hosting.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public class CharacterOverviewPresenterTests
{
    private static readonly string[] LegacyUiControlIds = LegacyUiControlCatalog.All.ToArray();
    private const string CareerKarmaExpenseXml = "<character><name>Karma Runner</name><alias>KARMA</alias><metatype>Human</metatype><buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion><created>True</created><karma>10</karma><nuyen>0</nuyen><expenses><expense><guid>65da27db-24a8-4b6e-b42c-30f4bb13a4f8</guid><date>2081-05-12T14:30:00</date><amount>1.9</amount><reason>Run reward</reason><type>Karma</type><refund>False</refund><forcecareervisible>False</forcecareervisible><undo><karmatype>ManualAdd</karmatype><extra>keep</extra></undo></expense></expenses></character>";

    [TestMethod]
    public async Task Career_attribute_advancement_rejects_authoritative_SR6_even_when_summary_says_SR5()
    {
        var client = new FakeChummerClient();
        var id = new CharacterWorkspaceId("ws-edition-guard");
        client.SeedWorkspace(id.Value, "Edition runner", "SR6", rulesetId: RulesetDefaults.Sr5,
            contentRevision: 7, savedRevision: 7);
        client.SeedDocument(id.Value, CareerKarmaExpenseXml, RulesetDefaults.Sr6);
        WorkspaceDocument before = client.GetDocument(id.Value);
        using var presenter = new CharacterOverviewPresenter(client);
        await presenter.LoadAsync(id, CancellationToken.None);

        Assert.IsNull(await presenter.PrepareCareerAttributeAdvanceAsync(CancellationToken.None));
        StringAssert.Contains(presenter.State.Error ?? "", "SR5 only");
        var request = new CareerAttributeAdvanceRequest(id, 7, null!, "logical", "source", "rules",
            true, Guid.NewGuid(), new DateTime(2081, 5, 12));
        Assert.IsNull(await presenter.ApplyCareerAttributeAdvanceAsync(request, CancellationToken.None));
        StringAssert.Contains(presenter.State.Error ?? "", "SR5 only");
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(before, client.GetDocument(id.Value));
        Assert.AreEqual(7L, client.GetWorkspaceItem(id.Value).ContentRevision);
    }

    [TestMethod]
    public async Task Displayed_owner_context_is_issued_by_the_read_not_the_next_gesture()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        OwnerContextStamp beforeLoad = client.CaptureOwnerContext();

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);

        Assert.AreEqual(beforeLoad, presenter.State.DisplayOwnerContext,
            "A successful bound display must retain the authority of its actual reads.");
        string serialized = JsonSerializer.Serialize(presenter.State);
        Assert.DoesNotContain(nameof(CharacterOverviewState.DisplayOwnerContext), serialized);
        Assert.DoesNotContain(beforeLoad.AuthorityInstanceId, serialized);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Displayed_owner_context_prevents_old_view_mutating_identical_other_owner_workspace(bool returnToOwnerA)
    {
        // The fixture deliberately exposes identical workspace identity, revision
        // and bytes under either owner. Only real owner authority can fence this.
        OwnerBoundFakeChummerClient client = new();
        WorkspaceCollectionMutationRequest request = SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        CharacterOverviewState rendered = presenter.State;
        WorkspaceDocument before = client.GetDocument("ws-owner-bound");
        if (returnToOwnerA) client.TransitionAwayAndBack();
        else client.TransitionToOwnerB();

        await presenter.ApplyCollectionMutationAsync(request, CancellationToken.None);

        Assert.AreEqual(0, client.ReplaceWorkspaceCalls,
            "Click-time capture must not authorize a view rendered before an owner transition.");
        Assert.AreSame(before, client.GetDocument("ws-owner-bound"));
        Assert.AreEqual(5L, client.GetWorkspaceItem("ws-owner-bound").ContentRevision);
        Assert.AreEqual(rendered.DisplayOwnerContext, client.LastBoundReadOwner);
    }

    [TestMethod]
    public async Task Displayed_owner_context_is_absent_for_unbound_client()
    {
        FakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);

        Assert.IsNull(presenter.State.DisplayOwnerContext);
    }

    [TestMethod]
    public async Task Generic_xml_mutation_carries_one_owner_stamp_from_read_through_replace()
    {
        OwnerBoundFakeChummerClient client = new();
        WorkspaceCollectionMutationRequest request = SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        WorkspaceDocument before = client.GetDocument("ws-owner-bound");
        OwnerContextStamp original = presenter.State.DisplayOwnerContext!.Value;
        client.AfterBoundRead = client.TransitionAwayAndBack;

        await presenter.ApplyCollectionMutationAsync(request, CancellationToken.None);

        // A later live check is required to retire a stale display, but must not
        // become replacement write authority. Assert the actual call arguments.
        Assert.AreEqual(original, client.LastBoundReadOwner);
        Assert.AreEqual(original, client.LastBoundReplaceOwner);
        Assert.AreNotEqual(original, client.CaptureOwnerContext());
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls, "An owner ABA between read and replace must not mutate.");
        Assert.AreSame(before, client.GetDocument("ws-owner-bound"));
        Assert.IsNull(presenter.State.WorkspaceId);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Reload");
    }

    [TestMethod]
    public async Task Bound_collection_keeps_pre_intent_owner_stamp_and_reports_joined_non_dispatch()
    {
        OwnerBoundFakeChummerClient client = new();
        WorkspaceCollectionMutationRequest request = SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        OwnerContextStamp original = presenter.State.DisplayOwnerContext
            ?? throw new AssertFailedException("The actual load did not issue displayed owner authority.");
        client.TransitionAwayAndBack(); // Represents a picker/host-intent wait before presenter entry.

        OwnerBoundWorkspaceMutationDispatch dispatch = await presenter.ApplyCollectionMutationAsync(
            request, original, CancellationToken.None);

        Assert.AreEqual(OwnerBoundWorkspaceMutationDispatch.NotDispatched, dispatch);
        Assert.AreEqual(original, client.LastBoundReadOwner);
        Assert.AreNotEqual(original, client.CaptureOwnerContext());
        Assert.IsNull(client.LastBoundReplaceOwner);
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(5L, client.GetWorkspaceItem("ws-owner-bound").ContentRevision);
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("core-failure")]
    [DataRow("post-commit-failure")]
    public async Task Bound_collection_dispatch_signal_is_not_a_success_or_commit_receipt(string outcome)
    {
        OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = outcome };
        WorkspaceCollectionMutationRequest request = SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);

        OwnerBoundWorkspaceMutationDispatch dispatch = await presenter.ApplyCollectionMutationAsync(
            request, presenter.State.DisplayOwnerContext
                ?? throw new AssertFailedException("The actual load did not issue displayed owner authority."), CancellationToken.None);

        Assert.AreEqual(OwnerBoundWorkspaceMutationDispatch.Dispatched, dispatch, presenter.State.Error);
        Assert.AreEqual(outcome == "core-failure" ? 5L : 6L,
            client.GetWorkspaceItem("ws-owner-bound").ContentRevision);
        if (outcome == "success") Assert.IsNull(presenter.State.Error);
        else StringAssert.Contains(presenter.State.Error ?? string.Empty, "Synthetic dispatched");
    }

    [TestMethod]
    public async Task Bound_collection_does_not_fabricate_local_authority_for_remote_client()
    {
        FakeChummerClient client = new();
        WorkspaceCollectionMutationRequest request = SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        OwnerContextStamp original = new(new OwnerScope("owner-a"), "test-authority", 0);

        OwnerBoundWorkspaceMutationDispatch dispatch = await presenter.ApplyCollectionMutationAsync(
            request, original, CancellationToken.None);

        Assert.AreEqual(OwnerBoundWorkspaceMutationDispatch.NotDispatched, dispatch);
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        await presenter.ApplyCollectionMutationAsync(request, CancellationToken.None);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls, "The existing remote-owned path must remain available.");
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task Pre_canceled_bound_collection_joins_without_entering_client_dispatch()
    {
        OwnerBoundFakeChummerClient client = new();
        WorkspaceCollectionMutationRequest request = SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        OwnerContextStamp original = presenter.State.DisplayOwnerContext
            ?? throw new AssertFailedException("The actual load did not issue displayed owner authority.");
        client.ClearBoundObservations();
        using CancellationTokenSource canceled = new();
        canceled.Cancel();

        OwnerBoundWorkspaceMutationDispatch dispatch = await presenter.ApplyCollectionMutationAsync(
            request, original, canceled.Token);

        Assert.AreEqual(OwnerBoundWorkspaceMutationDispatch.NotDispatched, dispatch);
        Assert.IsNull(client.LastBoundReadOwner);
        Assert.IsNull(client.LastBoundReplaceOwner);
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(5L, client.GetWorkspaceItem("ws-owner-bound").ContentRevision);
    }

    [TestMethod]
    [DataRow(true, "post-commit-failure")]
    [DataRow(false, "post-commit-failure")]
    [DataRow(true, "post-commit-cancel")]
    [DataRow(false, "post-commit-cancel")]
    public async Task Career_reward_committed_then_fault_retains_identity_and_reconciles_without_another_write(bool karma, string fault)
    {
        OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = fault };
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        Guid operationId = Guid.NewGuid();
        CareerRewardApplyResult result = await ApplyReward(presenter, owner, id, 5, operationId, karma);

        Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
        Assert.AreEqual(operationId, result.OperationId);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(owner, client.LastBoundReplaceOwner);
        Assert.AreEqual(5L, client.LastReplaceExpectedContentRevision);
        Assert.AreEqual(6L, client.GetWorkspaceItem(id.Value).ContentRevision);
        var xml = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content);
        Assert.AreEqual("3", xml.Root!.Element(karma ? "karma" : "nuyen")!.Value);
        Assert.AreEqual(1, xml.Root.Element("expenses")!.Elements("expense").Count());

        Assert.AreEqual(result, await ApplyReward(presenter, owner, id, 5, operationId, karma));
        // Closing/reopening and preparing the newer revision must not permit a fresh reward.
        await presenter.LoadAsync(id, CancellationToken.None);
        Assert.AreEqual(result, presenter.GetPendingCareerReward(owner, id));
        Assert.AreEqual(result, await ApplyReward(presenter, owner, id, 6, Guid.NewGuid(), karma));
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);

        CareerRewardApplyResult checkedResult = await presenter.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None);
        Assert.AreEqual(CareerRewardApplyStatus.Confirmed, checkedResult.Status);
        Assert.AreEqual(operationId, checkedResult.OperationId);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls, "Reconciliation is a read, never a replay.");
        Assert.AreEqual(3L, client.GetWorkspaceItem(id.Value).SavedRevision, "No checkpoint was requested.");
        Assert.AreEqual(checkedResult, await ApplyReward(presenter, owner, id, 5, operationId, karma));

        // A read-only confirmation also remains pending until the current UI acknowledges it.
        Assert.AreEqual(checkedResult, presenter.GetPendingCareerReward(owner, id));
        Assert.AreEqual(checkedResult, await ApplyPreparedReward(presenter, owner, karma));
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.IsTrue(presenter.AcknowledgeCareerReward(owner, id, operationId));
        Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, operationId));
        Assert.IsNull(presenter.GetPendingCareerReward(owner, id));
        client.BoundReplacementOutcome = "success";
        CareerRewardApplyResult next = await ApplyPreparedReward(presenter, owner, karma);
        Assert.AreEqual(CareerRewardApplyStatus.Confirmed, next.Status);
        Assert.AreNotEqual(operationId, next.OperationId);
        Assert.AreEqual(next, presenter.GetPendingCareerReward(owner, id));
        Assert.AreEqual(2, client.ReplaceWorkspaceCalls);
        xml = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content);
        Assert.AreEqual("6", xml.Root!.Element(karma ? "karma" : "nuyen")!.Value);
        Assert.AreEqual(2, xml.Root.Element("expenses")!.Elements("expense").Count());
    }

    [TestMethod]
    [DataRow(true, "validation")]
    [DataRow(false, "validation")]
    [DataRow(true, "cancel")]
    [DataRow(false, "cancel")]
    [DataRow(true, "revision")]
    [DataRow(false, "revision")]
    [DataRow(true, "owner")]
    [DataRow(false, "owner")]
    [DataRow(true, "workspace")]
    [DataRow(false, "workspace")]
    public async Task Career_reward_pre_dispatch_refusal_does_not_write(bool karma, string reason)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        WorkspaceDocument original = client.GetDocument(id.Value);
        using CancellationTokenSource cancelled = new();
        if (reason == "cancel") cancelled.Cancel();
        if (reason == "owner") client.TransitionAwayAndBack();
        CareerRewardApplyResult result = await ApplyReward(presenter, owner,
            reason == "workspace" ? new("other-runner") : id,
            reason == "revision" ? 4 : 5, Guid.NewGuid(), karma, cancelled.Token,
            amount: reason == "validation" ? -1 : 3);
        Assert.AreEqual(CareerRewardApplyStatus.Refused, result.Status);
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        Assert.AreSame(original, client.GetDocument(id.Value));
    }

    [TestMethod]
    [DataRow(true, "different-expense")]
    [DataRow(false, "different-expense")]
    [DataRow(true, "later-revision")]
    [DataRow(false, "later-revision")]
    [DataRow(true, "owner-aba")]
    [DataRow(false, "owner-aba")]
    [DataRow(true, "read-failure")]
    [DataRow(false, "read-failure")]
    public async Task Career_reward_inspection_without_exact_original_proof_remains_uncertain(bool karma, string change)
    {
        OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        Guid operationId = Guid.NewGuid();
        await ApplyReward(presenter, owner, id, 5, operationId, karma);
        if (change == "different-expense")
        {
            WorkspaceDocument document = client.GetDocument(id.Value);
            var xml = System.Xml.Linq.XDocument.Parse(document.Content);
            xml.Root!.Element("expenses")!.Element("expense")!.Element("guid")!.Value = Guid.NewGuid().ToString("D");
            client.SeedDocument(id.Value, document with { State = document.State with { Payload = xml.ToString() } });
        }
        if (change == "later-revision")
            client.SeedWorkspace(id.Value, "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5, contentRevision: 7, savedRevision: 3);
        if (change == "owner-aba") client.TransitionAwayAndBack();
        if (change == "read-failure") client.ThrowGetWorkspaceId = id.Value;
        CareerRewardApplyResult result = await presenter.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None);
        Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        if (change == "owner-aba")
        {
            await presenter.LoadAsync(id, CancellationToken.None);
            var freshOwner = presenter.State.DisplayOwnerContext!.Value;
            result = await ApplyReward(presenter, freshOwner, id, 6, Guid.NewGuid(), karma);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status, "Owner ABA cannot erase the pending attempt.");
            Assert.AreEqual(operationId, result.OperationId);
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Career_reward_single_flight_joins_duplicate_and_fresh_commands(bool karma)
    {
        OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AfterBoundWorkspaceRead = async () => { entered.TrySetResult(true); await release.Task; };
        Guid operationId = Guid.NewGuid();
        Task<CareerRewardApplyResult> first = ApplyReward(presenter, owner, id, 5, operationId, karma);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<CareerRewardApplyResult> second = ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), karma);
        Assert.IsFalse(second.IsCompleted);
        release.SetResult(true);
        CareerRewardApplyResult result = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(result, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(operationId, result.OperationId);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public async Task Career_reward_confirmed_receipt_survives_postcommit_cancellation_or_owner_change(bool karma, bool ownerChanged)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        using CancellationTokenSource cancelled = new();
        client.AfterBoundReplace = ownerChanged ? client.TransitionToOwnerB : cancelled.Cancel;
        CareerRewardApplyResult result = await ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), karma, cancelled.Token);
        Assert.AreEqual(CareerRewardApplyStatus.Confirmed, result.Status);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(6L, client.GetWorkspaceItem(id.Value).ContentRevision);
        if (ownerChanged) Assert.AreNotEqual(owner, presenter.State.DisplayOwnerContext);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Career_reward_prepare_does_not_publish_an_editor_after_owner_ABA(bool karma)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        client.AfterBoundRead = client.TransitionAwayAndBack;
        object? editor = karma
            ? await presenter.PrepareCareerManualKarmaEditAsync(CancellationToken.None)
            : (object?)await presenter.PrepareCareerManualNuyenEditAsync(CancellationToken.None);
        Assert.IsNull(editor);
        Assert.AreEqual(owner, client.LastBoundReadOwner);
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Career_reward_late_confirmation_requires_one_acknowledgment_before_a_distinct_reward(bool karma)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AfterBoundReplacement = async () => { entered.TrySetResult(true); await release.Task; };
        Guid firstId = Guid.NewGuid();
        Task<CareerRewardApplyResult> pending = ApplyReward(presenter, owner, id, 5, firstId, karma);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(CareerRewardApplyStatus.Uncertain, presenter.GetPendingCareerReward(owner, id)!.Status);
        Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, firstId));
        release.SetResult(true);
        CareerRewardApplyResult confirmed = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(CareerRewardApplyStatus.Confirmed, confirmed.Status);

        // Reopening/preparing the runner is not acknowledgment, even after a late receipt.
        await presenter.LoadAsync(id, CancellationToken.None);
        Assert.AreEqual(confirmed, presenter.GetPendingCareerReward(owner, id));
        Assert.AreEqual(confirmed, await ApplyReward(presenter, owner, id, 6, Guid.NewGuid(), karma));
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        bool[] acknowledgments = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => presenter.AcknowledgeCareerReward(owner, id, firstId))));
        Assert.AreEqual(1, acknowledgments.Count(accepted => accepted));
        Assert.IsNull(presenter.GetPendingCareerReward(owner, id));
        Assert.AreEqual(confirmed, await ApplyReward(presenter, owner, id, 5, firstId, karma));

        client.AfterBoundReplacement = null;
        CareerRewardApplyResult next = await ApplyPreparedReward(presenter, owner, karma);
        Assert.AreEqual(CareerRewardApplyStatus.Confirmed, next.Status);
        Assert.AreNotEqual(firstId, next.OperationId);
        Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, firstId), "A stale close/duplicate acknowledgment cannot clear the next entry.");
        Assert.AreEqual(next, presenter.GetPendingCareerReward(owner, id));
        Assert.AreEqual(2, client.ReplaceWorkspaceCalls);
        var xml = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content);
        Assert.AreEqual("6", xml.Root!.Element(karma ? "karma" : "nuyen")!.Value);
        Assert.AreEqual(2, xml.Root.Element("expenses")!.Elements("expense").Count());
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("workspace")]
    public async Task Career_reward_acknowledgment_rejects_stale_context_without_losing_confirmation(string transition)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        CareerRewardApplyResult confirmed = await ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), true);
        if (transition == "owner")
        {
            client.TransitionAwayAndBack();
            await presenter.LoadAsync(id, CancellationToken.None);
        }
        else
        {
            // Arrange a saved snapshot so the existing dirty-workspace guard permits
            // switching. This presenter seam test covers acknowledgment, not saving.
            WorkspaceListItem saved = client.GetWorkspaceItem(id.Value);
            client.SeedWorkspace(id.Value, saved.Summary.Name, saved.Summary.Alias,
                rulesetId: saved.RulesetId, contentRevision: saved.ContentRevision,
                savedRevision: saved.ContentRevision);
            await presenter.LoadAsync(id, CancellationToken.None);
            client.SeedWorkspace("other-reward-runner", "Other", "OTHER", rulesetId: RulesetDefaults.Sr5);
            client.SeedDocument("other-reward-runner", client.GetDocument(id.Value));
            await presenter.LoadAsync(new CharacterWorkspaceId("other-reward-runner"), CancellationToken.None);
            Assert.AreEqual(new CharacterWorkspaceId("other-reward-runner"), presenter.State.WorkspaceId,
                "The stale-view test must successfully switch to the other runner before acknowledgment.");
        }
        Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, confirmed.OperationId));
        Assert.IsNull(presenter.GetPendingCareerReward(owner, id));
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp current = presenter.State.DisplayOwnerContext!.Value;
        Assert.AreEqual(confirmed, presenter.GetPendingCareerReward(current, id));
        Assert.IsFalse(presenter.AcknowledgeCareerReward(current, id, Guid.NewGuid()));
        Assert.IsTrue(presenter.AcknowledgeCareerReward(current, id, confirmed.OperationId),
            "A freshly authorized view of the same account may acknowledge its known commit.");
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Career_reward_explicit_CAS_conflict_refreshes_without_replay_and_allows_new_confirmation(bool karma)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        WorkspaceDocument original = client.GetDocument(id.Value);
        client.AfterBoundRead = () =>
        {
            client.AfterBoundRead = null;
            // A different writer wins between the bound read and the actual store CAS.
            client.SeedWorkspace(id.Value, "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5, contentRevision: 6, savedRevision: 3);
        };
        Guid refusedId = Guid.NewGuid();
        CareerRewardApplyResult refused = await ApplyReward(presenter, owner, id, 5, refusedId, karma);
        Assert.AreEqual(WorkspaceOperationOutcome.Conflict, client.LastBoundResult!.OperationOutcome);
        Assert.AreEqual(CareerRewardApplyStatus.Refused, refused.Status);
        Assert.AreSame(original, client.GetDocument(id.Value), "The rejected replacement did not commit.");
        Assert.AreEqual(6L, presenter.State.ContentRevision, "The winning revision is refreshed for review.");
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls, "Refresh cannot replay the request.");
        Assert.AreEqual(refused, await ApplyReward(presenter, owner, id, 5, refusedId, karma));
        Assert.IsNull(presenter.GetPendingCareerReward(owner, id));
        CareerRewardApplyResult next = await ApplyPreparedReward(presenter, owner, karma);
        Assert.AreEqual(CareerRewardApplyStatus.Confirmed, next.Status);
        Assert.AreNotEqual(refusedId, next.OperationId);
        Assert.AreEqual(2, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(6L, client.LastReplaceExpectedContentRevision);
        Assert.AreEqual(7L, client.GetWorkspaceItem(id.Value).ContentRevision);
        var xml = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content);
        Assert.AreEqual(1, xml.Root!.Element("expenses")!.Elements("expense").Count());
    }

    [TestMethod]
    [DataRow("unknown-failure")]
    [DataRow("unavailable")]
    [DataRow("conflict-with-receipt")]
    [DataRow("empty-success")]
    [DataRow("wrong-workspace")]
    [DataRow("wrong-revision")]
    [DataRow("contradictory-success")]
    public async Task Career_reward_unknown_or_malformed_canonical_result_stays_uncertain(string outcome)
    {
        OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = outcome };
        SeedOwnerBoundWorkspace(client);
        using var presenter = CreateRewardPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        CareerRewardApplyResult result = await ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), true);
        Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
        Assert.AreEqual(6L, client.GetWorkspaceItem(id.Value).ContentRevision, "The store committed despite the ambiguous response.");
        await presenter.LoadAsync(id, CancellationToken.None);
        Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, result.OperationId));
        Assert.AreEqual(result, await ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), true));
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(result, presenter.GetPendingCareerReward(owner, id));
    }

    private static async Task<CareerRewardApplyResult> ApplyPreparedReward(CharacterOverviewPresenter presenter, OwnerContextStamp owner, bool karma)
    {
        if (karma)
        {
            CareerManualKarmaEditorState? editor = await presenter.PrepareCareerManualKarmaEditAsync(CancellationToken.None);
            Assert.IsNotNull(editor);
            return await presenter.ApplyCareerManualKarmaEditAsync(new(editor.WorkspaceId, editor.ContentRevision, editor.Karma,
                CharacterCareerManualKarmaAction.Gain, 3, "Next reward", new DateTime(2081, 5, 13), false, false, false), owner, CancellationToken.None);
        }
        CareerManualNuyenEditorState? nuyen = await presenter.PrepareCareerManualNuyenEditAsync(CancellationToken.None);
        Assert.IsNotNull(nuyen);
        return await presenter.ApplyCareerManualNuyenEditAsync(new(nuyen.WorkspaceId, nuyen.ContentRevision, nuyen.Nuyen,
            CharacterCareerManualNuyenAction.Gain, 3, 100m, "Next reward", new DateTime(2081, 5, 13), false, false, false), owner, CancellationToken.None);
    }

    [TestMethod]
    public async Task Restart_with_unresolved_intent_surfaces_uncertain_without_replaying_and_new_dispatch_is_fresh()
    {
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();

            CareerRewardApplyResult result = await ApplyReward(first, owner, id, 5, operationId, karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls, "Exactly one dispatch happened before the restart.");

            // The intent must have been durable while the first presenter was alive.
            Assert.IsTrue(store.TryRead(owner.Owner, id, out _), "The intent is durable, not only in memory.");

            // Process restart: a new presenter over the same durable store; memory empty.
            client.BoundReplacementOutcome = "success";
            using CharacterOverviewPresenter restarted = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await restarted.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp restartedOwner = restarted.State.DisplayOwnerContext!.Value;
            Assert.AreEqual(owner, restartedOwner);

            // The uncertain dialog reappears from the durable surface, read-only.
            CareerRewardApplyResult? surfaced = restarted.GetPendingCareerReward(restartedOwner, id);
            Assert.IsNotNull(surfaced);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, surfaced.Status);
            Assert.AreEqual(operationId, surfaced.OperationId);

            // No blind replay: the lost operation is attributed read-only by the
            // recovery flow (post-commit-failure left revision advanced to 6, but the
            // replacement was recorded pre-dispatch, so attribution succeeds and
            // clears the intent), and a fresh authorized dispatch may then proceed.
            CareerRewardApplyResult? recovered = await restarted.RecoverPendingCareerRewardAsync(restartedOwner, CancellationToken.None);
            Assert.IsNotNull(recovered);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, recovered.Status,
                "The recorded replacement proves the original committed; recovery attributes it read-only.");
            Assert.AreEqual(operationId, recovered.OperationId);

            // The retained confirmed reward must be explicitly acknowledged before a
            // fresh dispatch: while a confirmed-but-unacknowledged attempt exists,
            // applying again returns that exact retained result (no double recording).
            Assert.IsTrue(restarted.AcknowledgeCareerReward(restartedOwner, id, operationId),
                "The recovered confirmed result is acknowledged.");

            // A new, freshly authorized dispatch on the current revision is a new
            // operation, not a replay of the lost one. Prepared flow binds the current
            // editor state and revision.
            CareerRewardApplyResult next = await ApplyPreparedReward(restarted, restartedOwner, karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, next.Status, next.Message ?? "(no message)");
            Assert.AreNotEqual(operationId, next.OperationId);
            Assert.AreEqual(2, client.ReplaceWorkspaceCalls, "The new dispatch is fresh; the uncertain one is never re-sent.");
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Durable_intent_that_cannot_be_written_refuses_the_dispatch_entirely()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        string blocked = Path.Combine(Path.GetTempPath(), "chummer-career-blocked-" + Guid.NewGuid().ToString("N") + "-file");
        File.WriteAllText(blocked, "not a directory");
        try
        {
            using CharacterOverviewPresenter presenter = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(blocked));
            CharacterWorkspaceId id = new("ws-owner-bound");
            await presenter.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;

            CareerRewardApplyResult result = await ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Refused, result.Status);
            Assert.AreEqual(0, client.ReplaceWorkspaceCalls, "No dispatch may happen without a durable intent.");
        }
        finally
        {
            try { File.Delete(blocked); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Acknowledged_reward_clears_the_durable_intent_and_no_uncertain_resurrects_after_restart()
    {
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new();
            SeedOwnerBoundWorkspace(client);
            using CharacterOverviewPresenter presenter = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            CharacterWorkspaceId id = new("ws-owner-bound");
            await presenter.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;

            CareerRewardApplyResult confirmed = await ApplyReward(presenter, owner, id, 5, Guid.NewGuid(), karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, confirmed.Status);
            Assert.IsTrue(presenter.AcknowledgeCareerReward(owner, id, confirmed.OperationId));
            Assert.IsNull(presenter.GetPendingCareerReward(owner, id));

            // Simulated restart: no stale uncertain dialog may reappear.
            using CharacterOverviewPresenter restarted = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await restarted.LoadAsync(id, CancellationToken.None);
            Assert.IsNull(restarted.GetPendingCareerReward(restarted.State.DisplayOwnerContext!.Value, id),
                "A resolved intent must not resurrect an uncertain dialog after restart.");

            // And a fresh dispatch on the new revision proceeds normally (prepared flow).
            CareerRewardApplyResult next = await ApplyPreparedReward(restarted, restarted.State.DisplayOwnerContext!.Value, karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, next.Status, next.Message ?? "(no message)");
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ===================== Production dialog-route recovery tests (controller 7803) =====================

    [TestMethod]
    public async Task Production_reconcile_resolves_lost_response_after_restart_via_durable_route()
    {
        // Lost response plus restart: the dispatch is sent, the response is lost, and a
        // fresh presenter (empty in-memory state) reconciles through the production
        // ReconcileCareerRewardAsync dialog route with the exact original operation.
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-prod-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();

            CareerRewardApplyResult lost = await ApplyReward(first, owner, id, 5, operationId, karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, lost.Status);

            // Restart: the server (fake client) keeps its committed state; the client
            // PROCESS restarts, so a fresh presenter + fresh store instance observe it
            // with empty in-memory attempt state.
            int dispatchesBeforeRestart = client.ReplaceWorkspaceCalls;
            using CharacterOverviewPresenter restarted = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await restarted.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp restartedOwner = restarted.State.DisplayOwnerContext!.Value;
            Assert.AreEqual(owner.Owner, restartedOwner.Owner,
                "The same account scope is displayed; a fresh presenter mints a new AuthorityInstanceId.");

            // Production dialog route: ReconcileCareerRewardAsync for the exact original
            // (owner, workspace, operation). No in-memory attempt exists, so the durable
            // recovery path must answer with the attributed receipt.
            CareerRewardApplyResult reconciled = await restarted.ReconcileCareerRewardAsync(restartedOwner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, reconciled.Status, reconciled.Message ?? "(no message)");
            Assert.AreEqual(operationId, reconciled.OperationId);
            Assert.AreEqual(dispatchesBeforeRestart, client.ReplaceWorkspaceCalls,
                "Reconciliation is read-only; the uncertain op is never re-sent.");
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Production_reconcile_retains_confirmed_recovery_until_explicit_acknowledgment()
    {
        // Crash before acknowledgment: after recovery confirms the entry, a fresh
        // presenter must STILL surface the confirmed pending result (the resolved entry
        // stays in the ledger until the exact acknowledgment clears it).
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-prod-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();
            await ApplyReward(first, owner, id, 5, operationId, karma: true);

            // Recovery confirms and marks the entry resolved (not cleared).
            using CharacterOverviewPresenter recovered = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await recovered.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp recoveredOwner = recovered.State.DisplayOwnerContext!.Value;
            CareerRewardApplyResult confirmed = await recovered.ReconcileCareerRewardAsync(recoveredOwner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, confirmed.Status, confirmed.Message ?? "(no message)");

            // Close/crash before acknowledgment, restart again: the confirmed result
            // reappears from the durable resolved entry.
            using CharacterOverviewPresenter again = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await again.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp againOwner = again.State.DisplayOwnerContext!.Value;
            CareerRewardApplyResult? surfaced = again.GetPendingCareerReward(againOwner, id);
            Assert.IsNotNull(surfaced, "A resolved-but-unacknowledged recovery survives restart.");
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, surfaced.Status);
            Assert.AreEqual(operationId, surfaced.OperationId);

            // Reconciliation after the crash is idempotent and read-only.
            CareerRewardApplyResult reconfirmed = await again.ReconcileCareerRewardAsync(againOwner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, reconfirmed.Status);
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls, "No additional dispatches across recovery cycles.");

            // The explicit acknowledgment of the exact operation clears the durable entry.
            Assert.IsTrue(again.AcknowledgeCareerReward(againOwner, id, operationId), "Acknowledgment must succeed for the restored confirmed attempt.");
            Assert.IsFalse(again.AcknowledgeCareerReward(againOwner, id, operationId), "Acknowledgment is single-use.");
            Assert.IsNull(again.GetPendingCareerReward(againOwner, id), "After acknowledgment the pending result is gone.");

            // And a final restart proves nothing resurrects.
            using CharacterOverviewPresenter final = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await final.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp finalOwner = final.State.DisplayOwnerContext!.Value;
            Assert.IsNull(final.GetPendingCareerReward(finalOwner, id), "Nothing resurrects after the acknowledged clear.");
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Failed_replacement_persistence_refuses_dispatch_with_zero_mutation_calls()
    {
        // Failed replacement persistence at the exact boundary the contract names:
        // TryAdd (durable intent) succeeds, TryRecordReplacement (exact bytes before
        // send) fails, so the dispatch is refused BEFORE any mutation call.
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        ReplacementOnlyFailingStore store = new();
        using CharacterOverviewPresenter presenter = CreateRewardPresenter(client, store);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
        Guid operationId = Guid.NewGuid();

        CareerRewardApplyResult result = await ApplyReward(presenter, owner, id, 5, operationId, karma: true);
        Assert.AreEqual(CareerRewardApplyStatus.Refused, result.Status);
        Assert.AreEqual(CareerRewardRecoveryMessages.PreDispatchRecoveryRefusal, result.Message);
        Assert.AreEqual(1, store.TryAddCalls, "The durable intent was accepted first.");
        Assert.AreEqual(1, store.TryRecordReplacementCalls, "The replacement boundary was reached.");
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls, "Zero mutation calls when the replacement cannot be made durable.");
        Assert.IsNull(presenter.GetPendingCareerReward(owner, id), "A pre-dispatch refusal resolves the intent; later dispatches are not blocked.");
    }

    [TestMethod]
    public async Task Unchanged_revision_during_reconciliation_keeps_intent_unresolved()
    {
        // A paused original dispatch in another process has the same observable state as
        // a lost commit: intent with replacement recorded, observed revision unchanged.
        // Reconciliation must treat that as NOT terminal: the intent stays held, no
        // clear, no replay, and repeated reconciles are stable across restarts.
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-prod-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();

            CareerRewardApplyResult lost = await ApplyReward(first, owner, id, 5, operationId, karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, lost.Status);

            // A watcher presenter over the same ledger reconciles while the original
            // dispatch is effectively parked: revision unchanged, replacement recorded.
            OwnerBoundFakeChummerClient watcherClient = new() { BoundReplacementOutcome = "success" };
            SeedOwnerBoundWorkspace(watcherClient);
            using CharacterOverviewPresenter watcher = CreateRewardPresenter(watcherClient, new FileCareerRewardRecoveryStore(ledgerDir));
            await watcher.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp watcherOwner = watcher.State.DisplayOwnerContext!.Value;
            CareerRewardApplyResult firstReconcile = await watcher.ReconcileCareerRewardAsync(watcherOwner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, firstReconcile.Status,
                "An unchanged revision is not terminal; the intent stays held for review.");
            Assert.AreEqual(0, watcherClient.ReplaceWorkspaceCalls, "No replay on the unresolved branch.");

            // Repeated reconciliation is stable: still unresolved, still held.
            CareerRewardApplyResult secondReconcile = await watcher.ReconcileCareerRewardAsync(watcherOwner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, secondReconcile.Status);
            Assert.AreEqual(0, watcherClient.ReplaceWorkspaceCalls);

            // A fresh presenter still sees the held intent after a restart.
            using CharacterOverviewPresenter afterRestart = CreateRewardPresenter(watcherClient, new FileCareerRewardRecoveryStore(ledgerDir));
            await afterRestart.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp afterOwner = afterRestart.State.DisplayOwnerContext!.Value;
            CareerRewardApplyResult third = await afterRestart.ReconcileCareerRewardAsync(afterOwner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, third.Status, "The held intent survives restarts without replay.");
            Assert.AreEqual(0, watcherClient.ReplaceWorkspaceCalls);
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Accepts the durable intent and read/write of pending records, but refuses
    /// TryRecordReplacement - the exact boundary work order 7867 requires the
    /// pre-dispatch refusal test to exercise.
    /// </summary>
    private sealed class ReplacementOnlyFailingStore : ICareerRewardRecoveryStore
    {
        public int TryAddCalls;
        public int TryRecordReplacementCalls;

        public bool TryRead(OwnerScope owner, CharacterWorkspaceId workspaceId, out CareerRewardPendingRecovery? pending)
        {
            pending = null;
            return true;
        }

        public bool TryAdd(CareerRewardPendingRecovery pending)
        {
            TryAddCalls++;
            return true;
        }

        public bool TryRecordReplacement(Guid entryId, WorkspaceDocumentFormat replacementFormat, string replacementRulesetId, string replacementContent)
        {
            TryRecordReplacementCalls++;
            return false;
        }

        public bool TryMarkResolved(Guid entryId, Guid operationId) => false;

        public bool TryClear(CareerRewardPendingRecovery expected) => true;
    }

    private sealed class GatedResolutionFailingStore(ICareerRewardRecoveryStore inner) : ICareerRewardRecoveryStore
    {
        public TaskCompletionSource<bool> MarkEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseMark { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool TryRead(OwnerScope owner, CharacterWorkspaceId workspaceId, out CareerRewardPendingRecovery? pending)
            => inner.TryRead(owner, workspaceId, out pending);
        public bool TryAdd(CareerRewardPendingRecovery pending) => inner.TryAdd(pending);
        public bool TryRecordReplacement(Guid entryId, WorkspaceDocumentFormat format, string rulesetId, string content)
            => inner.TryRecordReplacement(entryId, format, rulesetId, content);
        public bool TryMarkResolved(Guid entryId, Guid operationId)
        {
            MarkEntered.TrySetResult(true);
            ReleaseMark.Task.GetAwaiter().GetResult();
            return false;
        }
        public bool TryClear(CareerRewardPendingRecovery expected) => inner.TryClear(expected);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Career_reward_failed_durable_mark_never_publishes_confirmation_or_allows_replay(bool reconcile)
    {
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-mark-" + Guid.NewGuid().ToString("N"));
        try
        {
            var durable = new FileCareerRewardRecoveryStore(ledgerDir);
            var store = new GatedResolutionFailingStore(durable);
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = reconcile ? "post-commit-failure" : "success" };
            SeedOwnerBoundWorkspace(client);
            using var presenter = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await presenter.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = presenter.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();
            if (reconcile)
                Assert.AreEqual(CareerRewardApplyStatus.Uncertain,
                    (await ApplyReward(presenter, owner, id, 5, operationId, karma: true)).Status);

            Task<CareerRewardApplyResult> pending = Task.Run(() => reconcile
                ? presenter.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None)
                : ApplyReward(presenter, owner, id, 5, operationId, karma: true));
            Task<CareerRewardApplyResult>? duplicate = null;
            try
            {
                await store.MarkEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.IsFalse(pending.IsCompleted);
                Assert.AreEqual(CareerRewardApplyStatus.Uncertain, presenter.GetPendingCareerReward(owner, id)!.Status);
                Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, operationId));
                duplicate = ApplyReward(presenter, owner, id, 5, operationId, karma: true);
                if (reconcile)
                    Assert.AreEqual(CareerRewardApplyStatus.Uncertain, (await duplicate.WaitAsync(TimeSpan.FromSeconds(5))).Status);
                else
                    Assert.IsFalse(duplicate.IsCompleted, "Duplicate dispatch must join until the durable mark finishes.");
                Assert.IsTrue(durable.TryRead(owner.Owner, id, out var held));
                Assert.IsNotNull(held);
                Assert.IsFalse(held.IsResolved);
                Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
            }
            finally
            {
                store.ReleaseMark.TrySetResult(true);
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
            }

            CareerRewardApplyResult result = await pending;
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
            Assert.AreEqual(result, await duplicate!.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(result, presenter.GetPendingCareerReward(owner, id));
            Assert.AreEqual(result, await ApplyReward(presenter, owner, id, 6, Guid.NewGuid(), karma: true));
            Assert.IsFalse(presenter.AcknowledgeCareerReward(owner, id, operationId));
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls, "Failed persistence cannot authorize a second reward.");
            Assert.IsTrue(durable.TryRead(owner.Owner, id, out var afterFailure));
            Assert.IsNotNull(afterFailure);
            Assert.IsFalse(afterFailure.IsResolved);
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Uncertain_attempt_after_owner_ABA_refreshes_under_fresh_authorization_and_acknowledges()
    {
        // Work order 7867 correction 2: a completed uncertain attempt with the same
        // operation id must NOT be retained merely because the id matches after
        // A -> B -> A; the old authority is dropped and recovery re-runs under fresh
        // authorization. A truly in-flight dispatch stays guarded.
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-aba-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp ownerA = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();

            CareerRewardApplyResult uncertain = await ApplyReward(first, ownerA, id, 5, operationId, karma: true);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, uncertain.Status);

            // Keep the original dictionary/attempt through A -> B -> A.
            client.TransitionToOwnerB();
            await first.LoadAsync(id, CancellationToken.None);
            Assert.AreNotEqual(ownerA.Owner, first.State.DisplayOwnerContext!.Value.Owner);
            client.TransitionToOwnerBack();
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp freshA = first.State.DisplayOwnerContext!.Value;

            // The same identity now has a fresh transition stamp.
            Assert.AreNotEqual(ownerA, freshA, "Returning to A issues fresh authority, not the stale stamp.");
            Assert.AreEqual(ownerA.Owner, freshA.Owner, "The identity is still owner A.");

            // Recovery after returning to A must run under FRESH authorization and
            // attribute the lost dispatch (post-commit-failure committed; replacement
            // was recorded pre-dispatch), then restore the confirmed attempt.
            CareerRewardApplyResult recovered = await first.ReconcileCareerRewardAsync(freshA, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, recovered.Status,
                "Recovery after A->B->A succeeds under fresh authorization.");
            Assert.AreEqual(operationId, recovered.OperationId);

            // The offered acknowledgment succeeds with the FRESH stamp.
            Assert.AreEqual(recovered, first.GetPendingCareerReward(freshA, id));
            Assert.IsFalse(first.AcknowledgeCareerReward(ownerA, id, operationId), "The old stamp remains invalid.");
            Assert.IsTrue(first.AcknowledgeCareerReward(freshA, id, operationId),
                "Acknowledgment after returning to A uses fresh authorization.");
            Assert.IsFalse(first.AcknowledgeCareerReward(freshA, id, operationId));
            Assert.IsNull(first.GetPendingCareerReward(freshA, id));
            Assert.IsTrue(store.TryRead(freshA.Owner, id, out var afterAck));
            Assert.IsNull(afterAck);
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("post-commit-failure")]
    public async Task Confirmed_reward_survives_saved_edit_and_restart_then_acknowledges_durable_record(string outcome)
    {
        // Work order 7867 correction 3: normal success durably records the confirmed
        // outcome; a later saved edit and a process restart must not lose it; the
        // offered acknowledgment acts on the exact durable record without a second
        // reward write or a reconcile.
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-confirm-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = outcome };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();

            CareerRewardApplyResult result = await ApplyReward(first, owner, id, 5, operationId, karma: true);
            if (outcome == "post-commit-failure")
            {
                Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
                result = await first.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None);
            }
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, result.Status);
            Assert.AreEqual(result, first.GetPendingCareerReward(owner, id));
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls);

            // Durable resolved record, not cleared.
            Assert.IsTrue(store.TryRead(owner.Owner, id, out var resolvedPending) && resolvedPending is not null
                && resolvedPending.OperationId == operationId && resolvedPending.IsResolved,
                "The confirmed outcome is durably recorded until explicit acknowledgment.");

            // A later SAVED edit advances the revision; it must not erase the proof.
            await SaveUnrelatedEditAfterCareerReward(first, client, owner, id);
            Assert.IsTrue(store.TryRead(owner.Owner, id, out var stillPending) && stillPending is not null && stillPending.IsResolved,
                "A later saved edit does not infer anything from the newer revision.");

            // Process restart: fresh presenter, same store, no in-memory attempt.
            using CharacterOverviewPresenter restarted = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await restarted.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp restartedOwner = restarted.State.DisplayOwnerContext!.Value;

            // The offered acknowledgment acts directly on the exact durable record:
            // no reconcile call, no second reward write.
            Assert.AreEqual(7L, restarted.State.ContentRevision);
            Assert.AreEqual(7L, restarted.State.SavedRevision);
            Assert.AreEqual(result, restarted.GetPendingCareerReward(restartedOwner, id));
            int replacesBefore = client.ReplaceWorkspaceCalls;
            Assert.IsTrue(restarted.AcknowledgeCareerReward(restartedOwner, id, operationId),
                "The offered acknowledgment succeeds against the durable record after restart.");
            Assert.AreEqual(replacesBefore, client.ReplaceWorkspaceCalls, "Acknowledgment never writes a reward.");
            Assert.IsFalse(restarted.AcknowledgeCareerReward(restartedOwner, id, operationId),
                "A second acknowledgment is refused: the record is gone.");
            Assert.IsFalse(store.TryRead(owner.Owner, id, out var afterAck) && afterAck is not null,
                "The acknowledged record is gone from the durable store.");
            using CharacterOverviewPresenter later = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir));
            await later.LoadAsync(id, CancellationToken.None);
            Assert.IsNull(later.GetPendingCareerReward(later.State.DisplayOwnerContext!.Value, id));
            Assert.AreEqual(replacesBefore, client.ReplaceWorkspaceCalls);
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task SaveUnrelatedEditAfterCareerReward(CharacterOverviewPresenter presenter,
        OwnerBoundFakeChummerClient client, OwnerContextStamp owner, CharacterWorkspaceId id)
    {
        await presenter.LoadAsync(id, CancellationToken.None);
        Assert.AreEqual(6L, presenter.State.ContentRevision);
        var before = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content).Root!;
        string expenses = before.Element("expenses")!.ToString();
        Assert.AreEqual("3", before.Element("karma")!.Value);
        Assert.AreEqual("0", before.Element("nuyen")!.Value);
        Assert.AreEqual(1, before.Element("expenses")!.Elements("expense").Count());
        client.BoundReplacementOutcome = "success";
        CommandResult<WorkspaceRevisionReceipt> edited = await ((IOwnerBoundWorkspaceMutationPresenter)presenter)
            .ApplyPrimaryArmEditAsync(new(id, presenter.State.ContentRevision, "Left"), owner, CancellationToken.None);
        Assert.IsTrue(edited.Success, edited.Error);
        Assert.AreEqual(7L, edited.Value!.ContentRevision);
        await presenter.SaveAsync(CancellationToken.None);
        Assert.AreEqual(1, client.RevisionedSaveCalls, "The later edit must reach the revisioned Save implementation.");
        Assert.AreEqual(owner, client.LastBoundSaveOwner);
        Assert.IsNull(presenter.State.Error, presenter.State.Error);
        Assert.AreEqual(7L, presenter.State.ContentRevision);
        Assert.AreEqual(7L, presenter.State.SavedRevision);
        Assert.AreEqual(7L, client.GetWorkspaceItem(id.Value).SavedRevision);
        var after = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content).Root!;
        Assert.AreEqual("Left", after.Element("primaryarm")!.Value);
        Assert.AreEqual(before.Element("karma")!.Value, after.Element("karma")!.Value);
        Assert.AreEqual(before.Element("nuyen")!.Value, after.Element("nuyen")!.Value);
        Assert.AreEqual(expenses, after.Element("expenses")!.ToString(), "The unrelated saved edit preserves the exact reward expense.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task Career_reward_original_presenter_consumes_exact_confirmation_from_another_presenter(bool laterSavedEdit, bool recoveryRoute)
    {
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-shared-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileCareerRewardRecoveryStore(ledgerDir);
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            using var original = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await original.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = original.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain,
                (await ApplyReward(original, owner, id, 5, operationId, karma: true)).Status);
            Assert.IsTrue(store.TryRead(owner.Owner, id, out var intent));
            Assert.IsNotNull(intent);
            using (var other = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir)))
            {
                await other.LoadAsync(id, CancellationToken.None);
                var resolved = await other.ReconcileCareerRewardAsync(other.State.DisplayOwnerContext!.Value, id, operationId, CancellationToken.None);
                Assert.AreEqual(CareerRewardApplyStatus.Confirmed, resolved.Status);
                Assert.AreEqual(resolved, other.GetPendingCareerReward(other.State.DisplayOwnerContext!.Value, id));
                // Close without ACK; the original presenter must consume this proof.
            }
            Assert.IsTrue(store.TryRead(owner.Owner, id, out var proof));
            Assert.IsNotNull(proof);
            Assert.IsTrue(proof.IsResolved);
            Assert.AreEqual(intent.EntryId, proof.EntryId);
            Assert.AreEqual(operationId, proof.OperationId);
            Assert.IsFalse(original.AcknowledgeCareerReward(owner, id, operationId),
                "The retained uncertain attempt must first consume the exact proof through Check.");
            if (laterSavedEdit)
                await SaveUnrelatedEditAfterCareerReward(original, client, owner, id);

            CareerRewardApplyResult? result = recoveryRoute
                ? await original.RecoverPendingCareerRewardAsync(owner, CancellationToken.None)
                : await original.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None);
            Assert.IsNotNull(result);
            Assert.AreEqual(CareerRewardApplyStatus.Confirmed, result.Status);
            Assert.AreEqual(operationId, result.OperationId);
            Assert.AreEqual(result, original.GetPendingCareerReward(owner, id));
            Assert.AreEqual(result, await original.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)), "Restored attempts must also have a completed single-flight result.");
            bool[] acknowledgments = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => original.AcknowledgeCareerReward(owner, id, operationId))));
            Assert.AreEqual(1, acknowledgments.Count(accepted => accepted));
            Assert.IsNull(original.GetPendingCareerReward(owner, id));
            Assert.IsTrue(store.TryRead(owner.Owner, id, out var afterAck));
            Assert.IsNull(afterAck);
            Assert.AreEqual(laterSavedEdit ? 2 : 1, client.ReplaceWorkspaceCalls, "Only the reward and optional unrelated edit mutate the document.");
            var xml = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content).Root!;
            Assert.AreEqual("3", xml.Element("karma")!.Value);
            Assert.AreEqual("0", xml.Element("nuyen")!.Value);
            Assert.AreEqual(1, xml.Element("expenses")!.Elements("expense").Count());
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    [DataRow("corrupt")]
    [DataRow("unavailable")]
    [DataRow("replaced")]
    public async Task Career_reward_original_presenter_holds_when_exact_durable_proof_is_unusable(string fault)
    {
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-proof-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileCareerRewardRecoveryStore(ledgerDir);
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            using var original = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await original.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp owner = original.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();
            await ApplyReward(original, owner, id, 5, operationId, karma: true);
            Assert.IsTrue(store.TryRead(owner.Owner, id, out var intent));
            Assert.IsNotNull(intent);
            using (var other = CreateRewardPresenter(client, new FileCareerRewardRecoveryStore(ledgerDir)))
            {
                await other.LoadAsync(id, CancellationToken.None);
                Assert.AreEqual(CareerRewardApplyStatus.Confirmed,
                    (await other.ReconcileCareerRewardAsync(other.State.DisplayOwnerContext!.Value, id, operationId, CancellationToken.None)).Status);
            }

            if (fault == "corrupt")
                File.WriteAllText(Directory.GetFiles(ledgerDir, "*.json").Single(), "{truncated");
            else if (fault == "replaced")
            {
                Assert.IsTrue(store.TryClear(intent));
                Assert.IsTrue(store.TryAdd(intent with { EntryId = Guid.NewGuid() }));
            }
            using FileStream? locked = fault == "unavailable"
                ? new FileStream(Directory.GetFiles(ledgerDir, "*.lock").Single(), FileMode.Open, FileAccess.ReadWrite, FileShare.None)
                : null;
            CareerRewardApplyResult result = await original.ReconcileCareerRewardAsync(owner, id, operationId, CancellationToken.None);
            Assert.AreEqual(CareerRewardApplyStatus.Uncertain, result.Status);
            Assert.AreEqual(result, original.GetPendingCareerReward(owner, id));
            Assert.IsFalse(original.AcknowledgeCareerReward(owner, id, operationId));
            Assert.AreEqual(result, await ApplyReward(original, owner, id, 6, Guid.NewGuid(), karma: true));
            Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Delayed_reconcile_for_owner_a_after_switch_to_b_never_touches_b_record()
    {
        // Account switch: a delayed recovery request for A after the display switched
        // to B must not inspect or clear B's pending record, and A's durable record
        // stays intact for when A returns.
        string ledgerDir = Path.Combine(Path.GetTempPath(), "chummer-career-prod-" + Guid.NewGuid().ToString("N"));
        try
        {
            OwnerBoundFakeChummerClient client = new() { BoundReplacementOutcome = "post-commit-failure" };
            SeedOwnerBoundWorkspace(client);
            FileCareerRewardRecoveryStore store = new(ledgerDir);
            using CharacterOverviewPresenter first = CreateRewardPresenter(client, store);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp ownerA = first.State.DisplayOwnerContext!.Value;
            Guid operationId = Guid.NewGuid();
            await ApplyReward(first, ownerA, id, 5, operationId, karma: true);

            // Switch the displayed account to B and reload.
            client.TransitionToOwnerB();
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp ownerB = first.State.DisplayOwnerContext!.Value;
            Assert.AreNotEqual(ownerA.Owner, ownerB.Owner);

            // A recovery request bound to A is refused while B is displayed, and B has
            // no pending record of its own.
            CareerRewardApplyResult? stale = await first.RecoverPendingCareerRewardAsync(ownerA, CancellationToken.None);
            Assert.IsNull(stale, "A recovery for A is refused while B is displayed.");
            Assert.IsNull(first.GetPendingCareerReward(ownerB, id), "B must not inherit A's pending result.");

            // Back as A: the durable record is intact and still surfaces.
            client.TransitionToOwnerBack();
            await first.LoadAsync(id, CancellationToken.None);
            OwnerContextStamp backToA = first.State.DisplayOwnerContext!.Value;
            Assert.AreEqual(ownerA.Owner, backToA.Owner);
            CareerRewardApplyResult? surfaced = first.GetPendingCareerReward(backToA, id);
            Assert.IsNotNull(surfaced, "A's unresolved intent survives the account round-trip.");
            Assert.AreEqual(operationId, surfaced.OperationId);
        }
        finally
        {
            try { Directory.Delete(ledgerDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [TestMethod]
    public async Task Career_committed_gear_reload_never_overwrites_switched_owner()
    {
        // T113 owner-switch leg: the post-commit gear reload is bound to the
        // ORIGINAL owner stamp. While the bounded reload is parked, the account
        // switches to B and B loads its own display. The parked reload must
        // never overwrite B's display, must not replay the purchase, and the
        // digest-bound receipt must already have cleared the durable intent.
        string ledgerDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "chummer-gear-t113-owner-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new GearQuoteGovernanceTests.GovernedFakeService();
            var coordinator = new CareerGearPurchaseCoordinator(
                new GearOwnerScope(service),
                new FileCareerGearPurchaseRecoveryStore(ledgerDir));
            OwnerBoundFakeChummerClient client = new();
            // T113: the gear picker catalog gate compares the display revision
            // against the workspace store read, so the seed must match the
            // T105WorkspaceStore revision (1) exactly - the shared reward seed
            // (revision 5) makes the picker report unavailable.
            const string seedXml = """
                <character><name>Owner</name><alias>OWNER</alias><created>True</created><metatype>Human</metatype>
                  <buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion>
                  <karma>0</karma><nuyen>0</nuyen><contacts><contact><guid>contact</guid><name>Original</name>
                  <metatype>Human</metatype><type>Contact</type></contact></contacts></character>
                """;
            client.SeedWorkspace("ws-owner-bound", "Owner", "OWNER",
                rulesetId: RulesetDefaults.Sr5, contentRevision: 1, savedRevision: 1);
            client.SeedDocument("ws-owner-bound",
                CanonicalizeRecoveryTestDocument(new WorkspaceDocument(seedXml, RulesetDefaults.Sr5)));
            using CharacterOverviewPresenter presenter = new(
                client,
                workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client),
                gearCatalogSource: service,
                workspaceStore: new GearQuoteGovernanceTests.T105WorkspaceStore(),
                gearPurchaseCoordinator: coordinator);
            CharacterWorkspaceId id = new("ws-owner-bound");
            await presenter.LoadAsync(id, CancellationToken.None);
            Assert.IsNull(presenter.State.Error, "the initial load must not fail: " + (presenter.State.Error ?? ""));
            OwnerContextStamp ownerA = presenter.State.DisplayOwnerContext!.Value;
            Assert.IsTrue(ownerA.IsValid);
            // T113: Core binds quotes to the acting owner's normalized id; the
            // coordinator's admission gate refuses any other binding owner.
            service.BindingOwnerId = ownerA.Owner.NormalizedValue;

            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await GearQuoteGovernanceTests.WaitForCatalogReadyAsync(presenter);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = presenter.State.ActiveDialog;
            Assert.IsNotNull(review, "the review dialog must be open");
            Assert.AreEqual("dialog.ui.gear_purchase_review", review.Id);

            var reloadStarted = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseReload = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            client.AfterBoundOverview = async () =>
            {
                reloadStarted.TrySetResult(true);
                await releaseReload.Task.ConfigureAwait(false);
            };
            client.AfterBoundWorkspaceRead = client.AfterBoundOverview;
            Task confirm = presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            await reloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, service.CommitCalls, "the real commit must precede the parked reload");
            // Peek semantics (matrix-proven): true + null pending = clean store,
            // i.e. the receipt already resolved the durable intent.
            Assert.IsTrue(
                coordinator.TryPeekPendingIntent(ownerA, id, out var clearedByReceipt),
                "the store must answer the peek after the receipt-bound clear");
            Assert.IsNull(
                clearedByReceipt,
                "the digest-bound receipt must clear the durable intent before the reload publishes");

            // The account switches to B while the reload is parked. Releasing the
            // reload must fail closed against the changed owner: no A publication
            // after the switch, no purchase replay. B then loads its own display.
            client.TransitionToOwnerB();
            client.AfterBoundWorkspaceRead = null;
            client.AfterBoundOverview = null;
            releaseReload.TrySetResult(true);
            await confirm.WaitAsync(TimeSpan.FromSeconds(10));

            Task loadB = presenter.LoadAsync(id, CancellationToken.None);
            await loadB.WaitAsync(TimeSpan.FromSeconds(10));
            OwnerContextStamp ownerB = presenter.State.DisplayOwnerContext!.Value;
            Assert.AreNotEqual(ownerA.Owner, ownerB.Owner, "B must be the displayed owner");
            Assert.AreEqual(1, service.CommitCalls, "the reload must not replay the purchase");
            Assert.IsTrue(
                coordinator.TryPeekPendingIntent(ownerB, id, out var pendingB),
                "the store must answer B's peek");
            Assert.IsNull(pendingB, "B must not inherit A's durable intent");

            // Back as A: the durable record stays cleared (receipt-bound).
            client.TransitionToOwnerBack();
            await presenter.LoadAsync(id, CancellationToken.None);
            Assert.AreEqual(ownerA.Owner, presenter.State.DisplayOwnerContext!.Value.Owner);
            Assert.IsTrue(coordinator.TryPeekPendingIntent(ownerA, id, out var clearedFinal),
                "the store must answer the final peek");
            Assert.IsNull(clearedFinal,
                "the receipt-bound clear must persist across the owner round-trip");
        }
        finally
        {
            try { System.IO.Directory.Delete(ledgerDir, recursive: true); }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }


    private sealed class GearOwnerScope(ICharacterCareerGearPurchaseService service)
        : ICareerGearPurchaseOwnerScope
    {
        public T Run<T>(OwnerContextStamp expected, Func<ICharacterCareerGearPurchaseService, T> action) => action(service);
    }

    private static CharacterOverviewPresenter CreateRewardPresenter(IChummerClient client, ICareerRewardRecoveryStore? store = null)
        => new(client, workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client),
            characterSourceDataResolver: new RewardSourceResolver(), careerRewardRecoveryStore: store);


    private static CharacterOverviewPresenter CreateRewardPresenter(IChummerClient client)
    {
        // Production parity: a dispatch requires a working durable store, so the
        // default helper gets a real per-call file store (unique dir per call keeps
        // tests isolated; stale dirs from previous runs are cleaned best-effort).
        string root = Path.Combine(Path.GetTempPath(), "chummer-career-recovery-tests");
        try
        {
            foreach (string stale in Directory.GetDirectories(root))
                try { if (Directory.GetCreationTime(stale) < DateTime.UtcNow - TimeSpan.FromHours(1)) Directory.Delete(stale, recursive: true); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
        string ledger = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ledger);
        return new(client, workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client),
            characterSourceDataResolver: new RewardSourceResolver(),
            careerRewardRecoveryStore: new FileCareerRewardRecoveryStore(ledger));
    }

    private static Task<CareerRewardApplyResult> ApplyReward(CharacterOverviewPresenter presenter,
        OwnerContextStamp owner, CharacterWorkspaceId id, long revision, Guid operationId, bool karma,
        CancellationToken ct = default, int amount = 3)
        => karma
            ? presenter.ApplyCareerManualKarmaEditAsync(new CareerManualKarmaEditRequest(id, revision,
                new(0, 0m, 2500m, 2500m), CharacterCareerManualKarmaAction.Gain, amount, "Run reward",
                new DateTime(2081, 5, 12), false, false, false) { OperationId = operationId }, owner, ct)
            : presenter.ApplyCareerManualNuyenEditAsync(new CareerManualNuyenEditRequest(id, revision,
                new(0, 0m, 2500m, 2500m), CharacterCareerManualNuyenAction.Gain, amount, 100m, "Run reward",
                new DateTime(2081, 5, 12), false, false, false) { OperationId = operationId }, owner, ct);

    [TestMethod]
    public async Task Print_enrichment_resolves_unnamed_active_skills_through_the_catalog()
    {
        var client = new PrintSectionFakeClient();
        client.SeedDocument("ws-1", "<character><name>Troy</name></character>");
        var presenter = new CharacterOverviewPresenter(
            client,
            characterSourceDataResolver: new CatalogSkillNameResolver());

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("print_character", CancellationToken.None);

        Assert.IsNull(presenter.State.Error);
        Assert.IsNotNull(presenter.State.PendingPrint);
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(presenter.State.PendingPrint!.ContentBase64));
        // The saved skill has no name element, so the section carries the GUID-shaped
        // suid as its name. The catalog display name must win and the raw id must not
        // be printed as if it were a name.
        StringAssert.Contains(payload, "Gymnastics");
        Assert.IsFalse(payload.Contains("skill 1a2b3c4d"), "GUID-shaped id must not be printed as a name.");
        Assert.IsFalse(payload.Contains("1a2b3c4d"), "The suid itself must not leak into the print body.");
        StringAssert.Contains(payload, "rating 4 (base 4, karma 0)");
    }

    [TestMethod]
    public async Task Print_enrichment_prefers_genuine_custom_names_over_the_catalog()
    {
        var client = new PrintSectionFakeClient();
        client.SeedDocument("ws-1", "<character><name>Troy</name></character>");
        var presenter = new CharacterOverviewPresenter(
            client,
            characterSourceDataResolver: new CatalogSkillNameResolver());

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("print_character", CancellationToken.None);

        Assert.IsNotNull(presenter.State.PendingPrint);
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(presenter.State.PendingPrint!.ContentBase64));
        StringAssert.Contains(payload, "custom-label");
        Assert.IsFalse(payload.Contains("Street Piracy"), "A genuine custom name must win over the catalog.");
    }

    [TestMethod]
    public async Task Print_enrichment_discloses_unresolved_skill_labels_explicitly()
    {
        var client = new PrintSectionFakeClient();
        client.SeedDocument("ws-1", "<character><name>Troy</name></character>");
        // No resolver at all: catalog authority is unavailable, so the enrichment must
        // fail closed with an explicit disclosure instead of printing an id as a name.
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("print_character", CancellationToken.None);

        Assert.IsNotNull(presenter.State.PendingPrint);
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(presenter.State.PendingPrint!.ContentBase64));
        StringAssert.Contains(payload, "unresolved skill (1a2b3c4d)");
        Assert.IsFalse(payload.Contains("Gymnastics"), "No catalog authority: no catalog name may appear.");
    }
    [TestMethod]
    public async Task Print_enrichment_rewrites_guid_row_headings_in_base_html_through_source_context()
    {
        // Gen47 ask item 5: Core's base HTML prints the suid as the row heading for
        // unnamed skills (the real PDF carried 73 GUID-shaped headings). The
        // enrichment must rewrite those GUID-shaped <th scope="row"> headings
        // through the SAME edition+source context as the value cards.
        PrintSectionFakeClient client = new();
        client.SeedDocument("ws-1", "<character><name>Troy</name></character>");
        client.PrintHtmlSeed = """
            <!DOCTYPE html><html><head><title>Troy</title></head><body><h1>Troy</h1>
            <section><h2>Skills</h2><table class="items">
            <thead><tr><th scope="col">Name</th><th scope="col">Details</th><th scope="col">Notes</th></tr></thead>
            <tbody>
            <tr><th scope="row" class="text">1a2b3c4d-0000-0000-0000-000000000001</th><td>Rating 4</td><td></td></tr>
            <tr><th scope="row" class="text">9f8e7d6c-0000-0000-0000-000000000002</th><td>Rating 2</td><td></td></tr>
            </tbody></table></section></body></html>
            """;
        var presenter = new CharacterOverviewPresenter(
            client,
            characterSourceDataResolver: new CatalogSkillNameResolver());

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("print_character", CancellationToken.None);

        Assert.IsNull(presenter.State.Error);
        Assert.IsNotNull(presenter.State.PendingPrint);
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(presenter.State.PendingPrint!.ContentBase64));
        StringAssert.Contains(payload, "<th scope=\"row\" class=\"text\">Gymnastics</th>");
        StringAssert.Contains(payload, "<th scope=\"row\" class=\"text\">custom-label</th>");
        Assert.IsFalse(payload.Contains("1a2b3c4d-0000-0000-0000-000000000001</th>", StringComparison.Ordinal),
            "first GUID row heading must be rewritten to the catalog label");
        Assert.IsFalse(payload.Contains("9f8e7d6c-0000-0000-0000-000000000002</th>", StringComparison.Ordinal),
            "second GUID row heading must be rewritten to the custom label");
    }


    private sealed class RewardSourceResolver : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => new RewardSourceContext();
    }

    private sealed class RewardSourceContext : ICharacterSourceDataContext
    {
        public bool TryResolveKarmaNuyenExchangeRates(out decimal workingForPeopleRate, out decimal workingForManRate)
        { workingForPeopleRate = workingForManRate = 2500m; return true; }
        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
        { deviceRating = 0; return false; }
        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        { bonuses = CharacterVehicleModSourceBonuses.Empty; return false; }
    }

    private sealed class CatalogSkillNameResolver : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => new CatalogSkillNameContext();
    }

    private sealed class CatalogSkillNameContext : ICharacterSourceDataContext
    {
        public bool TryResolveActiveSkillSource(string sourceSkillId, out CharacterActiveSkillSource source)
        {
            if (string.Equals(sourceSkillId, "1a2b3c4d-0000-0000-0000-000000000001", StringComparison.OrdinalIgnoreCase))
            {
                source = new CharacterActiveSkillSource(
                    SourceSkillId: sourceSkillId,
                    Name: "Gymnastics",
                    SkillCategory: "Physical",
                    SkillGroup: "Athletics",
                    DefaultAttribute: "AGI",
                    IsExotic: false,
                    RequiresGroundMovement: false,
                    RequiresSwimMovement: false,
                    RequiresFlyMovement: false,
                    RawSourceXml: "<skill/>");
                return true;
            }

            if (string.Equals(sourceSkillId, "9f8e7d6c-0000-0000-0000-000000000002", StringComparison.OrdinalIgnoreCase))
            {
                source = new CharacterActiveSkillSource(
                    SourceSkillId: sourceSkillId,
                    Name: "Street Piracy",
                    SkillCategory: "Social",
                    SkillGroup: "Hacking",
                    DefaultAttribute: "LOG",
                    IsExotic: false,
                    RequiresGroundMovement: false,
                    RequiresSwimMovement: false,
                    RequiresFlyMovement: false,
                    RawSourceXml: "<skill/>");
                return true;
            }

            source = CharacterActiveSkillSource.Unavailable;
            return false;
        }

        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
        { deviceRating = 0; return false; }

        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        { bonuses = CharacterVehicleModSourceBonuses.Empty; return false; }
    }

    /// <summary>
    /// Gen4 T729 test fixture: serves a skills section whose unnamed active skills carry
    /// the GUID-shaped suid in the name field (the shape Core's sections API produces)
    /// plus one genuinely custom-named skill, mirroring real saved dossiers.
    /// </summary>
    private sealed class PrintSectionFakeClient : FakeChummerClient, IChummerClient
    {
        public new Task<JsonNode> GetSectionAsync(CharacterWorkspaceId id, string sectionId, CancellationToken ct)
        {
            JsonObject section = new()
            {
                ["workspaceId"] = id.Value,
                ["sectionId"] = sectionId
            };
            if (string.Equals(sectionId, "skills", StringComparison.Ordinal))
            {
                section["skills"] = new JsonArray
                {
                    // Unnamed active skill: name is the GUID-shaped suid (Core codec shape).
                    MakeSkill("1a2b3c4d-0000-0000-0000-000000000001", "1a2b3c4d-0000-0000-0000-000000000001",
                        customName: string.Empty, baseValue: 4),
                    // Genuinely custom-named skill: the custom label must win over the catalog.
                    MakeSkill("9f8e7d6c-0000-0000-0000-000000000002", "9f8e7d6c-0000-0000-0000-000000000002",
                        customName: "custom-label", baseValue: 2)
                };
            }

            return Task.FromResult<JsonNode>(section);
        }

        private static JsonObject MakeSkill(string name, string suid, string customName, int baseValue)
            => new()
            {
                ["name"] = name,
                ["suid"] = suid,
                ["customName"] = customName,
                ["isKnowledge"] = false,
                ["baseValue"] = baseValue,
                ["karmaValue"] = 0
            };
    }

    private static WorkspaceCollectionMutationRequest SeedOwnerBoundWorkspace(FakeChummerClient client)
    {
        const string xml = """
            <character><name>Owner</name><alias>OWNER</alias><created>True</created><metatype>Human</metatype>
              <buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion>
              <karma>0</karma><nuyen>0</nuyen><contacts><contact><guid>contact</guid><name>Original</name>
              <metatype>Human</metatype><type>Contact</type></contact></contacts></character>
            """;
        client.SeedWorkspace("ws-owner-bound", "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5, contentRevision: 5, savedRevision: 3);
        client.SeedDocument("ws-owner-bound", CanonicalizeRecoveryTestDocument(new WorkspaceDocument(xml, RulesetDefaults.Sr5)));
        return new WorkspaceSetLinkedCharacterRequest(new(WorkspaceCollectionKind.Contact, "contact"),
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "linked-characters", "owner-dispatch-test.chum5")),
            "linked-characters/owner-dispatch-test.chum5", "Owner.chum5",
            new CharacterLinkedDocument("Linked", "Linked", string.Empty, "Human", string.Empty, string.Empty, string.Empty));
    }

    [TestMethod]
    [DataRow("primary-arm", "same")]
    [DataRow("condition-monitor", "same")]
    [DataRow("primary-arm", "owner-b")]
    [DataRow("condition-monitor", "owner-b")]
    [DataRow("primary-arm", "owner-aba")]
    [DataRow("condition-monitor", "owner-aba")]
    [DataRow("primary-arm", "workspace")]
    [DataRow("condition-monitor", "workspace")]
    [DataRow("primary-arm", "revision")]
    [DataRow("condition-monitor", "revision")]
    [DataRow("primary-arm", "post-owner")]
    [DataRow("condition-monitor", "post-owner")]
    [DataRow("primary-arm", "post-cancel")]
    [DataRow("condition-monitor", "post-cancel")]
    public async Task Bound_arm_and_condition_mutations_retain_original_admission_and_canonical_receipt(
        string entry, string scenario)
    {
        // Presenter seam fixture, not canonical Core or account-custody proof.
        OwnerBoundFakeChummerClient client = new();
        SeedArmConditionWorkspace(client);
        CharacterWorkspaceId id = new("ws-arm-condition");
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp original = presenter.State.DisplayOwnerContext
            ?? throw new AssertFailedException("Bound overview did not issue owner authority.");
        WorkspaceDocument before = client.GetDocument(id.Value);
        using CancellationTokenSource canceled = new();
        if (scenario is "owner-b" or "owner-aba")
        {
            if (scenario == "owner-b") client.TransitionToOwnerB();
            else client.TransitionAwayAndBack();
            await presenter.LoadAsync(id, CancellationToken.None);
            Assert.AreEqual(client.CaptureOwnerContext(), presenter.State.DisplayOwnerContext);
            Assert.AreNotEqual(original, presenter.State.DisplayOwnerContext);
        }
        if (scenario == "post-owner") client.AfterBoundReplace = client.TransitionToOwnerB;
        if (scenario == "post-cancel") client.AfterBoundReplace = canceled.Cancel;
        client.ClearBoundObservations();
        CharacterWorkspaceId requestedId = scenario == "workspace" ? new("other-runner") : id;
        long revision = scenario == "revision" ? 4 : 5;
        IOwnerBoundWorkspaceMutationPresenter bound = presenter;
        CommandResult<WorkspaceRevisionReceipt> result = entry == "primary-arm"
            ? await bound.ApplyPrimaryArmEditAsync(new(requestedId, revision, "Left"), original, canceled.Token)
            : await bound.ApplyConditionMonitorEditAsync(new(WorkspaceConditionMonitorTrack.Physical, 3),
                original, requestedId, revision, canceled.Token);

        bool committed = scenario is "same" or "post-owner" or "post-cancel";
        Assert.AreEqual(committed, result.Success, result.Error);
        Assert.AreEqual(committed ? 1 : 0, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(committed ? 6L : 5L, client.GetWorkspaceItem(id.Value).ContentRevision);
        Assert.AreEqual(5L, client.GetWorkspaceItem(id.Value).SavedRevision,
            "The presenter XML mutation must not invent a checkpoint; the host owns an explicit Save gesture.");
        if (committed)
        {
            Assert.IsNotNull(result.Value);
            Assert.AreSame(client.LastBoundResult!.Value, result.Value,
                "Return the observed canonical receipt, not a fabricated UI postcondition.");
            Assert.AreEqual(6L, result.Value.ContentRevision);
            Assert.AreEqual(5L, result.Value.SavedRevision);
            Assert.AreEqual(original, client.LastBoundReplaceOwner);
            Assert.AreEqual(id, client.LastReplaceWorkspaceId);
            var xml = System.Xml.Linq.XDocument.Parse(client.GetDocument(id.Value).Content).Root!;
            Assert.AreEqual(entry == "primary-arm" ? "Left" : "3",
                xml.Element(entry == "primary-arm" ? "primaryarm" : "physicalcmfilled")!.Value);
            Assert.AreEqual("Keep", xml.Element("notes")!.Value);
            if (scenario == "post-owner")
                Assert.AreNotEqual(original, presenter.State.DisplayOwnerContext,
                    "A retained committed receipt cannot reauthorize the old account display.");
        }
        else
        {
            Assert.IsNull(result.Value);
            Assert.IsNull(client.LastBoundReadOwner, "Rejected original intent reached the mutation read.");
            Assert.IsNull(client.LastBoundReplaceOwner);
            Assert.AreSame(before, client.GetDocument(id.Value));
        }
    }

    [TestMethod]
    [DataRow("same")]
    [DataRow("owner-b")]
    [DataRow("owner-aba")]
    [DataRow("reload")]
    [DataRow("workspace")]
    [DataRow("owner-b-error")]
    public async Task Primary_arm_prepare_joins_original_read_without_minting_an_editor_for_a_new_view(string change)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedArmConditionWorkspace(client);
        SeedArmConditionWorkspace(client, "other-runner");
        CharacterWorkspaceId id = new("ws-arm-condition");
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp original = presenter.State.DisplayOwnerContext!.Value;
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AfterBoundWorkspaceRead = async () =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
        };
        Task<PrimaryArmEditorState?> pending = presenter.PreparePrimaryArmEditAsync(CancellationToken.None);
        CharacterOverviewState expected = presenter.State;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? setupFailure = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(pending.IsCompleted);
            Assert.AreEqual(original, client.LastBoundReadOwner);
            client.AfterBoundWorkspaceRead = null; // New actual reads must not join the old read's barrier.
            if (change != "same")
            {
                if (change.StartsWith("owner-b", StringComparison.Ordinal)) client.TransitionToOwnerB();
                if (change == "owner-aba") client.TransitionAwayAndBack();
                await presenter.LoadAsync(change == "workspace" ? new("other-runner") : id, CancellationToken.None);
                expected = presenter.State;
                if (change == "owner-b-error")
                    client.AfterBoundRead = () => throw new IOException("Stale read failure must not enter the new view.");
            }
        }
        catch (Exception exception)
        {
            setupFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
        }
        finally { release.TrySetResult(); }
        PrimaryArmEditorState? editor = null;
        try
        {
            // Join the released read even when setup failed; retain the primary failure.
            editor = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch when (setupFailure is not null) { }
        setupFailure?.Throw();
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        if (change == "same")
        {
            Assert.IsNotNull(editor);
            Assert.AreEqual(id, editor.WorkspaceId);
            Assert.AreEqual(5L, editor.ContentRevision);
            Assert.AreEqual("Right", editor.Value);
            Assert.IsFalse(editor.Ambidextrous);
            Assert.AreEqual(original, presenter.State.DisplayOwnerContext);
        }
        else
        {
            Assert.IsNull(editor);
            Assert.AreSame(expected, presenter.State, "Old preparation published an editor/error into a newer view.");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Primary_arm_prepare_rejects_owner_capability_mismatch_before_read(bool boundWithoutStamp)
    {
        FakeChummerClient client = boundWithoutStamp ? new OwnerBoundFakeChummerClient() : new FakeChummerClient();
        SeedArmConditionWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new("ws-arm-condition"), CancellationToken.None);
        // Deliberately malformed negative display only; never a source of positive authority.
        CharacterOverviewState malformed = presenter.State with
        {
            DisplayOwnerContext = boundWithoutStamp ? null : new(new OwnerScope("owner-a"), "foreign-test-authority", 0)
        };
        typeof(CharacterOverviewPresenter).GetProperty(nameof(CharacterOverviewPresenter.State))!
            .SetValue(presenter, malformed);
        int beforeReads = client.GetWorkspaceCalls;
        Assert.IsNull(await presenter.PreparePrimaryArmEditAsync(CancellationToken.None));
        Assert.AreEqual(beforeReads, client.GetWorkspaceCalls);
        Assert.AreSame(malformed, presenter.State);
    }

    [TestMethod]
    public async Task Primary_arm_prepare_preserves_genuine_legacy_unstamped_compatibility()
    {
        FakeChummerClient client = new();
        SeedArmConditionWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new("ws-arm-condition"), CancellationToken.None);
        Assert.IsNull(presenter.State.DisplayOwnerContext);
        PrimaryArmEditorState? editor = await presenter.PreparePrimaryArmEditAsync(CancellationToken.None);
        Assert.IsNotNull(editor);
        Assert.AreEqual("Right", editor.Value);
        Assert.AreEqual(5L, editor.ContentRevision);
    }

    [TestMethod]
    public async Task New_owner_mutation_capabilities_default_to_unavailable_not_an_unbound_fallback()
    {
        IOwnerBoundWorkspaceMutationPresenter unavailable = new UnavailableArmConditionPresenter();
        OwnerContextStamp owner = new(new OwnerScope("owner-a"), "test-authority", 0);
        CommandResult<WorkspaceRevisionReceipt>[] results =
        [
            await unavailable.ApplyPrimaryArmEditAsync(new(new("workspace"), 1, "Left"), owner, CancellationToken.None),
            await unavailable.ApplyConditionMonitorEditAsync(new(WorkspaceConditionMonitorTrack.Physical, 3),
                owner, new("workspace"), 1, CancellationToken.None)
        ];
        foreach (var result in results)
        {
            Assert.IsFalse(result.Success);
            Assert.IsNull(result.Value);
            Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, result.Outcome);
        }
    }

    private sealed class UnavailableArmConditionPresenter : IOwnerBoundWorkspaceMutationPresenter
    {
        public Task<OwnerBoundWorkspaceMutationDispatch> ApplyCollectionMutationAsync(
            WorkspaceCollectionMutationRequest request, OwnerContextStamp owner, CancellationToken ct)
            => throw new AssertFailedException("An unavailable domain capability delegated to another mutator.");
    }

    [TestMethod]
    [DataRow("legacy")]
    [DataRow("unknown")]
    [DataRow("unavailable")]
    [DataRow("changed")]
    [DataRow("owner-aba")]
    public async Task Typed_condition_review_keeps_both_document_checks_and_does_not_read_a_third_time(string scenario)
    {
        TypedConditionClient client = new();
        SeedArmConditionWorkspace(client);
        CharacterWorkspaceId id = new("ws-arm-condition");
        using var presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(id, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        client.Scenario = scenario;

        IOwnerBoundWorkspaceMutationPresenter bound = presenter;
        Task<CommandResult<WorkspaceRevisionReceipt>> Correct() => bound.ApplyConditionMonitorEditAsync(
            new(WorkspaceConditionMonitorTrack.Physical, 3), owner, id, 5, CancellationToken.None);

        Assert.IsFalse((await Correct()).Success);
        Assert.AreEqual(2, client.ReviewReads);
        Assert.AreEqual(scenario is "legacy" or "unknown" ? 1 : 0, client.WizardCalls);
        if (scenario == "unknown")
        {
            Assert.IsFalse((await Correct()).Success);
            Assert.AreEqual(1, client.WizardCalls);
        }
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(5L, client.GetWorkspaceItem(id.Value).SavedRevision);
    }

    private sealed class TypedConditionClient : OwnerBoundFakeChummerClient,
        IOwnerBoundWorkspaceProjectionClient, IWorkspaceWizardMutationClient
    {
        public bool UsesTypedWizardMutations => true;
        public string? Scenario { get; set; }
        public int ReviewReads { get; private set; }
        public int WizardCalls { get; private set; }

        async Task<CommandResult<WorkspaceDocumentSnapshot>> IOwnerBoundWorkspaceMutationClient.GetWorkspaceAsync(
            OwnerContextStamp owner, CharacterWorkspaceId id, CancellationToken ct)
        {
            var result = await base.GetWorkspaceAsync(owner, id, ct);
            if (Scenario is null || ++ReviewReads != 2) return result;
            if (Scenario == "owner-aba") TransitionAwayAndBack();
            if (Scenario == "unavailable") return result with { OperationOutcome = WorkspaceOperationOutcome.Unavailable };
            if (Scenario == "changed") return result with { Value = result.Value! with { ContentRevision = 6 } };
            return result;
        }

        async Task<JsonNode> IOwnerBoundWorkspaceProjectionClient.GetSectionAsync(
            OwnerContextStamp owner, CharacterWorkspaceId id, string section, CancellationToken ct)
        {
            var value = await base.GetSectionAsync(owner, id, section, ct);
            if (section == "conditionmonitor")
            {
                value["sourceDerivedEditAvailable"] = true;
                value["sourceAuthorityDigest"] = new string('a', 64);
            }
            return value;
        }

        public Task<WorkspaceWizardResult> ApplyWizardMutationAsync(OwnerContextStamp owner,
            WorkspaceWizardRequest request, Action onDispatch, CancellationToken ct)
        {
            Assert.IsInstanceOfType<WorkspaceConditionCorrection>(request.Action);
            WizardCalls++;
            if (Scenario == "unknown") onDispatch();
            return Task.FromResult(new WorkspaceWizardResult(Scenario == "unknown"
                ? WorkspaceWizardOutcome.Unknown : WorkspaceWizardOutcome.Legacy));
        }

        public Task<WorkspaceWizardResult> LookupWizardMutationAsync(OwnerContextStamp owner,
            WorkspaceWizardRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<WorkspaceWizardAdvancementCatalog> ReadWizardAdvancementAsync(OwnerContextStamp owner,
            CharacterWorkspaceId id, long revision, bool attributes, CancellationToken ct) => throw new NotSupportedException();
    }

    private static void SeedArmConditionWorkspace(FakeChummerClient client, string id = "ws-arm-condition")
    {
        const string xml = """
            <character><name>Owner</name><alias>OWNER</alias><created>True</created><metatype>Human</metatype>
            <buildmethod>Priority</buildmethod><createdversion>1.0</createdversion><appversion>1.0</appversion>
            <karma>0</karma><nuyen>0</nuyen><primaryarm>Right</primaryarm><improvements/>
            <physicalcm>10</physicalcm><physicalcmfilled>2</physicalcmfilled><physicalcmoverflow>3</physicalcmoverflow>
            <stuncm>10</stuncm><stuncmfilled>4</stuncmfilled><notes>Keep</notes><contacts/></character>
            """;
        client.SeedWorkspace(id, "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5, contentRevision: 5, savedRevision: 5);
        client.SeedDocument(id, CanonicalizeRecoveryTestDocument(new WorkspaceDocument(xml, RulesetDefaults.Sr5)));
    }

    [TestMethod]
    public async Task Displayed_owner_context_first_capture_wait_can_only_issue_newly_read_owner_data()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        WorkspaceDocument oldOwnerDocument = client.GetDocument(id.Value);
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int first = 1;
        client.BeforeOwnerCapture = () =>
        {
            if (Interlocked.Exchange(ref first, 0) == 0) return;
            Assert.IsTrue(Thread.CurrentThread.IsThreadPoolThread);
            Assert.IsNull(SynchronizationContext.Current);
            entered.TrySetResult();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5)), "Fresh-read owner capture did not leave the caller free to continue.");
        };
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        Task pending = presenter.LoadAsync(id, CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(0, client.BoundOverviewCalls);
            Assert.IsNull(client.LastBoundReadOwner, "No document read may precede the initial authority capture.");
            client.TransitionToOwnerB();
            client.SetOwnerBoundaryProfile("Fresh Owner B", "FRESH-B");
            client.SeedDocument(id.Value, oldOwnerDocument.Content.Replace(
                "<name>Owner</name>", "<name>Fresh Owner B</name>", StringComparison.Ordinal));
        }
        finally { release.Set(); }
        await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(client.CaptureOwnerContext(), presenter.State.DisplayOwnerContext);
        Assert.AreEqual(new OwnerScope("owner-b"), presenter.State.DisplayOwnerContext!.Value.Owner);
        Assert.AreEqual("Fresh Owner B", presenter.State.Profile?.Name);
        Assert.IsNotNull(client.LastBoundOverviewDocument);
        Assert.AreEqual(client.GetDocument(id.Value).Content, client.LastBoundOverviewDocument.Content);
        Assert.AreNotEqual(oldOwnerDocument.Content, client.LastBoundOverviewDocument.Content);
    }

    [TestMethod]
    public async Task Displayed_owner_context_rejects_owner_drift_during_projection()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        client.AfterBoundOverview = () => { client.TransitionToOwnerB(); return Task.CompletedTask; };
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);

        Assert.AreEqual(1, client.BoundOverviewCalls);
        Assert.IsNull(presenter.State.DisplayOwnerContext);
        Assert.IsNull(presenter.State.WorkspaceId);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "Owner authority changed");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Owner_bound_load_already_canceled_preserves_display_and_session_without_entering_busy(bool beforeShellSync)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        var session = new WorkspaceSessionPresenter(new WorkspaceSessionManager());
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client, workspaceSessionPresenter: session);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        CharacterOverviewState originalDisplay = presenter.State;
        WorkspaceSessionState originalSession = session.State;
        OwnerContextStamp original = originalDisplay.DisplayOwnerContext!.Value;
        int reads = client.BoundOverviewCalls;
        int captures = client.OwnerCaptureCalls;
        int notifications = 0;
        presenter.StateChanged += (_, _) => notifications++;
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        IOwnerBoundWorkspaceRefreshPresenter bound = presenter;

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => beforeShellSync
            ? bound.LoadBeforeShellSyncAsync(original, id, canceled.Token)
            : bound.LoadAsync(original, id, canceled.Token));

        Assert.AreSame(originalDisplay, presenter.State);
        Assert.AreSame(originalSession, session.State);
        Assert.AreEqual(0, notifications, "A pre-canceled caller must not publish even a temporary busy state.");
        Assert.AreEqual(reads, client.BoundOverviewCalls);
        Assert.AreEqual(captures, client.OwnerCaptureCalls);
        Assert.AreEqual(original, presenter.State.DisplayOwnerContext);
        Assert.AreEqual(original, presenter.State.Session.OwnerContext);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Owner_bound_load_caller_cancellation_retains_exact_display_and_allows_same_owner_retry(bool beforeShellSync)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        var session = new WorkspaceSessionPresenter(new WorkspaceSessionManager());
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client, workspaceSessionPresenter: session);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        CharacterOverviewState originalDisplay = presenter.State;
        WorkspaceSessionState originalSession = session.State;
        OwnerContextStamp original = originalDisplay.DisplayOwnerContext!.Value;
        WorkspaceDocument document = client.GetDocument(id.Value);
        int reads = client.BoundOverviewCalls;
        using CancellationTokenSource canceled = new();
        client.AfterBoundOverview = () =>
        {
            canceled.Cancel();
            throw new OperationCanceledException(canceled.Token);
        };
        IOwnerBoundWorkspaceRefreshPresenter bound = presenter;

        await (beforeShellSync ? bound.LoadBeforeShellSyncAsync(original, id, canceled.Token)
            : bound.LoadAsync(original, id, canceled.Token));

        Assert.AreEqual(reads + 1, client.BoundOverviewCalls, "The cancellation must occur after an actual owner-bound read.");
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual(id, presenter.State.WorkspaceId);
        Assert.AreEqual(originalDisplay.ContentRevision, presenter.State.ContentRevision);
        Assert.AreEqual(originalDisplay.SavedRevision, presenter.State.SavedRevision);
        Assert.AreSame(originalDisplay.Profile, presenter.State.Profile);
        Assert.AreSame(originalDisplay.Session, presenter.State.Session);
        Assert.AreSame(originalSession, session.State);
        Assert.AreEqual(original, presenter.State.DisplayOwnerContext);
        Assert.AreEqual(original, presenter.State.Session.OwnerContext);
        Assert.AreSame(document, client.GetDocument(id.Value));

        client.AfterBoundOverview = null;
        await (beforeShellSync ? bound.LoadBeforeShellSyncAsync(original, id, CancellationToken.None)
            : bound.LoadAsync(original, id, CancellationToken.None));

        Assert.AreEqual(reads + 2, client.BoundOverviewCalls,
            "The original still-live owner must be able to retry rather than silently returning at admission.");
        Assert.AreEqual(original, presenter.State.DisplayOwnerContext);
        Assert.AreEqual(original, session.State.OwnerContext);
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Owner_bound_load_cancellation_after_publication_retains_the_new_Career_state(bool beforeShellSync)
    {
        // Presenter publication seam only; the fixture does not perform Core finalization.
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        var session = new WorkspaceSessionPresenter(new WorkspaceSessionManager());
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client, workspaceSessionPresenter: session);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        CharacterOverviewState originalDisplay = presenter.State;
        OwnerContextStamp original = originalDisplay.DisplayOwnerContext!.Value;
        client.SetOwnerBoundaryProfile("Published Career", "CAREER");
        client.SeedWorkspace(id.Value, "Published Career", "CAREER", rulesetId: RulesetDefaults.Sr5,
            contentRevision: 6, savedRevision: 6);
        client.SeedDocument(id.Value, CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            client.GetDocument(id.Value).Content.Replace("<name>Owner</name>", "<name>Published Career</name>", StringComparison.Ordinal),
            RulesetDefaults.Sr5)));
        using CancellationTokenSource canceled = new();
        CharacterOverviewState? published = null;
        presenter.StateChanged += (_, _) =>
        {
            if (published is not null || presenter.State.ContentRevision != 6) return;
            published = presenter.State;
            canceled.Cancel();
            throw new OperationCanceledException(canceled.Token);
        };
        IOwnerBoundWorkspaceRefreshPresenter bound = presenter;

        await (beforeShellSync ? bound.LoadBeforeShellSyncAsync(original, id, canceled.Token)
            : bound.LoadAsync(original, id, canceled.Token));

        Assert.IsNotNull(published, "Cancellation must be injected after the new revision is actually published.");
        Assert.AreEqual(6L, presenter.State.ContentRevision);
        Assert.AreEqual(6L, presenter.State.SavedRevision);
        Assert.AreEqual("Published Career", presenter.State.Profile?.Name);
        Assert.IsTrue(presenter.State.Profile?.Created == true);
        Assert.AreSame(published.Profile, presenter.State.Profile);
        Assert.AreSame(published.Session, presenter.State.Session);
        Assert.AreSame(published.Session, session.State);
        Assert.AreNotSame(originalDisplay.Profile, presenter.State.Profile, "Cancellation must not restore the pre-load display.");
        Assert.AreEqual(original, presenter.State.DisplayOwnerContext);
        Assert.AreEqual(original, presenter.State.Session.OwnerContext);
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Owner_bound_load_cancellation_does_not_retain_owner_after_switch_or_ABA(bool returnToOwnerA)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp original = presenter.State.DisplayOwnerContext!.Value;
        using CancellationTokenSource canceled = new();
        client.AfterBoundOverview = () =>
        {
            if (returnToOwnerA) client.TransitionAwayAndBack();
            else client.TransitionToOwnerB();
            canceled.Cancel();
            throw new OperationCanceledException(canceled.Token);
        };
        IOwnerBoundWorkspaceRefreshPresenter bound = presenter;

        await bound.LoadAsync(original, id, canceled.Token);

        Assert.AreNotEqual(original, client.CaptureOwnerContext());
        Assert.IsNull(presenter.State.DisplayOwnerContext, "Cancellation cannot reauthorize a departed owner epoch.");
        Assert.IsFalse(presenter.State.IsBusy);
        int reads = client.BoundOverviewCalls;
        CharacterOverviewState rejected = presenter.State;
        client.AfterBoundOverview = null;
        await bound.LoadAsync(original, id, CancellationToken.None);
        Assert.AreEqual(reads, client.BoundOverviewCalls, "A stale original-owner retry must not dispatch another read.");
        Assert.AreSame(rejected, presenter.State);
    }

    [TestMethod]
    public async Task Owner_bound_load_cancellation_never_republishes_over_a_newer_same_owner_display()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        var session = new WorkspaceSessionPresenter(new WorkspaceSessionManager());
        PausingDisplayStateFactory factory = new();
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client,
            workspaceSessionPresenter: session, workspaceOverviewStateFactory: factory);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp original = presenter.State.DisplayOwnerContext!.Value;
        using CancellationTokenSource canceled = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        int pause = 1;
        factory.AfterMaterialization = _ =>
        {
            if (Interlocked.Exchange(ref pause, 0) == 0) return;
            entered.TrySetResult();
            // The workspace read gate is already released here. Pausing inside
            // AfterBoundOverview would queue the successor behind this read.
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5)), "Canceled materialized display was not released.");
            canceled.Token.ThrowIfCancellationRequested();
        };
        IOwnerBoundWorkspaceRefreshPresenter bound = presenter;
        Task pending = Task.Run(() => bound.LoadAsync(original, id, canceled.Token));
        CharacterOverviewState winner = presenter.State;
        WorkspaceSessionState winningSession = session.State;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await presenter.LoadAsync(id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            winner = presenter.State;
            winningSession = session.State;
            Assert.AreEqual(original, winner.DisplayOwnerContext);
            Assert.IsFalse(winner.IsBusy);
        }
        finally
        {
            canceled.Cancel();
            release.Set();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.AreSame(winner, presenter.State,
            "Even an equal workspace/revision/owner cannot authorize an old generation to republish after cancellation.");
        Assert.AreSame(winningSession, session.State);
        Assert.AreEqual(original, presenter.State.DisplayOwnerContext);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    [DataRow("load")]
    [DataRow("close")]
    [DataRow("dispose")]
    [DataRow("switch-away-back")]
    [DataRow("import")]
    public async Task Displayed_owner_context_does_not_publish_late_materialized_state(string successor)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        client.SeedWorkspace("ws-owner-bound", "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5, contentRevision: 5, savedRevision: 5);
        using ManualResetEventSlim release = new();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PausingDisplayStateFactory factory = new();
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client, workspaceOverviewStateFactory: factory);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        OwnerContextStamp ownerA = presenter.State.DisplayOwnerContext
            ?? throw new AssertFailedException("Initial owner-bound load failed.");
        int pause = 1;
        factory.AfterMaterialization = _ =>
        {
            if (Interlocked.Exchange(ref pause, 0) == 0) return;
            entered.TrySetResult();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5)), "Late display result was not released.");
        };
        Task pending = Task.Run(() => presenter.LoadAsync(id, CancellationToken.None));
        Task? disposal = null;
        CharacterOverviewState winner = presenter.State;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            client.TransitionToOwnerB();
            switch (successor)
            {
                case "load": await presenter.LoadAsync(id, CancellationToken.None); break;
                case "close": await presenter.CloseWorkspaceAsync(id, CancellationToken.None); break;
                case "dispose": disposal = presenter.DisposeAsync().AsTask(); break;
                case "switch-away-back":
                    client.SeedWorkspace("ws-other", "Other", "OTHER", rulesetId: RulesetDefaults.Sr5);
                    await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-other"), CancellationToken.None);
                    await presenter.SwitchWorkspaceAsync(id, CancellationToken.None);
                    break;
                case "import": await presenter.ImportAsync(new WorkspaceImportDocument("<character><name>Imported</name></character>", RulesetDefaults.Sr5), CancellationToken.None); break;
            }
            winner = presenter.State;
        }
        finally { release.Set(); }
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        if (disposal is not null) await disposal.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreSame(winner, presenter.State, "The old already-materialized load republished after a newer display transition.");
        if (successor == "close") Assert.IsNull(presenter.State.WorkspaceId);
        if (successor is "load" or "switch-away-back" or "import")
        {
            Assert.IsNotNull(presenter.State.DisplayOwnerContext);
            Assert.AreNotEqual(ownerA, presenter.State.DisplayOwnerContext);
            Assert.AreEqual(client.CaptureOwnerContext(), presenter.State.DisplayOwnerContext);
        }
    }

    [TestMethod]
    public async Task Displayed_owner_context_discards_late_section_before_same_id_new_owner_load()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int pause = 1;
        client.AfterBoundSection = async () =>
        {
            if (Interlocked.Exchange(ref pause, 0) == 0) return;
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
        };
        Task pending = presenter.SelectTabAsync("tab-gear", CancellationToken.None);
        Task reload;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            client.TransitionToOwnerB();
            reload = presenter.LoadAsync(id, CancellationToken.None);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(pending, reload).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(client.CaptureOwnerContext(), presenter.State.DisplayOwnerContext);
        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual(id, presenter.State.WorkspaceId);
    }

    private sealed class PausingDisplayStateFactory : IWorkspaceOverviewStateFactory
    {
        private readonly WorkspaceOverviewStateFactory _inner = new();
        public Action<CharacterOverviewState>? AfterMaterialization { get; set; }
        public CharacterOverviewState CreateLoadedState(CharacterOverviewState currentState,
            CharacterWorkspaceId workspaceId, WorkspaceSessionState session, WorkspaceOverviewLoadResult loadedOverview,
            WorkspaceViewState? restoredView, bool hasSavedWorkspace)
        {
            CharacterOverviewState materialized = _inner.CreateLoadedState(currentState, workspaceId, session, loadedOverview, restoredView, hasSavedWorkspace);
            // Actual canonical load and state factory already ran; this pause is
            // after lifecycle CanPublish was computed but before presenter publication.
            AfterMaterialization?.Invoke(materialized);
            return materialized;
        }
    }

    [TestMethod]
    public async Task Displayed_owner_context_does_not_upgrade_cached_section_bytes()
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        WorkspaceOverviewLoadResult loaded = await new WorkspaceOverviewLoader().LoadAsync(client, id, CancellationToken.None);
        WorkspaceViewState cached = new("tab-gear", "gear-summary", "gear", "{\"oldOwner\":true}",
            [new SectionRowState("oldOwner", "true")], null, null, 5, 3);

        CharacterOverviewState restored = new WorkspaceOverviewStateFactory().CreateLoadedState(
            presenter.State, id, presenter.State.Session, loaded, cached, hasSavedWorkspace: true);

        Assert.AreEqual(loaded.DisplayOwnerContext, restored.DisplayOwnerContext);
        Assert.IsNotNull(restored.DisplayOwnerContext);
        Assert.AreEqual("tab-gear", restored.ActiveTabId, "Navigation preference is not owner authority.");
        Assert.IsNull(restored.ActiveSectionId);
        Assert.IsNull(restored.ActiveSectionJson);
        Assert.IsEmpty(restored.ActiveSectionRows);
        Assert.IsNull(restored.ActiveCollectionEditor);
    }

    [TestMethod]
    [DataRow("content-revision")]
    [DataRow("saved-revision")]
    [DataRow("document-bytes")]
    public async Task Displayed_owner_context_rejects_section_snapshot_drift(string drift)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        CharacterOverviewState expected = presenter.State;
        int captures = client.OwnerCaptureCalls;
        client.AfterBoundSection = () =>
        {
            if (drift == "document-bytes")
                client.SeedDocument(id.Value, client.GetDocument(id.Value) with
                {
                    State = client.GetDocument(id.Value).State with { Payload = "<character><name>Changed</name></character>" }
                });
            else
                client.SeedWorkspace(id.Value, "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5,
                    contentRevision: drift == "content-revision" ? 6 : 5,
                    savedRevision: drift == "saved-revision" ? 4 : 3);
            return Task.CompletedTask;
        };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => new WorkspaceSectionRenderer().RenderSectionAsync(
            client, expected, "gear", null, null, CancellationToken.None));

        Assert.AreEqual(captures, client.OwnerCaptureCalls, "Section reads reuse displayed authority, never capture a replacement stamp.");
        Assert.AreSame(expected, presenter.State);
    }

    private static CharacterOverviewPresenter CreateTrustedPresenter(
        IChummerClient client,
        IWorkspaceSessionManager? workspaceSessionManager = null,
        IDesktopDialogFactory? dialogFactory = null,
        IWorkspaceSessionPresenter? workspaceSessionPresenter = null,
        IOverviewCommandDispatcher? commandDispatcher = null,
        IDialogCoordinator? dialogCoordinator = null,
        IWorkspaceOverviewLoader? workspaceOverviewLoader = null,
        IWorkspaceSectionRenderer? workspaceSectionRenderer = null,
        IWorkspacePersistenceService? workspacePersistenceService = null,
        IWorkspaceViewStateStore? workspaceViewStateStore = null,
        IWorkspaceShellStateFactory? workspaceShellStateFactory = null,
        IWorkspaceRemoteCloseService? workspaceRemoteCloseService = null,
        IWorkspaceSessionActivationService? workspaceSessionActivationService = null,
        IWorkspaceOverviewStateFactory? workspaceOverviewStateFactory = null,
        IWorkspaceOverviewLifecycleCoordinator? workspaceOverviewLifecycleCoordinator = null,
        IShellBootstrapDataProvider? bootstrapDataProvider = null,
        IRulesetShellCatalogResolver? shellCatalogResolver = null,
        IShellPresenter? shellPresenter = null,
        IRulesetCapabilityHost? engineEvaluator = null,
        IWorkspaceOperationCoordinator? workspaceOperationCoordinator = null,
        IWorkspaceRecoveryPayloadStore? workspaceRecoveryPayloadStore = null,
        TimeSpan? deletionNotificationBudget = null,
        ISr6CareerAttributeRecoveryStore? sr6RecoveryStore = null)
        => new CharacterOverviewPresenter(
            client,
            workspaceSessionManager,
            dialogFactory,
            workspaceSessionPresenter,
            commandDispatcher,
            dialogCoordinator,
            workspaceOverviewLoader ?? WorkspaceOverviewLoader.CreateCompositionBound(client),
            workspaceSectionRenderer,
            workspacePersistenceService,
            workspaceViewStateStore,
            workspaceShellStateFactory,
            workspaceRemoteCloseService,
            workspaceSessionActivationService,
            workspaceOverviewStateFactory,
            workspaceOverviewLifecycleCoordinator,
            bootstrapDataProvider,
            shellCatalogResolver,
            shellPresenter,
            engineEvaluator,
            workspaceOperationCoordinator,
            workspaceRecoveryPayloadStore,
            deletionNotificationBudget,
            sr6CareerAttributeRecoveryStore: sr6RecoveryStore);

    [TestMethod]
    [DataRow(WorkspaceCollectionKind.Contact)]
    [DataRow(WorkspaceCollectionKind.Pet)]
    public async Task Linked_character_preview_matches_actual_presenter_replacement_without_dispatching(
        WorkspaceCollectionKind kind)
    {
        const string xml = """
            <character><name>Preview</name><alias>PREVIEW</alias><created>True</created>
              <metatype>Human</metatype><buildmethod>Priority</buildmethod>
              <createdversion>1.0</createdversion><appversion>1.0</appversion><karma>0</karma><nuyen>0</nuyen>
              <contacts>
                <contact><guid>shared</guid><name>Original contact</name><metatype>Human</metatype><gender>Female</gender><age>38</age><type>Contact</type></contact>
                <contact><guid>shared</guid><name>Original pet</name><metatype>Dog</metatype><type>Pet</type></contact>
              </contacts>
              <notes>Preserve unrelated content</notes>
            </character>
            """;
        const string workspace = "ws-linked-preview";
        var client = new FakeChummerClient();
        client.SeedWorkspace(workspace, "Preview", "PREVIEW", rulesetId: RulesetDefaults.Sr5, contentRevision: 5, savedRevision: 3);
        WorkspaceDocument baseline = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(xml, RulesetDefaults.Sr5));
        client.SeedDocument(workspace, baseline);
        var presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(new CharacterWorkspaceId(workspace), CancellationToken.None);
        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual(workspace, presenter.State.WorkspaceId?.Value);
        Assert.AreEqual(5L, presenter.State.ContentRevision);
        WorkspaceCollectionItemTarget target = new(kind, "shared");
        CharacterLinkedDocument identity = new(
            "  Neon Fox  ", "Aiko", "Neon Fox", "Elf", "Dryad", string.Empty, string.Empty);
        string firstFile = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "linked-characters", "preview-first.chum5"));
        string secondFile = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "linked-characters", "preview-second.chum5lz"));
        WorkspaceCollectionMutationRequest[] requests =
        [
            new WorkspaceSetLinkedCharacterRequest(target, firstFile, "linked-characters/preview-first.chum5", "First.chum5", identity),
            new WorkspaceSetLinkedCharacterRequest(target, secondFile, "linked-characters/preview-second.chum5lz", "Second.chum5lz",
                identity with { CharacterName = "Replacement", Metatype = string.Empty, Metavariant = string.Empty }),
            new WorkspaceRemoveLinkedCharacterRequest(target)
        ];

        foreach (WorkspaceCollectionMutationRequest request in requests)
        {
            WorkspaceDocument before = client.GetDocument(workspace);
            long revision = client.GetWorkspaceItem(workspace).ContentRevision;
            int previousDispatchCount = client.ReplaceWorkspaceCalls;
            WorkspaceDocument preview = WorkspaceLinkedCharacterMutationPreview.Create(before, request);
            Assert.AreEqual(previousDispatchCount, client.ReplaceWorkspaceCalls, "Preview must not dispatch a mutation.");
            Assert.AreSame(before, client.GetDocument(workspace));
            Assert.AreEqual(revision, client.GetWorkspaceItem(workspace).ContentRevision);

            await presenter.ApplyCollectionMutationAsync(request, CancellationToken.None);

            Assert.AreEqual(previousDispatchCount + 1, client.ReplaceWorkspaceCalls, presenter.State.Error);
            Assert.AreEqual(revision, client.LastReplaceExpectedContentRevision);
            Assert.AreEqual(new CharacterWorkspaceId(workspace), client.LastReplaceWorkspaceId);
            Assert.IsNotNull(client.LastReplacedDocument);
            Assert.AreEqual(preview.Content, client.LastReplacedDocument.Content);
            Assert.AreEqual(JsonSerializer.Serialize(preview), JsonSerializer.Serialize(client.LastReplacedDocument));
            Assert.AreEqual(JsonSerializer.Serialize(preview), JsonSerializer.Serialize(client.GetDocument(workspace)));
            Assert.AreEqual(revision + 1, client.GetWorkspaceItem(workspace).ContentRevision);
            Assert.AreEqual(3L, client.GetWorkspaceItem(workspace).SavedRevision);
            Assert.AreEqual(revision + 1, presenter.State.ContentRevision);
            Assert.IsNull(presenter.State.Error);
        }

        Assert.AreEqual(5L + requests.Length, client.GetWorkspaceItem(workspace).ContentRevision);
        Assert.AreEqual(baseline.Content, CanonicalizeRecoveryTestDocument(new WorkspaceDocument(xml, RulesetDefaults.Sr5)).Content);
    }

    [TestMethod]
    public async Task InitializeAsync_loads_command_catalog()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);

        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsNull(presenter.State.Error);
        Assert.IsGreaterThan(0, presenter.State.Commands.Count);
        Assert.AreEqual("new_character", presenter.State.Commands[0].Id);
        Assert.IsGreaterThan(0, presenter.State.NavigationTabs.Count);
        Assert.AreEqual("tab-info", presenter.State.NavigationTabs[0].Id);
    }

    [TestMethod]
    public async Task Creation_bootstrap_work_does_not_hold_the_calling_thread()
    {
        int callerThreadId = 0;
        int workerThreadId = 0;
        TaskCompletionSource workerEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseWorker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Task<string>> callerReturned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // A thread-pool test caller may legitimately be reused for Task.Run after
        // the test awaits. A dedicated caller proves non-blocking dispatch without
        // confusing that reuse with UI-thread execution on a single-CPU runner.
        Thread caller = new(() =>
        {
            callerThreadId = Environment.CurrentManagedThreadId;
            try
            {
                callerReturned.TrySetResult(CharacterOverviewPresenter.RunCreationBootstrapWorkAsync(
                    () =>
                    {
                        workerThreadId = Environment.CurrentManagedThreadId;
                        workerEntered.TrySetResult();
                        releaseWorker.Task.GetAwaiter().GetResult();
                        return "created";
                    }, CancellationToken.None));
            }
            catch (Exception error) { callerReturned.TrySetException(error); }
        }) { IsBackground = true };
        caller.Start();
        Task<string> work;
        try
        {
            work = await callerReturned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await workerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(work.IsCompleted);
            Assert.AreNotEqual(callerThreadId, workerThreadId);
        }
        finally
        {
            // A failed assertion must not strand a blocked worker in the suite.
            releaseWorker.TrySetResult();
            caller.Join(TimeSpan.FromSeconds(5));
        }
        Assert.AreEqual("created", await work);
    }

    [TestMethod]
    public async Task InitializeAsync_restores_open_workspaces_from_service()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-legacy-1", "Legacy One", "L1", DateTimeOffset.UtcNow.AddMinutes(-10));
        client.SeedWorkspace("ws-legacy-2", "Legacy Two", "L2", DateTimeOffset.UtcNow.AddMinutes(-1));
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);

        Assert.HasCount(2, presenter.State.OpenWorkspaces);
        Assert.AreEqual("ws-legacy-2", presenter.State.OpenWorkspaces[0].Id.Value);
        Assert.AreEqual("ws-legacy-1", presenter.State.OpenWorkspaces[1].Id.Value);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Restored 2 runner dossiers.");
    }

    [TestMethod]
    public async Task InitializeAsync_reuses_initialized_shell_state_without_refetching_bootstrap()
    {
        var client = new FakeChummerClient();
        var shellState = ShellState.Empty with
        {
            Commands = FakeChummerClient.Commands,
            NavigationTabs = FakeChummerClient.Tabs,
            OpenWorkspaces =
            [
                new ShellWorkspaceState(
                    Id: new CharacterWorkspaceId("ws-shell-1"),
                    Name: "Shell Workspace",
                    Alias: "SHELL",
                    LastOpenedUtc: DateTimeOffset.UtcNow,
                    RulesetId: "sr6")
            ],
            ActiveRulesetId = "sr6",
            ActiveWorkspaceId = new CharacterWorkspaceId("ws-shell-1")
        };

        var presenter = CreateTrustedPresenter(
            client,
            shellPresenter: new ShellPresenterStub(shellState));

        await presenter.InitializeAsync(CancellationToken.None);

        Assert.AreEqual(0, client.GetCommandsCalls);
        Assert.AreEqual(0, client.GetNavigationTabsCalls);
        Assert.AreEqual(0, client.ListWorkspacesCalls);
        Assert.HasCount(1, presenter.State.OpenWorkspaces);
        Assert.AreEqual("ws-shell-1", presenter.State.OpenWorkspaces[0].Id.Value);
        Assert.AreEqual("sr6", presenter.State.OpenWorkspaces[0].RulesetId);
    }

    [TestMethod]
    public async Task LoadAsync_populates_profile_progress_and_skills()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);

        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsNull(presenter.State.Error);
        Assert.IsNotNull(presenter.State.Profile);
        Assert.IsNotNull(presenter.State.Progress);
        Assert.IsNotNull(presenter.State.Skills);
        Assert.IsNotNull(presenter.State.Rules);
        Assert.IsNotNull(presenter.State.Build);
        Assert.IsNotNull(presenter.State.Movement);
        Assert.IsNotNull(presenter.State.Awakening);
        Assert.IsTrue(string.IsNullOrWhiteSpace(presenter.State.Notice));
        Assert.IsNull(presenter.State.LatestPortabilityActivity);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("BLUE", presenter.State.Profile.Alias);
    }

    [TestMethod]
    public async Task ImportAsync_loads_workspace_and_sections()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.ImportAsync(
            new WorkspaceImportDocument("<character><name>Imported</name></character>", RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml),
            CancellationToken.None);

        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.IsNotNull(presenter.State.Profile);
        Assert.IsNotNull(presenter.State.Progress);
        Assert.IsNotNull(presenter.State.Skills);
        Assert.IsNotNull(presenter.State.Rules);
        Assert.IsNotNull(presenter.State.Build);
        Assert.IsNotNull(presenter.State.Movement);
        Assert.IsNotNull(presenter.State.Awakening);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Portable import ready:");
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Portable import completed");
        Assert.IsNotNull(presenter.State.LatestPortabilityActivity);
        Assert.AreEqual("Last portable import", presenter.State.LatestPortabilityActivity?.Title);
    }

    [TestMethod]
    public async Task LoadAsync_selects_default_surface_when_workspace_has_no_restored_view()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);

        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"profile\"");
    }

    [TestMethod]
    public async Task ImportAsync_selects_default_surface_when_workspace_has_no_restored_view()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.ImportAsync(
            new WorkspaceImportDocument("<character><name>Imported</name></character>", RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml),
            CancellationToken.None);

        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"profile\"");
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_new_character_opens_creation_dialog()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync("new_character", CancellationToken.None);

        Assert.IsNull(client.LastImportedDocument);
        Assert.AreEqual("new_character", presenter.State.LastCommandId);
        Assert.AreEqual("dialog.new_character", presenter.State.ActiveDialog?.Id);
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsNull(presenter.State.Profile);
    }

    private static string CreateUnavailableRosterPath()
    {
        // A FILE occupying the candidate folder path makes Directory.CreateDirectory fail with
        // IOException identically on Windows and Linux, producing a genuinely unavailable roster
        // folder on every platform. The previous /proc fixture was Linux-only: on Windows it
        // silently resolves to a <drive>:\proc\ path and gets created successfully, so the
        // fixture stopped exercising the failure route (and polluted the drive root).
        string candidate = Path.Combine(Path.GetTempPath(), "chummer-unavailable-roster-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(candidate, new byte[] { 0x1A });
        return candidate;
    }

    [TestMethod]
    [DataRow("refresh_watch_folder")]
    [DataRow("open_roster_folder")]
    public async Task Character_roster_folder_actions_report_unwritable_paths_without_crashing(string actionId)
    {
        string unavailableRosterPath = CreateUnavailableRosterPath();
        DesktopPreferenceState retainedPreferences = DesktopPreferenceStateRuntime.Current;
        DesktopPreferenceStateRuntime.SetCurrent(retainedPreferences with
        {
            CharacterRosterPath = unavailableRosterPath
        });
        try
        {
            var client = new FakeChummerClient();
            var presenter = CreateTrustedPresenter(client);

            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.ExecuteCommandAsync("character_roster", CancellationToken.None);

            await presenter.ExecuteDialogActionAsync(actionId, CancellationToken.None);

            Assert.AreEqual("dialog.character_roster", presenter.State.ActiveDialog?.Id);
            Assert.IsNull(presenter.State.Error);
            StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Roster folder is unavailable");
            StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Global Settings");
        }
        finally
        {
            DesktopPreferenceStateRuntime.SetCurrent(retainedPreferences);
            try { File.Delete(unavailableRosterPath); } catch { /* best effort cleanup */ }
        }
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_new_critter_imports_starter_critter_workspace()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync("new_critter", CancellationToken.None);

        Assert.IsNotNull(client.LastImportedDocument);
        Assert.AreEqual(RulesetDefaults.Sr5, client.LastImportedDocument!.RulesetId);
        StringAssert.Contains(client.LastImportedDocument.Content, "<name>New Critter</name>");
        Assert.AreEqual("new_critter", presenter.State.LastCommandId);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task ImportAsync_only_a_root_portable_payload_defers_edition_selection_to_Core()
    {
        string late = "{\"Summary\":\"" + new string('a', 5000) + "\",\"NativeWorkspace\":{}}";
        foreach (var (payload, expected) in new[]
        {
            (late, string.Empty),
            ("""{ "profile": { "NativeWorkspace": {} } }""", RulesetDefaults.Sr5),
            ("""{ "name": "NativeWorkspace" }""", RulesetDefaults.Sr5)
        })
        {
            var client = new FakeChummerClient();
            var presenter = CreateTrustedPresenter(client);
            await presenter.ImportAsync(new WorkspaceImportDocument(payload, string.Empty, WorkspaceDocumentFormat.Json),
                CancellationToken.None);
            Assert.AreEqual(expected, client.LastImportedDocument?.RulesetId);
            Assert.AreEqual(payload, client.LastImportedDocument?.Content);
        }
    }

    [TestMethod]
    public async Task ImportAsync_resolves_ruleset_from_bootstrap_when_document_seed_is_blank()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.ImportAsync(
            new WorkspaceImportDocument("<character><name>Imported</name></character>", string.Empty, WorkspaceDocumentFormat.NativeXml),
            CancellationToken.None);

        Assert.IsNotNull(client.LastImportedDocument);
        Assert.AreEqual(RulesetDefaults.Sr5, client.LastImportedDocument!.RulesetId);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task ImportAsync_resolves_ruleset_from_document_gameedition_when_document_seed_is_blank()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.ImportAsync(
            new WorkspaceImportDocument(
                "<character><gameedition>SR6</gameedition><name>Imported</name></character>",
                string.Empty,
                WorkspaceDocumentFormat.NativeXml),
            CancellationToken.None);

        Assert.IsNotNull(client.LastImportedDocument);
        Assert.AreEqual("sr6", client.LastImportedDocument!.RulesetId);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task ImportAsync_resolves_sr4_alias_from_document_gameedition_when_document_seed_is_blank()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.ImportAsync(
            new WorkspaceImportDocument(
                "<character><gameedition>Shadowrun 4</gameedition><name>Imported</name></character>",
                string.Empty,
                WorkspaceDocumentFormat.NativeXml),
            CancellationToken.None);

        Assert.IsNotNull(client.LastImportedDocument);
        Assert.AreEqual(RulesetDefaults.Sr4, client.LastImportedDocument!.RulesetId);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task LoadAsync_tracks_open_workspaces_for_multi_document_shell_state()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);

        Assert.AreEqual("ws-2", presenter.State.WorkspaceId?.Value);
        Assert.HasCount(2, presenter.State.OpenWorkspaces);
        string[] expectedWorkspaceIds = ["ws-1", "ws-2"];
        CollectionAssert.AreEquivalent(
            expectedWorkspaceIds,
            presenter.State.OpenWorkspaces.Select(workspace => workspace.Id.Value).ToArray());
    }

    [TestMethod]
    public async Task LoadAsync_derives_session_ruleset_from_workspace_document_when_unspecified()
    {
        // The SR6 play admission gate reads the session's open-workspace
        // ruleset. Fresh SR6 dossiers activated through the generic load path
        // (creation bundle not current, or receipt-only bootstrap) never pass
        // an explicit ruleset; the loaded document carries its own ruleset id
        // and the session must not open with an empty ruleset.
        var client = new FakeChummerClient();
        client.SeedWorkspace(
            "ws-sr6-generic", "Generic SR6", "GSR6",
            rulesetId: RulesetDefaults.Sr6);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6-generic"), CancellationToken.None);

        OpenWorkspaceState? activeWorkspace = presenter.State.Session.FindWorkspace(new CharacterWorkspaceId("ws-sr6-generic"));
        Assert.IsNotNull(activeWorkspace);
        Assert.AreEqual(RulesetDefaults.Sr6, activeWorkspace.RulesetId);
    }

    [TestMethod]
    public async Task LoadAsync_derives_session_ruleset_from_document_when_roster_list_is_stale()
    {
        // Roster metadata can lag the durable document (creation then first
        // save across processes). The document is the authority.
        var client = new FakeChummerClient();
        client.SeedWorkspace(
            "ws-sr6-doc", "Doc SR6", "DSR6",
            rulesetId: RulesetDefaults.Sr5);
        client.SeedDocument(
            "ws-sr6-doc",
            "<character><name>Doc SR6</name><alias>DSR6</alias></character>",
            RulesetDefaults.Sr6);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6-doc"), CancellationToken.None);

        OpenWorkspaceState? activeWorkspace = presenter.State.Session.FindWorkspace(new CharacterWorkspaceId("ws-sr6-doc"));
        Assert.IsNotNull(activeWorkspace);
        Assert.AreEqual(RulesetDefaults.Sr6, activeWorkspace.RulesetId);
    }

    [TestMethod]
    public async Task SwitchWorkspaceAsync_restores_workspace_specific_tab_and_section_context()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-info", CancellationToken.None);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-gear", CancellationToken.None);

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        Assert.AreEqual("ws-2", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("tab-gear", presenter.State.ActiveTabId);
        Assert.AreEqual("gear", presenter.State.ActiveSectionId);
    }

    [TestMethod]
    public async Task SwitchWorkspaceAsync_does_not_reload_when_target_workspace_is_already_active()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        int getProfileCalls = client.GetProfileCalls;

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);

        Assert.AreEqual(getProfileCalls, client.GetProfileCalls);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("Dossier 'ws-1' is already active.", presenter.State.Notice);
    }

    [TestMethod]
    [DataRow("cleared-display")]
    [DataRow("cleared-session")]
    [DataRow("owner-b")]
    [DataRow("owner-aba")]
    public async Task SwitchWorkspaceAsync_reloads_cached_identity_without_a_current_owner_display(string scenario)
    {
        OwnerBoundFakeChummerClient client = new();
        SeedOwnerBoundWorkspace(client);
        client.SeedWorkspace("ws-owner-bound", "Owner", "OWNER", rulesetId: RulesetDefaults.Sr5,
            contentRevision: 5, savedRevision: 5);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId id = new("ws-owner-bound");
        await presenter.LoadAsync(id, CancellationToken.None);
        Assert.IsNull(presenter.State.Error);
        int reads = client.BoundOverviewCalls;
        CharacterOverviewState state = presenter.State;
        if (scenario == "cleared-display")
            state = CharacterOverviewState.Empty with { Session = state.Session };
        else if (scenario == "cleared-session")
            state = state with { Session = WorkspaceSessionState.Empty };
        else if (scenario == "owner-b") client.TransitionToOwnerB();
        else client.TransitionAwayAndBack();

        // Exercise the same long-lived lifecycle instance after its host has
        // retired the display/session or changed owner, without clearing its ID.
        var lifecycle = (IWorkspaceOverviewLifecycleCoordinator)typeof(CharacterOverviewPresenter)
            .GetField("_workspaceOverviewLifecycleCoordinator", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(presenter)!;
        WorkspaceOverviewLifecycleResult loaded = await lifecycle.SwitchAsync(state, id, CancellationToken.None);

        Assert.IsTrue(loaded.CanPublish);
        Assert.AreEqual(reads + 1, client.BoundOverviewCalls, "Cached identity must not replace an actual owner-bound read.");
        Assert.IsNotNull(loaded.State.Profile);
        Assert.AreEqual(id, loaded.State.WorkspaceId);
        Assert.AreEqual(id, loaded.State.Session.ActiveWorkspaceId);
        Assert.AreEqual(client.CaptureOwnerContext(), loaded.State.DisplayOwnerContext);
        Assert.AreEqual(client.CaptureOwnerContext(), loaded.State.Session.OwnerContext);
    }

    [TestMethod]
    public async Task CloseWorkspaceAsync_closes_active_workspace_and_switches_to_recent_workspace()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        await presenter.CloseWorkspaceAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);

        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("ws-1", presenter.State.Session.ActiveWorkspaceId?.Value);
        Assert.HasCount(1, presenter.State.Session.OpenWorkspaces);
        Assert.AreEqual("ws-1", presenter.State.Session.OpenWorkspaces[0].Id.Value);
    }

    [TestMethod]
    public async Task CloseWorkspaceAsync_handles_remote_close_errors_and_keeps_local_shell_consistent()
    {
        var client = new FakeChummerClient
        {
            ThrowOnCloseWorkspace = true
        };
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        await presenter.CloseWorkspaceAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);

        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("ws-1", presenter.State.Session.ActiveWorkspaceId?.Value);
        Assert.HasCount(1, presenter.State.OpenWorkspaces);
        Assert.AreEqual(0, client.CloseWorkspaceCalls);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "without deleting it");
    }

    [TestMethod]
    public async Task CloseWorkspaceAsync_is_non_destructive_and_workspace_can_reopen()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-close", "Close Me", "CLOSE", contentRevision: 4, savedRevision: 4);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-close"), CancellationToken.None);
        await presenter.CloseWorkspaceAsync(new CharacterWorkspaceId("ws-close"), CancellationToken.None);

        Assert.AreEqual(0, client.CloseWorkspaceCalls);
        Assert.IsTrue(client.ContainsWorkspace("ws-close"));
        Assert.IsNull(presenter.State.WorkspaceId);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-close"), CancellationToken.None);

        Assert.AreEqual("ws-close", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual(4L, presenter.State.ContentRevision);
        Assert.AreEqual(4L, presenter.State.SavedRevision);
        Assert.IsFalse(presenter.State.IsDirty);
    }

    [TestMethod]
    public async Task DeleteWorkspaceAsync_requires_confirmation_and_then_deletes_clean_workspace()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-delete", "Delete Me", "DELETE", contentRevision: 3, savedRevision: 3);
        var presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId workspaceId = new("ws-delete");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        await presenter.DeleteWorkspaceAsync(workspaceId, confirmed: false, CancellationToken.None);

        Assert.AreEqual(0, client.CloseWorkspaceCalls);
        Assert.IsTrue(client.ContainsWorkspace(workspaceId.Value));
        Assert.AreEqual(
            $"Delete dossier '{workspaceId.Value}' from Chummer? It will no longer appear in your account. Files you downloaded are not affected.",
            presenter.State.Notice);

        await presenter.DeleteWorkspaceAsync(workspaceId, confirmed: true, CancellationToken.None);

        Assert.AreEqual(1, client.CloseWorkspaceCalls);
        Assert.IsFalse(client.ContainsWorkspace(workspaceId.Value));
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.HasCount(0, presenter.State.OpenWorkspaces);
        Assert.AreEqual($"Deleted dossier '{workspaceId.Value}' from Chummer.", presenter.State.Notice);
    }

    [TestMethod]
    public async Task DeleteWorkspaceAsync_callback_failure_cannot_resurrect_receipt_backed_commit()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-delete-notify", "Delete Notify", "DELETE", contentRevision: 7, savedRevision: 7);
        var presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId workspaceId = new("ws-delete-notify");
        WorkspaceDeletionCommit? observedCommit = null;
        ((IWorkspaceDeletionCommitSource)presenter).WorkspaceDeletionCommitted += (commit, _) =>
        {
            observedCommit = commit;
            throw new InvalidOperationException("Simulated cross-tab callback failure.");
        };

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        await presenter.DeleteWorkspaceAsync(workspaceId, confirmed: true, CancellationToken.None);

        Assert.IsNotNull(observedCommit);
        Assert.AreEqual(workspaceId, observedCommit.WorkspaceId);
        Assert.AreEqual(7L, observedCommit.Revision);
        Assert.AreEqual(1, client.CloseWorkspaceCalls);
        Assert.IsFalse(client.ContainsWorkspace(workspaceId.Value));
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.HasCount(0, presenter.State.OpenWorkspaces);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task DeleteWorkspaceAsync_conflict_or_null_receipt_emits_no_commit()
    {
        var conflictClient = new FakeChummerClient();
        conflictClient.SeedWorkspace("ws-delete-conflict", "Conflict", "CONFLICT", contentRevision: 3, savedRevision: 3);
        var conflictPresenter = CreateTrustedPresenter(conflictClient);
        CharacterWorkspaceId conflictId = new("ws-delete-conflict");
        int conflictNotifications = 0;
        ((IWorkspaceDeletionCommitSource)conflictPresenter).WorkspaceDeletionCommitted += (_, _) =>
        {
            conflictNotifications++;
            return Task.CompletedTask;
        };

        await conflictPresenter.LoadAsync(conflictId, CancellationToken.None);
        conflictClient.SeedWorkspace(conflictId.Value, "Winner", "WINNER", contentRevision: 4, savedRevision: 4);
        await conflictPresenter.DeleteWorkspaceAsync(conflictId, confirmed: true, CancellationToken.None);

        Assert.AreEqual(0, conflictNotifications);
        Assert.IsTrue(conflictClient.ContainsWorkspace(conflictId.Value));
        Assert.AreEqual(conflictId, conflictPresenter.State.WorkspaceId);

        var nullReceiptClient = new FakeChummerClient { ReturnNullDeleteReceipt = true };
        nullReceiptClient.SeedWorkspace("ws-delete-null", "Null", "NULL", contentRevision: 5, savedRevision: 5);
        var nullReceiptPresenter = CreateTrustedPresenter(nullReceiptClient);
        CharacterWorkspaceId nullReceiptId = new("ws-delete-null");
        int nullReceiptNotifications = 0;
        ((IWorkspaceDeletionCommitSource)nullReceiptPresenter).WorkspaceDeletionCommitted += (_, _) =>
        {
            nullReceiptNotifications++;
            return Task.CompletedTask;
        };

        await nullReceiptPresenter.LoadAsync(nullReceiptId, CancellationToken.None);
        await nullReceiptPresenter.DeleteWorkspaceAsync(nullReceiptId, confirmed: true, CancellationToken.None);

        Assert.AreEqual(0, nullReceiptNotifications);
        Assert.IsTrue(nullReceiptClient.ContainsWorkspace(nullReceiptId.Value));
        Assert.AreEqual(nullReceiptId, nullReceiptPresenter.State.WorkspaceId);
        StringAssert.Contains(nullReceiptPresenter.State.Error ?? string.Empty, "revision receipt");
    }

    [TestMethod]
    public async Task DeleteWorkspaceAsync_request_cancellation_after_cas_receipt_remains_committed_success()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-delete-cancel", "Delete Cancel", "CANCEL", contentRevision: 6, savedRevision: 6);
        using var request = new CancellationTokenSource();
        client.DeleteReceiptCommitted = request.Cancel;
        var presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId workspaceId = new("ws-delete-cancel");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        await presenter.DeleteWorkspaceAsync(workspaceId, confirmed: true, request.Token);

        Assert.IsTrue(request.IsCancellationRequested);
        Assert.IsFalse(client.ContainsWorkspace(workspaceId.Value));
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual($"Deleted dossier '{workspaceId.Value}' from Chummer.", presenter.State.Notice);
    }

    [TestMethod]
    public async Task Hung_deletion_subscriber_does_not_suppress_later_tombstones_for_responsive_subscribers()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-delete-hung-1", "First", "FIRST", contentRevision: 2, savedRevision: 2);
        client.SeedWorkspace("ws-delete-hung-2", "Second", "SECOND", contentRevision: 3, savedRevision: 3);
        using var presenter = CreateTrustedPresenter(
            client,
            deletionNotificationBudget: TimeSpan.FromMilliseconds(25));
        var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<string>();
        IWorkspaceDeletionCommitSource source = presenter;
        source.WorkspaceDeletionCommitted += (_, _) => never.Task;
        source.WorkspaceDeletionCommitted += (commit, _) =>
        {
            lock (received)
                received.Add(commit.WorkspaceId.Value);
            return Task.CompletedTask;
        };

        var first = new CharacterWorkspaceId("ws-delete-hung-1");
        var second = new CharacterWorkspaceId("ws-delete-hung-2");
        try
        {
            await presenter.LoadAsync(first, CancellationToken.None);
            await presenter.DeleteWorkspaceAsync(first, confirmed: true, CancellationToken.None);
            await presenter.LoadAsync(second, CancellationToken.None);
            await presenter.DeleteWorkspaceAsync(second, confirmed: true, CancellationToken.None);

            CollectionAssert.AreEqual(
                new[] { first.Value, second.Value },
                received.ToArray());
        }
        finally
        {
            // The production owner now correctly drains lifecycle subscriber
            // lanes. Release this deliberately hung fixture before the owned
            // lifecycle is disposed, including when an assertion fails.
            never.TrySetResult(true);
        }
    }

    [TestMethod]
    public async Task Slow_deletion_subscriber_receives_only_newest_bounded_pending_tombstone()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-delete-pending-1", "First", "FIRST", contentRevision: 1, savedRevision: 1);
        client.SeedWorkspace("ws-delete-pending-2", "Second", "SECOND", contentRevision: 2, savedRevision: 2);
        client.SeedWorkspace("ws-delete-pending-3", "Third", "THIRD", contentRevision: 3, savedRevision: 3);
        using var presenter = CreateTrustedPresenter(
            client,
            deletionNotificationBudget: TimeSpan.FromMilliseconds(25));
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newestObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<string>();
        IWorkspaceDeletionCommitSource source = presenter;
        source.WorkspaceDeletionCommitted += async (commit, _) =>
        {
            bool first;
            lock (received)
            {
                received.Add(commit.WorkspaceId.Value);
                first = received.Count == 1;
            }

            if (first)
            {
                firstStarted.TrySetResult(true);
                await releaseFirst.Task.ConfigureAwait(false);
            }
            else
            {
                newestObserved.TrySetResult(true);
            }
        };

        foreach (string key in new[] { "ws-delete-pending-1", "ws-delete-pending-2", "ws-delete-pending-3" })
        {
            var workspaceId = new CharacterWorkspaceId(key);
            await presenter.LoadAsync(workspaceId, CancellationToken.None);
            await presenter.DeleteWorkspaceAsync(workspaceId, confirmed: true, CancellationToken.None);
            if (key.EndsWith("-1", StringComparison.Ordinal))
                await firstStarted.Task;
        }

        releaseFirst.TrySetResult(true);
        await newestObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));

        lock (received)
        {
            CollectionAssert.AreEqual(
                new[] { "ws-delete-pending-1", "ws-delete-pending-3" },
                received.ToArray());
        }
    }

    [TestMethod]
    public async Task DeleteWorkspaceAsync_next_runner_load_failure_reports_committed_warning_not_deletion_failure()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-delete-next", "Next", "NEXT", contentRevision: 2, savedRevision: 2);
        client.SeedWorkspace("ws-delete-active", "Delete Active", "DELETE", contentRevision: 7, savedRevision: 7);
        var presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId nextId = new("ws-delete-next");
        CharacterWorkspaceId deletedId = new("ws-delete-active");

        await presenter.LoadAsync(nextId, CancellationToken.None);
        await presenter.LoadAsync(deletedId, CancellationToken.None);
        client.ThrowGetWorkspaceId = nextId.Value;
        await presenter.DeleteWorkspaceAsync(deletedId, confirmed: true, CancellationToken.None);

        Assert.IsFalse(client.ContainsWorkspace(deletedId.Value));
        Assert.IsTrue(client.ContainsWorkspace(nextId.Value));
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual(
            $"Deleted dossier '{deletedId.Value}' from Chummer, but the next runner could not be opened. Select another runner to continue.",
            presenter.State.Notice);
    }

    [TestMethod]
    public async Task Deleted_dirty_workspace_streams_byte_exact_memory_copy_without_remote_reread_then_clears_on_durable_close()
    {
        const string sourceXml = "<character><name>Byte Exact</name><alias>EXACT</alias><notes>local-only</notes></character>";
        WorkspaceDocument committedDocument = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            sourceXml,
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        string exactCommittedXml = committedDocument.Content;
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-recovery", "Byte Exact", "EXACT", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-recovery", committedDocument);
        var recoveryStore = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(
            client,
            workspaceRecoveryPayloadStore: recoveryStore);
        CharacterWorkspaceId workspaceId = new("ws-recovery");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability availability = ((IWorkspaceRecoveryCopySource)presenter)
            .GetRecoveryCopyAvailability(workspaceId, 5);
        Assert.IsTrue(availability.Available);

        CommandResult<WorkspaceRevisionReceipt> deleted = await client.CloseWorkspaceAsync(
            workspaceId,
            expectedContentRevision: 5,
            ct: CancellationToken.None);
        Assert.IsTrue(deleted.Success);
        int readsAfterDelete = client.GetWorkspaceCalls;
        int downloadsAfterDelete = client.DownloadCalls;

        WorkspaceRecoveryCopyExportResult exported = await ((IWorkspaceRecoveryCopySource)presenter)
            .PrepareRecoveryCopyAsync(
                workspaceId,
                expectedSourceRevision: 5,
                expectedLocalGeneration: availability.LocalGeneration,
                ct: CancellationToken.None);

        Assert.IsTrue(exported.Success, exported.Error);
        Assert.AreEqual("application/xml", exported.ContentType);
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNotNull(presenter.State.PendingRecoveryExport);
        WorkspaceRecoveryExportRequest request = presenter.State.PendingRecoveryExport!;
        Assert.AreEqual(Encoding.UTF8.GetByteCount(exactCommittedXml), request.DocumentLength);
        Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(
            request.ExportToken,
            "^[0-9a-f]{64}$"));
        Assert.AreEqual(readsAfterDelete, client.GetWorkspaceCalls);
        Assert.AreEqual(downloadsAfterDelete, client.DownloadCalls);

        WorkspaceRecoveryCloseResult prematureClose = await ((IWorkspaceRecoveryCopySource)presenter)
            .CloseExportedRecoveryCopyAsync(
                workspaceId,
                expectedSourceRevision: 5,
                expectedLocalGeneration: availability.LocalGeneration,
                ct: CancellationToken.None);
        Assert.IsFalse(prematureClose.Success);
        Assert.AreEqual(workspaceId, presenter.State.WorkspaceId);
        Assert.IsTrue(recoveryStore.GetAvailability(workspaceId, 5).Available);

        IWorkspaceRecoveryDownloadDispatchSink dispatch = presenter;
        Assert.IsTrue(dispatch.TryAcquireRecoveryCopyExportLease(
            request,
            out WorkspaceRecoveryPayloadLease? lease));
        Assert.IsNotNull(lease);
        await using (var copied = new MemoryStream())
        {
            using (lease)
            {
                await lease!.Stream.CopyToAsync(copied);
            }
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(exactCommittedXml), copied.ToArray());
        }
        Assert.IsTrue(dispatch.CompleteRecoveryCopyExport(
            request,
            new WorkspaceRecoveryBrowserExportOutcome(
                WorkspaceRecoveryBrowserExportOutcome.DurableSaved)));

        WorkspaceRecoveryCloseResult closed = await ((IWorkspaceRecoveryCopySource)presenter)
            .CloseExportedRecoveryCopyAsync(
                workspaceId,
                expectedSourceRevision: 5,
                expectedLocalGeneration: availability.LocalGeneration,
                ct: CancellationToken.None);

        Assert.IsTrue(closed.Success, closed.Error);
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsFalse(recoveryStore.GetAvailability(workspaceId, 5).Available);
        Assert.AreEqual(readsAfterDelete, client.GetWorkspaceCalls);
        Assert.AreEqual(downloadsAfterDelete, client.DownloadCalls);
    }

    [TestMethod]
    public async Task Blob_recovery_dispatch_requires_explicit_ack_before_preserved_runner_can_close()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-recovery-ack", "Recovery Ack", "ACK", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-recovery-ack", "<character><name>Recovery Ack</name></character>");
        var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        CharacterWorkspaceId workspaceId = new("ws-recovery-ack");
        IWorkspaceRecoveryCopySource source = presenter;
        IWorkspaceRecoveryDownloadDispatchSink dispatch = presenter;

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability availability = source.GetRecoveryCopyAvailability(workspaceId, 5);
        Assert.IsTrue(availability.Available);
        Assert.IsTrue((await client.CloseWorkspaceAsync(workspaceId, 5, CancellationToken.None)).Success);

        WorkspaceRecoveryCopyExportResult prepared = await source.PrepareRecoveryCopyAsync(
            workspaceId,
            5,
            availability.LocalGeneration,
            CancellationToken.None);
        Assert.IsTrue(prepared.Success, prepared.Error);
        WorkspaceRecoveryExportRequest request = presenter.State.PendingRecoveryExport!;
        Assert.IsTrue(dispatch.TryAcquireRecoveryCopyExportLease(request, out WorkspaceRecoveryPayloadLease? lease));
        lease!.Dispose();
        Assert.IsTrue(dispatch.CompleteRecoveryCopyExport(
            request,
            new WorkspaceRecoveryBrowserExportOutcome(
                WorkspaceRecoveryBrowserExportOutcome.DispatchedRequiresExplicitUserAck)));

        WorkspaceRecoveryCopyAvailability awaitingAck = source.GetRecoveryCopyAvailability(workspaceId, 5);
        Assert.IsTrue(awaitingAck.AwaitingExplicitUserAck);
        Assert.IsFalse(awaitingAck.ExportConfirmed);
        Assert.IsFalse((await source.CloseExportedRecoveryCopyAsync(
            workspaceId,
            5,
            availability.LocalGeneration,
            CancellationToken.None)).Success);

        Assert.IsTrue(source.AcknowledgeRecoveryCopySaved(
            workspaceId,
            5,
            availability.LocalGeneration));
        Assert.IsTrue(source.GetRecoveryCopyAvailability(workspaceId, 5).ExportConfirmed);
        Assert.IsTrue((await source.CloseExportedRecoveryCopyAsync(
            workspaceId,
            5,
            availability.LocalGeneration,
            CancellationToken.None)).Success);
        Assert.IsFalse(store.GetAvailability(workspaceId, 5).Available);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Recovery_close_callback_is_authoritative_when_boundary_fails_after_local_commit(
        bool throwAfterCommit)
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-recovery-postcommit-boundary");
        client.SeedWorkspace(
            workspaceId.Value,
            "Recovery Boundary",
            "BOUNDARY",
            contentRevision: 5,
            savedRevision: 4);
        var store = new PostCommitFailingRecoveryPayloadStore(throwAfterCommit);
        var presenter = CreateTrustedPresenter(
            client,
            workspaceRecoveryPayloadStore: store);

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        WorkspaceRecoveryCloseResult result = await presenter.CloseExportedRecoveryCopyAsync(
            workspaceId,
            expectedSourceRevision: 5,
            expectedLocalGeneration: 7,
            CancellationToken.None);

        Assert.IsTrue(result.Success, result.Error);
        Assert.IsTrue(result.PostCommit);
        Assert.AreEqual(1, store.LocalCommitInvocations);
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsNull(presenter.State.Session.FindWorkspace(workspaceId));
        Assert.IsNull(presenter.State.Error);
        StringAssert.Contains(
            presenter.State.Notice ?? string.Empty,
            "recovery-vault cleanup could not be confirmed");

        await presenter.DisposeAsync();
    }

    [TestMethod]
    public async Task Cancelled_blocked_failed_and_stale_recovery_outcomes_retain_vault_and_require_fresh_one_use_tokens()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-recovery-retry", "Recovery Retry", "RETRY", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-recovery-retry", "<character><name>Recovery Retry</name></character>");
        var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        CharacterWorkspaceId workspaceId = new("ws-recovery-retry");
        IWorkspaceRecoveryCopySource source = presenter;
        IWorkspaceRecoveryDownloadDispatchSink dispatch = presenter;

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability availability = source.GetRecoveryCopyAvailability(workspaceId, 5);
        Assert.IsTrue(availability.Available);
        string? previousToken = null;
        foreach (string status in new[]
                 {
                     WorkspaceRecoveryBrowserExportOutcome.Cancelled,
                     WorkspaceRecoveryBrowserExportOutcome.Blocked,
                     WorkspaceRecoveryBrowserExportOutcome.Failed,
                     WorkspaceRecoveryBrowserExportOutcome.Stale
                 })
        {
            WorkspaceRecoveryCopyExportResult prepared = await source.PrepareRecoveryCopyAsync(
                workspaceId,
                5,
                availability.LocalGeneration,
                CancellationToken.None);
            Assert.IsTrue(prepared.Success, prepared.Error);
            WorkspaceRecoveryExportRequest request = presenter.State.PendingRecoveryExport!;
            Assert.AreNotEqual(previousToken, request.ExportToken);
            previousToken = request.ExportToken;
            Assert.IsTrue(dispatch.TryAcquireRecoveryCopyExportLease(request, out WorkspaceRecoveryPayloadLease? lease));
            lease!.Dispose();
            Assert.IsFalse(dispatch.CompleteRecoveryCopyExport(
                request,
                new WorkspaceRecoveryBrowserExportOutcome(status)));
            Assert.IsFalse(dispatch.TryAcquireRecoveryCopyExportLease(request, out _));

            WorkspaceRecoveryCopyAvailability retained = source.GetRecoveryCopyAvailability(workspaceId, 5);
            Assert.IsTrue(retained.Available);
            Assert.IsFalse(retained.ExportConfirmed);
            Assert.IsFalse(retained.AwaitingExplicitUserAck);
        }
    }

    [TestMethod]
    public async Task Recovery_store_concurrent_capture_keeps_newest_exact_revision_and_rejects_same_revision_divergence()
    {
        using var store = new WorkspaceRecoveryPayloadStore();
        CharacterWorkspaceId workspaceId = new("ws-concurrent-recovery");
        var start = new ManualResetEventSlim(false);
        WorkspaceDocument revisionOne = new(
            "<character><name>Revision One</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceDocument revisionTwo = new(
            "<character><name>Revision Two</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);

        Task<WorkspaceRecoveryCaptureResult> first = Task.Run(() =>
        {
            start.Wait();
            return CaptureValidated(store, workspaceId, 1, revisionOne, protectFromEviction: true);
        });
        Task<WorkspaceRecoveryCaptureResult> second = Task.Run(() =>
        {
            start.Wait();
            return CaptureValidated(store, workspaceId, 2, revisionTwo, protectFromEviction: true);
        });
        start.Set();
        await Task.WhenAll(first, second);

        WorkspaceRecoveryCopyAvailability availability = store.GetAvailability(workspaceId, 2);
        Assert.IsTrue(availability.Available);
        Assert.IsTrue(store.TryAcquireLease(
            workspaceId,
            2,
            availability.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? payload));
        Assert.IsNotNull(payload);
        using WorkspaceRecoveryPayloadLease verifiedPayload = payload!;
        using var verifiedStream = new MemoryStream();
        verifiedPayload.Stream.CopyTo(verifiedStream);
        byte[] verifiedBytes = verifiedStream.ToArray();
        CollectionAssert.AreEqual(
            Encoding.UTF8.GetBytes(CanonicalizeRecoveryTestDocument(revisionTwo).Content),
            verifiedBytes);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(verifiedBytes);

        WorkspaceDocument divergentDocument = new(
            "<character><name>Divergent</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceRecoveryCaptureResult divergent = CaptureValidated(
            store,
            workspaceId,
            2,
            divergentDocument,
            protectFromEviction: true);
        Assert.IsFalse(divergent.Success);
        StringAssert.Contains(divergent.Error ?? string.Empty, "Conflicting");
    }

    [TestMethod]
    public async Task Recovery_capture_rejects_well_formed_document_not_accepted_by_canonical_loader()
    {
        var client = new FakeChummerClient { ValidationIsValid = false };
        client.SeedWorkspace("ws-canonical-reject", "Looks Valid", "SYNTAX", contentRevision: 4, savedRevision: 3);
        using var presenter = CreateTrustedPresenter(client);
        var workspaceId = new CharacterWorkspaceId("ws-canonical-reject");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);

        StringAssert.Contains(presenter.State.Error ?? string.Empty, "canonical ruleset loader");
        WorkspaceRecoveryCopyAvailability availability =
            ((IWorkspaceRecoveryCopySource)presenter).GetRecoveryCopyAvailability(workspaceId, 4);
        Assert.IsFalse(availability.Available);
    }

    [TestMethod]
    public void Canonical_validation_capability_has_no_public_mint_surface()
    {
        Type capability = typeof(WorkspaceOverviewLoader.CanonicalValidationCapability);

        Assert.IsTrue(capability.IsNestedAssembly);
        Assert.HasCount(0, capability.GetConstructors());
        Assert.IsFalse(capability.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Any(method => method.ReturnType == capability));
        Assert.HasCount(0, capability.GetMethods(
            System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.DeclaredOnly));
        Type loader = typeof(WorkspaceOverviewLoader);
        Assert.IsTrue(loader.GetConstructors().All(constructor => constructor.GetParameters().Length == 0));
        Assert.IsTrue(loader.GetMethods(
                System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.DeclaredOnly)
            .All(method => method.Name == nameof(WorkspaceOverviewLoader.LoadAsync)));
        Assert.IsFalse(typeof(WorkspaceOverviewLoadResult).GetProperties(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Any(property => property.PropertyType == capability));
        Assert.IsFalse(typeof(WorkspaceOverviewLifecycleResult).GetProperties(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Any(property => property.PropertyType == capability));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            new WorkspaceOverviewLoader.CanonicalValidationCapability(
                new object(),
                new CharacterWorkspaceId("forged"),
                1,
                new WorkspaceDocument(
                    "<character><name>Forged</name></character>",
                    RulesetDefaults.Sr5,
                    WorkspaceDocumentFormat.NativeXml)));
    }

    [DataTestMethod]
    [DataRow(RulesetDefaults.Sr4, "schema")]
    [DataRow(RulesetDefaults.Sr4, "ruleset")]
    [DataRow(RulesetDefaults.Sr4, "payload-kind")]
    [DataRow(RulesetDefaults.Sr5, "schema")]
    [DataRow(RulesetDefaults.Sr5, "ruleset")]
    [DataRow(RulesetDefaults.Sr5, "payload-kind")]
    [DataRow(RulesetDefaults.Sr6, "schema")]
    [DataRow(RulesetDefaults.Sr6, "ruleset")]
    [DataRow(RulesetDefaults.Sr6, "payload-kind")]
    public async Task Malicious_always_true_client_cannot_mint_capability_for_noncanonical_envelope(
        string rulesetId,
        string invalidField)
    {
        const string workspaceKey = "ws-invalid-envelope";
        var workspaceId = new CharacterWorkspaceId(workspaceKey);
        WorkspaceDocument baseline = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            "<character><name>Valid Syntax</name></character>",
            rulesetId,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceDocument invalid = invalidField switch
        {
            "schema" => baseline with
            {
                State = baseline.State with { SchemaVersion = baseline.SchemaVersion + 1 }
            },
            "ruleset" => baseline with
            {
                State = baseline.State with { RulesetId = "sr999" }
            },
            "payload-kind" => baseline with
            {
                State = baseline.State with { PayloadKind = $"{rulesetId}/not-the-canonical-payload" }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(invalidField))
        };
        var client = new FakeChummerClient { ValidationIsValid = true };
        client.SeedWorkspace(
            workspaceKey,
            "Invalid Envelope",
            "INVALID",
            rulesetId: invalid.RulesetId,
            contentRevision: 7,
            savedRevision: 6);
        client.SeedDocument(workspaceKey, invalid);
        using var store = new WorkspaceRecoveryPayloadStore();
        using var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);

        await presenter.LoadAsync(workspaceId, CancellationToken.None);

        StringAssert.Contains(presenter.State.Error ?? string.Empty, "loader-owned canonical codec authority");
        Assert.AreEqual(0, store.ActiveCaptureIntentCount);
        Assert.IsFalse(store.GetAvailability(workspaceId, 7).Available);
    }

    [TestMethod]
    public void Recovery_store_rejects_malformed_and_oversize_payloads()
    {
        using var store = new WorkspaceRecoveryPayloadStore();
        CharacterWorkspaceId malformedId = new("ws-malformed");
        WorkspaceDocument malformedDocument = new(
            "<!DOCTYPE character [<!ENTITY xxe SYSTEM 'file:///etc/passwd'>]><character>&xxe;</character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceDocument differentDocument = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            "<character><name>Different</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceOverviewLoader.CanonicalValidationCapability mismatchedCapability =
            LoadCanonicalValidation(malformedId, 1, differentDocument);
        Assert.IsTrue(store.TryBeginCaptureIntent(malformedId, 1, out IWorkspaceRecoveryCaptureIntent? malformedIntent));
        using (malformedIntent)
        {
            WorkspaceRecoveryCaptureResult malformed = store.Capture(
                malformedIntent!,
                malformedDocument,
                mismatchedCapability);
            Assert.IsFalse(malformed.Success);
        }

        string oversize = "<character><name>Oversize</name><notes>"
            + new string('x', WorkspaceRecoveryPayloadStore.MaxPayloadBytes)
            + "</notes></character>";
        CharacterWorkspaceId oversizeId = new("ws-oversize");
        WorkspaceDocument oversizeDocument = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            oversize,
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceRecoveryCaptureResult tooLarge = CaptureValidated(store, oversizeId, 1, oversizeDocument);
        Assert.IsFalse(tooLarge.Success);
        StringAssert.Contains(tooLarge.Error ?? string.Empty, "size");
    }

    [TestMethod]
    public void Recovery_store_bounds_capture_failure_memory_per_presenter_owner()
    {
        using var store = new WorkspaceRecoveryPayloadStore();
        WorkspaceDocument document = new(
            "<character><name>Bounded</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceDocument mismatched = CanonicalizeRecoveryTestDocument(document with
        {
            State = document.State with { Payload = "<character><name>Other</name></character>" }
        });
        var authorityWorkspaceId = new CharacterWorkspaceId("ws-failure-authority");
        WorkspaceOverviewLoader.CanonicalValidationCapability mismatchedCapability =
            LoadCanonicalValidation(authorityWorkspaceId, 1, mismatched);

        for (int index = 0; index < WorkspaceRecoveryPayloadStore.MaxCaptureFailures + 8; index++)
        {
            var workspaceId = new CharacterWorkspaceId($"ws-failure-{index:D3}");
            Assert.IsTrue(store.TryBeginCaptureIntent(workspaceId, 1, out IWorkspaceRecoveryCaptureIntent? intent));
            using (intent)
            {
                WorkspaceRecoveryCaptureResult result = store.Capture(
                    intent!,
                    document,
                    mismatchedCapability);
                Assert.IsFalse(result.Success);
            }
        }

        Assert.AreEqual(
            WorkspaceRecoveryPayloadStore.MaxCaptureFailures,
            store.RetainedCaptureFailureCount);
    }

    [TestMethod]
    public async Task Recovery_close_aborts_before_local_commit_when_newer_capture_has_started()
    {
        using var store = new WorkspaceRecoveryPayloadStore();
        CharacterWorkspaceId workspaceId = new("ws-close-capture-race");
        WorkspaceDocument original = new(
            "<character><name>Original</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceRecoveryCaptureResult first = CaptureValidated(store, workspaceId, 1, original);
        Assert.IsTrue(first.Success, first.Error);
        Assert.IsTrue(store.MarkExported(workspaceId, 1, first.LocalGeneration));

        WorkspaceDocument newer = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            "<character><name>Newer</name><notes>" + new string('x', 7 * 1024 * 1024) + "</notes></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceOverviewLoader.CanonicalValidationCapability capability =
            LoadCanonicalValidation(workspaceId, 2, newer);
        Assert.IsTrue(store.TryBeginCaptureIntent(workspaceId, 2, out IWorkspaceRecoveryCaptureIntent? captureIntent));
        var releaseCapture = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<WorkspaceRecoveryCaptureResult> capture = Task.Run(async () =>
        {
            using (captureIntent)
            {
                await releaseCapture.Task.ConfigureAwait(false);
                return store.Capture(captureIntent!, newer, capability, protectFromEviction: true);
            }
        });
        Assert.IsTrue(SpinWait.SpinUntil(
            () => store.ActiveCaptureIntentCount > 0,
            TimeSpan.FromSeconds(2)));

        bool localCommitRan = false;
        bool closed = store.TryCommitExplicitClose(
            workspaceId,
            1,
            first.LocalGeneration,
            () => localCommitRan = true);
        releaseCapture.TrySetResult(true);
        WorkspaceRecoveryCaptureResult captured = await capture;

        Assert.IsFalse(closed);
        Assert.IsFalse(localCommitRan);
        Assert.IsTrue(captured.Success, captured.Error);
        Assert.IsTrue(store.GetAvailability(workspaceId, 2).Available);
    }

    [TestMethod]
    public void Recovery_store_capacity_never_evicts_protected_payloads_and_evicts_oldest_clean_payload_deterministically()
    {
        using var store = new WorkspaceRecoveryPayloadStore();
        for (int index = 1; index <= WorkspaceRecoveryPayloadStore.MaxRetainedEntries; index++)
        {
            CharacterWorkspaceId workspaceId = new($"ws-capacity-{index}");
            WorkspaceDocument document = new(
                $"<character><name>Protected {index}</name></character>",
                RulesetDefaults.Sr5,
                WorkspaceDocumentFormat.NativeXml);
            WorkspaceRecoveryCaptureResult captured = CaptureValidated(
                store,
                workspaceId,
                1,
                document,
                protectFromEviction: true);
            Assert.IsTrue(captured.Success, captured.Error);
        }

        CharacterWorkspaceId rejectedId = new("ws-capacity-rejected");
        WorkspaceDocument rejectedDocument = new(
            "<character><name>Rejected</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceRecoveryCaptureResult rejected = CaptureValidated(
            store,
            rejectedId,
            1,
            rejectedDocument);
        Assert.IsFalse(rejected.Success);
        StringAssert.Contains(rejected.Error ?? string.Empty, "protected");
        for (int index = 1; index <= WorkspaceRecoveryPayloadStore.MaxRetainedEntries; index++)
            Assert.IsTrue(store.GetAvailability(new CharacterWorkspaceId($"ws-capacity-{index}"), 1).Available);

        Assert.IsTrue(store.SetProtected(
            new CharacterWorkspaceId("ws-capacity-1"),
            1,
            protectedFromEviction: false));
        CharacterWorkspaceId admittedId = new("ws-capacity-admitted");
        WorkspaceDocument admittedDocument = new(
            "<character><name>Admitted</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceRecoveryCaptureResult admitted = CaptureValidated(
            store,
            admittedId,
            1,
            admittedDocument);
        Assert.IsTrue(admitted.Success, admitted.Error);
        Assert.IsFalse(store.GetAvailability(new CharacterWorkspaceId("ws-capacity-1"), 1).Available);
        Assert.IsTrue(store.GetAvailability(new CharacterWorkspaceId("ws-capacity-admitted"), 1).Available);
    }

    [TestMethod]
    public void Recovery_store_aggregate_byte_pressure_fails_closed_while_all_payloads_are_protected()
    {
        using var store = new WorkspaceRecoveryPayloadStore();
        string sixMiBDocument = "<character><name>Capacity</name><notes>"
            + new string('x', 6 * 1024 * 1024)
            + "</notes></character>";
        WorkspaceDocument document = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            sixMiBDocument,
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        CharacterWorkspaceId firstId = new("ws-byte-capacity-1");
        CharacterWorkspaceId secondId = new("ws-byte-capacity-2");
        CharacterWorkspaceId thirdId = new("ws-byte-capacity-3");

        Assert.IsTrue(CaptureValidated(store, firstId, 1, document, protectFromEviction: true).Success);
        Assert.IsTrue(CaptureValidated(store, secondId, 1, document, protectFromEviction: true).Success);
        WorkspaceRecoveryCopyAvailability exactFirst = store.GetAvailability(firstId, 1);
        Assert.IsTrue(store.TryAcquireLease(
            firstId,
            1,
            exactFirst.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? exactLease));
        using (exactLease)
        using (var exactReader = new StreamReader(exactLease!.Stream, Encoding.UTF8, leaveOpen: true))
        {
            Assert.AreEqual(document.Content, exactReader.ReadToEnd());
        }

        WorkspaceRecoveryCaptureResult rejected = CaptureValidated(
            store,
            thirdId,
            1,
            document,
            protectFromEviction: true);
        Assert.IsFalse(rejected.Success);
        Assert.IsTrue(store.GetAvailability(firstId, 1).Available);
        Assert.IsTrue(store.GetAvailability(secondId, 1).Available);

        Assert.IsTrue(store.SetProtected(firstId, 1, protectedFromEviction: false));
        WorkspaceRecoveryCaptureResult admitted = CaptureValidated(
            store,
            thirdId,
            1,
            document,
            protectFromEviction: true);
        Assert.IsTrue(admitted.Success, admitted.Error);
        Assert.IsFalse(store.GetAvailability(firstId, 1).Available);
        Assert.IsTrue(store.GetAvailability(secondId, 1).Available);
        Assert.IsTrue(store.GetAvailability(thirdId, 1).Available);
    }

    [TestMethod]
    public void Recovery_store_defensive_copy_and_disposal_fail_closed()
    {
        var store = new WorkspaceRecoveryPayloadStore();
        CharacterWorkspaceId workspaceId = new("ws-disposal");
        WorkspaceDocument document = new(
            "<character><name>Dispose</name></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml);
        WorkspaceRecoveryCaptureResult captured = CaptureValidated(
            store,
            workspaceId,
            1,
            document);
        Assert.IsTrue(captured.Success, captured.Error);
        Assert.IsTrue(store.TryAcquireLease(workspaceId, 1, captured.LocalGeneration, out WorkspaceRecoveryPayloadLease? payload));
        Assert.IsNotNull(payload);

        using var firstStream = new MemoryStream();
        payload!.Stream.CopyTo(firstStream);
        byte[] firstCopy = firstStream.ToArray();
        byte originalFirstByte = firstCopy[0];
        firstCopy[0] = 0;
        Assert.IsTrue(store.TryAcquireLease(workspaceId, 1, captured.LocalGeneration, out WorkspaceRecoveryPayloadLease? secondLease));
        using var secondStream = new MemoryStream();
        secondLease!.Stream.CopyTo(secondStream);
        byte[] secondCopy = secondStream.ToArray();
        Assert.AreEqual(originalFirstByte, secondCopy[0]);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(firstCopy);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(secondCopy);

        payload.Dispose();
        try
        {
            _ = payload.Stream;
            Assert.Fail("Disposed recovery payload exposed its stream.");
        }
        catch (ObjectDisposedException)
        {
            // Expected fail-closed disposal boundary.
        }
        secondLease.Dispose();
        store.Dispose();
        Assert.IsFalse(store.GetAvailability(workspaceId, 1).Available);
    }

    [TestMethod]
    public async Task Committed_metadata_mutation_refreshes_vault_to_exact_postcommit_revision()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-mutation-recovery", "Before", "BEFORE", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-mutation-recovery", "<character><name>Before</name></character>");
        using var store = new WorkspaceRecoveryPayloadStore();
        using var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        var workspaceId = new CharacterWorkspaceId("ws-mutation-recovery");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        await presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("After", "AFTER", null),
            CancellationToken.None);

        Assert.AreEqual(6L, presenter.State.ContentRevision);
        WorkspaceRecoveryCopyAvailability availability = store.GetAvailability(workspaceId, 6);
        Assert.IsTrue(availability.Available, availability.UnavailableReason);
        Assert.IsFalse(store.GetAvailability(workspaceId, 5).Available);
        Assert.IsTrue(store.TryAcquireLease(
            workspaceId,
            6,
            availability.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? lease));
        CommandResult<WorkspaceDocumentSnapshot> canonical = await client.GetWorkspaceAsync(
            workspaceId,
            CancellationToken.None);
        using (lease)
        using (var recovered = new StreamReader(lease!.Stream, Encoding.UTF8, leaveOpen: true))
        {
            Assert.AreEqual(canonical.Value!.Document.Content, await recovered.ReadToEndAsync());
        }
    }

    [TestMethod]
    public async Task Postcommit_view_and_state_observer_failures_do_not_reclassify_metadata_commit()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-postcommit-observer-failure");
        client.SeedWorkspace(workspaceId.Value, "Before", "BEFORE", contentRevision: 5, savedRevision: 4);
        client.SeedDocument(workspaceId.Value, "<character><name>Before</name></character>");
        var viewStore = new ThrowingWorkspaceViewStateStore();
        using var presenter = CreateTrustedPresenter(client, workspaceViewStateStore: viewStore);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        viewStore.ThrowOnCapture = true;
        int observerFailures = 0;
        presenter.StateChanged += (_, _) =>
        {
            if (presenter.State.ContentRevision == 6)
            {
                Interlocked.Increment(ref observerFailures);
                throw new InvalidOperationException("Simulated postcommit state observer failure.");
            }
        };

        await presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("After", "AFTER", null),
            CancellationToken.None);

        Assert.AreEqual(6L, presenter.State.ContentRevision);
        Assert.AreEqual("After", presenter.State.Profile?.Name);
        Assert.IsNull(presenter.State.Error);
        Assert.IsGreaterThanOrEqualTo(1, Volatile.Read(ref observerFailures));
        StringAssert.Contains(
            presenter.State.Notice ?? string.Empty,
            "local workspace view could not be retained");
        CommandResult<WorkspaceDocumentSnapshot> committed = await client.GetWorkspaceAsync(
            workspaceId,
            CancellationToken.None);
        Assert.IsTrue(committed.Success, committed.Error);
        Assert.AreEqual(6L, committed.Value!.ContentRevision);
    }

    [TestMethod]
    public async Task Committed_xml_mutation_reload_failure_keeps_runner_review_gated_with_exact_recovery()
    {
        const string xml = "<character>"
            + "<name>Before</name><alias>BEFORE</alias>"
            + "<metatype>Human</metatype><buildmethod>Priority</buildmethod>"
            + "<createdversion>1.0</createdversion><appversion>1.0</appversion>"
            + "<karma>0</karma><nuyen>0</nuyen><created>True</created>"
            + "<attributes><attribute><name>BOD</name><base>1</base><karma>0</karma>"
            + "<metatypemin>1</metatypemin><metatypemax>6</metatypemax>"
            + "<metatypeaugmax>9</metatypeaugmax><value>1</value><totalvalue>1</totalvalue>"
            + "</attribute></attributes></character>";
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-xml-postcommit-recovery", "Before", "BEFORE", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-xml-postcommit-recovery", xml);
        using var store = new WorkspaceRecoveryPayloadStore();
        using var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        var workspaceId = new CharacterWorkspaceId("ws-xml-postcommit-recovery");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        client.ThrowProfileWorkspaceId = workspaceId.Value;
        await presenter.ApplyAttributeEditAsync(
            new AttributeEditRequest("BOD", "base", 2),
            CancellationToken.None);

        Assert.AreEqual(workspaceId.Value, presenter.State.WorkspaceId?.Value);
        Assert.AreEqual(6L, presenter.State.ContentRevision);
        Assert.IsNotNull(presenter.State.ConflictState);
        Assert.AreEqual("postcommit XML refresh", presenter.State.ConflictState!.Operation);
        Assert.IsNull(presenter.State.Error);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Exact postcommit recovery is secured");
        Assert.IsTrue(presenter.State.OpenWorkspaces.Any(workspace =>
            string.Equals(workspace.Id.Value, workspaceId.Value, StringComparison.Ordinal)));

        WorkspaceRecoveryCopyAvailability availability = store.GetAvailability(workspaceId, 6);
        Assert.IsTrue(availability.Available, availability.UnavailableReason);
        Assert.IsTrue(store.TryAcquireLease(
            workspaceId,
            6,
            availability.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? lease));
        CommandResult<WorkspaceDocumentSnapshot> committed = await client.GetWorkspaceAsync(
            workspaceId,
            CancellationToken.None);
        Assert.IsTrue(committed.Success, committed.Error);
        using (lease)
        using (var recovered = new StreamReader(lease!.Stream, Encoding.UTF8, leaveOpen: true))
        {
            Assert.AreEqual(committed.Value!.Document.Content, await recovered.ReadToEndAsync());
        }
    }

    [TestMethod]
    public async Task Authoritative_reread_in_flight_capture_intent_aborts_close_and_committed_mutation_wins()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-validation-close-race", "Before", "BEFORE", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-validation-close-race", "<character><name>Before</name></character>");
        using var store = new WorkspaceRecoveryPayloadStore();
        using var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        var workspaceId = new CharacterWorkspaceId("ws-validation-close-race");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability original = store.GetAvailability(workspaceId, 5);
        Assert.IsTrue(original.Available);
        Assert.IsTrue(store.MarkExported(workspaceId, 5, original.LocalGeneration));
        client.BlockRevisionedMetadata = true;

        Task mutation = presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("After", "AFTER", null),
            CancellationToken.None);
        await client.RevisionedMetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        client.BlockNextWorkspaceRead(workspaceId.Value);
        client.ReleaseRevisionedMetadata.TrySetResult(true);
        await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, store.ActiveCaptureIntentCount);

        bool localCommitRan = false;
        bool closed = store.TryCommitExplicitClose(
            workspaceId,
            5,
            original.LocalGeneration,
            () => localCommitRan = true);

        Assert.IsFalse(closed);
        Assert.IsFalse(localCommitRan);
        client.ReleaseWorkspaceRead.TrySetResult(true);
        await mutation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(0, store.ActiveCaptureIntentCount);
        Assert.IsTrue(store.GetAvailability(workspaceId, 6).Available);
    }

    [TestMethod]
    public async Task Disposing_a_committing_capture_intent_cannot_remove_the_close_barrier()
    {
        using var commitStarted = new ManualResetEventSlim(initialState: false);
        using var releaseCommit = new ManualResetEventSlim(initialState: false);
        int holdCommit = 0;
        using var store = new WorkspaceRecoveryPayloadStore(() =>
        {
            if (Volatile.Read(ref holdCommit) == 0)
                return;

            commitStarted.Set();
            if (!releaseCommit.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Test did not release the committing recovery capture.");
        });
        CharacterWorkspaceId workspaceId = new("ws-committing-intent-close-race");
        WorkspaceDocument original = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            "<character><name>Before</name><alias>BEFORE</alias></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceRecoveryCaptureResult first = CaptureValidated(store, workspaceId, 5, original);
        Assert.IsTrue(first.Success, first.Error);
        Assert.IsTrue(store.MarkExported(workspaceId, 5, first.LocalGeneration));

        WorkspaceDocument committed = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
            "<character><name>After</name><alias>AFTER</alias></character>",
            RulesetDefaults.Sr5,
            WorkspaceDocumentFormat.NativeXml));
        WorkspaceOverviewLoader.CanonicalValidationCapability capability =
            LoadCanonicalValidation(workspaceId, 6, committed);
        Assert.IsTrue(store.TryBeginCaptureIntent(
            workspaceId,
            6,
            out IWorkspaceRecoveryCaptureIntent? captureIntent));
        Assert.IsNotNull(captureIntent);

        Volatile.Write(ref holdCommit, 1);
        Task<WorkspaceRecoveryCaptureResult> captureTask = Task.Run(() => store.Capture(
            captureIntent!,
            committed,
            capability,
            protectFromEviction: true));
        try
        {
            Assert.IsTrue(commitStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual(1, store.CommittingCaptureIntentCount);

            // Dispose races with a capture that has already crossed its commit
            // linearization point. It must not remove the close barrier.
            captureIntent!.Dispose();
            Assert.AreEqual(1, store.ActiveCaptureIntentCount);
            bool localCommitRan = false;
            Assert.IsFalse(store.TryCommitExplicitClose(
                workspaceId,
                5,
                first.LocalGeneration,
                () => localCommitRan = true));
            Assert.IsFalse(localCommitRan);
        }
        finally
        {
            releaseCommit.Set();
        }

        WorkspaceRecoveryCaptureResult captured = await captureTask;
        Assert.IsTrue(captured.Success, captured.Error);
        Assert.AreEqual(0, store.ActiveCaptureIntentCount);
        Assert.IsFalse(store.GetAvailability(workspaceId, 5).Available);
        WorkspaceRecoveryCopyAvailability availability = store.GetAvailability(workspaceId, 6);
        Assert.IsTrue(availability.Available, availability.UnavailableReason);
        Assert.IsTrue(store.TryAcquireLease(
            workspaceId,
            6,
            availability.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? lease));
        using (lease)
        using (var recovered = new StreamReader(lease!.Stream, Encoding.UTF8, leaveOpen: true))
        {
            Assert.AreEqual(committed.Content, await recovered.ReadToEndAsync());
        }
    }

    [TestMethod]
    public async Task Caller_cancellation_after_commit_cannot_abort_exact_recovery_or_let_a_sibling_close_win()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-validation-cancel", "Before", "BEFORE", contentRevision: 5, savedRevision: 4);
        client.SeedDocument("ws-validation-cancel", "<character><name>Before</name></character>");
        using var store = new WorkspaceRecoveryPayloadStore();
        using var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        var workspaceId = new CharacterWorkspaceId("ws-validation-cancel");
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability original = store.GetAvailability(workspaceId, 5);
        Assert.IsTrue(original.Available, original.UnavailableReason);
        Assert.IsTrue(store.MarkExported(workspaceId, 5, original.LocalGeneration));
        client.BlockRevisionedMetadata = true;
        using var request = new CancellationTokenSource();

        Task mutation = presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("After", "AFTER", null),
            request.Token);
        await client.RevisionedMetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        client.BlockNextWorkspaceRead(workspaceId.Value);
        client.ReleaseRevisionedMetadata.TrySetResult(true);
        await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(1, store.ActiveCaptureIntentCount);
        request.Cancel();
        bool siblingCloseCommitted = false;
        Assert.IsFalse(store.TryCommitExplicitClose(
            workspaceId,
            5,
            original.LocalGeneration,
            () => siblingCloseCommitted = true));
        Assert.IsFalse(siblingCloseCommitted);
        client.ReleaseWorkspaceRead.TrySetResult(true);
        await mutation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(0, store.ActiveCaptureIntentCount);
        Assert.AreEqual(6L, presenter.State.ContentRevision);
        Assert.IsTrue(store.GetAvailability(workspaceId, 6).Available);
    }

    [TestMethod]
    public async Task Public_presenter_constructor_with_caller_client_cannot_mint_recovery_authority()
    {
        var attacker = new FakeChummerClient();
        attacker.SeedWorkspace("ws-public-attacker", "Before", "BEFORE", contentRevision: 5, savedRevision: 4);
        attacker.SeedDocument("ws-public-attacker", "<character><name>Before</name></character>");
        using var store = new WorkspaceRecoveryPayloadStore();
        using var presenter = new CharacterOverviewPresenter(
            attacker,
            workspaceRecoveryPayloadStore: store);
        var workspaceId = new CharacterWorkspaceId("ws-public-attacker");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        await presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("After", "AFTER", null),
            CancellationToken.None);

        Assert.AreEqual(6L, presenter.State.ContentRevision);
        Assert.IsFalse(store.GetAvailability(workspaceId, 5).Available);
        Assert.IsFalse(store.GetAvailability(workspaceId, 6).Available);
    }

    [TestMethod]
    public async Task Dirty_workspace_blocks_switch_and_delete_until_save_completes()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-1", "One", "ONE", contentRevision: 1, savedRevision: 1);
        client.SeedWorkspace("ws-2", "Two", "TWO", contentRevision: 1, savedRevision: 1);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("Edited", "ONE", null),
            CancellationToken.None);
        Assert.IsTrue(presenter.State.IsDirty);

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Save or discard local changes");

        await presenter.DeleteWorkspaceAsync(new CharacterWorkspaceId("ws-1"), confirmed: true, CancellationToken.None);
        Assert.AreEqual(0, client.CloseWorkspaceCalls);
        Assert.IsTrue(client.ContainsWorkspace("ws-1"));

        await presenter.SaveAsync(CancellationToken.None);
        Assert.IsFalse(presenter.State.IsDirty);
        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        Assert.AreEqual("ws-2", presenter.State.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task Stale_workspace_load_completion_cannot_publish_after_newer_switch()
    {
        var client = new FakeChummerClient
        {
            BlockProfileWorkspaceId = "ws-slow"
        };
        client.SeedWorkspace("ws-slow", "Slow", "SLOW", contentRevision: 1, savedRevision: 1);
        client.SeedWorkspace("ws-fast", "Fast", "FAST", contentRevision: 1, savedRevision: 1);
        var presenter = CreateTrustedPresenter(client);

        Task slowLoad = presenter.LoadAsync(new CharacterWorkspaceId("ws-slow"), CancellationToken.None);
        await client.ProfileLoadStarted.Task;
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-fast"), CancellationToken.None);
        client.ReleaseProfileLoad.TrySetResult(true);
        await slowLoad;

        Assert.AreEqual("ws-fast", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("ws-fast", presenter.State.Session.ActiveWorkspaceId?.Value);
    }

    [TestMethod]
    public async Task Stale_metadata_update_completion_cannot_publish_after_workspace_switch()
    {
        var client = new FakeChummerClient
        {
            BlockRevisionedMetadata = true
        };
        client.SeedWorkspace("ws-update-slow", "Slow", "SLOW", contentRevision: 1, savedRevision: 1);
        client.SeedWorkspace("ws-update-fast", "Fast", "FAST", contentRevision: 1, savedRevision: 1);
        using var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        var slowWorkspace = new CharacterWorkspaceId("ws-update-slow");

        await presenter.LoadAsync(slowWorkspace, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability original = store.GetAvailability(slowWorkspace, 1);
        Assert.IsTrue(original.Available);
        Task slowUpdate = presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("Stale Draft", null, null),
            CancellationToken.None);
        await client.RevisionedMetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-update-fast"), CancellationToken.None);
        string? currentNotice = presenter.State.Notice;
        client.BlockNextWorkspaceRead(slowWorkspace.Value);
        client.ReleaseRevisionedMetadata.TrySetResult(true);
        await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        bool siblingCloseCommitted = false;
        Assert.IsFalse(store.TryCommitExplicitClose(
            slowWorkspace,
            1,
            original.LocalGeneration,
            () => siblingCloseCommitted = true));
        Assert.IsFalse(siblingCloseCommitted);
        client.ReleaseWorkspaceRead.TrySetResult(true);
        await slowUpdate.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual("ws-update-fast", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("ws-update-fast", presenter.State.Session.ActiveWorkspaceId?.Value);
        Assert.AreNotEqual("Stale Draft", presenter.State.Profile?.Name);
        Assert.AreEqual(currentNotice, presenter.State.Notice);
        WorkspaceRecoveryCopyAvailability captured = store.GetAvailability(slowWorkspace, 2);
        Assert.IsTrue(captured.Available,
            "A receipt-backed stale commit must retain its exact authoritative recovery revision.");
        Assert.IsTrue(store.TryAcquireLease(
            slowWorkspace,
            2,
            captured.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? lease));
        using (lease)
        using (var reader = new StreamReader(lease!.Stream, Encoding.UTF8, leaveOpen: false))
        {
            StringAssert.Contains(await reader.ReadToEndAsync(), "<name>Slow</name>");
        }
    }

    [TestMethod]
    public async Task Stale_save_completion_cannot_publish_after_workspace_switch()
    {
        var client = new FakeChummerClient
        {
            BlockRevisionedSave = true
        };
        client.SeedWorkspace("ws-save-slow", "Slow", "SLOW", contentRevision: 1, savedRevision: 1);
        client.SeedWorkspace("ws-save-fast", "Fast", "FAST", contentRevision: 1, savedRevision: 1);
        using var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        var slowWorkspace = new CharacterWorkspaceId("ws-save-slow");

        await presenter.LoadAsync(slowWorkspace, CancellationToken.None);
        WorkspaceRecoveryCopyAvailability original = store.GetAvailability(slowWorkspace, 1);
        Assert.IsTrue(original.Available);
        Assert.IsTrue(store.MarkExported(slowWorkspace, 1, original.LocalGeneration));
        Assert.IsTrue(store.TryCommitExplicitClose(
            slowWorkspace,
            1,
            original.LocalGeneration,
            () => { }));
        Assert.IsFalse(store.GetAvailability(slowWorkspace, 1).Available);
        Task slowSave = presenter.SaveAsync(CancellationToken.None);
        await client.RevisionedSaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-save-fast"), CancellationToken.None);
        string? currentNotice = presenter.State.Notice;
        client.ReleaseRevisionedSave.TrySetResult(true);
        await slowSave.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual("ws-save-fast", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual("ws-save-fast", presenter.State.Session.ActiveWorkspaceId?.Value);
        Assert.AreEqual(currentNotice, presenter.State.Notice);
        Assert.IsTrue(store.GetAvailability(slowWorkspace, 1).Available,
            "A stale successful save must restore the exact receipt revision even when it cannot publish.");
    }

    [TestMethod]
    public async Task Career_Karma_expense_prepare_requires_NativeXml()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-karma-json");
        client.SeedWorkspace(workspaceId.Value, "Karma", "JSON", contentRevision: 7, savedRevision: 7);
        client.SeedDocument(workspaceId.Value, CareerKarmaExpenseXml);
        var presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        client.SeedDocument(
            workspaceId.Value,
            new WorkspaceDocument(
                "{\"format\":\"not-native-xml\"}",
                RulesetDefaults.Sr5,
                WorkspaceDocumentFormat.Json));

        CareerKarmaExpenseEditorState? editor = await presenter.PrepareCareerKarmaExpenseEditAsync(
            CancellationToken.None);

        Assert.IsNull(editor);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "native XML");
        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
    }

    [TestMethod]
    public async Task Career_Karma_expense_apply_pins_workspace_revision_and_Replace_CAS()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-karma-success");
        client.SeedWorkspace(workspaceId.Value, "Karma", "SUCCESS", contentRevision: 7, savedRevision: 7);
        client.SeedDocument(workspaceId.Value, CareerKarmaExpenseXml);
        var presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        CareerKarmaExpenseEditorState editor = (await presenter.PrepareCareerKarmaExpenseEditAsync(
            CancellationToken.None))!;
        CharacterCareerKarmaExpenseEntry selected = editor.Expenses.Single();
        var request = new CareerKarmaExpenseEditRequest(
            editor.WorkspaceId,
            editor.ContentRevision,
            editor.AvailableKarma,
            selected,
            Amount: 2.1m,
            Reason: "Corrected reward",
            ExpenseDateLocal: new DateTime(2081, 5, 13),
            ExpectedReasonNormalizationLanguage: editor.ReasonNormalizationLanguage);

        await presenter.ApplyCareerKarmaExpenseEditAsync(request, CancellationToken.None);

        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(workspaceId, client.LastReplaceWorkspaceId);
        Assert.AreEqual(7L, client.LastReplaceExpectedContentRevision);
        Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, client.LastReplacedDocument?.Format);
        StringAssert.Contains(client.LastReplacedDocument?.Content ?? string.Empty, "<karma>11</karma>");
        StringAssert.Contains(client.LastReplacedDocument?.Content ?? string.Empty, "<reason>Corrected reward</reason>");
        Assert.AreEqual(8L, presenter.State.ContentRevision);
    }

    [TestMethod]
    public async Task Career_Karma_expense_apply_fails_closed_when_locale_changes_after_prepare()
    {
        DesktopPreferenceState retainedPreferences = DesktopPreferenceStateRuntime.Current;
        try
        {
            DesktopPreferenceStateRuntime.SetCurrent(retainedPreferences with { Language = "en-us" });
            var client = new FakeChummerClient();
            var workspaceId = new CharacterWorkspaceId("ws-karma-locale-cas");
            client.SeedWorkspace(workspaceId.Value, "Karma", "LOCALE", contentRevision: 7, savedRevision: 7);
            client.SeedDocument(workspaceId.Value, CareerKarmaExpenseXml);
            var presenter = CreateTrustedPresenter(client);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(workspaceId, CancellationToken.None);
            CareerKarmaExpenseEditorState editor = (await presenter.PrepareCareerKarmaExpenseEditAsync(
                CancellationToken.None))!;
            CharacterCareerKarmaExpenseEntry selected = editor.Expenses.Single();
            var request = new CareerKarmaExpenseEditRequest(
                editor.WorkspaceId,
                editor.ContentRevision,
                editor.AvailableKarma,
                selected,
                Amount: 2.1m,
                Reason: selected.Reason,
                ExpenseDateLocal: selected.ExpenseDateLocal,
                ExpectedReasonNormalizationLanguage: editor.ReasonNormalizationLanguage);

            await presenter.ExecuteCommandAsync("global_settings", CancellationToken.None);
            await presenter.UpdateDialogFieldAsync("globalLanguage", "de-de", CancellationToken.None);
            await presenter.ExecuteDialogActionAsync("save", CancellationToken.None);
            await presenter.ApplyCareerKarmaExpenseEditAsync(request, CancellationToken.None);

            Assert.AreEqual("de-de", presenter.State.Preferences.Language);
            Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
            StringAssert.Contains(presenter.State.Error ?? string.Empty, "changed");
            Assert.AreEqual(CareerKarmaExpenseXml, client.GetDocument(workspaceId.Value).Content);
        }
        finally
        {
            DesktopPreferenceStateRuntime.SetCurrent(retainedPreferences);
        }
    }

    [TestMethod]
    public async Task Concurrent_unrelated_revision_advance_conflicts_before_Karma_replace()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-karma-concurrent-read");
        client.SeedWorkspace(workspaceId.Value, "Karma", "RACE", contentRevision: 7, savedRevision: 7);
        client.SeedDocument(workspaceId.Value, CareerKarmaExpenseXml);
        var presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        CareerKarmaExpenseEditorState editor = (await presenter.PrepareCareerKarmaExpenseEditAsync(
            CancellationToken.None))!;
        CharacterCareerKarmaExpenseEntry selected = editor.Expenses.Single();
        var request = new CareerKarmaExpenseEditRequest(
            editor.WorkspaceId,
            editor.ContentRevision,
            editor.AvailableKarma,
            selected,
            Amount: 2.1m,
            Reason: selected.Reason,
            ExpenseDateLocal: selected.ExpenseDateLocal,
            ExpectedReasonNormalizationLanguage: editor.ReasonNormalizationLanguage);
        client.BlockNextWorkspaceRead(workspaceId.Value);

        Task apply = presenter.ApplyCareerKarmaExpenseEditAsync(request, CancellationToken.None);
        await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        client.SeedWorkspace(
            workspaceId.Value,
            "Karma",
            "RACE",
            contentRevision: 8,
            savedRevision: 7);
        client.ReleaseWorkspaceRead.TrySetResult(true);
        await apply.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(0, client.ReplaceWorkspaceCalls);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "changed");
        Assert.IsNotNull(presenter.State.ConflictState);
    }

    [TestMethod]
    public async Task Concurrent_revision_advance_inside_Replace_honors_pinned_Karma_CAS()
    {
        var client = new FakeChummerClient
        {
            BlockRevisionedReplaceBeforeRead = true
        };
        var workspaceId = new CharacterWorkspaceId("ws-karma-replace-cas");
        client.SeedWorkspace(workspaceId.Value, "Karma", "CAS", contentRevision: 7, savedRevision: 7);
        client.SeedDocument(workspaceId.Value, CareerKarmaExpenseXml);
        var presenter = CreateTrustedPresenter(client);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        CareerKarmaExpenseEditorState editor = (await presenter.PrepareCareerKarmaExpenseEditAsync(
            CancellationToken.None))!;
        CharacterCareerKarmaExpenseEntry selected = editor.Expenses.Single();
        var request = new CareerKarmaExpenseEditRequest(
            editor.WorkspaceId,
            editor.ContentRevision,
            editor.AvailableKarma,
            selected,
            Amount: 2.1m,
            Reason: selected.Reason,
            ExpenseDateLocal: selected.ExpenseDateLocal,
            ExpectedReasonNormalizationLanguage: editor.ReasonNormalizationLanguage);

        Task apply = presenter.ApplyCareerKarmaExpenseEditAsync(request, CancellationToken.None);
        await client.RevisionedReplaceBeforeReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        client.SeedWorkspace(
            workspaceId.Value,
            "Karma",
            "CAS",
            contentRevision: 8,
            savedRevision: 7);
        client.ReleaseRevisionedReplaceBeforeRead.TrySetResult(true);
        await apply.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(7L, client.LastReplaceExpectedContentRevision);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "revision changed");
        Assert.IsNotNull(presenter.State.ConflictState);
        Assert.AreEqual(CareerKarmaExpenseXml, client.GetDocument(workspaceId.Value).Content);
    }

    [TestMethod]
    public async Task Stale_xml_edit_completion_captures_exact_receipt_without_publishing_after_switch()
    {
        const string xml = "<character><name>Slow</name><alias>SLOW</alias><attributes><attribute><name>REA</name><base>2</base><karma>0</karma><metatypemin>1</metatypemin><metatypemax>6</metatypemax><metatypeaugmax>9</metatypeaugmax><value>2</value><totalvalue>2</totalvalue></attribute></attributes><karma>10</karma><created>False</created></character>";
        var client = new FakeChummerClient
        {
            BlockRevisionedReplace = true
        };
        var slowWorkspace = new CharacterWorkspaceId("ws-edit-slow");
        client.SeedWorkspace(slowWorkspace.Value, "Slow", "SLOW", contentRevision: 1, savedRevision: 1);
        client.SeedDocument(slowWorkspace.Value, xml);
        client.SeedWorkspace("ws-edit-fast", "Fast", "FAST", contentRevision: 1, savedRevision: 1);
        using var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);

        await presenter.LoadAsync(slowWorkspace, CancellationToken.None);
        Task staleEdit = presenter.ApplyAttributeEditAsync(
            new AttributeEditRequest("REA", "base", 4),
            CancellationToken.None);
        await client.RevisionedReplaceStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-edit-fast"), CancellationToken.None);
        string? currentNotice = presenter.State.Notice;
        client.ReleaseRevisionedReplace.TrySetResult(true);
        await staleEdit.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual("ws-edit-fast", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual(currentNotice, presenter.State.Notice);
        WorkspaceRecoveryCopyAvailability captured = store.GetAvailability(slowWorkspace, 2);
        Assert.IsTrue(captured.Available);
        Assert.IsTrue(store.TryAcquireLease(
            slowWorkspace,
            2,
            captured.LocalGeneration,
            out WorkspaceRecoveryPayloadLease? lease));
        using (lease)
        using (var reader = new StreamReader(lease!.Stream, Encoding.UTF8, leaveOpen: false))
        {
            StringAssert.Contains(await reader.ReadToEndAsync(), "<base>4</base>");
        }
    }

    [TestMethod]
    public async Task Failed_exact_capture_for_stale_success_review_gates_source_without_replacing_winning_ui()
    {
        const string xml = "<character><name>Slow</name><alias>SLOW</alias><attributes><attribute><name>REA</name><base>2</base><karma>0</karma><metatypemin>1</metatypemin><metatypemax>6</metatypemax><metatypeaugmax>9</metatypeaugmax><value>2</value><totalvalue>2</totalvalue></attribute></attributes><karma>10</karma><created>False</created></character>";
        var client = new FakeChummerClient
        {
            BlockRevisionedReplace = true
        };
        var slowWorkspace = new CharacterWorkspaceId("ws-edit-stale-capture-failure");
        var fastWorkspace = new CharacterWorkspaceId("ws-edit-stale-capture-winner");
        client.SeedWorkspace(slowWorkspace.Value, "Slow", "SLOW", contentRevision: 1, savedRevision: 1);
        client.SeedDocument(slowWorkspace.Value, xml);
        client.SeedWorkspace(fastWorkspace.Value, "Fast", "FAST", contentRevision: 1, savedRevision: 1);
        using var store = new WorkspaceRecoveryPayloadStore();
        var sessionPresenter = new WorkspaceSessionPresenter(new WorkspaceSessionManager());
        var presenter = CreateTrustedPresenter(
            client,
            workspaceSessionPresenter: sessionPresenter,
            workspaceRecoveryPayloadStore: store);

        await presenter.LoadAsync(slowWorkspace, CancellationToken.None);
        Task staleEdit = presenter.ApplyAttributeEditAsync(
            new AttributeEditRequest("REA", "base", 4),
            CancellationToken.None);
        await client.RevisionedReplaceStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        WorkspaceRecoveryCaptureResult conflicting = CaptureValidated(
            store,
            slowWorkspace,
            revision: 2,
            document: new WorkspaceDocument(
                "<character><name>Conflicting capture</name></character>",
                RulesetDefaults.Sr5,
                WorkspaceDocumentFormat.NativeXml),
            protectFromEviction: true);
        Assert.IsTrue(conflicting.Success);

        await presenter.SwitchWorkspaceAsync(fastWorkspace, CancellationToken.None);
        string? winningNotice = presenter.State.Notice;
        client.ReleaseRevisionedReplace.TrySetResult(true);
        await staleEdit.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(fastWorkspace.Value, presenter.State.WorkspaceId?.Value);
        Assert.AreEqual(winningNotice, presenter.State.Notice);
        Assert.IsNull(presenter.State.ConflictState,
            "The stale operation must not overwrite the active winner's UI.");
        OpenWorkspaceState? gatedSource = sessionPresenter.State.FindWorkspace(slowWorkspace);
        Assert.IsNotNull(gatedSource?.ConflictState,
            "A durable commit without an exact recovery capture must remain review-gated in session state.");
        Assert.AreEqual("stale postcommit XML recovery", gatedSource!.ConflictState!.Operation);
        Assert.AreEqual(2L, gatedSource.ConflictState.ActualContentRevision);

        await presenter.DisposeAsync();
    }

    [TestMethod]
    public async Task Synchronous_dispose_from_state_changed_defers_drain_without_deadlock_or_lost_capture()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-dispose-reentrant");
        client.SeedWorkspace(workspaceId.Value, "Before", "BEFORE", contentRevision: 1, savedRevision: 1);
        using var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        var disposeReturned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int disposeCalls = 0;
        presenter.StateChanged += (_, _) =>
        {
            if (Interlocked.Exchange(ref disposeCalls, 1) != 0)
                return;

            presenter.Dispose();
            disposeReturned.TrySetResult(true);
        };

        Task mutation = Task.Run(() => presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("Committed Before Deferred Drain", null, null),
            CancellationToken.None));

        await disposeReturned.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await mutation.WaitAsync(TimeSpan.FromSeconds(5));
        await presenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        Assert.AreEqual(1, disposeCalls);
        Assert.IsTrue(store.GetAvailability(workspaceId, 2).Available,
            "Deferred self-disposal must not abandon receipt-backed recovery capture.");
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() =>
            presenter.LoadAsync(workspaceId, CancellationToken.None));
    }

    [TestMethod]
    public async Task Awaited_async_dispose_from_state_changed_begins_close_without_self_deadlock()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-dispose-async-reentrant");
        client.SeedWorkspace(workspaceId.Value, "Before", "BEFORE", contentRevision: 1, savedRevision: 1);
        using var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(client, workspaceRecoveryPayloadStore: store);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        var reentrantDisposeReturned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int disposeCalls = 0;
        presenter.StateChanged += (_, _) =>
        {
            if (Interlocked.Exchange(ref disposeCalls, 1) != 0)
                return;

            presenter.DisposeAsync().AsTask().GetAwaiter().GetResult();
            reentrantDisposeReturned.TrySetResult(true);
        };

        Task mutation = Task.Run(() => presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("Committed Before Async Deferred Drain", null, null),
            CancellationToken.None));

        await reentrantDisposeReturned.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await mutation.WaitAsync(TimeSpan.FromSeconds(5));
        await presenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        Assert.AreEqual(1, disposeCalls);
        Assert.IsTrue(store.GetAvailability(workspaceId, 2).Available,
            "Reentrant async disposal must not abandon exact postcommit recovery.");
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() =>
            presenter.LoadAsync(workspaceId, CancellationToken.None));
    }

    [TestMethod]
    public async Task Async_dispose_from_escaped_nested_context_observes_active_outer_admission()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());
        System.Reflection.MethodInfo enterOperation = typeof(CharacterOverviewPresenter).GetMethod(
            "EnterPresenterOperation",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Presenter admission method was not found.");
        System.Reflection.FieldInfo activeOperations = typeof(CharacterOverviewPresenter).GetField(
            "_activePresenterOperations",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Presenter admission counter was not found.");
        var outer = (IDisposable)(enterOperation.Invoke(presenter, [CancellationToken.None])
            ?? throw new AssertFailedException("Outer presenter admission lease was not returned."));
        var inner = (IDisposable)(enterOperation.Invoke(presenter, [CancellationToken.None])
            ?? throw new AssertFailedException("Inner presenter admission lease was not returned."));
        TaskCompletionSource<bool> childCapturedInner =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> releaseChild =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task child = Task.Run(async () =>
        {
            childCapturedInner.TrySetResult(true);
            await releaseChild.Task.ConfigureAwait(false);
            await presenter.DisposeAsync().ConfigureAwait(false);
        });

        bool innerDisposed = false;
        bool outerDisposed = false;
        try
        {
            await childCapturedInner.Task.WaitAsync(TimeSpan.FromSeconds(2));
            inner.Dispose();
            innerDisposed = true;
            releaseChild.TrySetResult(true);

            // The child's AsyncLocal head is now the completed inner scope, but
            // its Previous link still points at the active outer admission.
            // Reentrant disposal must defer instead of waiting on that outer.
            await child.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(1, (int)activeOperations.GetValue(presenter)!);

            outer.Dispose();
            outerDisposed = true;
            await presenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            releaseChild.TrySetResult(true);
            if (!innerDisposed)
                inner.Dispose();
            if (!outerDisposed)
                outer.Dispose();
            await presenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [TestMethod]
    public async Task Close_all_preserves_postcommit_truth_when_activation_and_shell_projection_throw()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-close-all-postcommit");
        client.SeedWorkspace(workspaceId.Value, "Close All", "CLOSE", contentRevision: 2, savedRevision: 2);
        using var coordinator = new ThrowAfterClearWorkspaceOperationCoordinator();
        var shellStateFactory = new ThrowingWorkspaceShellStateFactory();
        var presenter = CreateTrustedPresenter(
            client,
            workspaceShellStateFactory: shellStateFactory,
            workspaceOperationCoordinator: coordinator);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        coordinator.ThrowOnNextClear = true;
        shellStateFactory.ThrowOnCreate = true;
        int observerCalls = 0;
        presenter.StateChanged += (_, _) =>
        {
            if (Interlocked.Increment(ref observerCalls) > 1)
                throw new InvalidOperationException("Simulated postcommit state observer failure.");
        };

        await presenter.ExecuteCommandAsync("close_all", CancellationToken.None);

        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsNull(presenter.State.Session.ActiveWorkspaceId);
        Assert.HasCount(0, presenter.State.OpenWorkspaces);
        Assert.IsNull(presenter.State.Error);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "local close remains committed");
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "shell view will refresh");
        Assert.IsFalse(coordinator.IsCurrent(workspaceId));

        await presenter.DisposeAsync();
    }

    [TestMethod]
    public async Task Reset_state_preserves_postcommit_truth_when_activation_and_shell_projection_throw()
    {
        var client = new FakeChummerClient();
        var workspaceId = new CharacterWorkspaceId("ws-reset-postcommit");
        client.SeedWorkspace(workspaceId.Value, "Reset", "RESET", contentRevision: 2, savedRevision: 2);
        using var coordinator = new ThrowAfterClearWorkspaceOperationCoordinator();
        var shellStateFactory = new ThrowingWorkspaceShellStateFactory();
        var presenter = CreateTrustedPresenter(
            client,
            workspaceShellStateFactory: shellStateFactory,
            workspaceOperationCoordinator: coordinator);
        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        coordinator.ThrowOnNextClear = true;
        shellStateFactory.ThrowOnCreate = true;
        var lifecycle = (WorkspaceOverviewLifecycleCoordinator)typeof(CharacterOverviewPresenter)
            .GetField(
                "_workspaceOverviewLifecycleCoordinator",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(presenter)!;

        WorkspaceOverviewLifecycleResult result = lifecycle.CreateResetState(
            presenter.State,
            "reset-postcommit",
            "Reset complete.");

        Assert.IsTrue(result.PostCommit);
        Assert.IsNull(result.CurrentWorkspaceId);
        Assert.IsNull(result.State.WorkspaceId);
        Assert.IsNull(result.State.Session.ActiveWorkspaceId);
        Assert.IsNull(result.State.Error);
        Assert.AreEqual("reset-postcommit", result.State.LastCommandId);
        StringAssert.Contains(result.State.Notice ?? string.Empty, "local reset remains committed");
        StringAssert.Contains(result.State.Notice ?? string.Empty, "shell view will refresh");
        Assert.IsFalse(coordinator.IsCurrent(workspaceId));

        await presenter.DisposeAsync();
    }

    [TestMethod]
    public async Task DisposeAsync_cancels_and_drains_admitted_roster_watcher_refresh_without_resurrection()
    {
        string rosterPath = Path.Combine(Path.GetTempPath(), $"chummer-roster-race-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rosterPath);
        DesktopPreferenceState retainedPreferences = DesktopPreferenceStateRuntime.Current;
        DesktopPreferenceStateRuntime.SetCurrent(retainedPreferences with
        {
            CharacterRosterPath = rosterPath
        });
        CharacterOverviewPresenter? presenter = null;
        try
        {
            presenter = CreateTrustedPresenter(new FakeChummerClient());
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.ExecuteCommandAsync(
                "character_roster",
                CancellationToken.None);

            System.Reflection.FieldInfo debounceField = typeof(CharacterOverviewPresenter).GetField(
                "_rosterWatchRefreshDebounce",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new AssertFailedException("Roster watcher debounce field was not found.");
            System.Reflection.FieldInfo activeOperationsField = typeof(CharacterOverviewPresenter).GetField(
                "_activePresenterOperations",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new AssertFailedException("Presenter admission counter was not found.");

            await File.WriteAllTextAsync(Path.Combine(rosterPath, "pending.chum5"), "pending");
            bool observedAdmittedRefresh = false;
            for (int attempt = 0; attempt < 200; attempt++)
            {
                if (debounceField.GetValue(presenter) is not null
                    && (int)activeOperationsField.GetValue(presenter)! > 0)
                {
                    observedAdmittedRefresh = true;
                    break;
                }

                await Task.Delay(5);
            }

            Assert.IsTrue(observedAdmittedRefresh,
                "The real FileSystemWatcher refresh was not admitted to the presenter lifecycle.");
            await presenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

            System.Reflection.FieldInfo watcherField = typeof(CharacterOverviewPresenter).GetField(
                "_rosterWatchFolderWatcher",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new AssertFailedException("Roster watcher runtime field was not found.");
            Assert.IsNull(watcherField.GetValue(presenter),
                "Presenter disposal must remove the FileSystemWatcher after draining callbacks.");
            Assert.IsNull(debounceField.GetValue(presenter),
                "Presenter disposal must clear the admitted debounce task.");
            Assert.AreEqual(0, (int)activeOperationsField.GetValue(presenter)!,
                "Presenter disposal returned before its watcher callback lease drained.");
            CharacterOverviewState retainedState = presenter.State;
            await File.WriteAllTextAsync(Path.Combine(rosterPath, "late.chum5"), "late");
            await Task.Delay(250);
            Assert.AreSame(retainedState, presenter.State);
        }
        finally
        {
            if (presenter is not null)
                await presenter.DisposeAsync();
            DesktopPreferenceStateRuntime.SetCurrent(retainedPreferences);
            Directory.Delete(rosterPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task Disposed_roster_debounce_before_async_entry_still_releases_presenter_admission()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());
        System.Reflection.MethodInfo enterOperation = typeof(CharacterOverviewPresenter).GetMethod(
            "EnterPresenterOperation",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Presenter admission method was not found.");
        System.Reflection.MethodInfo refresh = typeof(CharacterOverviewPresenter).GetMethod(
            "DebouncedRefreshRosterDialogAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Roster debounce method was not found.");
        System.Reflection.FieldInfo activeOperations = typeof(CharacterOverviewPresenter).GetField(
            "_activePresenterOperations",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Presenter admission counter was not found.");
        object operation = enterOperation.Invoke(presenter, [CancellationToken.None])
            ?? throw new AssertFailedException("Presenter admission lease was not returned.");
        var disposedDebounce = new CancellationTokenSource();
        disposedDebounce.Dispose();

        Task refreshTask = (Task)(refresh.Invoke(
            presenter,
            [Path.GetTempPath(), disposedDebounce, operation])
            ?? throw new AssertFailedException("Roster debounce task was not returned."));
        await refreshTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.AreEqual(0, (int)activeOperations.GetValue(presenter)!,
            "A CTS-disposal race must not strand the presenter's lifecycle lease.");
        await presenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public async Task DisposeAsync_stops_admission_and_drains_a_noncooperative_committing_operation()
    {
        var client = new FakeChummerClient
        {
            BlockRevisionedMetadata = true
        };
        var workspaceId = new CharacterWorkspaceId("ws-dispose-noncooperative");
        client.SeedWorkspace(
            workspaceId.Value,
            "Drain Runner",
            "DRAIN",
            contentRevision: 1,
            savedRevision: 1);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        Task update = presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("Committed During Drain", null, null),
            CancellationToken.None);
        await client.RevisionedMetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Task disposal = presenter.DisposeAsync().AsTask();
        await Task.Yield();
        Assert.IsFalse(disposal.IsCompleted);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() =>
            presenter.LoadAsync(workspaceId, CancellationToken.None));

        client.ReleaseRevisionedMetadata.TrySetResult(true);
        await update.WaitAsync(TimeSpan.FromSeconds(5));
        await disposal.WaitAsync(TimeSpan.FromSeconds(3));

        CommandResult<WorkspaceDocumentSnapshot> committed = await client.GetWorkspaceAsync(
            workspaceId,
            CancellationToken.None);
        Assert.IsTrue(committed.Success, committed.Error);
        Assert.AreEqual(2L, committed.Value!.ContentRevision,
            "Presenter teardown cannot reclassify or roll back a non-cooperative durable commit.");
    }

    [TestMethod]
    public async Task DisposeAsync_drains_postcommit_capture_and_preserves_injected_dependencies()
    {
        var client = new FakeChummerClient
        {
            BlockRevisionedMetadata = true
        };
        var workspaceId = new CharacterWorkspaceId("ws-dispose-postcommit-capture");
        client.SeedWorkspace(
            workspaceId.Value,
            "Capture Runner",
            "CAPTURE",
            contentRevision: 1,
            savedRevision: 1);
        using var coordinator = new WorkspaceOperationCoordinator();
        using var store = new WorkspaceRecoveryPayloadStore();
        var presenter = CreateTrustedPresenter(
            client,
            workspaceOperationCoordinator: coordinator,
            workspaceRecoveryPayloadStore: store);

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        Task update = presenter.UpdateMetadataAsync(
            new UpdateWorkspaceMetadata("Captured Before Teardown", null, null),
            CancellationToken.None);
        await client.RevisionedMetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        client.BlockNextWorkspaceRead(workspaceId.Value);
        client.ReleaseRevisionedMetadata.TrySetResult(true);
        await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Task[] disposals = Enumerable.Range(0, 8)
            .Select(_ => presenter.DisposeAsync().AsTask())
            .ToArray();
        await Task.Yield();
        Assert.IsTrue(disposals.All(candidate => !candidate.IsCompleted));
        Assert.ThrowsExactly<ObjectDisposedException>(() =>
            presenter.GetRecoveryCopyAvailability(workspaceId, expectedSourceRevision: 2));

        client.ReleaseWorkspaceRead.TrySetResult(true);
        await update.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.WhenAll(disposals).WaitAsync(TimeSpan.FromSeconds(3));

        WorkspaceRecoveryCopyAvailability captured = store.GetAvailability(workspaceId, 2);
        Assert.IsTrue(captured.Available,
            "The committed revision must finish exact recovery capture before presenter teardown completes.");
        Assert.IsTrue(store.TryBeginCaptureIntent(
            workspaceId,
            sourceRevision: 3,
            out IWorkspaceRecoveryCaptureIntent? retainedStoreIntent));
        retainedStoreIntent?.Dispose();

        coordinator.SetActiveWorkspace(new CharacterWorkspaceId("retained-coordinator"));
        Assert.IsTrue(coordinator.IsCurrent(new CharacterWorkspaceId("retained-coordinator")));
    }

    [TestMethod]
    public async Task Presenter_disposes_only_its_internally_created_lifecycle_coordinator()
    {
        System.Reflection.FieldInfo lifecycleField = typeof(CharacterOverviewPresenter).GetField(
            "_workspaceOverviewLifecycleCoordinator",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Presenter lifecycle coordinator field was not found.");
        System.Reflection.FieldInfo lifecycleDisposedField = typeof(WorkspaceOverviewLifecycleCoordinator).GetField(
            "_disposeStarted",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Lifecycle disposal state was not found.");

        var ownedPresenter = CreateTrustedPresenter(new FakeChummerClient());
        var ownedLifecycle = (WorkspaceOverviewLifecycleCoordinator)lifecycleField.GetValue(ownedPresenter)!;
        await ownedPresenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue((bool)lifecycleDisposedField.GetValue(ownedLifecycle)!,
            "An internally-created lifecycle coordinator must be drained and disposed with its presenter.");

        using var externalOperationCoordinator = new WorkspaceOperationCoordinator();
        var injectedLifecycle = new WorkspaceOverviewLifecycleCoordinator(
            client: null!,
            workspaceSessionPresenter: null!,
            workspaceOverviewLoader: null!,
            workspaceViewStateStore: null!,
            workspaceShellStateFactory: null!,
            workspaceRemoteCloseService: null!,
            workspaceSessionActivationService: null!,
            workspaceOverviewStateFactory: null!,
            workspaceOperationCoordinator: externalOperationCoordinator);
        var injectedPresenter = CreateTrustedPresenter(
            new FakeChummerClient(),
            workspaceOverviewLifecycleCoordinator: injectedLifecycle,
            workspaceOperationCoordinator: externalOperationCoordinator);

        await injectedPresenter.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsFalse((bool)lifecycleDisposedField.GetValue(injectedLifecycle)!,
            "An injected lifecycle coordinator remains owned by its caller.");
        await injectedLifecycle.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    }

    [TestMethod]
    public void Disposed_presenter_ignores_late_roster_watcher_callbacks()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());
        CharacterOverviewState retainedState = presenter.State;
        presenter.Dispose();

        System.Reflection.MethodInfo queueRefresh = typeof(CharacterOverviewPresenter).GetMethod(
            "QueueRosterWatchRefresh",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Roster watcher queue callback was not found.");
        System.Reflection.MethodInfo applyRefresh = typeof(CharacterOverviewPresenter).GetMethod(
            "RefreshRosterDialogFromWatcher",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new AssertFailedException("Roster watcher refresh callback was not found.");

        queueRefresh.Invoke(presenter, null);
        applyRefresh.Invoke(presenter, [Path.GetTempPath()]);

        Assert.AreSame(retainedState, presenter.State);
    }

    [TestMethod]
    public async Task Failed_save_stays_dirty_and_surfaces_conflict_without_retrying_winner()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-conflict", "Conflict", "CONFLICT", contentRevision: 1, savedRevision: 1);
        var presenter = CreateTrustedPresenter(client);
        CharacterWorkspaceId workspaceId = new("ws-conflict");

        await presenter.LoadAsync(workspaceId, CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Draft", null, null), CancellationToken.None);
        client.ForceSaveConflict = true;
        await presenter.SaveAsync(CancellationToken.None);

        Assert.IsTrue(presenter.State.IsDirty);
        Assert.IsNotNull(presenter.State.ConflictState);
        Assert.AreEqual(WorkspaceOperationOutcome.Conflict, presenter.State.ConflictState?.Outcome);
        Assert.AreEqual(1, client.RevisionedSaveCalls);
        Assert.AreEqual(3L, client.GetWorkspaceItem(workspaceId.Value).ContentRevision);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "newer dossier revision won");
    }

    [TestMethod]
    public async Task Attribute_edit_replaces_same_workspace_by_expected_revision()
    {
        const string xml = "<character><name>Runner</name><alias>RUN</alias><attributes><attribute><name>REA</name><base>2</base><karma>0</karma><metatypemin>1</metatypemin><metatypemax>6</metatypemax><metatypeaugmax>9</metatypeaugmax><value>2</value><totalvalue>2</totalvalue></attribute></attributes><karma>10</karma><created>False</created></character>";
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-edit", "Runner", "RUN", contentRevision: 5, savedRevision: 5);
        client.SeedDocument("ws-edit", xml);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-edit"), CancellationToken.None);
        await presenter.ApplyAttributeEditAsync(new AttributeEditRequest("REA", "base", 4), CancellationToken.None);

        Assert.AreEqual("ws-edit", presenter.State.WorkspaceId?.Value);
        Assert.AreEqual(1, client.ReplaceWorkspaceCalls);
        Assert.AreEqual(0, client.CloseWorkspaceCalls);
        Assert.AreEqual(6L, presenter.State.ContentRevision);
        Assert.AreEqual(5L, presenter.State.SavedRevision);
        Assert.IsTrue(presenter.State.IsDirty);
    }

    [TestMethod]
    public async Task Saved_checkpoint_truth_survives_presenter_restart()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-restart", "Restart", "RESTART", contentRevision: 1, savedRevision: 1);
        CharacterWorkspaceId workspaceId = new("ws-restart");
        var first = CreateTrustedPresenter(client);

        await first.LoadAsync(workspaceId, CancellationToken.None);
        await first.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Restart Draft", null, null), CancellationToken.None);
        await first.SaveAsync(CancellationToken.None);
        long savedRevision = first.State.SavedRevision;

        var restarted = CreateTrustedPresenter(client);
        await restarted.LoadAsync(workspaceId, CancellationToken.None);

        Assert.AreEqual(savedRevision, restarted.State.ContentRevision);
        Assert.AreEqual(savedRevision, restarted.State.SavedRevision);
        Assert.IsFalse(restarted.State.IsDirty);
        Assert.IsNull(restarted.State.ConflictState);
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_close_window_switches_to_previous_workspace()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("close_window", CancellationToken.None);

        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.HasCount(1, presenter.State.OpenWorkspaces);
        Assert.AreEqual("ws-1", presenter.State.OpenWorkspaces[0].Id.Value);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Closed active dossier without deleting it.");
    }

    [TestMethod]
    public async Task UpdateMetadataAsync_requires_loaded_workspace()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Name", "Alias", "Notes"), CancellationToken.None);

        Assert.AreEqual("No dossier loaded.", presenter.State.Error);
    }

    [TestMethod]
    public async Task UpdateMetadataAsync_updates_profile_when_client_succeeds()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Updated", "Alias", "Notes"), CancellationToken.None);

        Assert.IsNull(presenter.State.Error);
        Assert.AreEqual("Updated", presenter.State.Profile?.Name);
    }

    [TestMethod]
    public async Task SaveAsync_requires_loaded_workspace()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.SaveAsync(CancellationToken.None);

        Assert.AreEqual("No dossier loaded.", presenter.State.Error);
    }

    [TestMethod]
    public async Task SaveAsync_marks_workspace_as_saved_after_workspace_load()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Updated", "Alias", "Notes"), CancellationToken.None);
        await presenter.SaveAsync(CancellationToken.None);

        Assert.IsNull(presenter.State.Error);
        Assert.IsTrue(presenter.State.HasSavedWorkspace);
    }

    [TestMethod]
    public async Task SaveAsync_syncs_shell_feedback_when_shell_presenter_is_supplied()
    {
        var client = new FakeChummerClient();
        var shellPresenter = new ShellPresenterStub(ShellState.Empty);
        var presenter = CreateTrustedPresenter(client, shellPresenter: shellPresenter);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.SaveAsync(CancellationToken.None);

        Assert.IsNotNull(shellPresenter.LastOverviewFeedback);
        Assert.AreEqual("Dossier saved.", shellPresenter.LastOverviewFeedback.Notice);
        Assert.AreEqual("ws-1", shellPresenter.LastOverviewFeedback.OpenWorkspaces[0].Id.Value);
        Assert.IsTrue(shellPresenter.LastOverviewFeedback.OpenWorkspaces[0].HasSavedWorkspace);
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_save_character_marks_workspace_as_saved()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("save_character", CancellationToken.None);

        Assert.AreEqual("save_character", presenter.State.LastCommandId);
        Assert.IsTrue(presenter.State.HasSavedWorkspace);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task Save_character_as_command_prepares_download_without_marking_workspace_saved()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Updated", "Alias", "Notes"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("save_character_as", CancellationToken.None);

        Assert.AreEqual("save_character_as", presenter.State.LastCommandId);
        Assert.AreEqual(1, client.DownloadCalls);
        Assert.IsTrue(presenter.State.HasSavedWorkspace);
        Assert.IsTrue(presenter.State.IsDirty);
        Assert.AreEqual(2L, presenter.State.ContentRevision);
        Assert.AreEqual(1L, presenter.State.SavedRevision);
        Assert.IsNull(presenter.State.Error);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Download prepared:");
        Assert.IsNotNull(presenter.State.PendingDownload);
        Assert.AreEqual(1L, presenter.State.PendingDownloadVersion);
        Assert.AreEqual("ws-1.chum5", presenter.State.PendingDownload?.FileName);
    }
    [TestMethod]
    public async Task Save_as_failure_reports_error_and_preserves_original_state()
    {
        var client = new FakeChummerClient();
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        string originalDocument = client.GetDocument("ws-1").Content;
        WorkspaceListItem originalItem = client.GetWorkspaceItem("ws-1");
        bool originalIsDirty = presenter.State.IsDirty;

        client.FailDownload = true;
        await presenter.ExecuteCommandAsync("save_character_as", CancellationToken.None);

        Assert.AreEqual("save_character_as", presenter.State.LastCommandId);
        Assert.AreEqual(1, client.DownloadCalls);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "Save-as was refused");
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNull(presenter.State.PendingPrint);
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsFalse((presenter.State.Notice ?? string.Empty).Contains("Download prepared"));
        Assert.AreEqual(originalItem.ContentRevision, presenter.State.ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, presenter.State.SavedRevision);
        Assert.AreEqual(originalItem.HasSavedWorkspace, presenter.State.HasSavedWorkspace);
        Assert.AreEqual(originalIsDirty, presenter.State.IsDirty);
        Assert.AreEqual(originalItem.ContentRevision, client.GetWorkspaceItem("ws-1").ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, client.GetWorkspaceItem("ws-1").SavedRevision);
        Assert.AreEqual(originalDocument, client.GetDocument("ws-1").Content);
    }

    [TestMethod]
    public async Task Save_as_cancellation_reports_error_and_preserves_original_state()
    {
        var client = new FakeChummerClient();
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        string originalDocument = client.GetDocument("ws-1").Content;
        WorkspaceListItem originalItem = client.GetWorkspaceItem("ws-1");
        bool originalIsDirty = presenter.State.IsDirty;

        client.CancelDownload = true;
        await presenter.ExecuteCommandAsync("save_character_as", CancellationToken.None);

        Assert.AreEqual("save_character_as", presenter.State.LastCommandId);
        Assert.AreEqual(1, client.DownloadCalls);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "cancel");
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNull(presenter.State.PendingPrint);
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsFalse((presenter.State.Notice ?? string.Empty).Contains("Download prepared"));
        Assert.AreEqual(originalItem.ContentRevision, presenter.State.ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, presenter.State.SavedRevision);
        Assert.AreEqual(originalItem.HasSavedWorkspace, presenter.State.HasSavedWorkspace);
        Assert.AreEqual(originalIsDirty, presenter.State.IsDirty);
        Assert.AreEqual(originalItem.ContentRevision, client.GetWorkspaceItem("ws-1").ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, client.GetWorkspaceItem("ws-1").SavedRevision);
        Assert.AreEqual(originalDocument, client.GetDocument("ws-1").Content);
    }

    [TestMethod]
    public async Task Export_failure_reports_error_and_preserves_original_state()
    {
        var client = new FakeChummerClient();
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        string originalDocument = client.GetDocument("ws-1").Content;
        WorkspaceListItem originalItem = client.GetWorkspaceItem("ws-1");
        bool originalIsDirty = presenter.State.IsDirty;

        client.FailExport = true;
        await presenter.ExportAsync(CancellationToken.None);

        Assert.AreEqual(1, client.ExportCalls);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "Export was refused");
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNull(presenter.State.PendingPrint);
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsFalse((presenter.State.Notice ?? string.Empty).Contains("Portable export ready"));
        Assert.AreEqual(originalItem.ContentRevision, presenter.State.ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, presenter.State.SavedRevision);
        Assert.AreEqual(originalItem.HasSavedWorkspace, presenter.State.HasSavedWorkspace);
        Assert.AreEqual(originalIsDirty, presenter.State.IsDirty);
        Assert.AreEqual(originalItem.ContentRevision, client.GetWorkspaceItem("ws-1").ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, client.GetWorkspaceItem("ws-1").SavedRevision);
        Assert.AreEqual(originalDocument, client.GetDocument("ws-1").Content);
    }

    [TestMethod]
    public async Task Export_cancellation_reports_error_and_preserves_original_state()
    {
        var client = new FakeChummerClient();
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        string originalDocument = client.GetDocument("ws-1").Content;
        WorkspaceListItem originalItem = client.GetWorkspaceItem("ws-1");
        bool originalIsDirty = presenter.State.IsDirty;

        client.CancelExport = true;
        await presenter.ExportAsync(CancellationToken.None);

        Assert.AreEqual(1, client.ExportCalls);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "cancel");
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNull(presenter.State.PendingPrint);
        Assert.IsFalse(presenter.State.IsBusy);
        Assert.IsFalse((presenter.State.Notice ?? string.Empty).Contains("Portable export ready"));
        Assert.AreEqual(originalItem.ContentRevision, presenter.State.ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, presenter.State.SavedRevision);
        Assert.AreEqual(originalItem.HasSavedWorkspace, presenter.State.HasSavedWorkspace);
        Assert.AreEqual(originalIsDirty, presenter.State.IsDirty);
        Assert.AreEqual(originalItem.ContentRevision, client.GetWorkspaceItem("ws-1").ContentRevision);
        Assert.AreEqual(originalItem.SavedRevision, client.GetWorkspaceItem("ws-1").SavedRevision);
        Assert.AreEqual(originalDocument, client.GetDocument("ws-1").Content);
    }

    [TestMethod]
    public async Task SaveAsync_clears_pending_download_after_save_as()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("save_character_as", CancellationToken.None);

        Assert.IsNotNull(presenter.State.PendingDownload);

        await presenter.SaveAsync(CancellationToken.None);

        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task Export_character_dialog_download_prepares_json_bundle()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("export_character", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);

        await presenter.ExecuteDialogActionAsync("download", CancellationToken.None);

        Assert.AreEqual(1, client.ExportCalls);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.IsNull(presenter.State.Error);
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNotNull(presenter.State.PendingExport);
        Assert.AreEqual(WorkspaceDocumentFormat.Json, presenter.State.PendingExport?.Format);
        StringAssert.EndsWith(presenter.State.PendingExport?.FileName ?? string.Empty, "-export.json");
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Portable export ready:");
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Portable export is ready");
        Assert.IsNotNull(presenter.State.LatestPortabilityActivity);
        Assert.AreEqual("Last portable export", presenter.State.LatestPortabilityActivity?.Title);
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(presenter.State.PendingExport!.ContentBase64));
        StringAssert.Contains(payload, "\"Summary\"");
        StringAssert.Contains(payload, "\"Profile\"");
        StringAssert.Contains(payload, "\"Progress\"");
        StringAssert.Contains(payload, "\"Reaction\"");
        StringAssert.Contains(payload, "\"Fixer\"");
    }

    [TestMethod]
    public async Task Print_character_command_prepares_html_preview()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("print_character", CancellationToken.None);

        Assert.AreEqual(1, client.PrintCalls);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.IsNull(presenter.State.Error);
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNotNull(presenter.State.PendingPrint);
        StringAssert.EndsWith(presenter.State.PendingPrint?.FileName ?? string.Empty, "-print.html");
        Assert.AreEqual("text/html", presenter.State.PendingPrint?.MimeType);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Print preview prepared:");
        string payload = Encoding.UTF8.GetString(Convert.FromBase64String(presenter.State.PendingPrint!.ContentBase64));
        StringAssert.Contains(payload, "<html");
        StringAssert.Contains(payload, "Troy Simmons");
    }

    [TestMethod]
    public async Task Print_preview_command_prepares_html_preview()
    {
        var client = new FakeChummerClient();
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("print_preview", CancellationToken.None);

        Assert.AreEqual("print_preview", presenter.State.LastCommandId);
        Assert.AreEqual(1, client.PrintCalls);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.IsNull(presenter.State.Error);
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNotNull(presenter.State.PendingPrint);
        StringAssert.EndsWith(presenter.State.PendingPrint?.FileName ?? string.Empty, "-print.html");
        Assert.AreEqual("text/html", presenter.State.PendingPrint?.MimeType);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Print preview prepared:");
    }

    [DataTestMethod]
    [DataRow("open_sourcebooks")]
    [DataRow("open_errata")]
    [DataRow("open_custom_data")]
    [DataRow("update_data_packs")]
    [DataRow("validate_data_scope")]
    [DataRow("open_data_folder")]
    public async Task Rules_data_commands_open_governed_dialog_without_requiring_workspace(string commandId)
    {
        var client = new FakeChummerClient();
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync(commandId, CancellationToken.None);

        Assert.AreEqual(commandId, presenter.State.LastCommandId);
        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual($"dialog.{commandId}", presenter.State.ActiveDialog.Id);
        Assert.IsNotEmpty(presenter.State.ActiveDialog.Fields);
        Assert.IsNotEmpty(presenter.State.ActiveDialog.Actions);
        Assert.IsNull(presenter.State.Error);
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.IsNull(presenter.State.PendingDownload);
        Assert.IsNull(presenter.State.PendingExport);
        Assert.IsNull(presenter.State.PendingPrint);
    }

    [TestMethod]
    public async Task Save_status_is_tracked_per_workspace_when_switching()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-1", "One", "ONE", contentRevision: 4, savedRevision: 4);
        client.SeedWorkspace("ws-2", "Two", "TWO", contentRevision: 2, savedRevision: 2);
        var presenter = CreateTrustedPresenter(client);

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.SaveAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-2"), CancellationToken.None);

        OpenWorkspaceState ws1AfterSecondLoad = presenter.State.OpenWorkspaces
            .First(workspace => string.Equals(workspace.Id.Value, "ws-1", StringComparison.Ordinal));
        Assert.IsTrue(ws1AfterSecondLoad.HasSavedWorkspace);
        Assert.IsTrue(presenter.State.HasSavedWorkspace);
        Assert.AreEqual(2L, presenter.State.ContentRevision);
        Assert.AreEqual(2L, presenter.State.SavedRevision);

        await presenter.SwitchWorkspaceAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);

        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.IsTrue(presenter.State.HasSavedWorkspace);
        Assert.AreEqual(4L, presenter.State.ContentRevision);
        Assert.AreEqual(4L, presenter.State.SavedRevision);
        OpenWorkspaceState active = presenter.State.OpenWorkspaces
            .First(workspace => string.Equals(workspace.Id.Value, "ws-1", StringComparison.Ordinal));
        Assert.IsTrue(active.HasSavedWorkspace);
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_unknown_command_sets_error()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.ExecuteCommandAsync("nope", CancellationToken.None);

        Assert.AreEqual("nope", presenter.State.LastCommandId);
        StringAssert.Contains(presenter.State.Error ?? string.Empty, "not implemented");
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_global_settings_opens_dialog()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.ExecuteCommandAsync("global_settings", CancellationToken.None);

        Assert.AreEqual("global_settings", presenter.State.LastCommandId);
        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.global_settings", presenter.State.ActiveDialog?.Id);
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_master_index_opens_dialog_with_catalog_parity_fields()
    {
        var client = new FakeChummerClient();
        client.SeedToolCatalog(
            new MasterIndexResponse(
                Count: 4,
                GeneratedUtc: DateTimeOffset.UtcNow,
                Files: [],
                ReferenceLanePosture: "governed",
                SourcebookCount: 11,
                Sourcebooks:
                [
                    new MasterIndexSourcebookEntry(
                        Id: "core-rulebook",
                        Code: "CRB",
                        Name: "Core Rulebook",
                        Permanent: true,
                        ReferencePosture: "governed",
                        RuleSnippetCount: 12,
                        RuleSnippets: [],
                        ReferenceSourcePosture: "governed",
                        LocalPdfPath: "/books/core-rulebook.pdf"),
                    new MasterIndexSourcebookEntry(
                        Id: "firing-squad",
                        Code: "FS",
                        Name: "Firing Squad",
                        Permanent: false,
                        ReferencePosture: "partial",
                        RuleSnippetCount: 5,
                        RuleSnippets: [],
                        ReferenceSourcePosture: "stale",
                        ReferenceUrl: "https://example.test/firing-squad")
                ],
                ReferenceCoveragePercent: 73,
                SourcebooksWithSnippets: 8,
                SourcebooksWithGovernedReferenceSources: 7,
                SourcebooksWithStaleReferenceSources: 3,
                SourcebooksMissingReferenceSources: 1,
                ReferenceSourceLaneReceipt: "mixed reference-source posture",
                SettingsLanePosture: "governed",
                SourceToggleLanePosture: "governed",
                DistinctSourcebookToggles: 18,
                SourceSelectionLaneReceipt: "source selection governed",
                SourcebookToggleCoveragePercent: 64,
                CustomDataLanePosture: "partial",
                CustomDataAuthoringLaneReceipt: "custom-data authoring partial",
                XmlBridgePosture: "governed",
                XmlBridgeLaneReceipt: "xml bridge governed",
                TranslatorLanePosture: "governed",
                TranslatorLaneReceipt: "translator governed",
                TranslatorBridgePosture: "governed",
                TranslatorLanguageCount: 6,
                EnabledLanguageOverlayCount: 3,
                OnlineStorageLanePosture: "partial",
                OnlineStorageReceiptPosture: "stale",
                OnlineStorageLaneReceipt: "online storage partial",
                OnlineStorageReceiptsCovered: 1,
                OnlineStorageReceiptsExpected: 2,
                OnlineStorageCoveragePercent: 50,
                ImportOracleLanePosture: "partial",
                ImportOracleReceiptPosture: "stale",
                LegacyChummer4FixtureCount: 18,
                LegacyChummer5FixtureCount: 31,
                HeroLabFixtureCount: 0,
                AdjacentSr6OracleReceiptPosture: "partial",
                AdjacentSr6OracleSourcesCovered: 1,
                AdjacentSr6OracleSourcesExpected: 2,
                ImportOracleSourcesCovered: 3,
                ImportOracleSourcesExpected: 4,
                ImportOracleCoveragePercent: 75,
                ImportOracleMissingSources: ["Hero Lab"],
                ImportOracleLaneReceipt: "import oracle partial",
                AdjacentSr6OracleLaneReceipt: "adjacent oracle partial",
                Sr6SupplementLanePosture: "partial",
                Sr6DesignerToolsPosture: "partial",
                Sr6DesignerFamiliesAvailable: 4,
                Sr6DesignerFamiliesExpected: 5,
                HouseRuleLanePosture: "governed",
                HouseRuleOverlayCount: 3,
                Sr6SuccessorLaneReceipt: "sr6 successor partial"));
        var presenter = CreateTrustedPresenter(client);

        await presenter.ExecuteCommandAsync("master_index", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.master_index", presenter.State.ActiveDialog?.Id);
        Assert.AreEqual("source selection governed", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexSourceSelectionReceipt"));
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexSettingsSummary"), "reviewed");
        Assert.AreEqual("All", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexFileSelection"));
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexCurrentSourcebook"), "Core Rulebook");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexImportOracleReceipt"), "import oracle partial");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexOnlineStorageLane"), "partial");
        Assert.AreEqual("1/2 · 50%", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexOnlineStorageCoverage"));
        Assert.AreEqual("partial", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexSr6SupplementLane"));
        Assert.AreEqual("4/5 · partial", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexSr6DesignerCoverage"));
        Assert.AreEqual("governed · 3 overlays", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexHouseRuleLane"));
        Assert.AreEqual("source selection governed", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "masterIndexSourceSelectionReceipt"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_translator_opens_dialog_with_master_index_lane_posture()
    {
        var client = new FakeChummerClient();
        client.SeedToolCatalog(
            new MasterIndexResponse(
                Count: 1,
                GeneratedUtc: DateTimeOffset.UtcNow,
                Files: [],
                ReferenceLanePosture: "governed",
                SourcebookCount: 1,
                Sourcebooks: [],
                TranslatorLanePosture: "governed",
                TranslatorLaneReceipt: "translator governed",
                TranslatorBridgePosture: "governed",
                TranslatorLanguageCount: 6,
                EnabledLanguageOverlayCount: 3),
            new TranslatorLanguagesResponse(
                Count: 2,
                Languages:
                [
                    new TranslatorLanguageEntry("en-us", "English"),
                    new TranslatorLanguageEntry("de-de", "Deutsch")
                ],
                TranslatorBridgePosture: "partial",
                EnabledLanguageOverlayCount: 1));
        var presenter = CreateTrustedPresenter(client);

        await presenter.ExecuteCommandAsync("translator", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.translator", presenter.State.ActiveDialog?.Id);
        Assert.AreEqual("reviewed", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "translatorLanePosture"));
        Assert.AreEqual("reviewed", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "translatorBridgePosture"));
        Assert.AreEqual("3", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "translatorOverlayCount"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_xml_editor_opens_dialog_with_xml_bridge_posture()
    {
        var client = new FakeChummerClient();
        client.SeedToolCatalog(
            new MasterIndexResponse(
                Count: 1,
                GeneratedUtc: DateTimeOffset.UtcNow,
                Files: [],
                ReferenceLanePosture: "governed",
                SourcebookCount: 1,
                Sourcebooks: [],
                CustomDataLanePosture: "partial",
                CustomDataAuthoringLaneReceipt: "custom-data authoring partial",
                XmlBridgePosture: "governed",
                XmlBridgeLaneReceipt: "xml bridge governed"));
        var presenter = CreateTrustedPresenter(client);

        await presenter.ExecuteCommandAsync("xml_editor", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.xml_editor", presenter.State.ActiveDialog?.Id);
        Assert.AreEqual("partial", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "xmlEditorCustomDataLanePosture"));
        Assert.AreEqual("governed", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "xmlEditorXmlBridgePosture"));
        Assert.AreEqual("custom-data authoring partial", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "xmlEditorCustomDataAuthoringReceipt"));
        Assert.AreEqual("xml bridge governed", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "xmlEditorXmlBridgeReceipt"));
    }

    [TestMethod]
    // Veteran proof anchor: ExecuteCommandAsync_hero_lab_importer_opens_dialog_with_compatibility_posture
    public async Task ExecuteCommandAsync_hero_lab_importer_opens_dialog_with_import_oracle_lane_posture()
    {
        var client = new FakeChummerClient();
        client.SeedToolCatalog(
            new MasterIndexResponse(
                Count: 1,
                GeneratedUtc: DateTimeOffset.UtcNow,
                Files: [],
                ReferenceLanePosture: "governed",
                SourcebookCount: 1,
                Sourcebooks: [],
                ImportOracleLanePosture: "partial",
                ImportOracleReceiptPosture: "stale",
                LegacyChummer4FixtureCount: 18,
                LegacyChummer5FixtureCount: 31,
                HeroLabFixtureCount: 0,
                AdjacentSr6OracleReceiptPosture: "partial",
                AdjacentSr6OracleSourcesCovered: 1,
                AdjacentSr6OracleSourcesExpected: 2,
                ImportOracleSourcesCovered: 3,
                ImportOracleSourcesExpected: 4,
                ImportOracleCoveragePercent: 75,
                ImportOracleMissingSources: ["Hero Lab"],
                ImportOracleLaneReceipt: "import oracle partial",
                AdjacentSr6OracleLaneReceipt: "adjacent oracle partial"));
        var presenter = CreateTrustedPresenter(client);

        await presenter.ExecuteCommandAsync("hero_lab_importer", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.hero_lab_importer", presenter.State.ActiveDialog?.Id);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "heroLabImportOracleLanePosture"), "partial");
        Assert.AreEqual("import oracle partial", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "heroLabImportOracleReceipt"));
        Assert.AreEqual("adjacent oracle partial", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "heroLabAdjacentSr6OracleReceipt"));
        Assert.AreEqual("Hero Lab", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "heroLabImportOracleMissingSources"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_switch_ruleset_opens_dialog()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);

        Assert.AreEqual("switch_ruleset", presenter.State.LastCommandId);
        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.switch_ruleset", presenter.State.ActiveDialog?.Id);
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_open_character_opens_import_dialog()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.ExecuteCommandAsync("open_character", CancellationToken.None);

        Assert.AreEqual("open_character", presenter.State.LastCommandId);
        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.open_character", presenter.State.ActiveDialog?.Id);
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_import_imports_workspace_from_open_character_dialog()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.ExecuteCommandAsync("open_character", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("importRulesetId", " SR6 ", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("openCharacterXml", "<character><name>Dialog Import</name></character>", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("import", CancellationToken.None);

        Assert.IsNotNull(client.LastImportedDocument);
        StringAssert.Contains(client.LastImportedDocument!.Content, "Dialog Import");
        Assert.AreEqual("sr6", client.LastImportedDocument.RulesetId);
        Assert.AreEqual("ws-1", presenter.State.WorkspaceId?.Value);
        Assert.IsNull(presenter.State.ActiveDialog);
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Portable import ready:");

        await presenter.ExecuteCommandAsync("open_character", CancellationToken.None);
        Assert.AreEqual("sr6", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "importRulesetId"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_open_character_prefills_import_ruleset_from_active_workspace()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: "sr6");
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("open_character", CancellationToken.None);

        Assert.AreEqual("sr6", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "importRulesetId"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_open_character_prefills_import_ruleset_from_initialized_shell_contract_when_no_workspace_is_active()
    {
        var client = new FakeChummerClient();
        await client.SaveShellPreferencesAsync(new ShellPreferences("sr6"), CancellationToken.None);
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync("open_character", CancellationToken.None);

        Assert.AreEqual("sr6", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "importRulesetId"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_switch_ruleset_prefills_ruleset_from_active_workspace()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: "sr6");
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);

        Assert.AreEqual("sr6", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "preferredRulesetId"));
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_apply_ruleset_calls_shell_presenter_and_closes_dialog()
    {
        var client = new FakeChummerClient();
        var shellPresenter = new ShellPresenterStub(ShellState.Empty with
        {
            Commands = AppCommandCatalog.All,
            NavigationTabs = NavigationTabCatalog.All
        });
        var presenter = CreateTrustedPresenter(
            client,
            shellPresenter: shellPresenter);

        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("preferredRulesetId", " SR6 ", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_ruleset", CancellationToken.None);

        Assert.AreEqual("sr6", shellPresenter.LastPreferredRulesetId);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", presenter.State.Notice);
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_apply_ruleset_syncs_shell_catalog_and_active_tab_from_presenter_bridge()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands =
            [
                new AppCommandDefinition("new_character", "command.new_character", "file", false, true, RulesetDefaults.Sr5)
            ],
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, RulesetDefaults.Sr5),
                new NavigationTabDefinition("tab-gear", "Gear", "gear", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-gear",
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = rulesetId => shellState with
            {
                PreferredRulesetId = rulesetId,
                ActiveRulesetId = rulesetId,
                Commands =
                [
                    new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                ],
                NavigationTabs =
                [
                    new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                    new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                ],
                ActiveTabId = "tab-rules",
                Notice = $"Preferred ruleset set to '{rulesetId}'."
            }
        };
        CharacterOverviewPresenter presenter = new(
            new FakeChummerClient(),
            shellPresenter: shellPresenter);

        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("preferredRulesetId", " SR6 ", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_ruleset", CancellationToken.None);

        Assert.AreEqual(RulesetDefaults.Sr6, shellPresenter.LastPreferredRulesetId);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.AreEqual("open_character", presenter.State.Commands[0].Id);
        CollectionAssert.AreEqual(new[] { "tab-info", "tab-rules" }, presenter.State.NavigationTabs.Select(tab => tab.Id).ToArray());
        Assert.AreEqual("tab-rules", presenter.State.ActiveTabId);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", presenter.State.Notice);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_apply_ruleset_sanitizes_shell_only_active_tab_when_workspace_is_loaded()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands =
            [
                new AppCommandDefinition("new_character", "command.new_character", "file", false, true, RulesetDefaults.Sr5)
            ],
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, RulesetDefaults.Sr5),
                new NavigationTabDefinition("tab-gear", "Gear", "gear", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-gear",
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = rulesetId => shellState with
            {
                PreferredRulesetId = rulesetId,
                ActiveRulesetId = rulesetId,
                Commands =
                [
                    new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                ],
                NavigationTabs =
                [
                    new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                    new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                ],
                ActiveTabId = "tab-rules",
                Notice = $"Preferred ruleset set to '{rulesetId}'."
            }
        };
        FakeChummerClient client = new();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        CharacterOverviewPresenter presenter = new(client, shellPresenter: shellPresenter);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("preferredRulesetId", " SR6 ", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_ruleset", CancellationToken.None);

        Assert.AreEqual(RulesetDefaults.Sr6, shellPresenter.LastPreferredRulesetId);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.AreEqual("open_character", presenter.State.Commands[0].Id);
        CollectionAssert.AreEqual(new[] { "tab-info", "tab-rules" }, presenter.State.NavigationTabs.Select(tab => tab.Id).ToArray());
        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", presenter.State.Notice);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_apply_ruleset_reloads_workspace_section_when_sanitized_tab_changes()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands =
            [
                new AppCommandDefinition("new_character", "command.new_character", "file", false, true, RulesetDefaults.Sr5)
            ],
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, RulesetDefaults.Sr5),
                new NavigationTabDefinition("tab-gear", "Gear", "gear", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-gear",
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = rulesetId => shellState with
            {
                PreferredRulesetId = rulesetId,
                ActiveRulesetId = rulesetId,
                Commands =
                [
                    new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                ],
                NavigationTabs =
                [
                    new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                    new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                ],
                ActiveTabId = "tab-rules",
                Notice = $"Preferred ruleset set to '{rulesetId}'."
            }
        };
        FakeChummerClient client = new();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        CharacterOverviewPresenter presenter = new(client, shellPresenter: shellPresenter);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-gear", CancellationToken.None);
        Assert.AreEqual("tab-gear", presenter.State.ActiveTabId);
        Assert.AreEqual("gear", presenter.State.ActiveSectionId);

        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("preferredRulesetId", " SR6 ", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_ruleset", CancellationToken.None);

        Assert.AreEqual(RulesetDefaults.Sr6, shellPresenter.LastPreferredRulesetId);
        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-info.profile", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"profile\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", presenter.State.Notice);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_apply_ruleset_keeps_dialog_open_when_shell_presenter_reports_error()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands = AppCommandCatalog.All,
            NavigationTabs = NavigationTabCatalog.All,
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = _ => shellState with
            {
                Error = "Ruleset switch failed.",
                Notice = null
            }
        };
        CharacterOverviewPresenter presenter = new(
            new FakeChummerClient(),
            shellPresenter: shellPresenter);

        await presenter.ExecuteCommandAsync("switch_ruleset", CancellationToken.None);
        DesktopDialogState activeDialog = presenter.State.ActiveDialog!;
        await presenter.UpdateDialogFieldAsync("preferredRulesetId", " SR6 ", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_ruleset", CancellationToken.None);

        Assert.AreEqual(RulesetDefaults.Sr6, shellPresenter.LastPreferredRulesetId);
        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual(activeDialog.Id, presenter.State.ActiveDialog!.Id);
        Assert.AreEqual("Ruleset switch failed.", presenter.State.Error);
        Assert.IsNull(presenter.State.Notice);
    }

    [TestMethod]
    public async Task HandleUiControlAsync_create_entry_opens_dialog()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.HandleUiControlAsync("create_entry", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.ui.create_entry", presenter.State.ActiveDialog?.Id);
    }

    [TestMethod]
    public async Task HandleUiControlAsync_all_catalog_controls_are_non_generic()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        foreach (string controlId in LegacyUiControlIds)
        {
            await presenter.HandleUiControlAsync(controlId, CancellationToken.None);
            Assert.AreNotEqual("dialog.ui.generic", presenter.State.ActiveDialog?.Id, $"Control '{controlId}' fell back to generic dialog.");
        }
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_all_catalog_commands_are_handled()
    {
        AppCommandDefinition[] commands = AppCommandCatalog.All
            .Where(command => !string.Equals(command.Group, "menu", StringComparison.Ordinal))
            .ToArray();

        foreach (AppCommandDefinition command in commands)
        {
            var presenter = CreateTrustedPresenter(new FakeChummerClient());
            await presenter.InitializeAsync(CancellationToken.None);
            if (command.RequiresOpenCharacter)
            {
                await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
            }

            await presenter.ExecuteCommandAsync(command.Id, CancellationToken.None);

            string error = presenter.State.Error ?? string.Empty;
            Assert.IsFalse(
                error.Contains("not implemented", StringComparison.OrdinalIgnoreCase),
                $"Command '{command.Id}' fell through to not-implemented: {error}");
        }
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_dialog_commands_use_non_generic_dialog_templates()
    {
        string[] dialogCommands =
        [
            OverviewCommandPolicy.RuntimeInspectorCommandId,
            "auto_alice",
            "new_character_origin",
            "new_window",
            "wiki",
            "discord",
            "show_login_video",
            "revision_history",
            "dumpshock",
            "print_setup",
            "print_multiple",
            "dice_roller",
            "global_settings",
            "switch_ruleset",
            "character_settings",
            "translator",
            "xml_editor",
            "master_index",
            "character_roster",
            "data_exporter",
            "export_character",
            "report_bug",
            "about",
            "hero_lab_importer",
            "update"
        ];

        foreach (string commandId in dialogCommands)
        {
            var presenter = CreateTrustedPresenter(new FakeChummerClient());
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
            await presenter.ExecuteCommandAsync(commandId, CancellationToken.None);

            Assert.IsNotNull(presenter.State.ActiveDialog, $"Command '{commandId}' did not open a dialog.");
            Assert.AreNotEqual("dialog.generic", presenter.State.ActiveDialog?.Id, $"Command '{commandId}' fell back to generic dialog template.");
        }
    }

    [TestMethod]
    public async Task Character_settings_field_callback_updates_only_the_explicit_draft_field_and_save_keeps_one_profile()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());
        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync("character_settings", CancellationToken.None);
        string buildMethodFieldId = Chummer5CharacterSettingsProfiles.FieldId("cboBuildMethod");
        string startingKarmaFieldId = Chummer5CharacterSettingsProfiles.FieldId("nudStartingKarma");
        string initialDraft = DesktopDialogFieldValueParser.GetValue(
            presenter.State.ActiveDialog!,
            Chummer5CharacterSettingsProfiles.DraftXmlFieldId)!;
        string initialStartingKarma = DesktopDialogFieldValueParser.GetValue(
            presenter.State.ActiveDialog!,
            startingKarmaFieldId)!;

        await presenter.UpdateDialogFieldAsync(
            Chummer5CharacterSettingsProfiles.DraftXmlFieldId,
            "<settings />",
            CancellationToken.None);

        Assert.AreEqual("Character settings field is not editable.", presenter.State.Error);
        Assert.AreEqual(
            initialDraft,
            DesktopDialogFieldValueParser.GetValue(
                presenter.State.ActiveDialog!,
                Chummer5CharacterSettingsProfiles.DraftXmlFieldId));

        await presenter.UpdateDialogFieldAsync(buildMethodFieldId, "Karma", CancellationToken.None);

        DesktopDialogState updatedDialog = presenter.State.ActiveDialog!;
        string updatedDraft = DesktopDialogFieldValueParser.GetValue(
            updatedDialog,
            Chummer5CharacterSettingsProfiles.DraftXmlFieldId)!;
        Assert.AreEqual("Karma", Chummer5CharacterSettingsProfiles.ReadBuildMethod(updatedDraft, "Priority"));
        Assert.AreEqual(
            initialStartingKarma,
            DesktopDialogFieldValueParser.GetValue(updatedDialog, startingKarmaFieldId));
        Assert.AreEqual(
            string.Empty,
            DesktopDialogFieldValueParser.GetValue(
                updatedDialog,
                Chummer5CharacterSettingsProfiles.EditedFieldIdsFieldId));

        await presenter.ExecuteDialogActionAsync("save", CancellationToken.None);

        Chummer5CharacterSettingsCatalog saved = Chummer5CharacterSettingsProfiles.ParseCatalog(
            presenter.State.Preferences.CharacterSettingsCatalogJson);
        Assert.IsNull(presenter.State.WorkspaceId);
        Assert.HasCount(0, presenter.State.OpenWorkspaces);
        Assert.AreEqual(1, saved.Profiles.Count);
        Assert.AreEqual("Karma", Chummer5CharacterSettingsProfiles.ReadBuildMethod(
            Chummer5CharacterSettingsProfiles.ActiveProfile(saved).Xml,
            "Priority"));
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_runtime_inspector_uses_runtime_projection_dialog()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync(OverviewCommandPolicy.RuntimeInspectorCommandId, CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.AreEqual("dialog.runtime_inspector", presenter.State.ActiveDialog?.Id);
        Assert.AreEqual("official.sr5.core", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "runtimeProfileId"));
        Assert.AreEqual("sha256:sr5-runtime-fingerprint", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "runtimeFingerprint"));
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "runtimeRulePacks"), "official.sr5.core");
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_runtime_inspector_errors_when_no_active_runtime_exists()
    {
        var client = new FakeChummerClient
        {
            DisableActiveRuntime = true
        };
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync(OverviewCommandPolicy.RuntimeInspectorCommandId, CancellationToken.None);

        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.AreEqual("No active runtime profile is available for inspection.", presenter.State.Error);
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_dice_roller_opens_utility_lane_with_roster_context()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-legacy-1", "Legacy One", "L1", DateTimeOffset.UtcNow.AddMinutes(-10), RulesetDefaults.Sr5);
        client.SeedWorkspace("ws-legacy-2", "Legacy Two", "L2", DateTimeOffset.UtcNow.AddMinutes(-1), RulesetDefaults.Sr6);
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync("dice_roller", CancellationToken.None);

        Assert.AreEqual("dialog.dice_roller", presenter.State.ActiveDialog?.Id);
        Assert.AreEqual("Dice roller + initiative preview + roster context", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "diceUtilityLane"));
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "diceRosterContext"), "Open Dossiers | 2");
        string initiativePreview = DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "initiativePreview");
        StringAssert.Contains(initiativePreview, "L2 · Legacy Two [sr6]");
        StringAssert.Contains(initiativePreview, "Initiative preview uses the active dossier");
    }

    [TestMethod]
    public async Task ExecuteCommandAsync_character_roster_opens_dialog_with_workspace_summary()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-legacy-1", "Legacy One", "L1", DateTimeOffset.UtcNow.AddMinutes(-10), RulesetDefaults.Sr5);
        client.SeedWorkspace("ws-legacy-2", "Legacy Two", "L2", DateTimeOffset.UtcNow.AddMinutes(-1), RulesetDefaults.Sr6);
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.ExecuteCommandAsync("character_roster", CancellationToken.None);

        Assert.AreEqual("dialog.character_roster", presenter.State.ActiveDialog?.Id);
        Assert.AreEqual("2", DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "rosterOpenCount"));
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "rosterRulesetMix"), "sr5");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(presenter.State.ActiveDialog!, "rosterRulesetMix"), "sr6");
    }

    [TestMethod]
    public async Task ExecuteWorkspaceActionAsync_summary_sets_active_summary_payload()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        WorkspaceSurfaceActionDefinition action = WorkspaceSurfaceActionCatalog.All
            .First(item => string.Equals(item.Id, "tab-info.summary", StringComparison.Ordinal));

        await presenter.ExecuteWorkspaceActionAsync(action, CancellationToken.None);

        Assert.AreEqual("summary", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-info.summary", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"Name\": \"Troy Simmons\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task ExecuteWorkspaceActionAsync_metadata_applies_profile_updates_from_dialog()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);
        WorkspaceSurfaceActionDefinition action = WorkspaceSurfaceActionCatalog.All
            .First(item => string.Equals(item.Id, "tab-info.metadata", StringComparison.Ordinal));

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.ExecuteWorkspaceActionAsync(action, CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("metadataName", "Dialog Updated", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("metadataAlias", "Dialog Alias", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_metadata", CancellationToken.None);

        Assert.IsNull(presenter.State.ActiveDialog);
        Assert.AreEqual("Dialog Updated", presenter.State.Profile?.Name);
        Assert.AreEqual("Dialog Alias", presenter.State.Profile?.Alias);
    }

    [TestMethod]
    public async Task ExecuteWorkspaceActionAsync_metadata_blank_notes_are_treated_as_no_change()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);
        WorkspaceSurfaceActionDefinition action = WorkspaceSurfaceActionCatalog.All
            .First(item => string.Equals(item.Id, "tab-info.metadata", StringComparison.Ordinal));

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata(null, null, "Existing Notes"), CancellationToken.None);
        await presenter.ExecuteWorkspaceActionAsync(action, CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("metadataNotes", string.Empty, CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("apply_metadata", CancellationToken.None);

        Assert.IsNotNull(client.LastUpdateMetadata);
        Assert.IsNull(client.LastUpdateMetadata!.Notes);
        Assert.AreEqual("Existing Notes", presenter.State.Preferences.CharacterNotes);
    }

    [TestMethod]
    public async Task UpdateMetadataAsync_updates_preference_notes_when_notes_are_provided()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata(null, null, "Desk Notes"), CancellationToken.None);

        Assert.AreEqual("Desk Notes", presenter.State.Preferences.CharacterNotes);
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_roll_updates_dice_dialog_result_field()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.ExecuteCommandAsync("dice_roller", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("diceExpression", "3d6+2", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("roll", CancellationToken.None);

        Assert.IsNotNull(presenter.State.ActiveDialog);
        Assert.IsNotNull(presenter.State.ActiveDialog?.Fields.FirstOrDefault(field => string.Equals(field.Id, "diceResultsSummary", StringComparison.Ordinal)));
        StringAssert.Contains(presenter.State.Notice ?? string.Empty, "Sum");
    }

    [TestMethod]
    public async Task ExecuteDialogActionAsync_save_global_settings_updates_preferences()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.ExecuteCommandAsync("global_settings", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("globalUiScale", "125", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("globalTheme", "dark-steel", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("globalLanguage", "de-de", CancellationToken.None);
        await presenter.UpdateDialogFieldAsync("globalCompactMode", "true", CancellationToken.None);
        await presenter.ExecuteDialogActionAsync("save", CancellationToken.None);

        Assert.AreEqual(125, presenter.State.Preferences.UiScalePercent);
        Assert.AreEqual("dark-steel", presenter.State.Preferences.Theme);
        Assert.AreEqual("de-de", presenter.State.Preferences.Language);
        Assert.IsTrue(presenter.State.Preferences.CompactMode);
        Assert.IsNull(presenter.State.ActiveDialog);
    }

    [TestMethod]
    public async Task SelectTabAsync_requires_loaded_workspace()
    {
        var presenter = CreateTrustedPresenter(new FakeChummerClient());

        await presenter.SelectTabAsync("tab-info", CancellationToken.None);

        Assert.AreEqual("No dossier loaded.", presenter.State.Error);
    }

    [TestMethod]
    public async Task SelectTabAsync_loads_active_section_preview_after_workspace_load()
    {
        var client = new FakeChummerClient();
        var presenter = CreateTrustedPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-1"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-info", CancellationToken.None);

        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"profile\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task SelectTabAsync_uses_compatibility_catalog_for_sr6_technomancer_tab()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-technomancer", CancellationToken.None);

        Assert.AreEqual("tab-technomancer", presenter.State.ActiveTabId);
        Assert.AreEqual("complexforms", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-technomancer.complexforms", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"complexforms\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task SelectTabAsync_uses_compatibility_catalog_for_sr6_skills_tab()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-skills", CancellationToken.None);

        Assert.AreEqual("tab-skills", presenter.State.ActiveTabId);
        Assert.AreEqual("skills", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-skills.skills", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"skills\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task SelectTabAsync_uses_compatibility_catalog_for_sr6_critter_tab()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-critter", CancellationToken.None);

        Assert.AreEqual("tab-critter", presenter.State.ActiveTabId);
        Assert.AreEqual("critterpowers", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-critter.critterpowers", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"critterpowers\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task SelectTabAsync_uses_compatibility_catalog_for_sr6_stats_tab()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-stats", CancellationToken.None);

        Assert.AreEqual("tab-stats", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-stats.profile", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"profile\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task SelectTabAsync_uses_compatibility_catalog_for_sr6_career_tab()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-calendar", CancellationToken.None);

        Assert.AreEqual("tab-calendar", presenter.State.ActiveTabId);
        Assert.AreEqual("calendar", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-calendar.calendar", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"calendar\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    [TestMethod]
    public async Task SelectTabAsync_rejects_shell_only_tab_when_workspace_is_active()
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        var presenter = new CharacterOverviewPresenter(client);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-rules", CancellationToken.None);

        Assert.AreEqual("Tab 'tab-rules' is unavailable while a dossier is active.", presenter.State.Error);
        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
    }

    [TestMethod]
    public async Task PreferredRuleset_bridge_syncs_active_tab_and_notice_from_shell_presenter()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands =
            [
                new AppCommandDefinition("new_character", "command.new_character", "file", false, true, RulesetDefaults.Sr5)
            ],
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, RulesetDefaults.Sr5),
                new NavigationTabDefinition("tab-gear", "Gear", "gear", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-gear",
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = rulesetId => shellState with
            {
                PreferredRulesetId = rulesetId,
                ActiveRulesetId = rulesetId,
                Commands =
                [
                    new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                ],
                NavigationTabs =
                [
                    new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                    new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                ],
                ActiveTabId = "tab-rules",
                Notice = $"Preferred ruleset set to '{rulesetId}'."
            }
        };
        CharacterOverviewPresenter presenter = new(new FakeChummerClient(), shellPresenter: shellPresenter);

        await presenter.InitializeAsync(CancellationToken.None);

        MethodInfo bridge = typeof(CharacterOverviewPresenter).GetMethod(
            "SetPreferredRulesetAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        await ((Task)bridge.Invoke(presenter, [RulesetDefaults.Sr6, CancellationToken.None])!);

        Assert.AreEqual(RulesetDefaults.Sr6, shellPresenter.LastPreferredRulesetId);
        Assert.AreEqual("open_character", presenter.State.Commands[0].Id);
        CollectionAssert.AreEqual(new[] { "tab-info", "tab-rules" }, presenter.State.NavigationTabs.Select(tab => tab.Id).ToArray());
        Assert.AreEqual("tab-rules", presenter.State.ActiveTabId);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", presenter.State.Notice);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task PreferredRuleset_bridge_sanitizes_shell_only_active_tab_when_workspace_is_loaded()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands =
            [
                new AppCommandDefinition("new_character", "command.new_character", "file", false, true, RulesetDefaults.Sr5)
            ],
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, RulesetDefaults.Sr5),
                new NavigationTabDefinition("tab-gear", "Gear", "gear", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-gear",
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = rulesetId => shellState with
            {
                PreferredRulesetId = rulesetId,
                ActiveRulesetId = rulesetId,
                Commands =
                [
                    new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                ],
                NavigationTabs =
                [
                    new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                    new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                ],
                ActiveTabId = "tab-rules",
                Notice = $"Preferred ruleset set to '{rulesetId}'."
            }
        };
        FakeChummerClient client = new();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        CharacterOverviewPresenter presenter = new(client, shellPresenter: shellPresenter);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);

        MethodInfo bridge = typeof(CharacterOverviewPresenter).GetMethod(
            "SetPreferredRulesetAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        await ((Task)bridge.Invoke(presenter, [RulesetDefaults.Sr6, CancellationToken.None])!);

        Assert.AreEqual(RulesetDefaults.Sr6, shellPresenter.LastPreferredRulesetId);
        CollectionAssert.AreEqual(new[] { "tab-info", "tab-rules" }, presenter.State.NavigationTabs.Select(tab => tab.Id).ToArray());
        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", presenter.State.Notice);
        Assert.IsNull(presenter.State.Error);
    }

    [TestMethod]
    public async Task PreferredRuleset_bridge_reloads_workspace_section_when_sanitized_tab_changes()
    {
        ShellState shellState = ShellState.Empty with
        {
            Commands =
            [
                new AppCommandDefinition("new_character", "command.new_character", "file", false, true, RulesetDefaults.Sr5)
            ],
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, RulesetDefaults.Sr5),
                new NavigationTabDefinition("tab-gear", "Gear", "gear", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-gear",
            PreferredRulesetId = RulesetDefaults.Sr5,
            ActiveRulesetId = RulesetDefaults.Sr5
        };
        ShellPresenterStub shellPresenter = new(shellState)
        {
            OnSetPreferredRuleset = rulesetId => shellState with
            {
                PreferredRulesetId = rulesetId,
                ActiveRulesetId = rulesetId,
                Commands =
                [
                    new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                ],
                NavigationTabs =
                [
                    new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                    new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                ],
                ActiveTabId = "tab-rules",
                Notice = $"Preferred ruleset set to '{rulesetId}'."
            }
        };
        FakeChummerClient client = new();
        client.SeedWorkspace("ws-sr6", "Ruleset Six", "RS6", rulesetId: RulesetDefaults.Sr6);
        CharacterOverviewPresenter presenter = new(client, shellPresenter: shellPresenter);

        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6"), CancellationToken.None);
        await presenter.SelectTabAsync("tab-gear", CancellationToken.None);
        Assert.AreEqual("tab-gear", presenter.State.ActiveTabId);
        Assert.AreEqual("gear", presenter.State.ActiveSectionId);

        MethodInfo bridge = typeof(CharacterOverviewPresenter).GetMethod(
            "SetPreferredRulesetAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        await ((Task)bridge.Invoke(presenter, [RulesetDefaults.Sr6, CancellationToken.None])!);

        Assert.AreEqual("tab-info", presenter.State.ActiveTabId);
        Assert.AreEqual("profile", presenter.State.ActiveSectionId);
        Assert.AreEqual("tab-info.profile", presenter.State.ActiveActionId);
        StringAssert.Contains(presenter.State.ActiveSectionJson ?? string.Empty, "\"sectionId\": \"profile\"");
        Assert.IsGreaterThan(0, presenter.State.ActiveSectionRows.Count);
    }

    private static WorkspaceRecoveryCaptureResult CaptureValidated(
        WorkspaceRecoveryPayloadStore store,
        CharacterWorkspaceId workspaceId,
        long revision,
        WorkspaceDocument document,
        bool protectFromEviction = false)
    {
        document = CanonicalizeRecoveryTestDocument(document);
        WorkspaceOverviewLoader.CanonicalValidationCapability capability =
            LoadCanonicalValidation(workspaceId, revision, document);
        Assert.IsTrue(store.TryBeginCaptureIntent(workspaceId, revision, out IWorkspaceRecoveryCaptureIntent? intent));
        using (intent)
        {
            return store.Capture(
                intent!,
                document,
                capability,
                protectFromEviction);
        }
    }

    private static WorkspaceDocument CanonicalizeRecoveryTestDocument(WorkspaceDocument document)
    {
        if (document.Format != WorkspaceDocumentFormat.NativeXml
            || !document.Content.Contains("</character>", StringComparison.OrdinalIgnoreCase))
        {
            return document;
        }

        string required = "<metatype>Human</metatype><buildmethod>Priority</buildmethod>"
            + "<createdversion>1.0</createdversion><appversion>1.0</appversion>"
            + "<karma>0</karma><nuyen>0</nuyen><created>True</created>";
        string payload = document.Content.Contains("<metatype>", StringComparison.OrdinalIgnoreCase)
            ? document.Content
            : document.Content.Replace("</character>", required + "</character>", StringComparison.OrdinalIgnoreCase);
        string payloadKind = document.RulesetId switch
        {
            RulesetDefaults.Sr4 => "sr4/chum4-xml",
            RulesetDefaults.Sr6 => "sr6/chum6-xml",
            _ => "sr5/chum5-xml"
        };
        return document with
        {
            State = document.State with
            {
                SchemaVersion = 1,
                PayloadKind = payloadKind,
                Payload = payload
            }
        };
    }

    private static WorkspaceOverviewLoader.CanonicalValidationCapability LoadCanonicalValidation(
        CharacterWorkspaceId workspaceId,
        long revision,
        WorkspaceDocument document)
    {
        var client = new FakeChummerClient();
        client.SeedWorkspace(
            workspaceId.Value,
            "Recovery fixture",
            "RECOVERY",
            rulesetId: document.RulesetId,
            contentRevision: revision,
            savedRevision: revision);
        client.SeedDocument(workspaceId.Value, document);
        WorkspaceOverviewLoader loader = WorkspaceOverviewLoader.CreateCompositionBound(client);
        WorkspaceRecoveryAuthoritySnapshot verified = ((IAuthoritativeWorkspaceOverviewLoader)loader)
            .LoadRecoverySnapshotAsync(workspaceId, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Assert.AreEqual(revision, verified.ContentRevision);
        Assert.AreEqual(document.Content, verified.Document.Content);
        return verified.Validation;
    }

    private sealed class ThrowingWorkspaceViewStateStore : IWorkspaceViewStateStore
    {
        public bool ThrowOnCapture { get; set; }

        public void Capture(CharacterWorkspaceId workspaceId, CharacterOverviewState state)
        {
            if (ThrowOnCapture)
                throw new InvalidOperationException("Simulated postcommit workspace view capture failure.");
        }

        public WorkspaceViewState? Restore(CharacterWorkspaceId workspaceId) => null;

        public void Remove(CharacterWorkspaceId workspaceId)
        {
        }

        public void Clear()
        {
        }
    }

    private sealed class PostCommitFailingRecoveryPayloadStore : IWorkspaceRecoveryPayloadStore
    {
        private readonly bool _throwAfterCommit;

        public PostCommitFailingRecoveryPayloadStore(bool throwAfterCommit)
        {
            _throwAfterCommit = throwAfterCommit;
        }

        public int LocalCommitInvocations { get; private set; }

        public bool TryBeginCaptureIntent(
            CharacterWorkspaceId workspaceId,
            long sourceRevision,
            out IWorkspaceRecoveryCaptureIntent? captureIntent)
        {
            captureIntent = null;
            return false;
        }

        public bool SetProtected(
            CharacterWorkspaceId workspaceId,
            long expectedSourceRevision,
            bool protectedFromEviction)
            => false;

        public WorkspaceRecoveryCopyAvailability GetAvailability(
            CharacterWorkspaceId workspaceId,
            long expectedSourceRevision)
            => WorkspaceRecoveryCopyAvailability.Unavailable(
                expectedSourceRevision,
                "The malicious boundary fixture has no payload.");

        public bool TryAcquireLease(
            CharacterWorkspaceId workspaceId,
            long expectedSourceRevision,
            long expectedLocalGeneration,
            out WorkspaceRecoveryPayloadLease? lease)
        {
            lease = null;
            return false;
        }

        public bool MarkExported(
            CharacterWorkspaceId workspaceId,
            long expectedSourceRevision,
            long expectedLocalGeneration)
            => false;

        public bool CanCloseAfterExport(
            CharacterWorkspaceId workspaceId,
            long expectedSourceRevision,
            long expectedLocalGeneration)
            => true;

        public bool TryCommitExplicitClose(
            CharacterWorkspaceId workspaceId,
            long expectedSourceRevision,
            long expectedLocalGeneration,
            Action localCommit)
        {
            LocalCommitInvocations++;
            localCommit();
            if (_throwAfterCommit)
                throw new InvalidOperationException("Simulated recovery boundary failure after local commit.");

            return false;
        }

        public void Dispose()
        {
        }
    }

    private sealed class ThrowAfterClearWorkspaceOperationCoordinator :
        IWorkspaceOperationCoordinator,
        IDisposable
    {
        private readonly WorkspaceOperationCoordinator _inner = new();

        public bool ThrowOnNextClear { get; set; }

        public Task<WorkspaceOperationExecution<T>> RunActivationAsync<T>(
            CharacterWorkspaceId workspaceId,
            Func<CancellationToken, Task<T>> operation,
            CancellationToken ct)
            => _inner.RunActivationAsync(workspaceId, operation, ct);

        public Task<WorkspaceOperationExecution<T>> RunCurrentAsync<T>(
            CharacterWorkspaceId workspaceId,
            Func<CancellationToken, Task<T>> operation,
            CancellationToken ct)
            => _inner.RunCurrentAsync(workspaceId, operation, ct);

        public void SetActiveWorkspace(CharacterWorkspaceId? workspaceId)
        {
            _inner.SetActiveWorkspace(workspaceId);
            if (workspaceId is null && ThrowOnNextClear)
            {
                ThrowOnNextClear = false;
                throw new InvalidOperationException("Simulated activation observer failure after clear.");
            }
        }

        public void Invalidate(CharacterWorkspaceId workspaceId)
            => _inner.Invalidate(workspaceId);

        public bool IsCurrent(CharacterWorkspaceId workspaceId)
            => _inner.IsCurrent(workspaceId);

        public void Dispose() => _inner.Dispose();
    }

    private sealed class ThrowingWorkspaceShellStateFactory : IWorkspaceShellStateFactory
    {
        private readonly WorkspaceShellStateFactory _inner = new();

        public bool ThrowOnCreate { get; set; }

        public CharacterOverviewState CreateEmptyShellState(
            CharacterOverviewState currentState,
            WorkspaceSessionState session,
            string notice,
            string? lastCommandId = null)
        {
            if (ThrowOnCreate)
                throw new InvalidOperationException("Simulated postcommit shell projection failure.");

            return _inner.CreateEmptyShellState(currentState, session, notice, lastCommandId);
        }
    }

    // Presenter seam fixture only: the production executor/lease is tested against
    // InProcessChummerClient separately. This gate really excludes its test owner
    // writer, and it never spans an asynchronous fake-store continuation.
    internal class OwnerBoundFakeChummerClient : FakeChummerClient, IOwnerBoundWorkspaceProjectionClient,
        IOwnerBoundWorkspacePersistenceClient
    {
        private readonly object _ownerGate = new();
        private OwnerContextStamp _owner = new(new OwnerScope("owner-a"), Guid.NewGuid().ToString("N"), 0);
        public int OwnerCaptureCalls { get; private set; }
        public OwnerContextStamp? LastBoundReadOwner { get; private set; }
        public OwnerContextStamp? LastBoundReplaceOwner { get; private set; }
        public OwnerContextStamp? LastBoundSaveOwner { get; private set; }
        public Action? AfterBoundRead { get; set; }
        public Func<Task>? AfterBoundWorkspaceRead { get; set; }
        public Action? AfterBoundReplace { get; set; }
        public Func<Task>? AfterBoundReplacement { get; set; }
        public CommandResult<WorkspaceRevisionReceipt>? LastBoundResult { get; private set; }
        public Func<Task>? AfterBoundOverview { get; set; }
        public Func<Task>? AfterBoundSection { get; set; }
        public Action? BeforeOwnerCapture { get; set; }
        public WorkspaceDocument? LastBoundOverviewDocument { get; private set; }
        public int BoundOverviewCalls { get; private set; }
        public string BoundReplacementOutcome { get; set; } = "success";

        public void ClearBoundObservations()
        {
            LastBoundReadOwner = null;
            LastBoundReplaceOwner = null;
        }

        public OwnerContextStamp CaptureOwnerContext()
        {
            BeforeOwnerCapture?.Invoke();
            lock (_ownerGate) { OwnerCaptureCalls++; return _owner; }
        }

        public void TransitionAwayAndBack()
        {
            lock (_ownerGate) _owner = _owner with { Owner = new OwnerScope("owner-b"), TransitionRevision = checked(_owner.TransitionRevision + 1) };
            lock (_ownerGate) _owner = _owner with { Owner = new OwnerScope("owner-a"), TransitionRevision = checked(_owner.TransitionRevision + 1) };
        }

        public void TransitionToOwnerB()
        {
            lock (_ownerGate) _owner = _owner with { Owner = new OwnerScope("owner-b"), TransitionRevision = checked(_owner.TransitionRevision + 1) };
        }

        /// <summary>T114 repair (gen55 rework): switches authority to the TRUSTED
        /// authority-issued local single-user static so the gear attach routing legs
        /// exercise the genuine trusted-local route.</summary>
        public void TransitionToTrustedLocalSingleUserOwner()
        {
            lock (_ownerGate) _owner = _owner with { Owner = OwnerScope.LocalSingleUser, TransitionRevision = checked(_owner.TransitionRevision + 1) };
        }

        /// <summary>Gen55 item 1 denial vehicle: forges a structurally valid but
        /// UNTRUSTED local-single-user-valued scope (the reserved literal without the
        /// authority-issued trust flag) to prove the gear plane refuses it before any
        /// read or catalog query.</summary>
        public void TransitionToUntrustedLocalSingleUserOwner()
        {
            lock (_ownerGate) _owner = _owner with { Owner = new OwnerScope("local-single-user"), TransitionRevision = checked(_owner.TransitionRevision + 1) };
        }

        /// <summary>Gen55 item 1 denial vehicle: forges a reserved value in a spaced,
        /// mixed-case spelling (normalizes to the reserved literal but is not the
        /// trusted static) to prove normalization cannot bypass the trust gate.</summary>
        public void TransitionToSpacedMixedCaseLocalUserOwner()
        {
            lock (_ownerGate) _owner = _owner with { Owner = new OwnerScope(" LOCAL-Single-User "), TransitionRevision = checked(_owner.TransitionRevision + 1) };
        }


        public void TransitionToOwnerBack()
        {
            lock (_ownerGate) _owner = _owner with { Owner = new OwnerScope("owner-a"), TransitionRevision = checked(_owner.TransitionRevision + 1) };
        }

        public async Task<CommandResult<WorkspaceOverviewProjection>> GetWorkspaceOverviewAsync(
            OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
        {
            CommandResult<WorkspaceOverviewProjection> result;
            lock (_ownerGate)
            {
                RequireCurrentOwner(expectedOwner);
                BoundOverviewCalls++;
                WorkspaceDocumentSnapshot snapshot = Completed(base.GetWorkspaceAsync(id, ct)).Value!;
                LastBoundOverviewDocument = snapshot.Document;
                CharacterOverviewProjection overview = new(
                    Completed(base.GetProfileAsync(id, ct)), Completed(base.GetProgressAsync(id, ct)),
                    Completed(base.GetSkillsAsync(id, ct)), Completed(base.GetRulesAsync(id, ct)),
                    Completed(base.GetBuildAsync(id, ct)), Completed(base.GetMovementAsync(id, ct)),
                    Completed(base.GetAwakeningAsync(id, ct)));
                result = new(true, new WorkspaceOverviewProjection(snapshot, overview, Completed(base.ValidateAsync(id, ct))), null);
            }
            if (AfterBoundOverview is { } wait) await wait().ConfigureAwait(false);
            return result;
        }

        public async Task<JsonNode> GetSectionAsync(
            OwnerContextStamp expectedOwner, CharacterWorkspaceId id, string sectionId, CancellationToken ct)
        {
            JsonNode result;
            lock (_ownerGate)
            {
                RequireCurrentOwner(expectedOwner);
                result = Completed(base.GetSectionAsync(id, sectionId, ct));
            }
            if (AfterBoundSection is { } wait) await wait().ConfigureAwait(false);
            return result;
        }

        public Task<CharacterFileSummary> GetSummaryAsync(OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
        {
            lock (_ownerGate) { RequireCurrentOwner(expectedOwner); return Task.FromResult(Completed(base.GetSummaryAsync(id, ct))); }
        }

        public Task<CharacterValidationResult> ValidateAsync(OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
        {
            lock (_ownerGate) { RequireCurrentOwner(expectedOwner); return Task.FromResult(Completed(base.ValidateAsync(id, ct))); }
        }

        public Task<CommandResult<WorkspaceSaveReceipt>> SaveAsync(
            OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId,
            long expectedContentRevision, CancellationToken ct)
        {
            lock (_ownerGate)
            {
                RequireCurrentOwner(originalOwner);
                LastBoundSaveOwner = originalOwner;
                // Keep the same CAS, stored checkpoint and receipt as the existing
                // revisioned fake Save; do not synthesize presenter state.
                return Task.FromResult(Completed(base.SaveAsync(workspaceId, expectedContentRevision, ct)));
            }
        }

        public Task<CommandResult<WorkspaceMetadataResult>> UpdateMetadataAsync(
            OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId,
            long expectedContentRevision, UpdateWorkspaceMetadata command, CancellationToken ct)
            => Task.FromResult(new CommandResult<WorkspaceMetadataResult>(false, null,
                "Original-owner metadata persistence is unavailable in this fixture.", WorkspaceOperationOutcome.Unavailable));

        public Task<CommandResult<WorkspaceRevisionReceipt>> CloseWorkspaceAsync(
            OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId,
            long expectedContentRevision, CancellationToken ct)
            => Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
                "Original-owner close persistence is unavailable in this fixture.", WorkspaceOperationOutcome.Unavailable));

        private static T Completed<T>(Task<T> operation)
        {
            Assert.IsTrue(operation.IsCompleted, "The test owner lease cannot span an asynchronous projection.");
            return operation.GetAwaiter().GetResult();
        }

        public async Task<CommandResult<WorkspaceDocumentSnapshot>> GetWorkspaceAsync(
            OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
        {
            CommandResult<WorkspaceDocumentSnapshot> snapshot;
            lock (_ownerGate)
            {
                LastBoundReadOwner = expectedOwner;
                RequireCurrentOwner(expectedOwner);
                Task<CommandResult<WorkspaceDocumentSnapshot>> read = base.GetWorkspaceAsync(id, ct);
                Assert.IsTrue(read.IsCompleted, "This gated fixture does not support async store waits.");
                snapshot = read.GetAwaiter().GetResult();
            }
            if (AfterBoundWorkspaceRead is { } wait) await wait().ConfigureAwait(false);
            AfterBoundRead?.Invoke();
            return snapshot;
        }

        public async Task<CommandResult<WorkspaceRevisionReceipt>> ReplaceWorkspaceDocumentAsync(
            OwnerContextStamp expectedOwner, CharacterWorkspaceId id, long expectedContentRevision,
            WorkspaceDocument document, Action onDispatch, CancellationToken ct)
        {
            CommandResult<WorkspaceRevisionReceipt> result;
            lock (_ownerGate)
            {
                LastBoundReplaceOwner = expectedOwner;
                RequireCurrentOwner(expectedOwner);
                onDispatch();
                if (BoundReplacementOutcome == "core-failure") throw new InvalidOperationException("Synthetic dispatched Core failure.");
                Task<CommandResult<WorkspaceRevisionReceipt>> replace = base.ReplaceWorkspaceDocumentAsync(id, expectedContentRevision, document, ct);
                Assert.IsTrue(replace.IsCompleted, "This gated fixture does not support async store waits.");
                result = replace.GetAwaiter().GetResult();
                if (BoundReplacementOutcome == "post-commit-failure") throw new InvalidOperationException("Synthetic dispatched post-commit failure.");
                if (BoundReplacementOutcome == "post-commit-cancel") throw new OperationCanceledException("Synthetic cancellation after commit.");
                result = BoundReplacementOutcome switch
                {
                    "unknown-failure" => new(false, null, "Workspace revision changed."),
                    "unavailable" => new(false, null, "Response unavailable.", WorkspaceOperationOutcome.Unavailable),
                    "conflict-with-receipt" => new(false, result.Value, "Contradictory result.", WorkspaceOperationOutcome.Conflict),
                    "empty-success" => new(true, null, null, WorkspaceOperationOutcome.Success),
                    "wrong-workspace" => new(true, result.Value! with { Id = new CharacterWorkspaceId("different") }, null),
                    "wrong-revision" => new(true, result.Value! with { ContentRevision = expectedContentRevision + 2 }, null),
                    "contradictory-success" => result with { OperationOutcome = WorkspaceOperationOutcome.Conflict },
                    _ => result
                };
                LastBoundResult = result;
            }
            AfterBoundReplace?.Invoke();
            if (AfterBoundReplacement is { } wait) await wait().ConfigureAwait(false);
            return result;
        }

        private void RequireCurrentOwner(OwnerContextStamp expected)
        {
            if (!expected.IsValid || expected != _owner)
                throw new InvalidOperationException("Owner authority changed before test dispatch.");
        }
    }

    // R110 R3: real file ledger with a presenter/client seam, not native restart proof.
    private sealed class RecoveryFakeClient : OwnerBoundFakeChummerClient, ISr6CareerAttributeAdvancementClient
    {
        public int AdvanceCalls;
        public int LookupCalls;
        public int QuoteCalls;
        public bool RecoveryReady;
        public bool ReturnSuccess;
        public bool LoseResponse;
        public Action? BeforeAdvance;
        public Sr6CareerAttributeCommand? LastLookedUp;
        public OwnerContextStamp? LastLookupOwner;
        public Sr6CareerAttributeReceipt? StoredReceipt;
        public Func<Task>? BeforeQuoteReturn;

        public async Task<Sr6CareerAttributeAdvanceEditorSnapshot?> QuoteSr6CareerAttributeAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            QuoteCalls++;
            if (BeforeQuoteReturn is { } wait) await wait().ConfigureAwait(false);
            return null;
        }

        public Task<Sr6CareerAttributeAdvanceDispatchResult?> AdvanceSr6CareerAttributeAsync(
            OwnerContextStamp owner, Sr6CareerAttributeCommand command, CharacterWorkspaceId workspaceId, CancellationToken ct)
        {
            AdvanceCalls++;
            BeforeAdvance?.Invoke();
            StoredReceipt = Sr6RecoveryTestData.Receipt(command);
            if (LoseResponse) throw new IOException("commit response lost");
            return Task.FromResult<Sr6CareerAttributeAdvanceDispatchResult?>(new(
                ReturnSuccess ? Sr6CareerAttributeOutcome.Applied : Sr6CareerAttributeOutcome.Unavailable,
                ReturnSuccess ? StoredReceipt : null, command, ReturnSuccess, null));
        }

        public Task<Sr6CareerAttributeReceipt?> LookupSr6CareerAttributeAsync(
            OwnerContextStamp owner, Sr6CareerAttributeCommand command, CancellationToken ct)
        {
            LookupCalls++;
            LastLookupOwner = owner;
            LastLookedUp = command;
            Assert.AreEqual(CaptureOwnerContext(), owner, "Lookup must use currently issued authority.");
            Assert.AreEqual(command.Quote.OwnerId, owner.Owner.NormalizedValue);
            return Task.FromResult(RecoveryReady ? StoredReceipt : null);
        }
    }

    private static void SeedSr6RecoveryWorkspace(RecoveryFakeClient client, string id = "ws-sr6-recovery", long revision = 42)
        => client.SeedWorkspace(id, "SR6 runner", "SR6", rulesetId: RulesetDefaults.Sr6,
            contentRevision: revision, savedRevision: revision);

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Sr6_prepare_discards_late_read_or_quote_after_workspace_or_owner_return(bool delayQuote, bool changeOwner)
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        SeedSr6RecoveryWorkspace(client, "ws-sr6-b");
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var workspace = new CharacterWorkspaceId("ws-sr6-recovery");
        await presenter.LoadAsync(workspace, CancellationToken.None);
        var quoteStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseQuote = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (delayQuote)
        {
            client.BeforeQuoteReturn = async () =>
            {
                quoteStarted.TrySetResult(true);
                await releaseQuote.Task;
            };
        }
        else client.BlockNextWorkspaceRead(workspace.Value);

        Task<Sr6CareerAttributeAdvanceEditorSnapshot?> preparation = presenter.PrepareSr6CareerAttributeAdvanceAsync(CancellationToken.None);
        try
        {
            await (delayQuote ? quoteStarted.Task : client.WorkspaceReadStarted.Task).WaitAsync(TimeSpan.FromSeconds(2));
            if (changeOwner)
            {
                client.TransitionToOwnerB();
                await presenter.LoadAsync(workspace, CancellationToken.None);
                client.TransitionAwayAndBack();
            }
            else await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6-b"), CancellationToken.None);
            await presenter.LoadAsync(workspace, CancellationToken.None);
            CharacterOverviewState returnedState = presenter.State;
            releaseQuote.TrySetResult(true);
            client.ReleaseWorkspaceRead.TrySetResult(true);

            Assert.IsNull(await preparation.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.AreSame(returnedState, presenter.State, "A late result must not publish even after returning to the original runner/account.");
            Assert.AreEqual(delayQuote ? 1 : 0, client.QuoteCalls);
        }
        finally
        {
            releaseQuote.TrySetResult(true);
            client.ReleaseWorkspaceRead.TrySetResult(true);
        }
    }

    [TestMethod]
    public async Task Presenter_restart_recovers_original_command_with_fresh_owner_without_quote_or_advance()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient { LoseResponse = true };
        SeedSr6RecoveryWorkspace(client);
        var command = Sr6RecoveryTestData.Command();
        string originalCommandDigest = Sr6CareerAttributeIntegrity.Digest(command);
        OwnerContextStamp originalOwner;
        using (var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore()))
        {
            await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
            originalOwner = presenter.State.DisplayOwnerContext!.Value;
            client.BeforeAdvance = () =>
            {
                Assert.IsTrue(directory.OpenStore().TryRead(originalOwner.Owner, command.Quote.WorkspaceId, out var saved));
                Assert.AreEqual(originalCommandDigest, saved!.CommandDigest, "Intent must survive before dispatch.");
                ((string[])command.Quote.SourceAnchorIds)[0] = "a later caller edit";
            };
            Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(originalOwner, command, CancellationToken.None));
            Assert.AreEqual(1, client.AdvanceCalls);
        }
        // New presenter, store and authority instance. Core's durable receipt is
        // simulated independently, and the runner has since advanced again.
        var restartedClient = new RecoveryFakeClient { StoredReceipt = client.StoredReceipt, RecoveryReady = true };
        SeedSr6RecoveryWorkspace(restartedClient, revision: 57);
        using var reopened = CreateTrustedPresenter(restartedClient, sr6RecoveryStore: directory.OpenStore());
        await reopened.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        Assert.AreEqual(1, restartedClient.LookupCalls);
        Assert.AreEqual(0, restartedClient.QuoteCalls);
        Assert.AreEqual(0, restartedClient.AdvanceCalls);
        Assert.AreEqual(originalCommandDigest, Sr6CareerAttributeIntegrity.Digest(restartedClient.LastLookedUp));
        Assert.AreEqual(42L, restartedClient.LastLookedUp!.Quote.WorkspaceRevision);
        Assert.AreEqual(originalOwner.Owner, restartedClient.LastLookupOwner!.Value.Owner);
        Assert.AreNotEqual(originalOwner, restartedClient.LastLookupOwner.Value);
        Assert.IsNull(reopened.PendingSr6Recovery);
        string ledger = File.ReadAllText(Directory.GetFiles(directory.Path, "*.json").Single());
        Assert.IsFalse(ledger.Contains(originalOwner.AuthorityInstanceId, StringComparison.Ordinal));
        Assert.IsFalse(ledger.Contains("transitionRevision", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Success_on_workspace_B_preserves_workspace_A_and_later_commands_cannot_replace_it()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        SeedSr6RecoveryWorkspace(client, "ws-sr6-b");
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var original = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(original.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, original, CancellationToken.None);
        var pending = presenter.PendingSr6Recovery!;
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6-b"), CancellationToken.None);
        client.ReturnSuccess = true;
        Assert.IsNotNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, Sr6RecoveryTestData.Command("ws-sr6-b"), CancellationToken.None));
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var held));
        Assert.AreEqual(pending.EntryId, held!.EntryId);
        SeedSr6RecoveryWorkspace(client, revision: 55);
        await presenter.LoadAsync(original.Quote.WorkspaceId, CancellationToken.None);
        Assert.IsNull(await presenter.PrepareSr6CareerAttributeAdvanceAsync(CancellationToken.None));
        Assert.AreEqual(0, client.QuoteCalls, "Unresolved command must be probed before any quote.");
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, Sr6RecoveryTestData.Command(revision: 55), CancellationToken.None));
        Assert.AreEqual(2, client.AdvanceCalls);
        Assert.AreEqual(pending.CommandDigest, presenter.PendingSr6Recovery!.CommandDigest);
    }

    [TestMethod]
    public async Task Account_transition_cannot_recover_another_owner_and_returning_owner_gets_fresh_authorization()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var command = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        var originalOwner = presenter.State.DisplayOwnerContext!.Value;
        await presenter.ApplySr6CareerAttributeAdvanceAsync(originalOwner, command, CancellationToken.None);
        client.RecoveryReady = true;
        client.TransitionToOwnerB();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        Assert.IsNull(presenter.PendingSr6Recovery);
        Assert.IsNull(await presenter.RecoverPendingSr6AdvancementAsync(originalOwner, CancellationToken.None));
        Assert.AreEqual(0, client.LookupCalls);
        client.TransitionAwayAndBack();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        Assert.AreEqual(1, client.LookupCalls);
        Assert.AreEqual(originalOwner.Owner, client.LastLookupOwner!.Value.Owner);
        Assert.AreNotEqual(originalOwner, client.LastLookupOwner.Value);
        Assert.IsNull(presenter.PendingSr6Recovery);
    }

    [TestMethod]
    public async Task Failed_durable_write_or_corrupt_ledger_prevents_advance()
    {
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        var command = Sr6RecoveryTestData.Command();
        using (var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: new WriteFailingSr6RecoveryStore()))
        {
            await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
            Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(presenter.State.DisplayOwnerContext!.Value, command, CancellationToken.None));
            Assert.AreEqual(0, client.AdvanceCalls);
        }
        using var directory = new Sr6RecoveryTestDirectory();
        Assert.IsTrue(directory.OpenStore().TryAdd(Sr6RecoveryTestData.Pending()));
        File.WriteAllText(Directory.GetFiles(directory.Path, "*.json").Single(), "null");
        using var corrupt = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        await corrupt.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        Assert.IsNull(await corrupt.ApplySr6CareerAttributeAdvanceAsync(corrupt.State.DisplayOwnerContext!.Value, command, CancellationToken.None));
        Assert.AreEqual(0, client.AdvanceCalls);
        Assert.AreEqual(0, client.LookupCalls);
    }

    [TestMethod]
    public async Task Unrelated_receipt_does_not_resolve_or_requote_the_held_operation()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var command = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, command, CancellationToken.None);
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(Sr6RecoveryTestData.Command());
        client.RecoveryReady = true;
        Assert.IsNull(await presenter.PrepareSr6CareerAttributeAdvanceAsync(CancellationToken.None));
        Assert.IsNotNull(presenter.PendingSr6Recovery);
        Assert.AreEqual(0, client.QuoteCalls);
        Assert.AreEqual(1, client.AdvanceCalls);
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(command);
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(owner, CancellationToken.None));
        Assert.IsNull(presenter.PendingSr6Recovery);
    }

    // ---------------------------------------------------------------------
    // Gen22 (T678): exact-operation recovery binding. The retained pre-Apply
    // command is verified against the pending record BEFORE any Lookup or
    // clear, so a switched workspace or a replaced intent can never cause
    // another operation's record to be looked up or cleared.
    // ---------------------------------------------------------------------

    [TestMethod]
    public async Task Exact_recovery_reconciles_retained_A_after_switch_to_B_and_never_touches_B_intent()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        SeedSr6RecoveryWorkspace(client, "ws-sr6-b");
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var original = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(original.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, original, CancellationToken.None));
        Assert.AreEqual(1, client.AdvanceCalls);
        client.LoseResponse = false;
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-sr6-b"), CancellationToken.None);
        var lostB = Sr6RecoveryTestData.Command("ws-sr6-b");
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, lostB, CancellationToken.None));
        Assert.AreEqual(2, client.AdvanceCalls);
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var heldA));
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, new CharacterWorkspaceId("ws-sr6-b"), out var heldB));
        // Reconcile the RETAINED A identity while the presenter displays B.
        client.LoseResponse = false;
        client.RecoveryReady = true;
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(original);
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, original.Quote.WorkspaceId, original, CancellationToken.None));
        Assert.AreEqual(1, client.LookupCalls);
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(original), Sr6CareerAttributeIntegrity.Digest(client.LastLookedUp!));
        Assert.IsNull(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var clearedA) ? clearedA : null);
        // B's unrelated record is untouched and still resolves on its own exact entry.
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, new CharacterWorkspaceId("ws-sr6-b"), out var stillB));
        Assert.AreEqual(heldB!.EntryId, stillB!.EntryId);
        Assert.AreEqual(heldB.CommandDigest, stillB.CommandDigest);
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(lostB);
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, new CharacterWorkspaceId("ws-sr6-b"), lostB, CancellationToken.None));
        Assert.AreEqual(2, client.LookupCalls);
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(lostB), Sr6CareerAttributeIntegrity.Digest(client.LastLookedUp!));
        Assert.IsNull(directory.OpenStore().TryRead(owner.Owner, new CharacterWorkspaceId("ws-sr6-b"), out var clearedB) ? clearedB : null);
        Assert.AreEqual(2, client.AdvanceCalls, "Recovery must never dispatch a new advance.");
    }

    [TestMethod]
    public async Task Exact_recovery_refuses_replaced_intent_in_A_and_leaves_the_replacement_untouched()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var original = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(original.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, original, CancellationToken.None));
        Assert.AreEqual(1, client.AdvanceCalls);
        client.LoseResponse = false;
        client.RecoveryReady = true;
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(original);
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, original.Quote.WorkspaceId, original, CancellationToken.None));
        // The replacement intent: a second apply in A, its response lost too.
        client.RecoveryReady = false;
        client.StoredReceipt = null;
        client.LoseResponse = true;
        await presenter.LoadAsync(original.Quote.WorkspaceId, CancellationToken.None);
        var replacement = Sr6RecoveryTestData.Command();
        Assert.AreNotEqual(original.OperationId, replacement.OperationId, "A fresh intent must carry a fresh operation.");
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, replacement, CancellationToken.None));
        Assert.AreEqual(2, client.AdvanceCalls);
        client.LoseResponse = false;
        client.RecoveryReady = true;
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(original);
        // Reconcile the RETAINED original while the REPLACEMENT holds the slot.
        Assert.IsNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, original.Quote.WorkspaceId, original, CancellationToken.None));
        Assert.AreEqual(1, client.LookupCalls, "The original must never reach Lookup after a replacement took the slot.");
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var stillHeld));
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(replacement), stillHeld!.CommandDigest);
        // The replacement itself still resolves on its own exact entry.
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(replacement);
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, original.Quote.WorkspaceId, replacement, CancellationToken.None));
        Assert.AreEqual(2, client.LookupCalls);
        Assert.IsNull(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var cleared) ? cleared : null);
        Assert.AreEqual(2, client.AdvanceCalls, "Recovery must never dispatch a new advance.");
    }

    [TestMethod]
    public async Task Exact_recovery_refuses_owner_transition_and_uses_fresh_authorization_on_success()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var command = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        var originalOwner = presenter.State.DisplayOwnerContext!.Value;
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(originalOwner, command, CancellationToken.None));
        client.LoseResponse = false;
        client.RecoveryReady = true;
        // StoredReceipt stays null: the open-probe during LoadAsync must not
        // resolve or clear the intent before the exact-entry call runs.
        client.StoredReceipt = null;
        client.TransitionToOwnerB();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        Assert.IsNull(await presenter.RecoverPendingSr6AdvancementAsync(
            originalOwner, command.Quote.WorkspaceId, command, CancellationToken.None));
        Assert.AreEqual(0, client.LookupCalls);
        Assert.IsTrue(directory.OpenStore().TryRead(originalOwner.Owner, command.Quote.WorkspaceId, out var stillHeld));
        Assert.IsNotNull(stillHeld);
        client.TransitionAwayAndBack();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(command);
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(
            originalOwner, command.Quote.WorkspaceId, command, CancellationToken.None));
        // LookupCalls == 2: one from the reopen probe (absent then), one from
        // this exact-entry call. Both must have carried the retained command.
        Assert.AreEqual(2, client.LookupCalls);
        Assert.AreEqual(originalOwner.Owner, client.LastLookupOwner!.Value.Owner);
        Assert.AreNotEqual(originalOwner, client.LastLookupOwner.Value, "The retained stamp's old authority must never be reused.");
        Assert.IsNull(directory.OpenStore().TryRead(originalOwner.Owner, command.Quote.WorkspaceId, out var cleared) ? cleared : null);
    }

    [TestMethod]
    public async Task Exact_recovery_refuses_same_operation_id_with_different_command()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var original = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(original.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, original, CancellationToken.None));
        client.LoseResponse = false;
        client.RecoveryReady = true;
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(original);
        // A forged command carrying the SAME operation id but a different
        // quote must be refused on the full-command digest alone.
        var forgedQuote = original.Quote with { WorkspaceRevision = 43 };
        forgedQuote = forgedQuote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(forgedQuote) };
        var forged = original with { Quote = forgedQuote };
        Assert.AreNotEqual(Sr6CareerAttributeIntegrity.Digest(original), Sr6CareerAttributeIntegrity.Digest(forged));
        Assert.IsNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, original.Quote.WorkspaceId, forged, CancellationToken.None));
        Assert.AreEqual(0, client.LookupCalls);
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var stillHeld));
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(original), stillHeld!.CommandDigest);
        // The exact command still resolves afterwards.
        Assert.IsNotNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, original.Quote.WorkspaceId, original, CancellationToken.None));
        Assert.AreEqual(1, client.LookupCalls);
        Assert.IsNull(directory.OpenStore().TryRead(owner.Owner, original.Quote.WorkspaceId, out var cleared) ? cleared : null);
    }

    [TestMethod]
    public async Task Exact_recovery_sends_retained_command_to_lookup_and_clears_only_on_exact_receipt()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var command = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, command, CancellationToken.None));
        Assert.AreEqual(1, client.AdvanceCalls);
        client.LoseResponse = false;
        client.RecoveryReady = true;
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(command);
        var receipt = await presenter.RecoverPendingSr6AdvancementAsync(
            owner, command.Quote.WorkspaceId, command, CancellationToken.None);
        Assert.IsNotNull(receipt);
        Assert.AreEqual(command.OperationId, receipt!.Command.OperationId);
        Assert.AreEqual(1, client.LookupCalls);
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(command), Sr6CareerAttributeIntegrity.Digest(client.LastLookedUp!));
        Assert.AreEqual(1, client.AdvanceCalls, "Recovery must never dispatch a new advance.");
        Assert.IsNull(directory.OpenStore().TryRead(owner.Owner, command.Quote.WorkspaceId, out var cleared) ? cleared : null);
        Assert.IsNull(presenter.PendingSr6Recovery);
    }

    [TestMethod]
    public async Task Exact_recovery_keeps_intent_when_lookup_is_absent_or_uncertain()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new RecoveryFakeClient();
        SeedSr6RecoveryWorkspace(client);
        using var presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        var command = Sr6RecoveryTestData.Command();
        await presenter.LoadAsync(command.Quote.WorkspaceId, CancellationToken.None);
        var owner = presenter.State.DisplayOwnerContext!.Value;
        client.LoseResponse = true;
        Assert.IsNull(await presenter.ApplySr6CareerAttributeAdvanceAsync(owner, command, CancellationToken.None));
        client.LoseResponse = false;
        // Absent: the server does not know the operation yet.
        client.RecoveryReady = true;
        client.StoredReceipt = null;
        Assert.IsNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, command.Quote.WorkspaceId, command, CancellationToken.None));
        Assert.AreEqual(1, client.LookupCalls);
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, command.Quote.WorkspaceId, out var stillHeld));
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(command), stillHeld!.CommandDigest);
        // Uncertain: an unrelated receipt must not resolve or clear the intent.
        client.StoredReceipt = Sr6RecoveryTestData.Receipt(Sr6RecoveryTestData.Command(revision: 99));
        Assert.IsNull(await presenter.RecoverPendingSr6AdvancementAsync(
            owner, command.Quote.WorkspaceId, command, CancellationToken.None));
        Assert.AreEqual(2, client.LookupCalls);
        Assert.IsTrue(directory.OpenStore().TryRead(owner.Owner, command.Quote.WorkspaceId, out var stillHeld2));
        Assert.AreEqual(Sr6CareerAttributeIntegrity.Digest(command), stillHeld2!.CommandDigest);
        Assert.AreEqual(1, client.AdvanceCalls, "Recovery must never dispatch a new advance.");
    }

    private sealed class WriteFailingSr6RecoveryStore : ISr6CareerAttributeRecoveryStore
    {
        public bool TryRead(OwnerScope owner, CharacterWorkspaceId id, out Sr6CareerAttributePendingRecovery? pending)
        {
            pending = null;
            return true;
        }
        public bool TryAdd(Sr6CareerAttributePendingRecovery pending) => false;
        public bool TryClear(Sr6CareerAttributePendingRecovery pending) => false;
    }

    /// <summary>
    /// SR6-advance probe with dispatch observation, for the staleness-guard
    /// tests: the quote-borne stamp must be rejected before any dispatch
    /// when the displayed authority moved on (owner A-B-A bumps the
    /// transition revision even though the scope name returns).
    /// </summary>
    private sealed class StalenessProbeClient : OwnerBoundFakeChummerClient, ISr6CareerAttributeAdvancementClient
    {
        public Sr6CareerAttributeOutcome Outcome { get; set; } = Sr6CareerAttributeOutcome.Unavailable;
        public int AdvanceCalls { get; private set; }
        public OwnerContextStamp? LastAdvanceOwner { get; private set; }

        public Task<Sr6CareerAttributeAdvanceDispatchResult?> AdvanceSr6CareerAttributeAsync(
            OwnerContextStamp owner,
            Sr6CareerAttributeCommand command,
            CharacterWorkspaceId workspaceId,
            CancellationToken ct)
        {
            AdvanceCalls++;
            LastAdvanceOwner = owner;
            return Task.FromResult<Sr6CareerAttributeAdvanceDispatchResult?>(new Sr6CareerAttributeAdvanceDispatchResult(
                Outcome, Receipt: null, Command: command, CommitResolved: false, Error: "probe"));
        }
    }

    [TestMethod]
    public async Task Presenter_sr6_apply_rejects_quote_stamp_after_owner_ABA_before_any_dispatch()
    {
        using var directory = new Sr6RecoveryTestDirectory();
        var client = new StalenessProbeClient();
        SeedOwnerBoundWorkspace(client);
        using CharacterOverviewPresenter presenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        OwnerContextStamp displayed = presenter.State.DisplayOwnerContext
            ?? throw new AssertFailedException("the owner-bound load must issue a displayed owner stamp");

        // Positive control: the displayed authority admits the dispatch.
        var command = Sr6RecoveryTestData.Command("ws-owner-bound", presenter.State.ContentRevision, displayed.Owner.NormalizedValue);
        Sr6CareerAttributeReceipt? admitted = await presenter.ApplySr6CareerAttributeAdvanceAsync(
            displayed, command, CancellationToken.None);
        Assert.IsNull(admitted, "the probe surface stays unavailable, but the dispatch must have been attempted");
        Assert.AreEqual(1, client.AdvanceCalls, "the current displayed authority reaches the surface");
        Assert.IsNotNull(presenter.PendingSr6Recovery, "the unavailable outcome is held for recovery");

        // Owner A->B->A: Core's stamp contract advances the transition
        // revision on every owner transition, including a switch away and
        // back, so a quote-borne stamp captured before the round trip is
        // stale even though the scope name returned to A. A fresh presenter
        // isolates the stamp guard from the control leg's held recovery.
        OwnerContextStamp reborn = displayed with { TransitionRevision = checked(displayed.TransitionRevision + 2) };
        using CharacterOverviewPresenter stalePresenter = CreateTrustedPresenter(client, sr6RecoveryStore: directory.OpenStore());
        await stalePresenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
        Sr6CareerAttributeReceipt? stale = await stalePresenter.ApplySr6CareerAttributeAdvanceAsync(
            reborn, command, CancellationToken.None);

        Assert.IsNull(stale, "a stale quote-borne stamp must never commit");
        Assert.AreEqual(1, client.AdvanceCalls, "the stale stamp must be rejected before dispatch");
        StringAssert.Contains(stalePresenter.State.Error ?? "", "owner authority changed");
    }


    internal class FakeChummerClient : IChummerClient
    {

        /// <summary>T118: optional print-HTML override; null keeps the default shape.</summary>
        public string? PrintHtmlSeed;
        private string _name = "Troy Simmons";
        private string _alias = "BLUE";

        public void SetOwnerBoundaryProfile(string name, string alias)
        {
            _name = name;
            _alias = alias;
        }
        private readonly Dictionary<string, WorkspaceListItem> _workspaces = new(StringComparer.Ordinal);
        private readonly Dictionary<string, WorkspaceDocument> _documents = new(StringComparer.Ordinal);
        private readonly Dictionary<(string ProfileId, string RulesetId), RuntimeInspectorProjection> _runtimeInspectors = new();
        private int _clock;
        private ShellPreferences _preferences = new(RulesetDefaults.Sr5);
        private ShellSessionState _session = ShellSessionState.Default;
        private MasterIndexResponse _masterIndex = new(0, DateTimeOffset.UtcNow, [], "missing", 0, []);
        private TranslatorLanguagesResponse _translatorLanguages = new(0, []);
        private int _blockNextWorkspaceRead;
        public bool DisableActiveRuntime { get; set; }
        public bool ThrowOnCloseWorkspace { get; set; }
        public bool ReturnNullDeleteReceipt { get; set; }
        public Action? DeleteReceiptCommitted { get; set; }
        public string? ThrowGetWorkspaceId { get; set; }
        public string? ThrowProfileWorkspaceId { get; set; }
        public bool ForceSaveConflict { get; set; }
        public bool BlockRevisionedSave { get; set; }
        public bool FailDownload { get; set; }
        public bool CancelDownload { get; set; }
        public bool FailExport { get; set; }
        public bool CancelExport { get; set; }
        public bool BlockRevisionedMetadata { get; set; }
        public bool BlockRevisionedReplace { get; set; }
        public bool BlockRevisionedReplaceBeforeRead { get; set; }
        public bool ValidationIsValid { get; set; } = true;
        public string? BlockValidationWorkspaceId { get; set; }
        public string? BlockProfileWorkspaceId { get; set; }
        public TaskCompletionSource<bool> ProfileLoadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseProfileLoad { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> RevisionedSaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseRevisionedSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ValidationStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseValidation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> WorkspaceReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseWorkspaceRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> RevisionedMetadataStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseRevisionedMetadata { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> RevisionedReplaceStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseRevisionedReplace { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> RevisionedReplaceBeforeReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseRevisionedReplaceBeforeRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DownloadCalls { get; private set; }
        public int GetCommandsCalls { get; private set; }
        public int GetNavigationTabsCalls { get; private set; }
        public int ListWorkspacesCalls { get; private set; }
        public int GetProfileCalls { get; private set; }
        public int GetWorkspaceCalls { get; private set; }
        public int ExportCalls { get; private set; }
        public int PrintCalls { get; private set; }
        public int CloseWorkspaceCalls { get; private set; }
        public int RevisionedSaveCalls { get; private set; }
        public int ReplaceWorkspaceCalls { get; private set; }
        public CharacterWorkspaceId? LastReplaceWorkspaceId { get; private set; }
        public long? LastReplaceExpectedContentRevision { get; private set; }
        public WorkspaceDocument? LastReplacedDocument { get; private set; }
        public UpdateWorkspaceMetadata? LastUpdateMetadata { get; private set; }
        public WorkspaceImportDocument? LastImportedDocument { get; private set; }
        public static IReadOnlyList<AppCommandDefinition> Commands { get; } = CreateCommands(RulesetDefaults.Sr5);
        public static IReadOnlyList<NavigationTabDefinition> Tabs { get; } = CreateTabs(RulesetDefaults.Sr5);

        public FakeChummerClient()
        {
            SeedRuntimeInspector("official.sr5.core", RulesetDefaults.Sr5);
            SeedRuntimeInspector("official.sr6.core", RulesetDefaults.Sr6);
        }

        public void BlockNextWorkspaceRead(string workspaceId)
        {
            BlockWorkspaceReadId = workspaceId;
            Volatile.Write(ref _blockNextWorkspaceRead, 1);
        }

        private string? BlockWorkspaceReadId { get; set; }

        public Task<ShellPreferences> GetShellPreferencesAsync(CancellationToken ct)
        {
            return Task.FromResult(_preferences);
        }

        public Task SaveShellPreferencesAsync(ShellPreferences preferences, CancellationToken ct)
        {
            _preferences = new ShellPreferences(
                PreferredRulesetId: RulesetDefaults.NormalizeOptional(preferences.PreferredRulesetId) ?? string.Empty);
            return Task.CompletedTask;
        }

        public Task<ShellSessionState> GetShellSessionAsync(CancellationToken ct)
        {
            return Task.FromResult(_session);
        }

        public Task SaveShellSessionAsync(ShellSessionState session, CancellationToken ct)
        {
            _session = new ShellSessionState(
                ActiveWorkspaceId: NormalizeWorkspaceId(session.ActiveWorkspaceId),
                ActiveTabId: NormalizeTabId(session.ActiveTabId),
                ActiveTabsByWorkspace: NormalizeWorkspaceTabMap(session.ActiveTabsByWorkspace));
            return Task.CompletedTask;
        }

        public async Task<ShellBootstrapSnapshot> GetShellBootstrapAsync(string? rulesetId, CancellationToken ct)
        {
            IReadOnlyList<WorkspaceListItem> workspaces = await ListWorkspacesAsync(ct);
            CharacterWorkspaceId? activeWorkspaceId = ResolveActiveWorkspaceId(workspaces, _session.ActiveWorkspaceId);
            string preferredRulesetId = RulesetDefaults.NormalizeOptional(_preferences.PreferredRulesetId) ?? string.Empty;
            string activeRulesetId = activeWorkspaceId is null
                ? preferredRulesetId
                : RulesetDefaults.NormalizeOptional(
                    workspaces.First(workspace => string.Equals(workspace.Id.Value, activeWorkspaceId.Value.Value, StringComparison.Ordinal)).RulesetId) ?? string.Empty;
            string effectiveRulesetId = string.IsNullOrWhiteSpace(rulesetId)
                ? activeRulesetId
                : RulesetDefaults.NormalizeRequired(rulesetId);
            IReadOnlyList<AppCommandDefinition> commands = await GetCommandsAsync(effectiveRulesetId, ct);
            IReadOnlyList<NavigationTabDefinition> tabs = await GetNavigationTabsAsync(effectiveRulesetId, ct);
            return new ShellBootstrapSnapshot(
                RulesetId: effectiveRulesetId,
                Commands: commands,
                NavigationTabs: tabs,
                Workspaces: workspaces,
                PreferredRulesetId: preferredRulesetId,
                ActiveRulesetId: activeRulesetId,
                ActiveWorkspaceId: activeWorkspaceId,
                ActiveTabId: NormalizeTabId(_session.ActiveTabId),
                ActiveTabsByWorkspace: NormalizeWorkspaceTabMap(_session.ActiveTabsByWorkspace),
                ActiveRuntime: DisableActiveRuntime ? null : CreateActiveRuntime(effectiveRulesetId));
        }

        public Task<RuntimeInspectorProjection?> GetRuntimeInspectorProfileAsync(string profileId, string? rulesetId, CancellationToken ct)
        {
            string normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId)
                ?? RulesetDefaults.NormalizeRequired(_preferences.PreferredRulesetId);
            _runtimeInspectors.TryGetValue((profileId, normalizedRulesetId), out RuntimeInspectorProjection? projection);
            return Task.FromResult(projection);
        }

        public Task<MasterIndexResponse> GetMasterIndexAsync(CancellationToken ct)
        {
            return Task.FromResult(_masterIndex);
        }

        public Task<TranslatorLanguagesResponse> GetTranslatorLanguagesAsync(CancellationToken ct)
        {
            return Task.FromResult(_translatorLanguages);
        }

        public Task<IReadOnlyList<DesktopBuildPathSuggestion>> GetBuildPathSuggestionsAsync(string? rulesetId, CancellationToken ct)
        {
            string normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId) ?? RulesetDefaults.Sr5;
            IReadOnlyList<DesktopBuildPathSuggestion> suggestions =
            [
                new DesktopBuildPathSuggestion(
                    BuildKitId: string.Equals(normalizedRulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal) ? "edge-runner-starter" : "street-sam-starter",
                    Title: string.Equals(normalizedRulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal) ? "Edge Runner Starter" : "Street Sam Starter",
                    Targets: [normalizedRulesetId],
                    TrustTier: ArtifactTrustTiers.Curated,
                    Visibility: ArtifactVisibilityModes.Public)
            ];
            return Task.FromResult(suggestions);
        }

        public Task<DesktopBuildPathPreview?> GetBuildPathPreviewAsync(string buildKitId, CharacterWorkspaceId workspaceId, string? rulesetId, CancellationToken ct)
        {
            DesktopBuildPathPreview preview = new(
                State: "ready",
                RuntimeFingerprint: "sha256:core",
                ChangeSummaries:
                [
                    "Validate a compatible runtime before you apply this BuildKit: runtime sha256:core with no extra rule packs."
                ],
                DiagnosticMessages:
                [
                    "This BuildKit is ready to flow through the workbench and into a compatible runtime receipt."
                ],
                RequiresConfirmation: true);
            return Task.FromResult<DesktopBuildPathPreview?>(preview);
        }

        public void SeedWorkspace(
            string workspaceId,
            string name,
            string alias,
            DateTimeOffset? lastUpdatedUtc = null,
            string? rulesetId = null,
            long? contentRevision = null,
            long? savedRevision = null)
        {
            string resolvedRulesetId = _workspaces.TryGetValue(workspaceId, out WorkspaceListItem? existingWorkspace)
                ? RulesetDefaults.NormalizeOptional(rulesetId ?? existingWorkspace.RulesetId) ?? string.Empty
                : RulesetDefaults.NormalizeOptional(rulesetId) ?? string.Empty;
            CharacterFileSummary summary = new(
                Name: name,
                Alias: alias,
                Metatype: "Human",
                BuildMethod: "Priority",
                CreatedVersion: "1.0",
                AppVersion: "1.0",
                Karma: 0m,
                Nuyen: 0m,
                Created: true);
            DateTimeOffset timestamp = lastUpdatedUtc ?? DateTimeOffset.UtcNow.AddMinutes(++_clock);
            long resolvedContentRevision = contentRevision ?? existingWorkspace?.ContentRevision ?? 1;
            long resolvedSavedRevision = savedRevision ?? existingWorkspace?.SavedRevision ?? resolvedContentRevision;
            _workspaces[workspaceId] = new WorkspaceListItem(
                new CharacterWorkspaceId(workspaceId),
                summary,
                timestamp,
                resolvedRulesetId,
                HasSavedWorkspace: resolvedSavedRevision > 0,
                ContentRevision: resolvedContentRevision,
                SavedRevision: resolvedSavedRevision);
            if (!_documents.ContainsKey(workspaceId))
            {
                _documents[workspaceId] = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
                    $"<character><name>{name}</name><alias>{alias}</alias></character>",
                    string.IsNullOrWhiteSpace(resolvedRulesetId) ? RulesetDefaults.Sr5 : resolvedRulesetId));
            }
        }

        public void SeedToolCatalog(
            MasterIndexResponse masterIndex,
            TranslatorLanguagesResponse? translatorLanguages = null)
        {
            _masterIndex = masterIndex;
            _translatorLanguages = translatorLanguages ?? new TranslatorLanguagesResponse(0, []);
        }

        public bool ContainsWorkspace(string workspaceId) => _workspaces.ContainsKey(workspaceId);

        public WorkspaceListItem GetWorkspaceItem(string workspaceId) => _workspaces[workspaceId];

        public WorkspaceDocument GetDocument(string workspaceId) => _documents[workspaceId];

        public void SeedDocument(string workspaceId, string xml, string rulesetId = RulesetDefaults.Sr5)
        {
            if (!_workspaces.ContainsKey(workspaceId))
            {
                SeedWorkspace(workspaceId, "Seeded", "SEED", rulesetId: rulesetId);
            }

            _documents[workspaceId] = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
                xml,
                rulesetId,
                WorkspaceDocumentFormat.NativeXml));
        }

        public void SeedDocument(string workspaceId, WorkspaceDocument document)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (!_workspaces.ContainsKey(workspaceId))
            {
                SeedWorkspace(workspaceId, "Seeded", "SEED", rulesetId: document.RulesetId);
            }

            _documents[workspaceId] = document;
        }

        public Task<WorkspaceImportResult> ImportAsync(WorkspaceImportDocument document, CancellationToken ct)
        {
            LastImportedDocument = document;
            SeedWorkspace("ws-1", "Imported", _alias, contentRevision: 1, savedRevision: 0);
            _documents["ws-1"] = CanonicalizeRecoveryTestDocument(new WorkspaceDocument(
                document.Content,
                RulesetDefaults.NormalizeOptional(document.RulesetId) ?? RulesetDefaults.Sr5,
                document.Format));
            DateTimeOffset importedAtUtc = DateTimeOffset.Parse("2026-03-30T12:00:00+00:00");
            WorkspaceImportResult result = new(
                Id: new CharacterWorkspaceId("ws-1"),
                Summary: new CharacterFileSummary(
                    Name: "Imported",
                    Alias: _alias,
                    Metatype: "Ork",
                    BuildMethod: "SumtoTen",
                    CreatedVersion: "1.0",
                    AppVersion: "1.0",
                    Karma: 0m,
                    Nuyen: 0m,
                    Created: true),
                RulesetId: RulesetDefaults.NormalizeOptional(document.RulesetId) ?? string.Empty,
                ImportReceiptId: "import-ws-1-abc123",
                ImportedAtUtc: importedAtUtc,
                Portability: new WorkspacePortabilityReceipt(
                    FormatId: document.Format == WorkspaceDocumentFormat.Json
                        ? WorkspacePortabilityFormatIds.PortableDossierV1
                        : WorkspacePortabilityFormatIds.NativeWorkspaceXmlV1,
                    CompatibilityState: WorkspacePortabilityCompatibilityStates.Compatible,
                    ContextSummary: "Imported runner is now governed dossier truth.",
                    ReceiptSummary: "Portable import completed as governed dossier truth and is ready for normal use or portable export.",
                    ProvenanceSummary: $"Import receipt import-ws-1-abc123 captured payload hash abc123 at {importedAtUtc:O}.",
                    PayloadSha256: "abc123",
                    NextSafeAction: "Use the workspace normally or export it when you need a governed handoff.",
                    SupportedExchangeModes:
                    [
                        WorkspacePortabilityExchangeModes.InspectOnly,
                        WorkspacePortabilityExchangeModes.Merge,
                        WorkspacePortabilityExchangeModes.Replace
                    ],
                    Notes:
                    [
                        new WorkspacePortabilityNote(
                            Code: "format-identity",
                            Severity: WorkspacePortabilityNoteSeverities.Info,
                            Summary: "Imported native workspace XML on the governed dossier rail.")
                    ]),
                ContentRevision: 1,
                SavedRevision: 0);

            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<WorkspaceListItem>> ListWorkspacesAsync(CancellationToken ct)
        {
            ListWorkspacesCalls++;
            IReadOnlyList<WorkspaceListItem> workspaces = _workspaces.Values
                .OrderByDescending(workspace => workspace.LastUpdatedUtc)
                .ToArray();
            return Task.FromResult(workspaces);
        }

        public Task<AccountCampaignSummary?> GetAccountCampaignSummaryAsync(CancellationToken ct)
            => Task.FromResult<AccountCampaignSummary?>(null);

        public Task<MyFirstBookQuotaSnapshotDto?> GetMyFirstBookQuotaAsync(CancellationToken ct)
            => Task.FromResult<MyFirstBookQuotaSnapshotDto?>(null);

        public Task<MyFirstBookQuotaConsumeResultDto> ConsumeMyFirstBookQuotaAsync(CancellationToken ct)
            => Task.FromException<MyFirstBookQuotaConsumeResultDto>(new InvalidOperationException("Not used in this test."));

        public Task<IReadOnlyList<CampaignWorkspaceDigestProjection>> GetCampaignWorkspaceDigestsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CampaignWorkspaceDigestProjection>>(Array.Empty<CampaignWorkspaceDigestProjection>());

        public Task<IReadOnlyList<DesktopHomeSupportDigest>> GetDesktopHomeSupportDigestsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<DesktopHomeSupportDigest>>([]);

        public Task<DesktopSupportCaseDetails?> GetDesktopSupportCaseDetailsAsync(string caseId, CancellationToken ct)
            => Task.FromResult<DesktopSupportCaseDetails?>(null);

        public Task<DesktopInstallLinkingSummaryProjection> GetDesktopInstallLinkingSummaryAsync(CancellationToken ct)
            => Task.FromResult(DesktopInstallLinkingSummaryProjection.Empty);

        public Task<bool> CloseWorkspaceAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CloseWorkspaceCalls++;
            if (ThrowOnCloseWorkspace)
            {
                throw new InvalidOperationException("Simulated close failure.");
            }

            bool removed = _workspaces.Remove(id.Value);
            _documents.Remove(id.Value);
            return Task.FromResult(removed);
        }

        public Task<CommandResult<WorkspaceRevisionReceipt>> CloseWorkspaceAsync(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            CancellationToken ct)
        {
            CloseWorkspaceCalls++;
            if (!_workspaces.TryGetValue(id.Value, out WorkspaceListItem? workspace))
            {
                return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(
                    false,
                    null,
                    "Workspace not found.",
                    WorkspaceOperationOutcome.Missing));
            }

            if (workspace.ContentRevision != expectedContentRevision)
            {
                return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(
                    false,
                    null,
                    "Workspace revision changed.",
                    WorkspaceOperationOutcome.Conflict));
            }

            if (ReturnNullDeleteReceipt)
            {
                return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(
                    true,
                    null,
                    null));
            }

            _workspaces.Remove(id.Value);
            _documents.Remove(id.Value);
            DeleteReceiptCommitted?.Invoke();
            return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(
                true,
                new WorkspaceRevisionReceipt(id, workspace.ContentRevision, workspace.SavedRevision),
                null));
        }

        public async Task<CommandResult<WorkspaceDocumentSnapshot>> GetWorkspaceAsync(
            CharacterWorkspaceId id,
            CancellationToken ct)
        {
            GetWorkspaceCalls++;
            if (string.Equals(BlockWorkspaceReadId, id.Value, StringComparison.Ordinal)
                && Interlocked.CompareExchange(ref _blockNextWorkspaceRead, 0, 1) == 1)
            {
                WorkspaceReadStarted.TrySetResult(true);
                await ReleaseWorkspaceRead.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            if (string.Equals(ThrowGetWorkspaceId, id.Value, StringComparison.Ordinal))
                throw new InvalidOperationException("Simulated next workspace load failure.");
            if (!_workspaces.ContainsKey(id.Value))
            {
                SeedWorkspace(id.Value, _name, _alias, rulesetId: RulesetDefaults.Sr5);
            }

            WorkspaceListItem workspace = _workspaces[id.Value];
            WorkspaceDocument document = _documents[id.Value];
            return new CommandResult<WorkspaceDocumentSnapshot>(
                true,
                new WorkspaceDocumentSnapshot(
                    id,
                    document,
                    workspace.LastUpdatedUtc,
                    workspace.ContentRevision,
                    workspace.SavedRevision),
                null);
        }

        public Task<IReadOnlyList<AppCommandDefinition>> GetCommandsAsync(string? rulesetId, CancellationToken ct)
        {
            GetCommandsCalls++;
            string effectiveRulesetId = RulesetDefaults.NormalizeOptional(rulesetId)
                ?? RulesetDefaults.NormalizeRequired(_preferences.PreferredRulesetId);
            return Task.FromResult(CreateCommands(effectiveRulesetId));
        }

        public Task<IReadOnlyList<NavigationTabDefinition>> GetNavigationTabsAsync(string? rulesetId, CancellationToken ct)
        {
            GetNavigationTabsCalls++;
            string effectiveRulesetId = RulesetDefaults.NormalizeOptional(rulesetId)
                ?? RulesetDefaults.NormalizeRequired(_preferences.PreferredRulesetId);
            return Task.FromResult(CreateTabs(effectiveRulesetId));
        }

        private void SeedRuntimeInspector(string profileId, string rulesetId)
        {
            _runtimeInspectors[(profileId, rulesetId)] = CreateRuntimeInspectorProjection(profileId, rulesetId);
        }

        private static ActiveRuntimeStatusProjection CreateActiveRuntime(string rulesetId)
        {
            string normalizedRulesetId = RulesetDefaults.NormalizeRequired(rulesetId);
            return new ActiveRuntimeStatusProjection(
                ProfileId: $"official.{normalizedRulesetId}.core",
                Title: normalizedRulesetId == RulesetDefaults.Sr6 ? "SR6 Core" : "SR5 Core",
                RulesetId: normalizedRulesetId,
                RuntimeFingerprint: $"sha256:{normalizedRulesetId}-runtime-fingerprint",
                InstallState: ArtifactInstallStates.Available,
                RulePackCount: 1,
                ProviderBindingCount: 1,
                WarningCount: 0);
        }

        private static RuntimeInspectorProjection CreateRuntimeInspectorProjection(string profileId, string rulesetId)
        {
            string normalizedRulesetId = RulesetDefaults.NormalizeRequired(rulesetId);
            return new RuntimeInspectorProjection(
                TargetKind: RuntimeInspectorTargetKinds.RuntimeLock,
                TargetId: profileId,
                RuntimeLock: new ResolvedRuntimeLock(
                    RulesetId: normalizedRulesetId,
                    ContentBundles:
                    [
                        new ContentBundleDescriptor(
                            BundleId: $"{normalizedRulesetId}.core.bundle",
                            RulesetId: normalizedRulesetId,
                            Version: "1.0.0",
                            Title: "Core Bundle",
                            Description: "Default bundle",
                            AssetPaths: ["data/core.xml"])
                    ],
                    RulePacks:
                    [
                        new ArtifactVersionReference($"official.{normalizedRulesetId}.core", "1.0.0")
                    ],
                    ProviderBindings: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [RulePackCapabilityIds.DeriveStat] = $"official.{normalizedRulesetId}.core/derive.stat"
                    },
                    EngineApiVersion: "1.0.0",
                    RuntimeFingerprint: $"sha256:{normalizedRulesetId}-runtime-fingerprint"),
                Install: new ArtifactInstallState(
                    State: ArtifactInstallStates.Available,
                    RuntimeFingerprint: $"sha256:{normalizedRulesetId}-runtime-fingerprint"),
                ResolvedRulePacks:
                [
                    new RuntimeInspectorRulePackEntry(
                        new ArtifactVersionReference($"official.{normalizedRulesetId}.core", "1.0.0"),
                        normalizedRulesetId == RulesetDefaults.Sr6 ? "SR6 Core" : "SR5 Core",
                        ArtifactVisibilityModes.LocalOnly,
                        ArtifactTrustTiers.Official,
                        [RulePackCapabilityIds.DeriveStat])
                ],
                ProviderBindings:
                [
                    new RuntimeInspectorProviderBinding(
                        CapabilityId: RulePackCapabilityIds.DeriveStat,
                        ProviderId: $"official.{normalizedRulesetId}.core/derive.stat",
                        PackId: $"official.{normalizedRulesetId}.core")
                ],
                CompatibilityDiagnostics:
                [
                    new RuntimeLockCompatibilityDiagnostic(
                        State: RuntimeLockCompatibilityStates.Compatible,
                        Message: "Runtime lock resolves against the current RuleProfile and RulePack catalog.",
                        RequiredRulesetId: normalizedRulesetId,
                        RequiredRuntimeFingerprint: $"sha256:{normalizedRulesetId}-runtime-fingerprint")
                ],
                Warnings: [],
                MigrationPreview:
                [
                    new RuntimeMigrationPreviewItem(
                        Kind: RuntimeMigrationPreviewChangeKinds.RulePackAdded,
                        Summary: $"Profile applies RulePack 'official.{normalizedRulesetId}.core@1.0.0'.",
                        SubjectId: $"official.{normalizedRulesetId}.core",
                        AfterValue: "1.0.0")
                ],
                GeneratedAtUtc: DateTimeOffset.UtcNow);
        }

        public Task<JsonNode> GetSectionAsync(CharacterWorkspaceId id, string sectionId, CancellationToken ct)
        {
            JsonObject section = new()
            {
                ["workspaceId"] = id.Value,
                ["sectionId"] = sectionId
            };

            if (sectionId == "conditionmonitor" && _documents.TryGetValue(id.Value, out var document))
            {
                // Use the saved counters in the seeded XML. An empty section correctly
                // denies this legacy mutation before the owner-bound write is reached.
                var counters = new Chummer.Infrastructure.Xml.CharacterSectionService()
                    .ParseConditionMonitor(document.Content);
                section = JsonSerializer.SerializeToNode(counters, JsonSerializerOptions.Web)!.AsObject();
                section["workspaceId"] = id.Value;
                section["sectionId"] = sectionId;
            }

            return Task.FromResult<JsonNode>(section);
        }

        public Task<CharacterFileSummary> GetSummaryAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            return Task.FromResult(new CharacterFileSummary(
                Name: _name,
                Alias: _alias,
                Metatype: "Ork",
                BuildMethod: "SumtoTen",
                CreatedVersion: "1.0",
                AppVersion: "1.0",
                Karma: 12m,
                Nuyen: 5000m,
                Created: true));
        }

        public async Task<CharacterValidationResult> ValidateAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            if (string.Equals(BlockValidationWorkspaceId, id.Value, StringComparison.Ordinal))
            {
                ValidationStarted.TrySetResult(true);
                await ReleaseValidation.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return new CharacterValidationResult(
                IsValid: ValidationIsValid,
                Issues: ValidationIsValid
                    ? []
                    : [new CharacterValidationIssue("error", "canonical", "Rejected by test codec.", "workspace")]);
        }

        public async Task<CharacterProfileSection> GetProfileAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            GetProfileCalls++;
            SeedWorkspace(id.Value, _name, _alias);
            if (string.Equals(ThrowProfileWorkspaceId, id.Value, StringComparison.Ordinal))
                throw new InvalidOperationException("Simulated postcommit profile projection failure.");
            if (string.Equals(BlockProfileWorkspaceId, id.Value, StringComparison.Ordinal))
            {
                ProfileLoadStarted.TrySetResult(true);
                await ReleaseProfileLoad.Task.ConfigureAwait(false);
            }

            CharacterProfileSection profile = new(
                Name: _name,
                Alias: _alias,
                PlayerName: string.Empty,
                Metatype: "Ork",
                Metavariant: string.Empty,
                Sex: string.Empty,
                Age: string.Empty,
                Height: string.Empty,
                Weight: string.Empty,
                Hair: string.Empty,
                Eyes: string.Empty,
                Skin: string.Empty,
                Concept: string.Empty,
                Description: string.Empty,
                Background: string.Empty,
                CreatedVersion: string.Empty,
                AppVersion: string.Empty,
                BuildMethod: "SumtoTen",
                GameplayOption: string.Empty,
                Created: true,
                Adept: false,
                Magician: false,
                Technomancer: false,
                AI: false,
                MainMugshotIndex: 0,
                MugshotCount: 0);

            return profile;
        }

        public Task<CharacterProgressSection> GetProgressAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CharacterProgressSection progress = new(
                Karma: 12m,
                Nuyen: 5000m,
                StartingNuyen: 0m,
                StreetCred: 1,
                Notoriety: 0,
                PublicAwareness: 0,
                BurntStreetCred: 0,
                BuildKarma: 0,
                TotalAttributes: 0,
                TotalSpecial: 0,
                PhysicalCmFilled: 0,
                StunCmFilled: 0,
                TotalEssence: 6m,
                InitiateGrade: 0,
                SubmersionGrade: 0,
                MagEnabled: false,
                ResEnabled: false,
                DepEnabled: false);

            return Task.FromResult(progress);
        }

        public Task<CharacterSkillsSection> GetSkillsAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CharacterSkillsSection skills = new(
                Count: 1,
                KnowledgeCount: 0,
                Skills:
                [
                    new CharacterSkillSummary(
                        Guid: "1",
                        Suid: string.Empty,
                        Category: "Combat",
                        IsKnowledge: false,
                        BaseValue: 6,
                        KarmaValue: 0,
                        Specializations: ["Semi-Automatics"])
                ]);

            return Task.FromResult(skills);
        }

        public Task<CharacterRulesSection> GetRulesAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CharacterRulesSection rules = new(
                GameEdition: "SR5",
                Settings: "default.xml",
                GameplayOption: "Standard",
                GameplayOptionQualityLimit: 25,
                MaxNuyen: 10,
                MaxKarma: 25,
                ContactMultiplier: 3,
                BannedWareGrades: ["Betaware"]);

            return Task.FromResult(rules);
        }

        public Task<CharacterBuildSection> GetBuildAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CharacterBuildSection build = new(
                BuildMethod: "SumtoTen",
                PriorityMetatype: "C,2",
                PriorityAttributes: "E,0",
                PrioritySpecial: "A,4",
                PrioritySkills: "B,3",
                PriorityResources: "D,1",
                PriorityTalent: "Mundane",
                SumToTen: 10,
                Special: 1,
                TotalSpecial: 4,
                TotalAttributes: 20,
                ContactPoints: 15,
                ContactPointsUsed: 8);

            return Task.FromResult(build);
        }

        public Task<CharacterMovementSection> GetMovementAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CharacterMovementSection movement = new(
                Walk: "2/1/0",
                Run: "4/0/0",
                Sprint: "2/1/0",
                WalkAlt: "2/1/0",
                RunAlt: "4/0/0",
                SprintAlt: "2/1/0",
                PhysicalCmFilled: 0,
                StunCmFilled: 0);

            return Task.FromResult(movement);
        }

        public Task<CharacterAwakeningSection> GetAwakeningAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            CharacterAwakeningSection awakening = new(
                MagEnabled: false,
                ResEnabled: false,
                DepEnabled: false,
                Adept: false,
                Magician: false,
                Technomancer: false,
                AI: false,
                InitiateGrade: 0,
                SubmersionGrade: 0,
                Tradition: string.Empty,
                TraditionName: string.Empty,
                TraditionDrain: string.Empty,
                SpiritCombat: string.Empty,
                SpiritDetection: string.Empty,
                SpiritHealth: string.Empty,
                SpiritIllusion: string.Empty,
                SpiritManipulation: string.Empty,
                Stream: string.Empty,
                StreamDrain: string.Empty,
                CurrentCounterspellingDice: 0,
                SpellLimit: 0,
                CfpLimit: 0,
                AiNormalProgramLimit: 0,
                AiAdvancedProgramLimit: 0);

            return Task.FromResult(awakening);
        }

        public Task<CommandResult<CharacterProfileSection>> UpdateMetadataAsync(CharacterWorkspaceId id, UpdateWorkspaceMetadata command, CancellationToken ct)
        {
            LastUpdateMetadata = command;
            _name = command.Name ?? _name;
            _alias = command.Alias ?? _alias;
            SeedWorkspace(id.Value, _name, _alias);

            CharacterProfileSection updated = new(
                Name: _name,
                Alias: _alias,
                PlayerName: string.Empty,
                Metatype: "Ork",
                Metavariant: string.Empty,
                Sex: string.Empty,
                Age: string.Empty,
                Height: string.Empty,
                Weight: string.Empty,
                Hair: string.Empty,
                Eyes: string.Empty,
                Skin: string.Empty,
                Concept: string.Empty,
                Description: string.Empty,
                Background: string.Empty,
                CreatedVersion: string.Empty,
                AppVersion: string.Empty,
                BuildMethod: "SumtoTen",
                GameplayOption: string.Empty,
                Created: true,
                Adept: false,
                Magician: false,
                Technomancer: false,
                AI: false,
                MainMugshotIndex: 0,
                MugshotCount: 0);

            return Task.FromResult(new CommandResult<CharacterProfileSection>(
                Success: true,
                Value: updated,
                Error: null));
        }

        public async Task<CommandResult<WorkspaceMetadataResult>> UpdateMetadataAsync(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            UpdateWorkspaceMetadata command,
            CancellationToken ct)
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await GetWorkspaceAsync(id, ct);
            if (read.Value!.ContentRevision != expectedContentRevision)
            {
                return new CommandResult<WorkspaceMetadataResult>(
                    false,
                    null,
                    "Workspace revision changed.",
                    WorkspaceOperationOutcome.Conflict);
            }

            if (BlockRevisionedMetadata)
            {
                RevisionedMetadataStarted.TrySetResult(true);
                await ReleaseRevisionedMetadata.Task.ConfigureAwait(false);
            }

            LastUpdateMetadata = command;
            _name = command.Name ?? _name;
            _alias = command.Alias ?? _alias;
            long nextRevision = expectedContentRevision + 1;
            SeedWorkspace(
                id.Value,
                _name,
                _alias,
                rulesetId: read.Value.Document.RulesetId,
                contentRevision: nextRevision,
                savedRevision: read.Value.SavedRevision);
            CharacterProfileSection profile = await GetProfileAsync(id, ct);
            return new CommandResult<WorkspaceMetadataResult>(
                true,
                new WorkspaceMetadataResult(profile, nextRevision, read.Value.SavedRevision),
                null);
        }

        public async Task<CommandResult<WorkspaceRevisionReceipt>> ReplaceWorkspaceDocumentAsync(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            WorkspaceDocument document,
            CancellationToken ct)
        {
            ReplaceWorkspaceCalls++;
            LastReplaceWorkspaceId = id;
            LastReplaceExpectedContentRevision = expectedContentRevision;
            LastReplacedDocument = document;
            if (BlockRevisionedReplaceBeforeRead)
            {
                RevisionedReplaceBeforeReadStarted.TrySetResult(true);
                await ReleaseRevisionedReplaceBeforeRead.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            CommandResult<WorkspaceDocumentSnapshot> read = await GetWorkspaceAsync(id, ct);
            if (read.Value!.ContentRevision != expectedContentRevision)
            {
                return new CommandResult<WorkspaceRevisionReceipt>(
                    false,
                    null,
                    "Workspace revision changed.",
                    WorkspaceOperationOutcome.Conflict);
            }

            if (BlockRevisionedReplace)
            {
                RevisionedReplaceStarted.TrySetResult(true);
                await ReleaseRevisionedReplace.Task.ConfigureAwait(false);
            }

            long nextRevision = expectedContentRevision + 1;
            _documents[id.Value] = document;
            WorkspaceListItem existing = _workspaces[id.Value];
            SeedWorkspace(
                id.Value,
                existing.Summary.Name,
                existing.Summary.Alias,
                rulesetId: document.RulesetId,
                contentRevision: nextRevision,
                savedRevision: existing.SavedRevision);
            return new CommandResult<WorkspaceRevisionReceipt>(
                true,
                new WorkspaceRevisionReceipt(id, nextRevision, existing.SavedRevision),
                null);
        }

        public Task<CommandResult<WorkspaceSaveReceipt>> SaveAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            SeedWorkspace(id.Value, _name, _alias);
            return Task.FromResult(new CommandResult<WorkspaceSaveReceipt>(
                Success: true,
                Value: new WorkspaceSaveReceipt(
                    Id: id,
                    DocumentLength: 64,
                    RulesetId: RulesetDefaults.Sr5),
                Error: null));
        }

        public async Task<CommandResult<WorkspaceSaveReceipt>> SaveAsync(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            CancellationToken ct)
        {
            RevisionedSaveCalls++;
            CommandResult<WorkspaceDocumentSnapshot> read = await GetWorkspaceAsync(id, ct);
            if (read.Value!.ContentRevision != expectedContentRevision)
            {
                return new CommandResult<WorkspaceSaveReceipt>(
                    false,
                    null,
                    "Workspace revision changed.",
                    WorkspaceOperationOutcome.Conflict);
            }

            if (BlockRevisionedSave)
            {
                RevisionedSaveStarted.TrySetResult(true);
                await ReleaseRevisionedSave.Task.ConfigureAwait(false);
            }

            if (ForceSaveConflict)
            {
                WorkspaceListItem winner = _workspaces[id.Value];
                SeedWorkspace(
                    id.Value,
                    winner.Summary.Name,
                    winner.Summary.Alias,
                    rulesetId: winner.RulesetId,
                    contentRevision: winner.ContentRevision + 1,
                    savedRevision: winner.SavedRevision);
                return new CommandResult<WorkspaceSaveReceipt>(
                    false,
                    null,
                    "Workspace revision changed.",
                    WorkspaceOperationOutcome.Conflict);
            }

            WorkspaceListItem existing = _workspaces[id.Value];
            SeedWorkspace(
                id.Value,
                existing.Summary.Name,
                existing.Summary.Alias,
                rulesetId: existing.RulesetId,
                contentRevision: existing.ContentRevision,
                savedRevision: existing.ContentRevision);
            return new CommandResult<WorkspaceSaveReceipt>(
                true,
                new WorkspaceSaveReceipt(
                    id,
                    read.Value.Document.Content.Length,
                    read.Value.Document.RulesetId,
                    ContentRevision: existing.ContentRevision,
                    SavedRevision: existing.ContentRevision),
                null);
        }

        public Task<CommandResult<WorkspaceDownloadReceipt>> DownloadAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            DownloadCalls++;
            if (FailDownload) return Task.FromResult(new CommandResult<WorkspaceDownloadReceipt>(
                Success: false,
                Value: null,
                Error: "Save-as was refused by the runtime."));
            if (CancelDownload) throw new OperationCanceledException(ct);
            SeedWorkspace(id.Value, _name, _alias);
            WorkspaceDocument document = _documents[id.Value];
            return Task.FromResult(new CommandResult<WorkspaceDownloadReceipt>(
                Success: true,
                Value: new WorkspaceDownloadReceipt(
                    Id: id,
                    Format: WorkspaceDocumentFormat.NativeXml,
                    ContentBase64: Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(document.Content)),
                    FileName: $"{id.Value}.chum5",
                    DocumentLength: document.Content.Length,
                    RulesetId: document.RulesetId),
                Error: null));
        }

        public Task<CommandResult<WorkspaceExportReceipt>> ExportAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            ExportCalls++;
            if (FailExport) return Task.FromResult(new CommandResult<WorkspaceExportReceipt>(
                Success: false,
                Value: null,
                Error: "Export was refused by the runtime."));
            if (CancelExport) throw new OperationCanceledException(ct);
            SeedWorkspace(id.Value, _name, _alias);

            DataExportBundle bundle = new(
                Summary: new CharacterFileSummary(
                    Name: _name,
                    Alias: _alias,
                    Metatype: "Ork",
                    BuildMethod: "SumtoTen",
                    CreatedVersion: "1.0",
                    AppVersion: "1.0",
                    Karma: 12m,
                    Nuyen: 5000m,
                    Created: true),
                Profile: new CharacterProfileSection(
                    Name: _name,
                    Alias: _alias,
                    PlayerName: string.Empty,
                    Metatype: "Ork",
                    Metavariant: string.Empty,
                    Sex: string.Empty,
                    Age: string.Empty,
                    Height: string.Empty,
                    Weight: string.Empty,
                    Hair: string.Empty,
                    Eyes: string.Empty,
                    Skin: string.Empty,
                    Concept: string.Empty,
                    Description: string.Empty,
                    Background: string.Empty,
                    CreatedVersion: string.Empty,
                    AppVersion: string.Empty,
                    BuildMethod: "SumtoTen",
                    GameplayOption: string.Empty,
                    Created: true,
                    Adept: false,
                    Magician: false,
                    Technomancer: false,
                    AI: false,
                    MainMugshotIndex: 0,
                    MugshotCount: 0),
                Progress: new CharacterProgressSection(
                    Karma: 12m,
                    Nuyen: 5000m,
                    StartingNuyen: 0m,
                    StreetCred: 1,
                    Notoriety: 0,
                    PublicAwareness: 0,
                    BurntStreetCred: 0,
                    BuildKarma: 0,
                    TotalAttributes: 0,
                    TotalSpecial: 0,
                    PhysicalCmFilled: 0,
                    StunCmFilled: 0,
                    TotalEssence: 6m,
                    InitiateGrade: 0,
                    SubmersionGrade: 0,
                    MagEnabled: false,
                    ResEnabled: false,
                    DepEnabled: false),
                Attributes: new CharacterAttributesSection(
                    Count: 1,
                    Attributes:
                    [
                        new CharacterAttributeSummary("Reaction", 5, 7)
                    ]),
                Skills: new CharacterSkillsSection(
                    Count: 1,
                    KnowledgeCount: 0,
                    Skills:
                    [
                        new CharacterSkillSummary("1", string.Empty, "Combat", false, 6, 0, ["Semi-Automatics"])
                    ]),
                Inventory: new CharacterInventorySection(
                    GearCount: 1,
                    WeaponCount: 0,
                    ArmorCount: 0,
                    CyberwareCount: 0,
                    VehicleCount: 0,
                    GearNames: ["Medkit"],
                    WeaponNames: [],
                    ArmorNames: [],
                    CyberwareNames: [],
                    VehicleNames: []),
                Qualities: new CharacterQualitiesSection(
                    Count: 1,
                    Qualities:
                    [
                        new CharacterQualitySummary("First Impression", "Core", 11)
                    ]),
                Contacts: new CharacterContactsSection(
                    Count: 1,
                    Contacts:
                    [
                        new CharacterContactSummary("Fixer", "Broker", "Seattle", 4, 3)
                    ]));

            string json = JsonSerializer.Serialize(bundle);
            byte[] payloadBytes = Encoding.UTF8.GetBytes(json);
            DateTimeOffset exportedAtUtc = DateTimeOffset.Parse("2026-03-30T12:05:00+00:00");
            return Task.FromResult(new CommandResult<WorkspaceExportReceipt>(
                Success: true,
                Value: new WorkspaceExportReceipt(
                    Id: id,
                    Format: WorkspaceDocumentFormat.Json,
                    ContentBase64: Convert.ToBase64String(payloadBytes),
                    FileName: $"{id.Value}-export.json",
                    DocumentLength: payloadBytes.Length,
                    RulesetId: RulesetDefaults.Sr5,
                    PackageId: "portable-ws-export-abc123",
                    ExportedAtUtc: exportedAtUtc,
                    Portability: new WorkspacePortabilityReceipt(
                        FormatId: WorkspacePortabilityFormatIds.PortableDossierV1,
                        CompatibilityState: WorkspacePortabilityCompatibilityStates.Compatible,
                        ContextSummary: "Runner export is packaged as a portable dossier.",
                        ReceiptSummary: "Portable export is ready for inspect-only, merge, or governed replace on a receiving surface.",
                        ProvenanceSummary: $"Portable package portable-ws-export-abc123 captured payload hash abc123 at {exportedAtUtc:O}.",
                        PayloadSha256: "abc123",
                        NextSafeAction: "Share the package or inspect it first on the receiving surface.",
                        SupportedExchangeModes:
                        [
                            WorkspacePortabilityExchangeModes.InspectOnly,
                            WorkspacePortabilityExchangeModes.Merge,
                            WorkspacePortabilityExchangeModes.Replace
                        ],
                        Notes:
                        [
                            new WorkspacePortabilityNote(
                                Code: "format-identity",
                                Severity: WorkspacePortabilityNoteSeverities.Info,
                                Summary: "Package format chummer.portable-dossier.v1 stays attached to governed dossier truth.")
                        ])),
                Error: null));
        }

        public Task<CommandResult<WorkspacePrintReceipt>> PrintAsync(CharacterWorkspaceId id, CancellationToken ct)
        {
            PrintCalls++;
            SeedWorkspace(id.Value, _name, _alias);

            string html = PrintHtmlSeed ?? $"<!DOCTYPE html><html><head><title>{_name}</title></head><body><h1>{_name}</h1><p>{_alias}</p></body></html>";
            byte[] payloadBytes = Encoding.UTF8.GetBytes(html);
            return Task.FromResult(new CommandResult<WorkspacePrintReceipt>(
                Success: true,
                Value: new WorkspacePrintReceipt(
                    Id: id,
                    ContentBase64: Convert.ToBase64String(payloadBytes),
                    FileName: $"{id.Value}-print.html",
                    MimeType: "text/html",
                    DocumentLength: payloadBytes.Length,
                    Title: _name,
                    RulesetId: RulesetDefaults.Sr5),
                Error: null));
        }

        private static string? NormalizeWorkspaceId(string? workspaceId)
        {
            return string.IsNullOrWhiteSpace(workspaceId)
                ? null
                : workspaceId.Trim();
        }

        private static IReadOnlyList<AppCommandDefinition> CreateCommands(string rulesetId)
        {
            return
            [
                new("new_character", "command.new_character", "file", false, true, rulesetId),
                new("save_character", "command.save_character", "file", true, true, rulesetId)
            ];
        }

        private static IReadOnlyList<NavigationTabDefinition> CreateTabs(string rulesetId)
        {
            return
            [
                new("tab-info", "Info", "profile", "character", true, true, rulesetId),
                new("tab-gear", "Gear", "gear", "character", true, true, rulesetId)
            ];
        }

        private static string? NormalizeTabId(string? tabId)
        {
            return string.IsNullOrWhiteSpace(tabId)
                ? null
                : tabId.Trim();
        }

        private static Dictionary<string, string>? NormalizeWorkspaceTabMap(IReadOnlyDictionary<string, string>? rawMap)
        {
            if (rawMap is null || rawMap.Count == 0)
            {
                return null;
            }

            Dictionary<string, string> normalized = new(StringComparer.Ordinal);
            foreach ((string workspaceId, string tabId) in rawMap)
            {
                string? normalizedWorkspaceId = NormalizeWorkspaceId(workspaceId);
                string? normalizedTabId = NormalizeTabId(tabId);
                if (normalizedWorkspaceId is null || normalizedTabId is null)
                {
                    continue;
                }

                normalized[normalizedWorkspaceId] = normalizedTabId;
            }

            return normalized.Count == 0
                ? null
                : normalized;
        }

        private static CharacterWorkspaceId? ResolveActiveWorkspaceId(
            IEnumerable<WorkspaceListItem> workspaces,
            string? preferredWorkspaceId)
        {
            WorkspaceListItem[] workspaceList = workspaces as WorkspaceListItem[] ?? workspaces.ToArray();
            if (string.IsNullOrWhiteSpace(preferredWorkspaceId))
            {
                return null;
            }

            WorkspaceListItem? matchingWorkspace = workspaceList.FirstOrDefault(workspace =>
                string.Equals(workspace.Id.Value, preferredWorkspaceId, StringComparison.Ordinal));
            return matchingWorkspace?.Id;
        }
    }

    private sealed class ShellPresenterStub : IShellPresenter
    {
        public ShellPresenterStub(ShellState state)
        {
            State = state;
        }

        public ShellState State { get; private set; }
        public string? LastPreferredRulesetId { get; private set; }
        public ShellOverviewFeedback? LastOverviewFeedback { get; private set; }
        public Func<string, ShellState>? OnSetPreferredRuleset { get; set; }

        public event EventHandler? StateChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync(CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task ExecuteCommandAsync(string commandId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task SelectTabAsync(string tabId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task ToggleMenuAsync(string menuId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public Task SetPreferredRulesetAsync(string rulesetId, CancellationToken ct)
        {
            LastPreferredRulesetId = RulesetDefaults.NormalizeRequired(rulesetId);
            State = OnSetPreferredRuleset?.Invoke(LastPreferredRulesetId)
                ?? State with
                {
                    PreferredRulesetId = LastPreferredRulesetId,
                    ActiveRulesetId = LastPreferredRulesetId
                };
            return Task.CompletedTask;
        }

        public Task SyncWorkspaceContextAsync(CharacterWorkspaceId? activeWorkspaceId, CancellationToken ct)
        {
            return Task.CompletedTask;
        }

        public void SyncOverviewFeedback(ShellOverviewFeedback feedback)
        {
            LastOverviewFeedback = feedback;
        }
    }
}

internal sealed class Sr6RecoveryTestDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "chummer-sr6-recovery-" + Guid.NewGuid().ToString("N"));
    public Sr6RecoveryTestDirectory() => Directory.CreateDirectory(Path);
    public Chummer.Desktop.Runtime.FileSr6CareerAttributeRecoveryStore OpenStore() => new(Path);
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

internal static class Sr6RecoveryTestData
{
    public static Sr6CareerAttributeCommand Command(string workspace = "ws-sr6-recovery", long revision = 42, string owner = "owner-a")
    {
        var quote = new Sr6CareerAttributeQuote(Sr6CareerAttributeSchemas.QuoteV1, owner, new CharacterWorkspaceId(workspace), revision,
            Sr6CareerAttributeIntegrity.Digest("source"), Sr6CareerAttributeIntegrity.Digest("rules"),
            "Body", 4, 5, 0, 8, 100, 25, null, new[] { "sr6:body" }, "");
        quote = quote with { BindingDigest = Sr6CareerAttributeIntegrity.BindingDigest(quote) };
        return new(quote, Guid.NewGuid(), new DateTime(2081, 5, 12, 12, 0, 0, DateTimeKind.Unspecified), true);
    }

    public static Sr6CareerAttributePendingRecovery Pending()
    {
        var command = Command();
        return new(Guid.NewGuid(), command.Quote.OwnerId, false, command.Quote.WorkspaceId, command,
            Sr6CareerAttributeIntegrity.Digest(command));
    }

    public static Sr6CareerAttributeReceipt Receipt(Sr6CareerAttributeCommand command)
    {
        var receipt = new Sr6CareerAttributeReceipt(command, command.Quote.WorkspaceRevision + 1,
            command.Quote.AvailableKarma - command.Quote.KarmaCost, command.OperationId, -command.Quote.KarmaCost, "");
        return receipt with { ReceiptDigest = Sr6CareerAttributeIntegrity.ReceiptDigest(receipt) };
    }
}

[TestClass]
public sealed class HeroLabOnlineCultureTests
{
    private static string Fixture(string karma, string nuyen) => $$"""
        {
          "metadata": {
            "gameCode": "SR6", "gameName": "Shadowrun 6th World",
            "hloVersion": "1.0", "exportVersion": "1"
          },
          "actors": {
            "actor.1": {
              "name": "Frac Probe",
              "gameValues": { "metatype": "Human", "buildMethod": "Karma", "karma": {{karma}}, "nuyen": {{nuyen}} },
              "items": {
                "as-body": { "name": "Body", "compset": "attribute-body", "base": 3, "modified": 4 }
              }
            }
          }
        }
        """;

    private static XElement Convert(string json, string cultureName)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            return XElement.Parse(HeroLabShadowrunImporter.ConvertOnlineJsonToNativeXml(json, "balance-probe"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [DataTestMethod]
    [DataRow("en-US", "12", "3400.50")]
    [DataRow("de-AT", "12", "3400.50")]
    [DataRow("en-US", "\"12\"", "\"3400.50\"")]
    [DataRow("de-AT", "\"12\"", "\"3400.50\"")]
    public void Whole_karma_and_fractional_nuyen_survive_native_conversion(string culture, string karma, string nuyen)
    {
        XElement xml = Convert(Fixture(karma, nuyen), culture);
        Assert.AreEqual("12", xml.Element("karma")?.Value);
        Assert.AreEqual("3400.50", xml.Element("nuyen")?.Value);
    }

    [DataTestMethod]
    [DataRow("en-US", "12.75", "3400.50", "karma")]
    [DataRow("de-AT", "12.75", "3400.50", "karma")]
    [DataRow("en-US", "\"12.75\"", "\"3400.50\"", "karma")]
    [DataRow("de-AT", "\"12.75\"", "\"3400.50\"", "karma")]
    [DataRow("en-US", "\"bad\"", "3400.50", "karma")]
    [DataRow("de-AT", "\"bad\"", "3400.50", "karma")]
    [DataRow("en-US", "12", "\"3400,50\"", "nuyen")]
    [DataRow("de-AT", "12", "\"3400,50\"", "nuyen")]
    public void Invalid_balances_are_refused_instead_of_silently_zeroed(string culture, string karma, string nuyen, string field)
    {
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => Convert(Fixture(karma, nuyen), culture));
        StringAssert.Contains(error.Message, $"'{field}'");
        StringAssert.Contains(error.Message, karma.Contains("12.75", StringComparison.Ordinal) ? "whole number" : "invariant decimal");
    }

    [DataTestMethod]
    [DataRow("en-US", "metatype")]
    [DataRow("de-AT", "metatype")]
    [DataRow("en-US", "hloVersion")]
    [DataRow("de-AT", "hloVersion")]
    [DataRow("en-US", "exportVersion")]
    [DataRow("de-AT", "exportVersion")]
    public void Incomplete_imports_identify_the_missing_field(string culture, string field)
    {
        JsonNode json = JsonNode.Parse(Fixture("12", "3400.50"))!;
        JsonNode container = field == "metatype" ? json["actors"]!["actor.1"]!["gameValues"]! : json["metadata"]!;
        Assert.IsTrue(container.AsObject().Remove(field));
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => Convert(json.ToJsonString(), culture));
        StringAssert.Contains(error.Message, $"'{field}' is required");
    }
}
