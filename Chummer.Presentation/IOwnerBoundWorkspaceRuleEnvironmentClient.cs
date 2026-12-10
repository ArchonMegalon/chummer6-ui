using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation;

public interface IOwnerBoundWorkspaceRuleEnvironmentClient
{
    Task<IReadOnlyList<WorkspaceRuleUpdateAlternative>> ListUpdateAlternativesAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<WorkspaceRuleUpdateAlternative>>([]);
    Task<WorkspaceRuleUpdatePreview> InspectUpdateAlternativeAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, CancellationToken ct)
        => Task.FromException<WorkspaceRuleUpdatePreview>(new NotSupportedException());
    Task<IWorkspaceRuleEnvironmentReview> ReviewUpdateAlternativeAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, CancellationToken ct)
        => Task.FromException<IWorkspaceRuleEnvironmentReview>(new NotSupportedException());
    Task<WorkspaceRuleEnvironmentExport> ExportAsync(OwnerContextStamp owner, CharacterWorkspaceId id, CancellationToken ct);
    Task<IWorkspaceRuleEnvironmentReview> ReviewAsync(OwnerContextStamp owner, ReadOnlyMemory<byte> bytes,
        WorkspaceRuleEnvironmentTransfer transfer, CancellationToken ct);
    Task<WorkspaceContinuationRestoreResult> ConfirmAsync(OwnerContextStamp owner,
        IWorkspaceRuleEnvironmentReview review, bool explicitlyConfirmed, CancellationToken ct);
    // A completed ordinary SR5 import only: never reconcile update journals,
    // resume a stage, confirm an import, or activate a historical snapshot.
    Task<WorkspaceContinuationRestoreResult> ReadCompletedPortableImportAsync(OwnerContextStamp owner,
        WorkspaceRuleEnvironmentTransfer original, Guid operationId, string admissionDigest, CancellationToken ct)
        => Task.FromResult(new WorkspaceContinuationRestoreResult(WorkspaceContinuationRestoreOutcome.Unavailable));
    Task<WorkspaceContinuationRestoreResult> RecoverAsync(OwnerContextStamp owner, CharacterWorkspaceId id,
        Guid operationId, string admissionDigest, CancellationToken ct);
}

// Optional local capability: hosts retain the pending original operation. A
// serialized witness does not grant admission or replace Core's current fences.
public interface IOwnerBoundWorkspaceRuleEnvironmentResumeClient
{
    Task<WorkspaceContinuationRestoreResult> ResumeOriginalMissingTargetAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, string admissionDigest, string closureDigest,
        OwnerContextStamp originalOwner, CancellationToken ct);
}

public sealed class WorkspaceRuleEnvironmentExport(WorkspaceRuleEnvironmentTransfer transfer,
    WorkspaceContinuationExport continuation, byte[] bytes) : IDisposable
{
    public WorkspaceRuleEnvironmentTransfer Transfer { get; } = transfer;
    public WorkspaceContinuationExport Continuation { get; } = continuation;
    public byte[] Bytes { get; } = bytes;
    public void Dispose() => System.Security.Cryptography.CryptographicOperations.ZeroMemory(Bytes);
    public override string ToString() => nameof(WorkspaceRuleEnvironmentExport);
}

public interface IWorkspaceRuleEnvironmentReview : IWorkspaceContinuationReview
{
    WorkspaceRuleUpdatePreview? UpdatePreview => null;
    WorkspaceCurrentRuleEnvironmentBinding? CurrentEnvironment => null;
    Chummer.Contracts.Characters.CharacterFileSummary? Character => null;
    WorkspaceContinuationExport Expected { get; }
    WorkspaceRuleEnvironmentTransfer Transfer { get; }
}
