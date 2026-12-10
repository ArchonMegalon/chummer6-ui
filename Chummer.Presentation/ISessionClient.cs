using Chummer.Application.Owners;
using Chummer.Contracts.Content;
using Chummer.Contracts.Session;

namespace Chummer.Presentation;

public interface ISessionClient
{
    bool SupportsDurableLocalPlay => false;

    Task<SessionApiResult<SessionDashboardProjection>> GetLocalCharacterProjectionAsync(
        OwnerContextStamp owner, string characterId, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionDashboardProjection>.Failed(
            SessionPlayFailures.Unavailable("authenticated-local-play-unavailable")));

    Task<SessionApiResult<SessionOverlaySnapshot>> ApplyLocalCharacterPatchesAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionOverlaySnapshot>.Failed(
            SessionPlayFailures.Unavailable("authenticated-local-play-unavailable")));

    Task<SessionApiResult<SessionOverlaySnapshot>> ApplyLocalCharacterPatchesAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, Func<bool> isCurrent, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionOverlaySnapshot>.Failed(
            SessionPlayFailures.Unavailable("guarded-local-play-unavailable")));

    Task<SessionApiResult<SessionPlaySustainingReview>> PreviewCharacterSustainingAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlaySustainingReview>.Failed(SessionPlayFailures.Unavailable("sustaining-preview-unavailable")));
    Task<SessionApiResult<SessionPlayThreadingReview>> PreviewCharacterThreadingAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlayThreadingReview>.Failed(SessionPlayFailures.Unavailable("threading-preview-unavailable")));

    Task<SessionApiResult<SessionPlayCastingReview>> PreviewCharacterCastingAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlayCastingReview>.Failed(SessionPlayFailures.Unavailable("casting-preview-unavailable")));

    Task<SessionApiResult<SessionPlayAmmunitionReview5701>> PreviewCharacterAmmunition5706Async(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlayAmmunitionReview5701>.Failed(SessionPlayFailures.Unavailable("ammunition-preview-unavailable")));

    Task<SessionApiResult<SessionOverlaySnapshot>> ConfirmCharacterAmmunition5706Async(
        OwnerContextStamp owner, string characterId, SessionPlayAmmunitionReview5701 review,
        bool explicitlyConfirmed, Func<bool> isCurrent, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Unavailable("ammunition-confirmation-unavailable")));
    Task<SessionApiResult<SessionPlayElementalReview>> PreviewCharacterElementalFollowupAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlayElementalReview>.Failed(SessionPlayFailures.Unavailable("elemental-preview-unavailable")));
    Task<SessionApiResult<SessionPlayOperationLookup>> InspectCharacterOperationAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlayOperationLookup>.Failed(SessionPlayFailures.Unavailable("read-only-inspection-unavailable")));

    Task<SessionApiResult<SessionPlayOperationResult>> RecoverCharacterOperationAsync(
        OwnerContextStamp owner, string characterId, string operationId, CancellationToken ct)
        => Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Failed(
            SessionPlayFailures.Unavailable("authenticated-recovery-route-unavailable")));

    Task<SessionApiResult<SessionCharacterCatalog>> ListCharactersAsync(CancellationToken ct);

    Task<SessionApiResult<SessionDashboardProjection>> GetCharacterProjectionAsync(string characterId, CancellationToken ct);

    Task<SessionApiResult<SessionOverlaySnapshot>> ApplyCharacterPatchesAsync(string characterId, SessionPatchRequest request, CancellationToken ct);

    Task<SessionApiResult<SessionSyncReceipt>> SyncCharacterLedgerAsync(string characterId, SessionSyncBatch batch, CancellationToken ct);

    Task<SessionApiResult<SessionProfileCatalog>> ListProfilesAsync(CancellationToken ct);

    Task<SessionApiResult<SessionRuntimeStatusProjection>> GetRuntimeStateAsync(string characterId, CancellationToken ct);

    Task<SessionApiResult<SessionRuntimeBundleIssueReceipt>> GetRuntimeBundleAsync(string characterId, CancellationToken ct);

    Task<SessionApiResult<SessionRuntimeBundleRefreshReceipt>> RefreshRuntimeBundleAsync(string characterId, CancellationToken ct);

    Task<SessionApiResult<SessionProfileSelectionReceipt>> SelectProfileAsync(string characterId, SessionProfileSelectionRequest request, CancellationToken ct);

    Task<SessionApiResult<RulePackCatalog>> ListRulePacksAsync(CancellationToken ct);

    Task<SessionApiResult<SessionOverlaySnapshot>> UpdatePinsAsync(SessionPinUpdateRequest request, CancellationToken ct);
}
