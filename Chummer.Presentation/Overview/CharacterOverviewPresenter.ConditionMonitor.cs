using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public async Task ApplyConditionMonitorEditAsync(ConditionMonitorEditRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        CharacterOverviewState original = State;
        if (original.WorkspaceId is not { } id || original.ContentRevision <= 0)
        {
            Publish(State with { Error = "Reload the runner before editing condition damage." });
            return;
        }
        await ApplyConditionMonitorMutationAsync(request, original, id, original.ContentRevision,
            original.DisplayOwnerContext, null, operation.Token).ConfigureAwait(false);
    }

    public Task<CommandResult<WorkspaceRevisionReceipt>> ApplyConditionMonitorEditAsync(
        ConditionMonitorEditRequest request, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunOriginalPersistenceGestureAsync<WorkspaceRevisionReceipt>(expectedOwner, workspaceId,
            expectedContentRevision, async (original, observe) =>
            {
                using PresenterOperationLease operation = EnterPresenterOperation(ct);
                await ApplyConditionMonitorMutationAsync(request, original, workspaceId,
                    expectedContentRevision, expectedOwner, observe, operation.Token).ConfigureAwait(false);
            });
    }

    private sealed record ConditionReviewRead(OwnerContextStamp Owner, long Generation,
        CommandResult<WorkspaceDocumentSnapshot> Document);

    private async Task ApplyConditionMonitorMutationAsync(ConditionMonitorEditRequest request,
        CharacterOverviewState original, CharacterWorkspaceId id, long revision,
        OwnerContextStamp? owner, Action<CommandResult<WorkspaceRevisionReceipt>?>? observe,
        CancellationToken ct)
    {
        BeginWizardMutationObservation();
        long generation = CaptureDisplayGeneration();
        ConditionMonitorEditorState? monitor;
        WorkspaceWizardAction? typedAction = null;
        ConditionReviewRead? reviewRead = null;
        try
        {
            // Read the same Core projection used by the inspector. Its derived
            // values do not grant the XML editor authority over legacy counters.
            if (_client is IOwnerBoundWorkspaceProjectionClient bound)
            {
                var (section, document) = await WorkspaceSectionRenderer.RenderCheckedSectionAsync(
                    bound, original, "conditionmonitor", null, null, ct).ConfigureAwait(false);
                monitor = section.ActiveConditionMonitor;
                if (observe is not null && owner is { IsValid: true } stamp && original.DisplayOwnerContext == stamp)
                    reviewRead = new(stamp, generation, document);
            }
            else if (_client is IOwnerBoundWorkspaceMutationClient)
                throw new InvalidOperationException("Owner-bound condition projection is unavailable.");
            else
                monitor = ConditionMonitorEditorProjector.TryProject("conditionmonitor",
                    await _client.GetSectionAsync(id, "conditionmonitor", ct).ConfigureAwait(false));

            bool typed = _client is IWorkspaceWizardMutationClient { UsesTypedWizardMutations: true };
            if (monitor is not { CareerEditable: true }
                || (typed ? !monitor.SourceDerivedEditAvailable : !monitor.LegacySavedEditAvailable))
                throw new InvalidOperationException(
                    "Saved condition counters are unavailable for editing. Record damage in live Play and confirm the save before recovery.");
            if (!IsDisplayGenerationCurrent(generation)
                || State.WorkspaceId != id || State.ContentRevision != revision
                || !IsOriginalPersistenceOwnerCurrent(owner))
                throw new InvalidOperationException("The original account or runner changed. Reload before editing.");

            if (typed)
            {
                ConditionMonitorTrackState[] tracks = monitor.Tracks.Where(track => track.Track == request.Track).ToArray();
                if (original.SavedRevision != revision || revision == long.MaxValue
                    || request.Track is not (WorkspaceConditionMonitorTrack.Physical or WorkspaceConditionMonitorTrack.Stun)
                    || tracks.Length != 1 || monitor.Tracks.Any(track => track.ActsAsAlternateTrack)
                    || string.IsNullOrWhiteSpace(monitor.SourceAuthorityDigest))
                    throw new InvalidOperationException("Reopen a saved SR5 runner with ordinary condition tracks before editing.");
                ConditionMonitorTrackState track = tracks[0];
                if (track.EditableMaximum is <= 0 or > 1000 || track.Filled < 0 || track.Filled > track.EditableMaximum
                    || request.Filled < 0 || request.Filled > track.EditableMaximum || request.Filled == track.Filled)
                    throw new InvalidOperationException("Choose a changed damage value within the current condition track.");
                if (original.ActiveConditionMonitor is { } reviewed
                    && (reviewed.SourceAuthorityDigest != monitor.SourceAuthorityDigest
                        || reviewed.Tracks.Count(row => row == track) != 1))
                    throw new InvalidOperationException("The reviewed condition track changed. Reopen it before editing.");
                typedAction = new WorkspaceConditionCorrection(
                    request.Track == WorkspaceConditionMonitorTrack.Physical, track.Filled,
                    track.EditableMaximum, request.Filled, monitor.SourceAuthorityDigest, Confirmed: true);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or IOException
            or System.Text.Json.JsonException)
        {
            observe?.Invoke(new(false, null, error.Message, WorkspaceOperationOutcome.Unavailable));
            if (IsOriginalPersistenceOwnerCurrent(owner))
                TryPublishDisplayTransition(generation, State with { Error = error.Message }, original);
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(id, revision,
            xml => WorkspaceXmlMutationCatalog.ApplyConditionMonitorEdit(xml, request, monitor), ct,
            expectedOwner: owner,
            requiredRulesetId: typedAction is null ? null : "sr5",
            typedAction: typedAction,
            conditionReview: typedAction is WorkspaceConditionCorrection ? reviewRead : null,
            observeCanonical: result =>
            {
                // A missing, failed or mismatched receipt is never edit success.
                if (result.Success && (result.Value is not { } receipt || receipt.Id != id
                    || revision == long.MaxValue || receipt.ContentRevision != revision + 1
                    || (receipt.SavedRevision != original.SavedRevision
                        && receipt.SavedRevision != receipt.ContentRevision)))
                    result = new(false, null, "The condition edit has no matching persistence receipt. Reload before retrying.",
                        WorkspaceOperationOutcome.Unavailable);
                observe?.Invoke(result);
            }).ConfigureAwait(false);
    }
}
