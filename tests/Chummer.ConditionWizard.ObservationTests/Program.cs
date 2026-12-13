using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Tests;

internal static class ConditionWizardTests
{
    public static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static async Task<int> Main()
    {
        (string Name, Func<Task> Run)[] checks =
        [
            ("typed physical and stun commands use current limits, checkpoint once and preserve unrelated data", Mapping),
            ("stale owner, workspace, revision, projection and reviewed track refuse before dispatch", Stale),
            ("unsupported tracks, rules, unavailable source, dirty and unchanged edits refuse", Unsupported),
            ("typed rejection, unknown and Legacy never replace XML", Refusals),
            ("mismatched canonical receipts remain unknown", ReceiptMismatch),
            ("unknown survives reset and exact read-only lookup settles without replay", Recovery),
            ("Core condition authority rejects stale counters, limits, digest and alternate tracks", CoreAuthority),
            ("unbound legacy client retains dirty edit semantics", Legacy),
        ];
        int failures = 0;
        foreach (var check in checks)
        {
            try { await check.Run(); Console.WriteLine("PASS " + check.Name); }
            catch (Exception e) { failures++; Console.WriteLine("FAIL " + check.Name + ": " + e); }
        }
        Console.WriteLine($"{checks.Length - failures}/{checks.Length} checks passed");
        return failures == 0 ? 0 : 1;
    }

    private static async Task Mapping()
    {
        foreach (var track in new[] { WorkspaceConditionMonitorTrack.Physical, WorkspaceConditionMonitorTrack.Stun })
        {
            using var f = new ConditionFixture();
            string before = f.Spy.Snapshot.Document.Content;
            var auxiliary = f.Spy.Snapshot.Document.AuxiliaryState;
            var result = await f.Apply(track, 4);
            Check(result.Success && result.Value is { ContentRevision: 2, SavedRevision: 2 }, "Missing canonical checkpoint: " + result.Error);
            var action = f.Spy.LastRequest!.Action as WorkspaceConditionCorrection;
            Check(action == new WorkspaceConditionCorrection(track == WorkspaceConditionMonitorTrack.Physical,
                track == WorkspaceConditionMonitorTrack.Physical ? 2 : 1,
                track == WorkspaceConditionMonitorTrack.Physical ? 13 : 10, 4, "current-source", true), "Wrong command mapping");
            Check(f.Spy.LastRequest.OperationId == WorkspaceWizardTransaction.OperationIdentity(ConditionFixture.Id, 1, action!), "Wrong operation identity");
            Check(f.Spy.DispatchedOwner == f.Owner && f.Spy.Applies == 1 && f.Spy.Replacements == 0 && f.Spy.Saves == 0,
                "Typed edit lost owner, repeated, replaced XML or saved twice");
            Check(f.Presenter.LastWizardMutationResult?.Applied == true, "Wizard receipt not retained");
            string field = track == WorkspaceConditionMonitorTrack.Physical ? "physicalcmfilled" : "stuncmfilled";
            var expected = XDocument.Parse(before, LoadOptions.PreserveWhitespace);
            expected.Root!.Element(field)!.Value = "4";
            Check(XNode.DeepEquals(expected, XDocument.Parse(f.Spy.Snapshot.Document.Content, LoadOptions.PreserveWhitespace)), "Unrelated XML changed");
            var afterAux = f.Spy.Snapshot.Document.AuxiliaryState;
            Check(afterAux with { WorkspaceWizardReceipts = auxiliary.WorkspaceWizardReceipts } == auxiliary, "Unrelated auxiliary state changed");
            var request = f.Spy.LastRequest;
            var replay = WorkspaceWizardTransaction.Lookup(f.Spy.Stored(), f.Owner.Owner.NormalizedValue, request);
            Check(replay.Outcome == WorkspaceWizardOutcome.Replayed && replay.Receipt == f.Presenter.LastWizardMutationResult!.Receipt,
                "Core did not recognize the exact operation");
            Check(!WorkspaceWizardTransaction.Lookup(f.Spy.Stored(), "other", request).Applied, "Foreign receipt accepted");
            f.Seed();
            var stale = await f.Presenter.ApplyConditionMonitorEditAsync(new(track, 4), f.Owner, ConditionFixture.Id, 1, default);
            Check(!stale.Success && f.Spy.Applies == 1 && f.Spy.Replacements == 0, "Old review applied twice");
        }
    }

