using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Session;
using Chummer.Presentation.Overview;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using System.Text.Json.Nodes;

namespace Chummer.Presentation;

/// <summary>One Play opening followed by at most one explicit equipment read.</summary>
public interface IOwnerBoundPlayEquipmentDisplayClient
{
    Task<IPlayEquipmentDisplay?> ObservePlayOpeningAsync(ISessionClient session, OwnerContextStamp owner,
        CharacterWorkspaceId id, Func<Task> load, CancellationToken token);
}

public interface IEquipmentAmmunitionPreviewClient
{
    Task<SessionApiResult<SessionPlayAmmunitionReview5701>> PreviewEquipmentAmmunitionAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request,
        WorkspaceAmmunitionPreviewRead preview, CancellationToken ct);
}

public interface IPlayEquipmentDisplay : IDisposable
{
    // At most once after a successful read. The new owner must dispose on abandonment.
    WorkspaceAmmunitionPreviewRead? TakeAmmunitionPreview() => null;

    Task<CommandResult<WorkspaceWeaponsSnapshot>> ReadAsync(OwnerContextStamp owner, CharacterWorkspaceId id,
        CancellationToken token);
}

/// <summary>
/// Optional, display-only projection of an admitted snapshot and its weapons.
/// Support is scoped to the current callback. A refusal must not trigger a new read.
/// </summary>
public interface IOwnerBoundWorkspaceWeaponsSnapshotDisplayClient
{
    bool SupportsCurrentWeaponsSnapshot { get; }
    Task<CommandResult<WorkspaceWeaponsSnapshot>> GetCurrentWeaponsSnapshotAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct);
}

/// <summary>Optional typed read with full current-rules admission. Does not grant mutation authority.</summary>
public interface IOwnerBoundWorkspaceWeaponsDisplayClient
{
    bool SupportsCurrentWeaponsDisplay { get; }
    Task<CommandResult<CharacterWeaponsSection>> GetCurrentWeaponsAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct);
}

/// <summary>
/// Local capability for carrying the original live owner authority across UI and
/// queue waits. A captured stamp is not a lease, credential or commit receipt.
/// Implementations must acquire the matching live lease after queue admission.
/// </summary>
public interface IOwnerBoundWorkspaceMutationClient
{
    OwnerContextStamp CaptureOwnerContext();

    Task<CommandResult<WorkspaceDocumentSnapshot>> GetWorkspaceAsync(
        OwnerContextStamp expectedOwner,
        CharacterWorkspaceId id,
        CancellationToken ct);

    /// <param name="onDispatch">
    /// Trusted synchronous local notification, invoked under the exact live lease
    /// immediately before the Core call. It may only record dispatch state; it
    /// must not reenter owner transitions, perform I/O, await or acquire UI locks.
    /// Once entered, even an exception is conservatively a dispatched/unknown
    /// outcome. The notification proves neither success nor historical commit.
    /// </param>
    Task<CommandResult<WorkspaceRevisionReceipt>> ReplaceWorkspaceDocumentAsync(
        OwnerContextStamp expectedOwner,
        CharacterWorkspaceId id,
        long expectedContentRevision,
        WorkspaceDocument document,
        Action onDispatch,
        CancellationToken ct);
}

/// <summary>
/// Keeps the original live owner stamp throughout a quality review/commit flow,
/// including the caller's own asynchronous projection and confirmation waits.
/// The returned workspace must admit that exact stamp at every Core operation;
/// it must never recapture a later owner with the same account name.
/// </summary>
public interface IOwnerBoundCareerQualityAtomicWorkspace
{
    ICareerQualityAtomicWorkspace ForOwner(OwnerContextStamp expectedOwner);
}

/// <summary>
/// Local read capability. Each projection is materialized under the original
/// live owner lease; no lease is held across an await. Callers also bind the
/// before/after canonical snapshot and revisions before publishing display data.
/// </summary>
public interface IOwnerBoundWorkspaceProjectionClient : IOwnerBoundWorkspaceMutationClient
{
    Task<CommandResult<WorkspaceOverviewProjection>> GetWorkspaceOverviewAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct);

    Task<JsonNode> GetSectionAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, string sectionId, CancellationToken ct);

    Task<CharacterFileSummary> GetSummaryAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct);

    Task<CharacterValidationResult> ValidateAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct);
}

/// <summary>Joined local dispatch observation, never a persisted operation receipt.</summary>
public enum OwnerBoundWorkspaceMutationDispatch
{
    NotDispatched,
    Dispatched
}

/// <summary>
/// Optional local presenter capability. Callers capture authority before their
/// own picker, confirmation or durable-intent waits and pass that original stamp.
/// Remote clients must not fabricate this local authority capability.
/// </summary>
public interface IOwnerBoundWorkspaceMutationPresenter
{
    Task<CommandResult<WorkspaceRevisionReceipt>> ApplyPrimaryArmEditAsync(
        PrimaryArmEditRequest request, OwnerContextStamp expectedOwner, CancellationToken ct)
        => Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
            "Original-account primary-arm mutation is unavailable.", WorkspaceOperationOutcome.Unavailable));

    Task<CommandResult<WorkspaceRevisionReceipt>> ApplyConditionMonitorEditAsync(
        ConditionMonitorEditRequest request, OwnerContextStamp expectedOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision, CancellationToken ct)
        => Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
            "Original-account condition-monitor mutation is unavailable.", WorkspaceOperationOutcome.Unavailable));

    Task<CommandResult<WorkspaceRevisionReceipt>> ApplyCareerReputationEditAsync(
        CareerReputationEditRequest request, OwnerContextStamp expectedOwner, CancellationToken ct)
        => Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
            "Original-account reputation mutation is unavailable.", WorkspaceOperationOutcome.Unavailable));

    Task<CommandResult<WorkspaceRevisionReceipt>> ApplyBurnStreetCredAsync(
        BurnStreetCredRequest request, OwnerContextStamp expectedOwner, CancellationToken ct)
        => Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
            "Original-account Street Cred mutation is unavailable.", WorkspaceOperationOutcome.Unavailable));

    Task<OwnerBoundWorkspaceMutationDispatch> ApplyCollectionMutationAsync(
        WorkspaceCollectionMutationRequest request,
        OwnerContextStamp expectedOwner,
        CancellationToken ct);
}

/// <summary>Reload an existing gesture's workspace without recapturing another account.</summary>
public interface IOwnerBoundWorkspaceRefreshPresenter
{
    Task LoadAsync(OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct);

    /// <summary>
    /// Reload for a host that will synchronize its shell after validating the
    /// refreshed state. Implementations may defer their own shell synchronization;
    /// the caller must still perform its owner-bound shell synchronization.
    /// Older implementations retain their normal load behavior.
    /// </summary>
    Task LoadBeforeShellSyncAsync(OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
        => LoadAsync(expectedOwner, id, ct);
}
