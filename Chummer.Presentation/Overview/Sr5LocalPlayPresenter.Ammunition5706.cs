using System.Text.Json;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    private string? _ammunitionReviewedRequest5706;

    public Task PreviewAmmunitionFire5706Async(Sr5LocalPlayFrame frame, Sr5LocalPlayAction action, CancellationToken ct)
        => PreviewAmmunitionFire5706Async(frame, action, ct, null);

    public Task PreviewAmmunitionFire5706Async(Sr5LocalPlayFrame frame, Sr5LocalPlayAction action,
        CancellationToken ct, WorkspaceAmmunitionPreviewRead? preview)
    {
        if (action.EventType != SessionPlayEventTypes.WeaponFire
            || !frame.Actions.Any(a => ReferenceEquals(a, action))) return Task.CompletedTask;
        return PreviewAmmunition5706Async(frame, action.EventType, action.Payload, ct, preview);
    }

    public Task PreviewAmmunitionTransfer5706Async(Sr5LocalPlayFrame frame, Sr5LocalPlayAmmoChoice choice,
        int rounds, CancellationToken ct)
        => PreviewAmmunitionTransfer5706Async(frame, choice, rounds, ct, null);

    public Task PreviewAmmunitionTransfer5706Async(Sr5LocalPlayFrame frame, Sr5LocalPlayAmmoChoice choice,
        int rounds, CancellationToken ct, WorkspaceAmmunitionPreviewRead? preview)
    {
        if (rounds <= 0 || rounds > choice.MaximumRounds
            || !Sr5LocalPlayAmmoChoice.Project(frame.Snapshot).Contains(choice)) return Task.CompletedTask;
        var r = choice.Transfer with { Rounds = rounds };
        IReadOnlyDictionary<string, RulesetCapabilityValue> payload = new Dictionary<string, RulesetCapabilityValue>
        {
            ["weaponId"] = Sr5LocalPlayActions.Text(r.WeaponId.ToString("D")),
            ["gearId"] = Sr5LocalPlayActions.Text(r.GearId.ToString("D")), ["feed"] = Sr5LocalPlayActions.Text(r.Feed),
            ["rounds"] = Sr5LocalPlayActions.Integer(r.Rounds), ["kind"] = Sr5LocalPlayActions.Text(r.Kind.ToString()),
            ["revision"] = Sr5LocalPlayActions.Text(r.WeaponRevision), ["ammoRevision"] = Sr5LocalPlayActions.Text(r.AmmunitionRevision)
        };
        return PreviewAmmunition5706Async(frame, r.Kind == SessionPlayAmmoTransferKind.Unload
            ? SessionPlayEventTypes.WeaponUnload : SessionPlayEventTypes.WeaponReload, payload, ct, preview);
    }

    private Task PreviewAmmunition5706Async(Sr5LocalPlayFrame frame, string type,
        IReadOnlyDictionary<string, RulesetCapabilityValue> payload, CancellationToken ct,
        WorkspaceAmmunitionPreviewRead? preview) => RunAsync(async () =>
    {
        if (!IsCurrent(frame) || !frame.Context.CleanSaved || _screen.Pending is not null
            || _screen.AmmunitionReview5706 is not null) return;
        await refreshRuntime().ConfigureAwait(false);
        if (!IsCurrent(frame)) return;
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        ct.ThrowIfCancellationRequested();
        var parent = frame.Snapshot.Play!.History.LastOrDefault();
        var envelope = new SessionEventEnvelope(Guid.NewGuid().ToString("N"), frame.Snapshot.OverlayId,
            frame.Snapshot.BaseCharacterVersion, "native-local", frame.Context.Owner.Owner.NormalizedValue,
            checked((parent?.Sequence ?? 0) + 1), type,
            payload.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            DateTimeOffset.UtcNow, ParentEventId: parent?.EventId);
        var request = new SessionPatchRequest(frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion, [envelope])
            { OperationId = Guid.NewGuid().ToString("N") };
        var result = preview is not null && client is IEquipmentAmmunitionPreviewClient local
            ? await local.PreviewEquipmentAmmunitionAsync(frame.Context.Owner, frame.Context.CharacterId, request,
                preview, ct).ConfigureAwait(false)
            : await client.PreviewCharacterAmmunition5706Async(frame.Context.Owner,
                frame.Context.CharacterId, request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        if (result.Payload is { } review && result.Failure is null && result.NotImplemented is null
            && ReviewBelongsTo(frame, review.Request))
        {
            // Retain exactly what Ammunition reviewed; controls cannot amend the intent at confirmation.
            _ammunitionReviewedRequest5706 = JsonSerializer.Serialize(review.Request);
            PublishScreen(frame.Context, new(frame, null, "Review loaded and inventory quantities. Nothing has been applied.")
                { AmmunitionReview5706 = review });
        }
        else PublishScreen(frame.Context, new(frame, null, AmmunitionFailure5706(result.Failure)));
    }, ct);

    public void CancelAmmunitionReview5706(Sr5LocalPlayFrame frame)
    {
        if (!IsBusy && IsCurrent(frame) && _screen.Pending is null)
        {
            _ammunitionReviewedRequest5706 = null;
            PublishScreen(frame.Context, new(frame, null, "Ammunition review cancelled. Nothing was applied."));
        }
    }

    public async Task ConfirmAmmunition5706Async(Sr5LocalPlayFrame frame, SessionPlayAmmunitionReview5701 review,
        bool explicitlyConfirmed, CancellationToken ct)
    {
        bool reload = false;
        await RunAsync(async () =>
        {
            if (!explicitlyConfirmed || !IsCurrent(frame) || !ReferenceEquals(_screen.AmmunitionReview5706, review)
                || _screen.Pending is not null || !frame.Context.CleanSaved || _ammunitionReviewedRequest5706 is null
                || _ammunitionReviewedRequest5706 != JsonSerializer.Serialize(review.Request)) return;
            var frozen = JsonSerializer.Deserialize<SessionPatchRequest>(_ammunitionReviewedRequest5706)
                ?? throw new InvalidDataException("The reviewed ammunition request is unavailable.");
            await refreshRuntime().ConfigureAwait(false);
            if (!IsCurrent(frame)) return;
            bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
            if (!IsCurrent(frame) || !current) return;
            ct.ThrowIfCancellationRequested();
            var pending = await Task.Run(() => journal.Prepare(frame.Context.Owner.Owner.NormalizedValue,
                frame.Context.CharacterId, frozen, review.PayloadDigest), ct).ConfigureAwait(false);
            if (SameView(frame.Context)) PublishScreen(frame.Context, new(null, pending, "Original ammunition request saved. Applying this exact request…"));
            if (!Current(frame.Context) || ct.IsCancellationRequested) return;
            try
            {
                // The final view/runtime/cancellation check runs inside the original owner lease.
                // Once dispatch starts, keep the original identity even if acknowledgement is lost.
                await client.ConfirmCharacterAmmunition5706Async(frame.Context.Owner, frame.Context.CharacterId,
                    review with { Request = frozen }, true,
                    () => !ct.IsCancellationRequested && Current(frame.Context)
                        && runtimeCurrent(frame.Context) && Current(frame.Context), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (Expected(e)) { /* Inspect the saved original; never redispatch here. */ }
            await RecoverOriginalAsync(frame.Context, pending).ConfigureAwait(false);
            reload = Current(frame.Context) && _screen.Pending is null;
        }, ct).ConfigureAwait(false);
        // Re-enter the existing loader after releasing the mutation gate. Its projection is
        // authoritative saved state, never the review's predicted After display values.
        if (reload && Current(frame.Context)) await LoadAsync(ct).ConfigureAwait(false);
    }

    private static string AmmunitionFailure5706(SessionPlayFailure? failure) => failure?.Code switch
    {
        "ammunition-authority-unavailable" or "ammunition-preview-unavailable" =>
            "Ammunition review is unavailable for this runner. Check equipped weapons, compatible ammunition and source support, then reload.",
        "original-operation-needs-inspection" => "Recover the original saved local request before reviewing ammunition.",
        _ => Failure(failure) + " No ammunition action was applied by this review."
    };
}
