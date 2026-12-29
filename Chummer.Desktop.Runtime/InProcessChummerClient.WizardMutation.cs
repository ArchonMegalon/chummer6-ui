using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
namespace Chummer.Desktop.Runtime;

public sealed partial class InProcessChummerClient : IWorkspaceWizardMutationClient
{
    public bool UsesTypedWizardMutations => UsesLocalRosterMetadata;

    public Task<WorkspaceWizardAdvancementCatalog> ReadWizardAdvancementAsync(OwnerContextStamp owner, CharacterWorkspaceId id,
        long revision, bool attributes, CancellationToken cancellationToken)
        => _workspaceOperations.Execute(() =>
        {
            var owners = RequireOwnerLeaseAccessor();
            if (!owners.TryAcquire(owner,out var lease)) return Failed();
            using (lease)
                return lease is not null && lease.Stamp == owner && _workspaceService is IWorkspaceWizardMutationCapability typed
                    ? typed.ReadWizardAdvancement(owners,owner,lease,id,revision,attributes,cancellationToken) : Failed();
            WorkspaceWizardAdvancementCatalog Failed() => new(WorkspaceWizardOutcome.Rejected,id,revision,[],[],0,[],0,
                "The displayed owner or advancement authority changed.");
        }, cancellationToken);
    public Task<WorkspaceWizardResult> ApplyWizardMutationAsync(OwnerContextStamp owner, WorkspaceWizardRequest request,
        Action onDispatch, CancellationToken cancellationToken)
        => _workspaceOperations.ExecuteCommitAsync(() =>
        {
            var owners = RequireOwnerLeaseAccessor();
            if (!owners.TryAcquire(owner, out var lease)) return RefusedWizardOwner();
            using (lease)
            {
                if (lease is null || lease.Stamp != owner || _workspaceService is not IWorkspaceWizardMutationCapability typed)
                    return RefusedWizardOwner();
                using var pair = request.Action is WorkspaceConditionCorrection && typed is IWorkspaceConditionPreviewCapability conditions
                    ? conditions.BeginConditionPreview(owners, owner, lease, request, CancellationToken.None)
                    : null;
                var preview = pair is null
                    ? typed.PreviewWizardMutation(owners, owner, lease, request, CancellationToken.None)
                    : pair.Preview(CancellationToken.None);
                if (preview.Outcome != WorkspaceWizardOutcome.Available || preview.Command is null) return preview;
                onDispatch();
                return pair is null
                    ? typed.CommitWizardMutation(owners, owner, lease, preview.Command, CancellationToken.None)
                    : pair.Commit(preview.Command, CancellationToken.None);
            }
        }, result => result.Applied ? SynchronizeOriginalCommittedWorkspaceAsync(owner, request.WorkspaceId)
            : Task.CompletedTask, cancellationToken);

    public Task<WorkspaceWizardResult> LookupWizardMutationAsync(OwnerContextStamp owner, WorkspaceWizardRequest request,
        CancellationToken cancellationToken)
        => _workspaceOperations.Execute(() =>
        {
            var owners = RequireOwnerLeaseAccessor();
            if (!owners.TryAcquire(owner, out var lease)) return RefusedWizardOwner();
            using (lease)
                return lease is not null && lease.Stamp == owner && _workspaceService is IWorkspaceWizardMutationCapability typed
                    ? typed.LookupWizardMutation(owners, owner, lease, request, cancellationToken) : RefusedWizardOwner();
        }, cancellationToken);
    private static WorkspaceWizardResult RefusedWizardOwner() => new(WorkspaceWizardOutcome.Rejected,
        Error: "The displayed owner or typed wizard authority changed. Reopen the review.");
}
