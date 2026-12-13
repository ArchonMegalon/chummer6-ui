using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Tests;

// The same public Calendar and save-observation routes as the owner worker's
// managed checks. All data and authority are in memory; no installed Android
// assembly, developer fixture, service, network or durable workspace is needed.
internal static class CommonWizardObservationTests
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static async Task<int> Main()
    {
        (string Name, Func<Task> Run)[] checks =
        [
            ("legacy Calendar dispatches once and exposes canonical save", LegacyAndSave),
            ("owner transition refuses before dispatch", ChangedOwner),
            ("typed Calendar binds owner, request and receipt without XML fallback", TypedReceipt),
            ("mismatched receipts remain unknown", MismatchedReceipts),
            ("unknown dispatch survives reset and settles through read-only NotFound", NotFoundRecovery),
            ("lost response recovers the exact receipt without replay or adoption", ReceiptRecovery),
            ("dispatched Legacy cannot start a second write", DispatchedLegacy),
            ("save refusal, canonical failure and lost response stay distinct", SaveOutcomes),
            ("local refresh refuses dirty and superseded views", RefreshGuards),
        ];
        int failures = 0;
        foreach (var check in checks)
        {
            try { await check.Run(); Console.WriteLine("PASS " + check.Name); }
            catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + check.Name + ": " + error); }
        }
        Console.WriteLine($"{checks.Length - failures}/{checks.Length} common wizard checks passed.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task LegacyAndSave()
    {
        using var f = new Fixture();
        f.Spy.Outcome = WorkspaceWizardOutcome.Legacy;
        var request = await f.CalendarRequest();
        WorkspaceWizardOutcome? observed = null;
        f.Presenter.CalendarMutationResultObserved += (_, result) => observed = result.Outcome;
        f.Presenter.CalendarMutationResultObserved += (_, _) => throw new IOException("optional observer failed");
        await f.Presenter.ApplyCareerCalendarAddAsync(request, default);
        Check(observed == WorkspaceWizardOutcome.Legacy, "Calendar observation was suppressed");
        Check(f.Spy.Applies == 1 && f.Spy.Replacements == 1 && f.Presenter.WizardMutationDispatched,
            "Legacy dispatch was missing or duplicated");
        Check(f.Spy.Snapshot.ContentRevision == 2 && f.Spy.Snapshot.SavedRevision == 1,
            "Legacy edit incorrectly claimed save");
        Check(XDocument.Parse(f.Spy.Snapshot.Document.Content).Descendants("week").Any(), "Calendar edit was not applied");
        f.Seed();
        var saved = await f.Persistence.ObserveSaveAsync(f.Owner, Fixture.Id, 2, default);
        Check(ReferenceEquals(saved.CanonicalResult, f.Spy.LastSave) && saved.CanonicalResult?.Success == true
            && !saved.RefusedBeforeDispatch && f.Spy.Saves == 1 && f.Spy.Snapshot.SavedRevision == 2,
            $"Canonical save result was lost or another save was sent (refused={saved.RefusedBeforeDispatch}, canonical={saved.CanonicalResult}, calls={f.Spy.Saves}, savedRevision={f.Spy.Snapshot.SavedRevision}, error={f.Presenter.State.Error})");
    }

    private static async Task ChangedOwner()
    {
        using var f = new Fixture();
        var request = await f.CalendarRequest();
        f.Spy.CurrentOwner = f.Owner with { TransitionRevision = f.Owner.TransitionRevision + 1 };
        await f.Presenter.ApplyCareerCalendarAddAsync(request, default);
        Check(!f.Presenter.WizardMutationDispatched && f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Rejected
            && f.Spy.Applies == 0 && f.Spy.Replacements == 0 && f.Spy.Snapshot.ContentRevision == 1,
            "Changed owner dispatched or retained stale success");
    }

    private static async Task TypedReceipt()
    {
        using var f = new Fixture();
        var request = await f.CalendarRequest();
        f.Presenter.CalendarMutationResultObserved += (_, _) => throw new IOException("optional observer failed");
        await f.Presenter.ApplyCareerCalendarAddAsync(request, default);
        Check(f.Presenter.WizardMutationDispatched && f.Presenter.LastWizardMutationResult?.Applied == true,
            "Typed receipt was not observed");
        Check(f.Spy.Applies == 1 && f.Spy.Replacements == 0 && f.Spy.DispatchedOwner == f.Owner,
            "Typed dispatch lost original authority or used fallback");
        var action = f.Spy.LastRequest!.Action as WorkspaceCalendarAdd;
        Check(action is not null && action.NewIdentity == request.NewIdentity, "Public Calendar action was not forwarded");
        var receipt = f.Presenter.LastWizardMutationResult!.Receipt!;
        Check(receipt.OperationId == f.Presenter.LastWizardMutationRequest!.OperationId
            && receipt.OwnerId == f.Owner.Owner.NormalizedValue && receipt.WorkspaceId == Fixture.Id
            && receipt.CommandDigest == WorkspaceWizardTransaction.RequestDigest(f.Spy.LastRequest), "Receipt binding was lost");
    }

    private static async Task MismatchedReceipts()
    {
        foreach (string defect in new[] { "owner", "workspace", "operation", "revision", "command", "receipt", "missing" })
        {
            using var f = new Fixture();
            f.Spy.ReceiptDefect = defect;
            await f.Presenter.ApplyCareerCalendarAddAsync(await f.CalendarRequest(), default);
            Check(f.Presenter.WizardMutationDispatched && f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown
                && f.Spy.Applies == 1 && f.Spy.Replacements == 0, "Mismatched receipt accepted or replayed: " + defect);
        }
    }

    private static async Task NotFoundRecovery()
    {
        using var f = new Fixture();
        f.Spy.InterruptAtDispatch = true;
        var request = await f.CalendarRequest();
        await f.Presenter.ApplyCareerCalendarAddAsync(request, default);
        var pending = f.Presenter.LastWizardMutationRequest;
        Check(f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown && pending is not null,
            "Dispatch interruption was assumed safe");
        f.Presenter.ResetWizardMutationObservation();
        Check(ReferenceEquals(pending, f.Presenter.LastWizardMutationRequest), "Reset erased unknown identity");
        await f.Presenter.ApplyCareerCalendarAddAsync(request, default);
        Check(f.Spy.Applies == 1 && f.Spy.Replacements == 0, "Unknown write was replayed");
        var result = await f.Presenter.LookupWizardMutationAsync(pending!, default, f.Owner.Owner.NormalizedValue);
        Check(result.Outcome == WorkspaceWizardOutcome.NotFound && f.Spy.Lookups == 1
            && f.Spy.Snapshot.ContentRevision == 1, "NotFound lookup wrote or fabricated confirmation");
        f.Presenter.ResetWizardMutationObservation();
        Check(f.Presenter.LastWizardMutationRequest is null && f.Presenter.LastWizardMutationResult is null
            && !f.Presenter.WizardMutationDispatched, "Conclusive absence did not settle observation");
    }

    private static async Task ReceiptRecovery()
    {
        using var f = new Fixture();
        f.Spy.LoseResponse = true;
        await f.Presenter.ApplyCareerCalendarAddAsync(await f.CalendarRequest(), default);
        var pending = f.Presenter.LastWizardMutationRequest!;
        var displayed = f.Presenter.State;
        Check(f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown, "Lost response became success");
        var wrongOwner = await f.Presenter.LookupWizardMutationAsync(pending, default, "foreign");
        Check(!wrongOwner.Applied && f.Spy.Lookups == 0, "Foreign owner lookup dispatched");
        var unrelated = await f.Presenter.LookupWizardMutationAsync(pending with { OperationId = Guid.NewGuid() }, default);
        Check(!unrelated.Applied && f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown,
            "Unrelated lookup erased pending identity");
        var result = await f.Presenter.LookupWizardMutationAsync(pending, default, f.Owner.Owner.NormalizedValue);
        Check(result.Applied && result.Receipt?.OperationId == pending.OperationId
            && f.Presenter.LastWizardMutationResult?.Applied == true, "Exact receipt did not settle pending operation");
        Check(f.Spy.Applies == 1 && f.Spy.Replacements == 0 && f.Spy.Saves == 0
            && ReferenceEquals(displayed, f.Presenter.State), "Lookup wrote, reloaded or adopted another revision");
        f.Presenter.ResetWizardMutationObservation();
        Check(f.Presenter.LastWizardMutationRequest is null, "Settled receipt could not reset");
    }

    private static async Task DispatchedLegacy()
    {
        using var f = new Fixture();
        f.Spy.Outcome = WorkspaceWizardOutcome.Legacy;
        f.Spy.NotifyLegacyDispatch = true;
        await f.Presenter.ApplyCareerCalendarAddAsync(await f.CalendarRequest(), default);
        Check(f.Presenter.LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown
            && f.Spy.Applies == 1 && f.Spy.Replacements == 0, "Dispatched Legacy selected a second write");
    }

    private static async Task SaveOutcomes()
    {
        using var f = new Fixture();
        foreach (var (owner, id, revision) in new[]
        {
            (f.Owner with { TransitionRevision = 99 }, Fixture.Id, 1L),
            (f.Owner, new CharacterWorkspaceId("foreign"), 1L),
            (f.Owner, Fixture.Id, 2L),
        })
        {
            var refused = await f.Persistence.ObserveSaveAsync(owner, id, revision, default);
            Check(refused.RefusedBeforeDispatch && refused.CanonicalResult is null && f.Spy.Saves == 0,
                "Superseded save was sent");
        }
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        var canceledSave = await f.Persistence.ObserveSaveAsync(f.Owner, Fixture.Id, 1, canceled.Token);
        Check(canceledSave.RefusedBeforeDispatch && f.Spy.Saves == 0, "Canceled save dispatched");
        f.Spy.FailSave = true;
        var failed = await f.Persistence.ObserveSaveAsync(f.Owner, Fixture.Id, 1, default);
        Check(!failed.RefusedBeforeDispatch && ReferenceEquals(failed.CanonicalResult, f.Spy.LastSave)
            && failed.CanonicalResult?.Success == false && f.Spy.Saves == 1, "Canonical failure became unknown or success");
        f.Spy.FailSave = false; f.Spy.LoseSave = true;
        var unknown = await f.Persistence.ObserveSaveAsync(f.Owner, Fixture.Id, 1, default);
        Check(!unknown.RefusedBeforeDispatch && unknown.CanonicalResult is null && f.Spy.Saves == 2,
            "Lost save fabricated a result or retried");
    }

    private static async Task RefreshGuards()
    {
        using var f = new Fixture();
        int reads = f.Spy.Reads;
        Check(!await f.Persistence.RefreshLocalSaveViewAsync(f.Owner with { TransitionRevision = 99 }, Fixture.Id, 1, default),
            "Foreign owner refreshed local view");
        f.Spy.Snapshot = f.Spy.Snapshot with { ContentRevision = 2 }; f.Seed();
        Check(!await f.Persistence.RefreshLocalSaveViewAsync(f.Owner, Fixture.Id, 2, default) && f.Spy.Reads == reads,
            "Dirty local view was read or replaced");
    }

    private sealed class Fixture : IDisposable
    {
        public static readonly CharacterWorkspaceId Id = new("common-wizard-test");
        public readonly OwnerContextStamp Owner = new(new OwnerScope("wizard-owner"), "session", 1);
        public readonly WizardObservationClientSpy Spy;
        public readonly CharacterOverviewPresenter Presenter;
        private readonly WorkspaceSessionPresenter session = new(new WorkspaceSessionManager());
        public IOwnerBoundWorkspacePersistencePresenter Persistence => Presenter;

        public Fixture()
        {
            var client = DispatchProxy.Create<IWizardObservationTestClient, WizardObservationClientSpy>();
            Spy = (WizardObservationClientSpy)client;
            Spy.CurrentOwner = Owner;
            Spy.Snapshot = new(Id, new WorkspaceDocument("<character><name>Test</name><created>True</created><calendar/></character>", "sr5"),
                DateTimeOffset.UnixEpoch, 1, 1);
            var operations = new WorkspaceOperationCoordinator(); operations.SetActiveWorkspace(Id);
            Presenter = new(client, workspaceSessionPresenter: session, workspaceOperationCoordinator: operations);
            Operations = operations;
            Seed();
        }
        private readonly WorkspaceOperationCoordinator Operations;

        public void Seed()
        {
            // Optional view loading can invalidate the old activation. Seeding a
            // displayed fixture must establish the same active-operation scope.
            Operations.SetActiveWorkspace(Id);
            var saved = Spy.Snapshot;
            OpenWorkspaceState open = new(Id, "Test", "", DateTimeOffset.UnixEpoch, "sr5", saved.ContentRevision, saved.SavedRevision);
            WorkspaceSessionState state = new(Id, [open], []) { OwnerContext = Owner };
            typeof(WorkspaceSessionPresenter).GetProperty(nameof(WorkspaceSessionPresenter.State))!.SetValue(session, state);
            typeof(CharacterOverviewPresenter).GetProperty(nameof(CharacterOverviewPresenter.State))!.SetValue(Presenter,
                CharacterOverviewState.Empty with { WorkspaceId = Id, OpenWorkspaces = [open], Session = state, DisplayOwnerContext = Owner });
        }

        public async Task<CareerCalendarAddRequest> CalendarRequest()
        {
            var editor = await Presenter.PrepareCareerCalendarEditAsync(default);
            Check(editor is not null, Presenter.State.Error ?? "Calendar editor missing");
            return new(Id, Spy.Snapshot.ContentRevision, editor!.CalendarRevision, editor.SourceAuthorityDigest,
                new(Guid.Parse("83e60b4b-2e12-4ca1-bd1c-27cfc03c2750")), 2080, 1);
        }

        public void Dispose() { Presenter.Dispose(); Operations.Dispose(); }
    }
}