    private static async Task Stale()
    {
        foreach (string defect in new[] { "owner", "transition", "workspace", "revision", "section-revision", "section-owner", "reviewed", "digest" })
        {
            using var f = new ConditionFixture();
            var owner = f.Owner; var id = ConditionFixture.Id; long revision = 1;
            switch (defect)
            {
                case "owner": owner = owner with { Owner = new OwnerScope("other") }; break;
                case "transition": f.Spy.CurrentOwner = owner with { TransitionRevision = 3 }; break;
                case "workspace": id = new("other"); break;
                case "revision": revision = 2; break;
                case "section-revision": f.Spy.AfterSection = () => f.Spy.Snapshot = f.Spy.Snapshot with { ContentRevision = 2 }; break;
                case "section-owner": f.Spy.AfterSection = () => f.Spy.CurrentOwner = owner with { TransitionRevision = 3 }; break;
                case "reviewed": f.Spy.Monitor = f.Spy.Monitor with { PhysicalTrack = 12 }; break;
                case "digest": f.Spy.Monitor = f.Spy.Monitor with { SourceAuthorityDigest = "changed" }; break;
            }
            var result = await f.Presenter.ApplyConditionMonitorEditAsync(new(WorkspaceConditionMonitorTrack.Physical, 4), owner, id, revision, default);
            Check(!result.Success && f.Spy.Applies == 0 && f.Spy.Replacements == 0, "Stale input dispatched: " + defect);
        }
    }

    private static async Task Unsupported()
    {
        foreach (string defect in new[] { "unknown-track", "core-track", "matrix-track", "source", "digest", "career", "rules", "dirty", "unchanged", "negative", "excess" })
        {
            using var f = new ConditionFixture();
            var track = WorkspaceConditionMonitorTrack.Physical; int filled = 4;
            switch (defect)
            {
                case "unknown-track": track = (WorkspaceConditionMonitorTrack)42; break;
                case "core-track": f.Spy.Monitor = f.Spy.Monitor with { PhysicalActsAsCore = true }; break;
                case "matrix-track": f.Spy.Monitor = f.Spy.Monitor with { StunActsAsMatrix = true }; break;
                case "source": f.Spy.Monitor = f.Spy.Monitor with { SourceDerivedEditAvailable = false }; break;
                case "digest": f.Spy.Monitor = f.Spy.Monitor with { SourceAuthorityDigest = null }; break;
                case "career": f.Spy.Monitor = f.Spy.Monitor with { Created = false }; break;
                case "rules": f.Spy.Snapshot = f.Spy.Snapshot with { Document = new(f.Spy.Snapshot.Document.Content, "sr6") }; break;
                case "dirty": f.Spy.Snapshot = f.Spy.Snapshot with { ContentRevision = 2 }; break;
                case "unchanged": filled = 2; break;
                case "negative": filled = -1; break;
                case "excess": filled = 14; break;
            }
            f.Seed();
            var result = await f.Apply(track, filled);
            Check(!result.Success && f.Spy.Applies == 0 && f.Spy.Replacements == 0, "Unsupported input dispatched: " + defect);
        }
    }

    private static async Task Refusals()
    {
        foreach (var outcome in new[] { WorkspaceWizardOutcome.Rejected, WorkspaceWizardOutcome.Unknown, WorkspaceWizardOutcome.Legacy })
        foreach (bool dispatched in new[] { false, true })
        {
            using var f = new ConditionFixture(); f.Spy.ForcedOutcome = outcome; f.Spy.NotifyForcedDispatch = dispatched;
            var result = await f.Apply();
            Check(!result.Success && f.Spy.Applies == 1 && f.Spy.Replacements == 0 && f.Spy.Saves == 0, "Typed refusal fell back");
        }
    }

