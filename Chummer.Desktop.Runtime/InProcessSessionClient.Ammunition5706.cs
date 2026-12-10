using Chummer.Application.Owners;
using Chummer.Contracts.Session;

namespace Chummer.Desktop.Runtime;

public sealed partial class InProcessSessionClient
{
    // Android's existing local runtime registers this same durable Play service.
    // Bind it to the original lease, exactly as the other local session calls.
    // The optional constructor dependency preserves remote/legacy composition;
    // absence fails closed rather than falling back to unreviewed dispatch.
    public Task<SessionApiResult<SessionPlayAmmunitionReview5701>> PreviewCharacterAmmunition5706Async(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _ammunitionPlay5706 is { } play
            ? play.WithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease)
                .PreviewCharacterAmmunition5701(owner.Owner, characterId, request)
            : SessionApiResult<SessionPlayAmmunitionReview5701>.Failed(SessionPlayFailures.Unavailable("ammunition-preview-unavailable")), ct);

    public Task<SessionApiResult<SessionOverlaySnapshot>> ConfirmCharacterAmmunition5706Async(
        OwnerContextStamp owner, string characterId, SessionPlayAmmunitionReview5701 review,
        bool explicitlyConfirmed, Func<bool> isCurrent, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => !isCurrent()
            ? SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Conflict("native-view-changed"))
            : _ammunitionPlay5706 is { } play
                ? play.WithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease)
                    .ConfirmCharacterAmmunition5701(owner.Owner, characterId, review, explicitlyConfirmed)
                : SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Unavailable("ammunition-confirmation-unavailable")), ct);
}
