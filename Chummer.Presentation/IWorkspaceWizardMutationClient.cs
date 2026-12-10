using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;
namespace Chummer.Presentation;

// Optional typed capability preserves existing IChummerClient implementations.
public interface IWorkspaceWizardMutationClient
{
    bool UsesTypedWizardMutations { get; }

    Task<WorkspaceWizardAdvancementCatalog> ReadWizardAdvancementAsync(OwnerContextStamp owner, CharacterWorkspaceId id,
        long revision, bool attributes, CancellationToken cancellationToken);
    Task<WorkspaceWizardResult> ApplyWizardMutationAsync(OwnerContextStamp owner, WorkspaceWizardRequest request,
        Action onDispatch, CancellationToken cancellationToken);
    Task<WorkspaceWizardResult> LookupWizardMutationAsync(OwnerContextStamp owner, WorkspaceWizardRequest request,
        CancellationToken cancellationToken);
}