    private static async Task ReceiptMismatch()
    {
        foreach (string defect in new[] { "owner", "workspace", "operation", "revision", "command", "receipt", "missing" })
        {
            using var f = new ConditionFixture(); f.Spy.ReceiptDefect = defect;
            var result = await f.Apply();
            Check(!result.Success && f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown
                && f.Spy.Applies == 1 && f.Spy.Replacements == 0, "Mismatched receipt accepted: " + defect);
        }
    }

    private static async Task Recovery()
    {
        foreach (bool commit in new[] { false, true })
        {
            using var f = new ConditionFixture(); f.Spy.InterruptAtDispatch = !commit; f.Spy.LoseResponse = commit;
            Check(!(await f.Apply()).Success, "Missing response invented success");
            var pending = f.Presenter.LastWizardMutationRequest!;
            Check(f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown, "Unknown discarded");
            f.Presenter.ResetWizardMutationObservation();
            Check(ReferenceEquals(pending, f.Presenter.LastWizardMutationRequest), "Reset erased operation");
            f.Seed();
            Check(!(await f.Apply(filled: 5)).Success && f.Spy.Applies == 1, "Pending operation replayed");
            var displayed = f.Presenter.State;
            var found = await f.Presenter.LookupWizardMutationAsync(pending, default, f.Owner.Owner.NormalizedValue);
            Check(found.Outcome == (commit ? WorkspaceWizardOutcome.Replayed : WorkspaceWizardOutcome.NotFound)
                && f.Spy.Applies == 1 && f.Spy.Lookups == 1 && ReferenceEquals(displayed, f.Presenter.State), "Lookup wrote or lost exact result");
            f.Presenter.ResetWizardMutationObservation();
            Check(f.Presenter.LastWizardMutationRequest is null, "Conclusive result did not settle pending operation");
        }
    }

