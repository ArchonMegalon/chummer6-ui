using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public async Task<WorkspaceSaveObservation> ObserveSaveAsync(OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision, CancellationToken ct)
    {
        CharacterOverviewState originalState = State;
        if (ct.IsCancellationRequested || !originalOwner.IsValid || originalState.DisplayOwnerContext != originalOwner
            || originalState.WorkspaceId != workspaceId || expectedContentRevision <= 0
            || originalState.ContentRevision != expectedContentRevision
            || !IsOriginalPersistenceOwnerCurrent(originalOwner))
            return new(null, RefusedBeforeDispatch: true);

        CommandResult<WorkspaceSaveReceipt>? observed = null;
        try { await SaveCoreAsync(originalState, ct, result => observed = result).ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A joined result survives optional follow-up failure. No result remains unknown.
        }
        return new(observed);
    }

    public async Task<bool> RefreshLocalSaveViewAsync(OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision, CancellationToken ct)
    {
        CharacterOverviewState original = State;
        if (expectedContentRevision <= 0 || original.IsBusy || original.IsDirty || original.ConflictState is not null
            || original.PendingRecoveryExport is not null || original.ActiveDialog is not null
            || original.WorkspaceId != workspaceId || original.ContentRevision != expectedContentRevision
            || original.Session.OwnerContext != originalOwner || !IsOriginalPersistenceOwnerCurrent(originalOwner))
            return false;
        await LoadWorkspaceForOwnerAsync(workspaceId, originalOwner, ct, synchronizeShell: false).ConfigureAwait(false);
        return !ct.IsCancellationRequested && IsOriginalPersistenceOwnerCurrent(originalOwner)
            && State.WorkspaceId == workspaceId && State.ContentRevision == expectedContentRevision
            && !State.IsBusy && State.Error is null && !State.IsDirty
            && State.ConflictState is null && State.PendingRecoveryExport is null;
    }
}