public interface IWizardObservationTestClient : IChummerClient, IWorkspaceWizardMutationClient,
    IOwnerBoundWorkspaceMutationClient, IOwnerBoundWorkspacePersistenceClient { }

public class WizardObservationClientSpy : DispatchProxy
{
    public OwnerContextStamp CurrentOwner, DispatchedOwner;
    public WorkspaceDocumentSnapshot Snapshot = null!;
    public WorkspaceWizardRequest? LastRequest;
    public WorkspaceWizardReceipt? SavedReceipt;
    public CommandResult<WorkspaceSaveReceipt>? LastSave;
    public WorkspaceWizardOutcome Outcome = WorkspaceWizardOutcome.Applied;
    public string? ReceiptDefect;
    public bool NotifyLegacyDispatch, InterruptAtDispatch, LoseResponse, FailSave, LoseSave;
    public int Reads, Applies, Lookups, Replacements, Saves;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "CaptureOwnerContext": return CurrentOwner;
            case "get_UsesTypedWizardMutations": return true;
            case "GetWorkspaceAsync": Reads++; return Task.FromResult(new CommandResult<WorkspaceDocumentSnapshot>(true, Snapshot, null));
            case "ApplyWizardMutationAsync": return Apply(args!);
            case "LookupWizardMutationAsync":
                Lookups++;
                var request = (WorkspaceWizardRequest)args![1]!;
                return Task.FromResult(SavedReceipt is { } receipt && receipt.OperationId == request.OperationId
                    ? new WorkspaceWizardResult(WorkspaceWizardOutcome.Replayed, Receipt: receipt)
                    : new WorkspaceWizardResult(WorkspaceWizardOutcome.NotFound));
            case "ReplaceWorkspaceDocumentAsync":
                Replacements++;
                args!.OfType<Action>().SingleOrDefault()?.Invoke();
                Snapshot = Snapshot with { Document = args!.OfType<WorkspaceDocument>().Single(), ContentRevision = Snapshot.ContentRevision + 1 };
                return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(true,
                    new(Snapshot.Id, Snapshot.ContentRevision, Snapshot.SavedRevision), null));
            case "SaveAsync":
                Saves++;
                if (LoseSave) throw new IOException("Injected lost save response");
                if (!FailSave) Snapshot = Snapshot with { SavedRevision = Snapshot.ContentRevision };
                LastSave = FailSave ? new(false, null, "Injected canonical failure", WorkspaceOperationOutcome.Unavailable)
                    : new(true, new(Snapshot.Id, Snapshot.Document.Content.Length, "sr5",
                        ContentRevision: Snapshot.ContentRevision, SavedRevision: Snapshot.SavedRevision), null);
                return Task.FromResult(LastSave);
            default: throw new NotSupportedException("Optional view follow-up outside this focused client: " + method.Name);
        }
    }

    private Task<WorkspaceWizardResult> Apply(object?[] args)
    {
        Applies++; DispatchedOwner = (OwnerContextStamp)args[0]!; LastRequest = (WorkspaceWizardRequest)args[1]!;
        if (Outcome == WorkspaceWizardOutcome.Legacy && !NotifyLegacyDispatch)
            return Task.FromResult(new WorkspaceWizardResult(Outcome));
        ((Action)args[2]!)();
        if (InterruptAtDispatch) throw new IOException("Injected interruption after dispatch notification");
        if (Outcome == WorkspaceWizardOutcome.Legacy) return Task.FromResult(new WorkspaceWizardResult(Outcome));
        var receipt = new WorkspaceWizardReceipt(Snapshot.Id, CurrentOwner.Owner.NormalizedValue, LastRequest.OperationId,
            WorkspaceWizardTransaction.RequestDigest(LastRequest), Snapshot.ContentRevision, Snapshot.ContentRevision + 1,
            WorkspaceWizardTransaction.Hash(Snapshot.Document.Content), null, "");
        receipt = receipt with { ReceiptDigest = WorkspaceWizardTransaction.Hash(receipt) };
        SavedReceipt = receipt;
        Snapshot = Snapshot with { ContentRevision = receipt.CommittedRevision, SavedRevision = receipt.CommittedRevision,
            Document = Snapshot.Document with { State = Snapshot.Document.State with
                { AuxiliaryState = Snapshot.Document.AuxiliaryState with { WorkspaceWizardReceipts = [receipt] } } } };
        if (LoseResponse) throw new IOException("Injected lost response after in-memory commit");
        receipt = ReceiptDefect switch
        {
            "owner" => receipt with { OwnerId = "foreign" },
            "workspace" => receipt with { WorkspaceId = new("foreign") },
            "operation" => receipt with { OperationId = Guid.NewGuid() },
            "revision" => receipt with { PreviousRevision = 99 },
            "command" => receipt with { CommandDigest = new('0', 64) },
            "receipt" => receipt with { ReceiptDigest = new('0', 64) },
            "missing" => null,
            _ => receipt,
        };
        return Task.FromResult(new WorkspaceWizardResult(Outcome, Receipt: receipt));
    }
}
