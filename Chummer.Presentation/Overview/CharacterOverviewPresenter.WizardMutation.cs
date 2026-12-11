using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation.Overview;

public interface ICharacterOverviewWizardMutationPresenter
{
    event Action<WorkspaceWizardRequest, WorkspaceWizardResult>? CalendarMutationResultObserved;
    bool WizardMutationDispatched { get; }
    WorkspaceWizardResult? LastWizardMutationResult { get; }
    void ResetWizardMutationObservation();
    Task<WorkspaceWizardResult> LookupWizardMutationAsync(WorkspaceWizardRequest request,
        CancellationToken ct, string? expectedOwnerId = null);
}

public sealed partial class CharacterOverviewPresenter : ICharacterOverviewWizardMutationPresenter
{
    private readonly object _wizardObservationGate = new();
    private bool _wizardMutationActive;
    private OwnerContextStamp? _lastWizardMutationOwner;
    public event Action<WorkspaceWizardRequest, WorkspaceWizardResult>? CalendarMutationResultObserved;
    public bool WizardMutationDispatched { get; private set; }
    public WorkspaceWizardResult? LastWizardMutationResult { get; private set; }
    public WorkspaceWizardRequest? LastWizardMutationRequest { get; private set; }

    public void ResetWizardMutationObservation()
    {
        lock (_wizardObservationGate)
        {
            // A reset is not evidence that an interrupted write failed.
            if (_wizardMutationActive || LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown)
                return;
            LastWizardMutationResult = null;
            LastWizardMutationRequest = null;
            _lastWizardMutationOwner = null;
            WizardMutationDispatched = false;
        }
    }

    private static WorkspaceWizardResult WizardRefused(string message)
        => new(WorkspaceWizardOutcome.Rejected, Error: message);

    private void BeginWizardMutationObservation()
    {
        lock (_wizardObservationGate)
        {
            if (_wizardMutationActive || LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown)
                return;
            WizardMutationDispatched = false;
            LastWizardMutationRequest = null;
            _lastWizardMutationOwner = null;
            LastWizardMutationResult = WizardRefused("The action did not reach dispatch.");
        }
    }

    private static bool MatchesWizardReceipt(WorkspaceWizardResult result, WorkspaceWizardRequest request,
        OwnerContextStamp owner)
        => !result.Applied || result.Receipt is { } receipt
            && receipt.WorkspaceId == request.WorkspaceId
            && receipt.OwnerId == owner.Owner.NormalizedValue
            && receipt.OperationId == request.OperationId
            && receipt.PreviousRevision == request.ExpectedContentRevision
            && receipt.CommandDigest == WorkspaceWizardTransaction.RequestDigest(request)
            && WorkspaceWizardTransaction.ValidLedger(request.WorkspaceId, receipt.CommittedRevision, [receipt]);

    public async Task<WorkspaceWizardResult> LookupWizardMutationAsync(WorkspaceWizardRequest request,
        CancellationToken ct, string? expectedOwnerId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        CharacterOverviewState captured = State;
        long generation = CaptureDisplayGeneration();
        if (_client is not IWorkspaceWizardMutationClient { UsesTypedWizardMutations: true } typed
            || captured.DisplayOwnerContext is not { IsValid: true } owner
            || expectedOwnerId is not null && expectedOwnerId != owner.Owner.NormalizedValue
            || captured.WorkspaceId != request.WorkspaceId || !WorkspaceWizardTransaction.Valid(request))
            return WizardRefused("The current owner or runner cannot recover this operation.");

        bool Current() => IsDisplayGenerationCurrent(generation)
            && IsOriginalPersistenceOwnerCurrent(owner) && State.WorkspaceId == captured.WorkspaceId
            && State.ContentRevision == captured.ContentRevision && State.SavedRevision == captured.SavedRevision;
        if (!Current()) return WizardRefused("The current owner or runner changed before lookup.");
        var result = await typed.LookupWizardMutationAsync(owner, request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!Current() || !MatchesWizardReceipt(result, request, owner))
            return WizardRefused("The saved operation could not be verified for this owner and runner.");

        lock (_wizardObservationGate)
        {
            if (!_wizardMutationActive && LastWizardMutationRequest is { } pending
                && _lastWizardMutationOwner?.Owner == owner.Owner
                && pending.OperationId == request.OperationId && pending.WorkspaceId == request.WorkspaceId
                && WorkspaceWizardTransaction.RequestDigest(pending) == WorkspaceWizardTransaction.RequestDigest(request)
                && (result.Applied || result.Outcome == WorkspaceWizardOutcome.NotFound
                    && captured.ContentRevision == request.ExpectedContentRevision
                    && captured.SavedRevision == request.ExpectedContentRevision))
                LastWizardMutationResult = result;
        }
        // Historical receipt lookup never writes, reloads or adopts a newer displayed revision.
        return result;
    }

