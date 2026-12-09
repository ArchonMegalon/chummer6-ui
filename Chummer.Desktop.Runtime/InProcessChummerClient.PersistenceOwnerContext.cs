using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;

namespace Chummer.Desktop.Runtime;

public sealed partial class InProcessChummerClient : IOwnerBoundWorkspacePersistenceClient
{
    public Task<CommandResult<IReadOnlyList<WorkspaceStoreEntry>>> InspectLocalWorkspacesAsync(
        OwnerContextStamp originalOwner, CancellationToken ct)
        => _workspaceOperations.Execute(() => WithOwnerLease(originalOwner, owner =>
            _workspaceStore is IWorkspaceStoreInventory inventory
                ? owner.IsLocalSingleUser ? inventory.Inspect() : inventory.Inspect(owner)
                : new CommandResult<IReadOnlyList<WorkspaceStoreEntry>>(false, null,
                    "Complete original-owner inventory is unavailable.", WorkspaceOperationOutcome.Unavailable)), ct);

    public Task<CommandResult<WorkspaceMetadataResult>> UpdateMetadataAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId,
        long expectedContentRevision, UpdateWorkspaceMetadata command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _workspaceOperations.ExecuteCommitAsync(
            () => WithOwnerLease(originalOwner, owner =>
                _workspaceService.UpdateMetadata(owner, workspaceId, expectedContentRevision, command)),
            result => result.Success && result.Value is not null
                ? SynchronizeOriginalCommittedWorkspaceAsync(originalOwner, workspaceId)
                : Task.CompletedTask,
            ct);
    }

    public Task<CommandResult<WorkspaceSaveReceipt>> SaveAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId,
        long expectedContentRevision, CancellationToken ct)
        => _workspaceOperations.ExecuteCommitAsync(
            () => WithOwnerLease(originalOwner, owner =>
                _workspaceService.Save(owner, workspaceId, expectedContentRevision)),
            result => result.Success && result.Value is not null
                ? SynchronizeOriginalCommittedWorkspaceAsync(originalOwner, workspaceId)
                : Task.CompletedTask,
            ct);

    public Task<CommandResult<WorkspaceRevisionReceipt>> CloseWorkspaceAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId,
        long expectedContentRevision, CancellationToken ct)
        => _workspaceOperations.Execute(
            () => WithOwnerLease(originalOwner, owner =>
                _workspaceService.Close(owner, workspaceId, expectedContentRevision)), ct);

    private Task SynchronizeOriginalCommittedWorkspaceAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId)
        => SynchronizeCommittedWorkspaceAsync(originalOwner, workspaceId, allowUnbound: false);

    private readonly object _postCommitRoamingGate = new();
    private readonly CancellationTokenSource _postCommitRoamingLifetime = new();
    private readonly SerializedBackgroundExecutor _postCommitRoamingOperations = new();
    private long _postCommitRoamingGeneration;
    private bool _disposed;

    private async Task SynchronizeCommittedWorkspaceAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId, bool allowUnbound)
    {
        Task<DesktopWorkspaceRoamingResult> operation;
        lock (_postCommitRoamingGate)
        {
            if (_disposed) return;
            long generation = ++_postCommitRoamingGeneration;
            LastWorkspaceRoamingResult = new(DesktopWorkspaceRoamingOutcome.Unavailable, workspaceId);
            var budget = CancellationTokenSource.CreateLinkedTokenSource(_postCommitRoamingLifetime.Token);
            budget.CancelAfter(WorkspaceTransferHttpRetry.TransferBudget);
            // This queue owns the transfer beyond the caller's short observation.
            // Each dispatch retains the original owner stamp, and a later save
            // waits for the preceding transfer/recovery instead of overlapping it.
            operation = _postCommitRoamingOperations.ExecuteAsync(async () =>
            {
                using (budget)
                {
                    var result = new DesktopWorkspaceRoamingResult(DesktopWorkspaceRoamingOutcome.Unavailable, workspaceId);
                    try
                    {
                        budget.Token.ThrowIfCancellationRequested();
                        if (CaptureOwnerContext() != originalOwner) return result;
                        if (_workspaceRoamingSync is IOwnerBoundDesktopWorkspaceRoamingSync bound)
                            result = await bound.SynchronizeOutboundAsync(originalOwner, workspaceId, budget.Token).ConfigureAwait(false);
                        else if (allowUnbound)
                            result = await _workspaceRoamingSync.SynchronizeOutboundAsync(originalOwner.Owner, workspaceId, budget.Token).ConfigureAwait(false);
                        lock (_postCommitRoamingGate)
                        {
                            if (!_disposed && !budget.IsCancellationRequested
                                && generation == _postCommitRoamingGeneration && CaptureOwnerContext() == originalOwner)
                                LastWorkspaceRoamingResult = result;
                        }
                    }
                    catch (Exception ex) when (IsRecoverableRoamingFailure(ex))
                    {
                        // No automatic replay. The existing sync journal owns
                        // uncertain outcomes on the next explicit invocation.
                    }
                    return result;
                }
            }, CancellationToken.None);
        }
        try
        {
            // Timing out this wait never cancels the retained transfer. The local
            // commit receipt must return even if a remote implementation stalls.
            await operation.WaitAsync(_postCommitRoamingTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecoverableRoamingFailure(ex)) { }
    }

    public void Dispose()
    {
        lock (_postCommitRoamingGate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        // Cancellation must run outside the gate: transport callbacks may finish
        // synchronously and publish their last observation through that gate.
        _postCommitRoamingLifetime.Cancel();
        _postCommitRoamingLifetime.Dispose();
    }
}