    private static Task CoreAuthority()
    {
        using var f = new ConditionFixture();
        var good = new WorkspaceConditionCorrection(true, 2, 13, 4, "current-source", true);
        foreach (var action in new[] { good with { ExpectedFilled = 1 }, good with { ExpectedMaximum = 12 }, good with { SourceAuthorityDigest = "old" } })
            Refuses(action, f.Spy.Monitor);
        Refuses(good, f.Spy.Monitor with { SourceDerivedEditAvailable = false });
        Refuses(good, f.Spy.Monitor with { PhysicalActsAsCore = true });
        Refuses(good, f.Spy.Monitor with { StunActsAsMatrix = true });
        return Task.CompletedTask;
        void Refuses(WorkspaceConditionCorrection action, CharacterConditionMonitorSection monitor)
        {
            var request = new WorkspaceWizardRequest(ConditionFixture.Id, 1, WorkspaceWizardTransaction.OperationIdentity(ConditionFixture.Id, 1, action), action);
            try { WorkspaceWizardTransaction.Build(f.Spy.Stored(), request, f.Owner.Owner.NormalizedValue, null!, null, null, out _, monitor); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Core accepted stale/unsupported authority");
        }
    }

    private static async Task Legacy()
    {
        using var f = new ConditionFixture(legacy: true);
        await f.Presenter.ApplyConditionMonitorEditAsync(new(WorkspaceConditionMonitorTrack.Physical, 4), default);
        Check(f.Spy.Applies == 0 && f.Spy.Replacements == 1 && f.Spy.Saves == 0
            && f.Spy.Snapshot.ContentRevision == 2 && f.Spy.Snapshot.SavedRevision == 1, "Legacy semantics changed");
        Check(XDocument.Parse(f.Spy.Snapshot.Document.Content).Root!.Element("physicalcmfilled")!.Value == "4", "Legacy counter did not change");
    }
}

internal sealed class ConditionFixture : IDisposable
{
    public static readonly CharacterWorkspaceId Id = new("condition-wizard-test");
    public readonly OwnerContextStamp Owner = new(new OwnerScope("condition-owner"), "session", 1);
    public readonly ConditionClientSpy Spy;
    public readonly CharacterOverviewPresenter Presenter;
    private readonly WorkspaceSessionPresenter session = new(new WorkspaceSessionManager());
    private readonly WorkspaceOperationCoordinator operations = new();
    private readonly bool legacy;
    public ConditionFixture(bool legacy = false)
    {
        this.legacy = legacy;
        IChummerClient client = legacy ? DispatchProxy.Create<IChummerClient, ConditionClientSpy>()
            : DispatchProxy.Create<IConditionTestClient, ConditionClientSpy>();
        Spy = (ConditionClientSpy)client; Spy.CurrentOwner = Owner;
        Spy.Monitor = new(10, 2, 3, 0, "6", 10, 1, 0, "6", false, false, true)
            { LegacySavedEditAvailable = legacy, SourceDerivedEditAvailable = true, SourceAuthorityDigest = "current-source" };
        // Frozen-style cached limits disagree with the admitted source projection.
        Spy.Snapshot = new(Id, new WorkspaceDocument($"<character><name>Test</name><created>True</created><physicalcm>{(legacy ? 10 : 9)}</physicalcm><physicalcmoverflow>3</physicalcmoverflow><physicalcmfilled>2</physicalcmfilled><stuncm>10</stuncm><stuncmfilled>1</stuncmfilled><gear><item keep='yes'/></gear><karma>17</karma><notes>keep all text</notes></character>", "sr5"), DateTimeOffset.UnixEpoch, 1, 1);
        Presenter = new(client, workspaceSessionPresenter: session, workspaceOperationCoordinator: operations);
        Seed();
    }
    public void Seed()
    {
        operations.SetActiveWorkspace(Id);
        var saved = Spy.Snapshot;
        OpenWorkspaceState open = new(Id, "Test", "", DateTimeOffset.UnixEpoch, "sr5", saved.ContentRevision, saved.SavedRevision);
        WorkspaceSessionState state = new(Id, [open], []) { OwnerContext = legacy ? null : Owner };
        typeof(WorkspaceSessionPresenter).GetProperty(nameof(WorkspaceSessionPresenter.State))!.SetValue(session, state);
        typeof(CharacterOverviewPresenter).GetProperty(nameof(CharacterOverviewPresenter.State))!.SetValue(Presenter,
            CharacterOverviewState.Empty with { WorkspaceId = Id, OpenWorkspaces = [open], Session = state,
                DisplayOwnerContext = legacy ? null : Owner, ActiveSectionId = "conditionmonitor",
                ActiveConditionMonitor = ConditionMonitorEditorProjector.TryProject("conditionmonitor", JsonSerializer.SerializeToNode(Spy.Monitor)) });
    }
    public Task<CommandResult<WorkspaceRevisionReceipt>> Apply(WorkspaceConditionMonitorTrack track = WorkspaceConditionMonitorTrack.Physical, int filled = 4)
        => Presenter.ApplyConditionMonitorEditAsync(new(track, filled), Owner, Id, Presenter.State.ContentRevision, default);
    public void Dispose() { Presenter.Dispose(); operations.Dispose(); }
}

public interface IConditionTestClient : IChummerClient, IWorkspaceWizardMutationClient, IOwnerBoundWorkspaceProjectionClient { }

// Models the runtime's closed owner-bound projection and typed dispatcher. Core's
// real transaction performs the in-memory mutation; no durable store or E2E is run.
public class ConditionClientSpy : DispatchProxy
{
    public OwnerContextStamp CurrentOwner, DispatchedOwner;
    public WorkspaceDocumentSnapshot Snapshot = null!;
    public CharacterConditionMonitorSection Monitor = null!;
    public WorkspaceWizardRequest? LastRequest;
    public WorkspaceWizardOutcome? ForcedOutcome;
    public bool NotifyForcedDispatch, InterruptAtDispatch, LoseResponse;
    public string? ReceiptDefect;
    public Action? AfterSection;
    public int Applies, Lookups, Replacements, Saves;
    public WorkspaceStoredDocument Stored() => new(Snapshot.Id, Snapshot.Document, Snapshot.ContentRevision, Snapshot.SavedRevision, Snapshot.LastUpdatedUtc);
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "CaptureOwnerContext": return CurrentOwner;
            case "get_UsesTypedWizardMutations": return true;
            case "GetWorkspaceAsync": return Task.FromResult(new CommandResult<WorkspaceDocumentSnapshot>(true, Snapshot, null));
            case "GetSectionAsync":
                JsonNode section = JsonSerializer.SerializeToNode(Monitor)!; AfterSection?.Invoke(); return Task.FromResult(section);
            case "ApplyWizardMutationAsync": return Apply(args!);
            case "LookupWizardMutationAsync":
                Lookups++; return Task.FromResult(WorkspaceWizardTransaction.Lookup(Stored(), ((OwnerContextStamp)args![0]!).Owner.NormalizedValue, (WorkspaceWizardRequest)args[1]!));
            case "ReplaceWorkspaceDocumentAsync":
                Replacements++;
                if (this is IConditionTestClient) throw new InvalidOperationException("Frozen environment refuses generic replacement");
                Snapshot = Snapshot with { Document = args!.OfType<WorkspaceDocument>().Single(), ContentRevision = Snapshot.ContentRevision + 1 };
                return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(true, new(Snapshot.Id, Snapshot.ContentRevision, Snapshot.SavedRevision), null));
            case "SaveAsync": Saves++; throw new InvalidOperationException("Unexpected duplicate save");
            default: throw new NotSupportedException("Optional view follow-up outside this focused client: " + method.Name);
        }
    }
    private Task<WorkspaceWizardResult> Apply(object?[] args)
    {
        Applies++; DispatchedOwner = (OwnerContextStamp)args[0]!; LastRequest = (WorkspaceWizardRequest)args[1]!;
        if (ForcedOutcome is { } forced)
        {
            if (NotifyForcedDispatch) ((Action)args[2]!)();
            return Task.FromResult(new WorkspaceWizardResult(forced));
        }
        ((Action)args[2]!)();
        if (InterruptAtDispatch) throw new IOException("Injected interruption before in-memory commit");
        var replacement = WorkspaceWizardTransaction.Build(Stored(), LastRequest, CurrentOwner.Owner.NormalizedValue, null!, null, null, out var receipt, Monitor);
        Snapshot = Snapshot with { Document = replacement, ContentRevision = receipt.CommittedRevision, SavedRevision = receipt.CommittedRevision };
        var action = (WorkspaceConditionCorrection)LastRequest.Action;
        Monitor = action.Physical ? Monitor with { PhysicalFilled = action.Filled } : Monitor with { StunFilled = action.Filled };
        if (LoseResponse) throw new IOException("Injected lost response after in-memory commit");
        receipt = ReceiptDefect switch
        {
            "owner" => receipt with { OwnerId = "foreign" }, "workspace" => receipt with { WorkspaceId = new("foreign") },
            "operation" => receipt with { OperationId = Guid.NewGuid() }, "revision" => receipt with { PreviousRevision = 99 },
            "command" => receipt with { CommandDigest = new('0', 64) }, "receipt" => receipt with { ReceiptDigest = new('0', 64) },
            "missing" => null, _ => receipt,
        };
        return Task.FromResult(new WorkspaceWizardResult(WorkspaceWizardOutcome.Applied, Receipt: receipt));
    }
}