    private async Task<WorkspaceWizardResult> DispatchWizardMutationAsync(IWorkspaceWizardMutationClient client,
        OwnerContextStamp owner, WorkspaceWizardRequest request, Action? onDispatch, CancellationToken ct)
    {
        request = WorkspaceWizardTransaction.Freeze(request);
        lock (_wizardObservationGate)
        {
            if (_wizardMutationActive || LastWizardMutationResult?.Outcome == WorkspaceWizardOutcome.Unknown)
                return WizardRefused("Recover the pending wizard receipt before another action.");
            _wizardMutationActive = true;
            WizardMutationDispatched = false;
            LastWizardMutationRequest = request;
            _lastWizardMutationOwner = owner;
            LastWizardMutationResult = WizardRefused("The action did not reach dispatch.");
        }
        try
        {
            var result = await client.ApplyWizardMutationAsync(owner, request, () =>
            {
                lock (_wizardObservationGate)
                {
                    WizardMutationDispatched = true;
                    LastWizardMutationResult = new(WorkspaceWizardOutcome.Unknown,
                        Error: "Recover this operation's receipt before another action.");
                }
                onDispatch?.Invoke();
            }, ct).ConfigureAwait(false);
            if (result.Outcome == WorkspaceWizardOutcome.Legacy && WizardMutationDispatched)
                result = new(WorkspaceWizardOutcome.Unknown, Error: "A dispatched wizard cannot fall back to another write.");
            if (!MatchesWizardReceipt(result, request, owner))
                result = new(WorkspaceWizardOutcome.Unknown, Error: "The returned receipt did not match the wizard request.");
            lock (_wizardObservationGate) LastWizardMutationResult = result;
            if (request.Action is WorkspaceCalendarAdd or WorkspaceCalendarEdit or WorkspaceCalendarDelete)
            {
                // Observation cannot change a joined canonical result or trigger a repeated write.
                foreach (var observer in CalendarMutationResultObserved?.GetInvocationList() ?? [])
                    try { ((Action<WorkspaceWizardRequest, WorkspaceWizardResult>)observer)(request, result); }
                    catch (Exception error) when (error is not OutOfMemoryException) { }
            }
            return result;
        }
        finally
        {
            lock (_wizardObservationGate) _wizardMutationActive = false;
        }
    }

    private async Task<(CommandResult<WorkspaceRevisionReceipt>? Result, WorkspaceDocument? Document)>
        TryApplyTypedWizardMutationAsync(WorkspaceWizardAction action, OwnerContextStamp? owner,
            CharacterWorkspaceId workspaceId, long revision, Action? onDispatch, CancellationToken ct)
    {
        if (_client is not IWorkspaceWizardMutationClient { UsesTypedWizardMutations: true } typed) return (null, null);
        if (owner is not { IsValid: true } original || !IsOriginalPersistenceOwnerCurrent(original))
            return (new(false, null, "The wizard owner changed before dispatch.", WorkspaceOperationOutcome.Conflict), null);
        var request = new WorkspaceWizardRequest(workspaceId, revision,
            WorkspaceWizardTransaction.OperationIdentity(workspaceId, revision, action), action);
        var result = await DispatchWizardMutationAsync(typed, original, request, onDispatch, ct).ConfigureAwait(false);
        if (result.Outcome == WorkspaceWizardOutcome.Legacy)
        {
            // Condition correction has its own typed unbound authority in Core.
            // A client that cannot supply it must never select XML replacement.
            if (action is WorkspaceConditionCorrection)
                return (new(false, null, "Typed condition correction is unavailable. Reopen before editing.",
                    WorkspaceOperationOutcome.Unavailable), null);
            // Only Core's admitted unbound result selects the existing Windows-compatible path.
            ResetWizardMutationObservation();
            return (null, null);
        }
        if (!result.Applied || result.Receipt is not { } receipt)
            return (new(false, null, result.Error ?? "Recover the wizard operation before retrying.",
                WorkspaceOperationOutcome.Unavailable), null);

        WorkspaceDocument? document = null;
        using var budget = new CancellationTokenSource(PostCommitRecoveryBudget);
        try
        {
            var after = await ((IOwnerBoundWorkspaceMutationClient)_client)
                .GetWorkspaceAsync(original, workspaceId, budget.Token).ConfigureAwait(false);
            if (after.Success && after.Value is { } snapshot && snapshot.Id == workspaceId
                && snapshot.ContentRevision == receipt.CommittedRevision && snapshot.SavedRevision == receipt.CommittedRevision
                && WorkspaceWizardTransaction.Hash(snapshot.Document.Content) == receipt.PayloadDigest
                && WorkspaceWizardTransaction.ValidLedger(workspaceId, snapshot.ContentRevision,
                    snapshot.Document.AuxiliaryState.WorkspaceWizardReceipts)
                && snapshot.Document.AuxiliaryState.WorkspaceWizardReceipts?.Any(row =>
                    row.OperationId == receipt.OperationId && row.ReceiptDigest == receipt.ReceiptDigest) == true)
                document = snapshot.Document;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        return (new(true, new(workspaceId, receipt.CommittedRevision, receipt.CommittedRevision),
            null, WorkspaceOperationOutcome.Success), document);
    }
}
