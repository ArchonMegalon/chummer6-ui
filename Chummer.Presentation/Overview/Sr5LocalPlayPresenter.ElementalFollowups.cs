using Chummer.Application.Session;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    public Task PreviewElementalFollowupAsync(Sr5LocalPlayFrame frame, SessionPlayElementalCommand command,
        CancellationToken ct) => RunAsync(async () =>
    {
        if (!IsCurrent(frame) || !frame.Context.CleanSaved || _screen.Pending is not null) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        var parent = frame.Snapshot.Play!.History.LastOrDefault();
        var envelope = new SessionEventEnvelope(Guid.NewGuid().ToString("N"), frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion,
            "native-local", frame.Context.Owner.Owner.NormalizedValue, checked((parent?.Sequence ?? 0) + 1), SessionPlayEventTypes.ElementalFollowup,
            SessionPlayElementalFollowups.Encode(command), DateTimeOffset.UtcNow, ParentEventId: parent?.EventId);
        var request = new SessionPatchRequest(frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion, [envelope]) { OperationId = Guid.NewGuid().ToString("N") };
        var result = await client.PreviewCharacterElementalFollowupAsync(frame.Context.Owner, frame.Context.CharacterId, request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        PublishScreen(frame.Context, result.Payload is { } review && result.Failure is null && result.NotImplemented is null
            ? new(frame, null, review.Outcome is null ? "Core pools ready. Enter the table's roll results." : "Review this local table effect. Nothing has been saved or sent.") { ElementalReview = review }
            : new(frame, null, "Follow-up blocked: " + (result.Failure?.Code ?? "preview unavailable") + ". Correct the inputs or reload current effects."));
    }, ct);

    public void CancelElementalReview(Sr5LocalPlayFrame frame)
    {
        if (!IsBusy && IsCurrent(frame) && _screen.Pending is null)
            PublishScreen(frame.Context, new(frame, null, "Follow-up cancelled. No action was saved or sent."));
    }

    public Task ConfirmElementalFollowupAsync(Sr5LocalPlayFrame frame, SessionPlayElementalReview review,
        bool explicitlyConfirmed, CancellationToken ct) => RunAsync(async () =>
    {
        if (!explicitlyConfirmed || review.Outcome is null || !IsCurrent(frame) || !ReferenceEquals(_screen.ElementalReview, review)
            || _screen.Pending is not null || !frame.Context.CleanSaved) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        ct.ThrowIfCancellationRequested();
        var pending = await Task.Run(() => journal.Prepare(frame.Context.Owner.Owner.NormalizedValue, frame.Context.CharacterId,
            review.Request, review.PayloadDigest), ct).ConfigureAwait(false);
        if (SameView(frame.Context)) PublishScreen(frame.Context, new(null, pending, "Original follow-up saved. Applying this exact request…"));
        if (!Current(frame.Context) || ct.IsCancellationRequested) return;
        await DispatchOriginalAsync(frame.Context, pending).ConfigureAwait(false);
    }, ct);
}
