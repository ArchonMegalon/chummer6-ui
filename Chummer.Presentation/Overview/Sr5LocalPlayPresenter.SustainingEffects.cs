using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    public Task PreviewSustainingApplyAsync(Sr5LocalPlayFrame frame, SessionPlaySustainingChoice choice,
        int force, int netHits, CancellationToken ct)
    {
        if (frame.Snapshot.Play?.MechanicalEffects is not { } mechanical || !mechanical.Choices.Contains(choice)) return Task.CompletedTask;
        var request = new SessionPlaySustainingApply(mechanical.AuthorityDigest, frame.Snapshot.Play.ReplicaCursor,
            choice.CapabilityId, "local:" + Guid.NewGuid().ToString("N"), force, netHits);
        return PreviewSustaining5262Async(frame, SessionPlayEventTypes.SustainingApply, new Dictionary<string, RulesetCapabilityValue> {
            ["authority"] = Sr5LocalPlayActions.Text(request.AuthorityDigest), ["cursor"] = Sr5LocalPlayActions.Text(request.Cursor),
            ["capability"] = Sr5LocalPlayActions.Text(request.CapabilityId), ["instance"] = Sr5LocalPlayActions.Text(request.InstanceId),
            ["force"] = Sr5LocalPlayActions.Integer(request.Force), ["hits"] = Sr5LocalPlayActions.Integer(request.NetHits) }, ct);
    }

    public Task PreviewSustainingEndAsync(Sr5LocalPlayFrame frame, SessionPlayMechanicalEffect instance, CancellationToken ct)
    {
        if (frame.Snapshot.Play?.MechanicalEffects is not { } mechanical || !mechanical.Instances.Contains(instance)) return Task.CompletedTask;
        var request = new SessionPlaySustainingEnd(mechanical.AuthorityDigest, frame.Snapshot.Play.ReplicaCursor, instance.InstanceId, instance.StateDigest);
        return PreviewSustaining5262Async(frame, SessionPlayEventTypes.SustainingEnd, new Dictionary<string, RulesetCapabilityValue> {
            ["authority"] = Sr5LocalPlayActions.Text(request.AuthorityDigest), ["cursor"] = Sr5LocalPlayActions.Text(request.Cursor),
            ["instance"] = Sr5LocalPlayActions.Text(request.InstanceId), ["state"] = Sr5LocalPlayActions.Text(request.ExpectedStateDigest) }, ct);
    }

    private Task PreviewSustaining5262Async(Sr5LocalPlayFrame frame, string type,
        IReadOnlyDictionary<string, RulesetCapabilityValue> payload, CancellationToken ct) => RunAsync(async () =>
    {
        if (!IsCurrent(frame) || !frame.Context.CleanSaved || _screen.Pending is not null) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        var parent = frame.Snapshot.Play!.History.LastOrDefault();
        var envelope = new SessionEventEnvelope(Guid.NewGuid().ToString("N"), frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion,
            "native-local", frame.Context.Owner.Owner.NormalizedValue, checked((parent?.Sequence ?? 0) + 1), type,
            payload, DateTimeOffset.UtcNow, ParentEventId: parent?.EventId);
        var request = new SessionPatchRequest(frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion, [envelope]) { OperationId = Guid.NewGuid().ToString("N") };
        var review = await client.PreviewCharacterSustainingAsync(frame.Context.Owner, frame.Context.CharacterId, request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        PublishScreen(frame.Context, review.Payload is { } reviewed && review.Failure is null && review.NotImplemented is null
            ? new(frame, null, "Review Core's sustaining penalty and affected pools. No action has been saved or sent.") { SustainingReview = reviewed }
            : new(frame, null, Failure(review.Failure)));
    }, ct);

    public void CancelSustainingReview(Sr5LocalPlayFrame frame)
    {
        if (!IsBusy && IsCurrent(frame) && _screen.Pending is null)
            PublishScreen(frame.Context, new(frame, null, "Sustaining review cancelled. No action was saved or sent."));
    }

    public Task ConfirmSustainingAsync(Sr5LocalPlayFrame frame, SessionPlaySustainingReview review,
        bool explicitlyConfirmed, CancellationToken ct) => RunAsync(async () =>
    {
        if (!explicitlyConfirmed || !IsCurrent(frame) || !ReferenceEquals(_screen.SustainingReview, review)
            || _screen.Pending is not null || !frame.Context.CleanSaved) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        ct.ThrowIfCancellationRequested();
        var pending = await Task.Run(() => journal.Prepare(frame.Context.Owner.Owner.NormalizedValue, frame.Context.CharacterId, review.Request, review.PayloadDigest), ct).ConfigureAwait(false);
        if (SameView(frame.Context)) PublishScreen(frame.Context, new(null, pending, "Original sustaining request saved. Applying this exact request…"));
        if (!Current(frame.Context) || ct.IsCancellationRequested) return;
        await DispatchOriginalAsync(frame.Context, pending).ConfigureAwait(false);
    }, ct);

    private static bool IsMechanical5262(Sr5LocalPlayPending pending) => pending.Request().Events
        .Any(e => e.EventType is SessionPlayEventTypes.SustainingApply or SessionPlayEventTypes.SustainingEnd or SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast or SessionPlayEventTypes.ComplexFormThread or SessionPlayEventTypes.MagicCapabilitiesAdopt or SessionPlayEventTypes.IndirectCastingAdopt or SessionPlayEventTypes.ElementalFollowup or SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType) || pending.HasReviewedAmmunition5706();

    private async Task<bool> InspectMechanicalOriginal5262Async(Sr5LocalPlayContext context, Sr5LocalPlayPending pending,
        CancellationToken ct = default)
    {
        // No runtime refresh or source capture. A completed original remains readable
        // after canonical edits or loss of the source catalog. Prepared-only is uncertain.
        var result = await client.InspectCharacterOperationAsync(context.Owner, context.CharacterId, pending.Request(), ct).ConfigureAwait(false);
        bool verified = result.Failure is null && result.NotImplemented is null && pending.MatchesMechanicalLookup(result.Payload);
        bool absent = verified && result.Payload!.Status == SessionPlayLookupStatus.NotFound;
        if (verified && result.Payload is { Status: SessionPlayLookupStatus.Completed, Result: { } outcome })
        {
            await Task.Run(() => journal.Complete(pending, outcome)).ConfigureAwait(false);
        _verifiedReceiptApplied = outcome.Failure is null;
            // Complete validates the exact original envelope/result. Recheck the
            // live account epoch and selected character AFTER the asynchronous read/write.
            if (SameView(context) && pending.OwnerId == context.Owner.Owner.NormalizedValue
                && pending.CharacterId == context.CharacterId)
            {
                if (outcome.Failure is null && pending.Request().Events.Single() is { EventType: SessionPlayEventTypes.SpellCast or SessionPlayEventTypes.IndirectSpellCast } cast)
                {
                    var original = outcome.Snapshot?.Play?.Casting?.History.SingleOrDefault(c => c.EventId == cast.EventId);
                    if (original is not null)
                    { _historicalCastingResult = original; _historicalCastingContext = context; }
                }
                if (outcome.Failure is null && pending.Request().Events.Single() is { EventType: SessionPlayEventTypes.ComplexFormThread } thread)
                {
                    _historicalThreadingResult = outcome.Snapshot?.Play?.Threading?.History.SingleOrDefault(h => h.EventId == thread.EventId);
                    _historicalCastingContext = context;
                }
                if (outcome.Failure is null && pending.Request().Events.Single() is { EventType: SessionPlayEventTypes.ElementalFollowup } followup)
                {
                    _historicalElementalResult = outcome.Snapshot?.Play?.ElementalEffects?.History.SingleOrDefault(h => h.EventId == followup.EventId);
                    _historicalCastingContext = context;
                }
                PublishScreen(context, new(null, null, outcome.Failure is null
                    ? "Verified original local result recovered. Reload current play to continue." : VerifiedOriginalFailure(pending, outcome))
                { HasVerifiedReceipt = true });
                if (outcome.Failure is null && Current(context) && context.CleanSaved)
                {
                    var eventType = pending.Request().Events.Single().EventType;
                    if (eventType is SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType)
                        await RefreshSavedPlayAsync(context, "Condition saved on this device.",
                            "Condition saved on this device. Reload Play to see the updated tracks.", ct).ConfigureAwait(false);
                    else if (eventType is SessionPlayEventTypes.SustainingEnd or SessionPlayEventTypes.SustainingApply)
                        await RefreshSavedPlayAsync(context, "Sustained effects updated.",
                            "Sustained effects updated. Reload Play to see your active spells.", ct).ConfigureAwait(false);
                }
            }
            else ClearHistoricalCastingResult();
        }
        else if (SameView(context))
        {
            PublishScreen(context, new(null, pending, absent
                ? "Core has no prepared operation for this ID. Only the exact saved request may be explicitly sent while its version is current."
                : verified && result.Payload?.Status == SessionPlayLookupStatus.PreparedOnly
                    ? "The original request is prepared but its outcome is uncertain. Retain it for inspection; it cannot be replayed."
                    : "Original mechanical custody could not be verified. Keep this request and inspect again.", absent));
        }
        // Resend callers must also retain their original owner/selection/revision admission.
        return absent && Current(context);
    }

    // Called only after recovery/inspection and journal.Complete verify the original receipt.
    // A code on an unverified response, prepared intent or different action is not proof of no effect.
    private static string VerifiedOriginalFailure(Sr5LocalPlayPending pending, SessionPlayOperationResult outcome)
    {
        var failure = outcome.Failure!;
        if (outcome.Snapshot is null && failure.Kind == "unavailable" && failure.OperationId == pending.OperationId)
        {
            // Ordinary actions have no reviewed digest. Bind this stronger feedback to
            // Core's canonical apply digest too, without changing their recovery or eligibility.
            var request = pending.Request();
            if (failure.Code == "local-operation-not-applied")
            {
                var digest = pending.PayloadDigest;
                if (string.IsNullOrWhiteSpace(digest))
                {
                    // Same canonical basis as RecoveryOutcomeBinds: the raw request
                    // events, unnormalized, exactly as the journal retained them.
                    digest = Chummer.Application.Session.SessionPlayEncoding.OperationDigest(
                        "apply", request.OverlayId, request.BaseCharacterVersion, request.Events, null);
                }
                if (outcome.PayloadDigest == digest)
                    return request.Events.Single().EventType == SessionPlayEventTypes.IndirectSpellCast
                        ? "The original indirect cast was not applied. It made no changes. Choose Reload current local play to continue."
                        : "The original local action was not applied. It made no changes. Choose Reload current local play to continue.";
            }
            return (request.Events.Single().EventType, failure.Code) switch
            {
                (SessionPlayEventTypes.SpellCast, "casting-operation-not-applied") =>
                    "The original direct cast was not applied. No damage or drain was applied. Choose Reload current local play to continue.",
                (SessionPlayConditionCommand5412.EventType or SessionPlayAiDamageCommand.EventType, "condition-operation-not-applied") =>
                    "The original condition change was not applied. Your condition tracks were not changed. Choose Reload current local play to continue.",
                _ => Failure(failure)
            };
        }
        return Failure(failure);
    }

    private async Task RefreshSavedPlayAsync(Sr5LocalPlayContext context, string savedMessage, string reloadMessage, CancellationToken ct)
    {
        // The receipt can refer to an older play snapshot. Only the current projection may supply new actions.
        PublishScreen(context, new(null, null, reloadMessage));
        try
        {
            var pending = await Task.Run(() => journal.ReadPending(context.Owner.Owner.NormalizedValue, context.CharacterId), ct).ConfigureAwait(false);
            if (!Current(context)) return;
            var screen = await ReadCurrentProjectionAsync(context, pending, ct).ConfigureAwait(false);
            if (Current(context) && screen?.Frame is not null)
                PublishScreen(context, pending is null ? screen with { Message = savedMessage } : screen);
        }
        catch (Exception error) when (Expected(error))
        {
            // Saving already succeeded. Leave the read-only reload action available.
        }
    }
}
