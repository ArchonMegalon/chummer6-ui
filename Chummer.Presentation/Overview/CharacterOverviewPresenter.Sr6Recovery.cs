using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    private const string Sr6RecoveryStorageError =
        "The advancement recovery record could not be safely read or saved. Further purchases are blocked; keep the recovery data for review.";
    private const string Sr6RecoveryUnresolvedError =
        "The advancement stays held for recovery. Reopen this runner with the original account to check its receipt; further purchases remain blocked.";

    /// <summary>The pending entry for this displayed owner/workspace, never a global slot.</summary>
    public Sr6CareerAttributePendingRecovery? PendingSr6Recovery
    {
        get
        {
            if (State.WorkspaceId is not { } id || State.DisplayOwnerContext is not { } owner
                || !IsOriginalPersistenceOwnerCurrent(owner)) return null;
            return _sr6CareerAttributeRecoveryStore.TryRead(owner.Owner, id, out var pending) ? pending : null;
        }
    }

    private bool IsSr6RecoveryDisplayCurrent(CharacterOverviewState original, OwnerContextStamp owner, long generation)
        => IsDisplayGenerationCurrent(generation) && State.WorkspaceId == original.WorkspaceId
            && State.ContentRevision == original.ContentRevision && IsOriginalPersistenceOwnerCurrent(owner);

    private void PublishSr6RecoveryError(CharacterOverviewState original, OwnerContextStamp owner, long generation, string error)
    {
        if (IsSr6RecoveryDisplayCurrent(original, owner, generation))
            TryPublishDisplayTransition(generation, State with { Error = error }, original);
    }

    private bool TryCaptureSr6RecoveryOwner(OwnerContextStamp expectedIdentity, out OwnerContextStamp fresh)
    {
        fresh = default;
        if (_client is not IOwnerBoundWorkspaceMutationClient bound) return false;
        try
        {
            fresh = bound.CaptureOwnerContext();
            // Scope includes trusted-local identity. A same-name account is not
            // permission to read the trusted local store. Core still admits a
            // fresh live lease when Lookup actually executes.
            return fresh.IsValid && fresh.Owner == expectedIdentity.Owner && State.DisplayOwnerContext == fresh;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<bool> CanPrepareSr6AdvancementAsync(CharacterOverviewState state, CancellationToken ct)
    {
        if (state.WorkspaceId is not { } id || state.DisplayOwnerContext is not { } displayed
            || !TryCaptureSr6RecoveryOwner(displayed, out var fresh))
        {
            Publish(State with { Error = "Reload this runner with its original account before advancing an attribute." });
            return false;
        }
        long generation = CaptureDisplayGeneration();
        if (!_sr6CareerAttributeRecoveryStore.TryRead(fresh.Owner, id, out var pending))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return false;
        }
        if (pending is null) return IsSr6RecoveryDisplayCurrent(state, fresh, generation);
        await RecoverPendingSr6AdvancementAsync(state, fresh, generation, ct).ConfigureAwait(false);
        // This gesture was a recovery probe, including when it succeeded. Never
        // turn an uncertain purchase into a quote or a new purchase implicitly.
        return false;
    }

    private async Task RecoverSr6AdvancementOnOpenAsync(long generation, CancellationToken ct)
    {
        CharacterOverviewState state = State;
        // The durable command identifies the SR6 operation. The optional active
        // tab/session projection may not yet be populated when a runner opens.
        if (!IsDisplayGenerationCurrent(generation)
            || state.WorkspaceId is not { } id || state.DisplayOwnerContext is not { } displayed
            || !TryCaptureSr6RecoveryOwner(displayed, out var fresh)) return;
        if (!_sr6CareerAttributeRecoveryStore.TryRead(fresh.Owner, id, out var pending))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return;
        }
        if (pending is not null) await RecoverPendingSr6AdvancementAsync(state, fresh, generation, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Fresh authorization for the original owner; read-only Lookup of the exact
    /// durable command, regardless of later character revisions. The parameter
    /// identifies the expected owner only; its old authority is never reused.
    /// </summary>
    public Task<Sr6CareerAttributeReceipt?> RecoverPendingSr6AdvancementAsync(OwnerContextStamp owner, CancellationToken ct)
        => RecoverPendingSr6AdvancementAsync(State, owner, CaptureDisplayGeneration(), ct);

    /// <summary>
    /// Exact-operation timeout reconciliation for a caller that retained the
    /// complete pre-Apply command of the pressed dialog. The pending record of
    /// the RETAINED workspace is verified against that command - valid, same
    /// owner scope, same workspace, same full command digest - BEFORE any
    /// Lookup or clear runs. A switched workspace or a replaced intent can
    /// therefore never cause another operation's record to be looked up or
    /// cleared; mismatches leave every record untouched. Fresh authorization
    /// is captured live from the current owner context; the retained stamp's
    /// old authority is never reused.
    /// </summary>
    public Task<Sr6CareerAttributeReceipt?> RecoverPendingSr6AdvancementAsync(
        OwnerContextStamp owner,
        CharacterWorkspaceId workspace,
        Sr6CareerAttributeCommand command,
        CancellationToken ct)
        => RecoverExactSr6PendingAsync(State, owner, workspace, command, CaptureDisplayGeneration(), ct);

    private async Task<Sr6CareerAttributeReceipt?> RecoverExactSr6PendingAsync(
        CharacterOverviewState state,
        OwnerContextStamp owner,
        CharacterWorkspaceId workspace,
        Sr6CareerAttributeCommand command,
        long generation,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        if (command is null || !Sr6CareerAttributeIntegrity.IsConfirmed(command)
            || command.Quote.WorkspaceId != workspace)
        {
            PublishSr6RecoveryError(state, owner, generation, Sr6RecoveryUnresolvedError);
            return null;
        }
        if (!TryCaptureSr6RecoveryOwner(owner, out var fresh)) return null;
        if (!_sr6CareerAttributeRecoveryStore.TryRead(fresh.Owner, workspace, out var pending))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return null;
        }
        if (pending is null) return null;
        if (!pending.IsValid || !pending.BelongsTo(fresh.Owner, workspace)
            || pending.CommandDigest != Sr6CareerAttributeIntegrity.Digest(command))
        {
            // A different operation incarnation holds this workspace's
            // recovery slot. Refuse BEFORE any Lookup or clear: the stored
            // record stays exactly as it is, and no command but the retained
            // one is ever sent to Lookup.
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryUnresolvedError);
            return null;
        }
        if (!IsSr6RecoveryDisplayCurrent(state, fresh, generation)) return null;
        Sr6CareerAttributeReceipt? receipt;
        try
        {
            receipt = await _client.LookupSr6CareerAttributeAsync(fresh, command, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryUnresolvedError);
            return null;
        }
        if (!pending.MatchesReceipt(receipt))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryUnresolvedError);
            return null;
        }
        // The receipt can resolve the original entry after a display transition,
        // but cannot clear another owner/workspace or a newer intent incarnation.
        if (!_sr6CareerAttributeRecoveryStore.TryClear(pending))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return null;
        }
        if (IsSr6RecoveryDisplayCurrent(state, fresh, generation))
            TryPublishDisplayTransition(generation, State with
            {
                Error = null,
                Notice = "The held advancement was confirmed. Reload the runner to review its current values."
            }, state);
        return receipt;
    }
    private async Task<Sr6CareerAttributeReceipt?> RecoverPendingSr6AdvancementAsync(
        CharacterOverviewState state, OwnerContextStamp owner, long generation, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        if (state.WorkspaceId is not { } id || !TryCaptureSr6RecoveryOwner(owner, out var fresh)) return null;
        if (!_sr6CareerAttributeRecoveryStore.TryRead(fresh.Owner, id, out var pending))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return null;
        }
        if (pending is null) return null;
        if (!pending.IsValid || !pending.BelongsTo(fresh.Owner, id))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return null;
        }
        if (!IsSr6RecoveryDisplayCurrent(state, fresh, generation)) return null;
        Sr6CareerAttributeReceipt? receipt;
        try
        {
            receipt = await _client.LookupSr6CareerAttributeAsync(fresh, pending.Command, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryUnresolvedError);
            return null;
        }
        if (!pending.MatchesReceipt(receipt))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryUnresolvedError);
            return null;
        }
        // The receipt can resolve the original entry after a display transition,
        // but cannot clear another owner/workspace or a newer intent incarnation.
        if (!_sr6CareerAttributeRecoveryStore.TryClear(pending))
        {
            PublishSr6RecoveryError(state, fresh, generation, Sr6RecoveryStorageError);
            return null;
        }
        if (IsSr6RecoveryDisplayCurrent(state, fresh, generation))
            TryPublishDisplayTransition(generation, State with
            {
                Error = null,
                Notice = "The held advancement was confirmed. Reload the runner to review its current values."
            }, state);
        return receipt;
    }
    /// <summary>
    /// Gen39: gear-purchase counterpart of the SR6 on-open probe. Reads the
    /// owner/workspace-scoped pending gear intent, reconciles it through a
    /// read-only owner-fresh Lookup, and clears it only on a digest-valid,
    /// matching receipt. Storage unavailability is reported, never repaired.
    /// </summary>
    private async Task RecoverGearPurchaseOnOpenAsync(long generation, CancellationToken ct)
    {
        CharacterOverviewState state = State;
        if (!IsDisplayGenerationCurrent(generation)
            || state.WorkspaceId is not { } id || state.DisplayOwnerContext is not { } displayed
            || !TryCaptureSr6RecoveryOwner(displayed, out var fresh)) return;
        if (_gearPurchaseCoordinator is not { } coordinator) return;
        CharacterCareerGearPurchaseResult reconciled;
        try
        {
            reconciled = coordinator.Recover(fresh, id);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Publish(State with { Error = "Gear purchase recovery unavailable: " + error.Message });
            return;
        }
        if (reconciled.Outcome is CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed
            && reconciled.Receipt is not null)
        {
            // The purchase completed while the UI was away; surface its receipt
            // without replaying anything. A bounded reload keeps the visible
            // balance/revision consistent with the committed dossier.
            await CompleteGearPurchasePostCommitAsync(reconciled, id, ct).ConfigureAwait(false);
            return;
        }
        if (reconciled.Outcome is CharacterCareerGearPurchaseOutcome.UnknownOutcome or CharacterCareerGearPurchaseOutcome.Unavailable
            or CharacterCareerGearPurchaseOutcome.Corrupt)
        {
            Publish(State with { Error = "Gear purchase outcome stays unresolved; it remains durable for review. Error: " + (reconciled.Error ?? "none") });
            return;
        }
        // Gen40 item 1: NotFound has two meanings, distinguished read-only:
        // no durable intent = an ordinary open, stays silent; a durable intent
        // whose Core lookup proves the write never landed = an interrupted
        // purchase the user must SEE. The notice names the operation and
        // states funds/inventory are untouched; it never replays anything.
        if (reconciled.Outcome is CharacterCareerGearPurchaseOutcome.NotFound
            && coordinator.TryPeekPendingIntent(fresh, id, out var peeked)
            && peeked is not null && peeked.IsValid
            && peeked.BelongsTo(fresh.Owner, id))
        {
            Publish(State with
            {
                Error = "An interrupted gear purchase (operation " + peeked.Command.Request.OperationId
                    + ") has no committed result. Funds and inventory are untouched; it stays durable for review."
            });
        }
    }
}

