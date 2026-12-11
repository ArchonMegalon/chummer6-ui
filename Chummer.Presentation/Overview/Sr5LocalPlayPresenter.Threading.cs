using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;
namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    public Task PreviewThreadingAsync(Sr5LocalPlayFrame frame, SessionPlayThreadingChoice choice,
        int level, int oppositionPool, int threadingHits, int oppositionHits, int fadingHits,
        bool ordinary, CancellationToken ct) => RunAsync(async () =>
    {
        if (!IsCurrent(frame) || !frame.Context.CleanSaved || _screen.Pending is not null
            || frame.Snapshot.Play?.Threading is not { } threading || !threading.Choices.Contains(choice)) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        var payload = new Dictionary<string, RulesetCapabilityValue>
        {
            ["authority"] = Sr5LocalPlayActions.Text(threading.AuthorityDigest),
            ["cursor"] = Sr5LocalPlayActions.Text(frame.Snapshot.Play.ReplicaCursor),
            ["capability"] = Sr5LocalPlayActions.Text(choice.CapabilityId),
            ["level"] = Sr5LocalPlayActions.Integer(level),
            ["rolls"] = new(RulesetCapabilityValueKinds.List,
                Items: new[] { oppositionPool, threadingHits, oppositionHits, fadingHits }.Select(v => Sr5LocalPlayActions.Integer(v)).ToArray()),
            ["ordinary"] = Sr5LocalPlayActions.Boolean(ordinary)
        };
        var parent = frame.Snapshot.Play.History.LastOrDefault();
        var envelope = new SessionEventEnvelope(Guid.NewGuid().ToString("N"), frame.Snapshot.OverlayId,
            frame.Snapshot.BaseCharacterVersion, "native-local", frame.Context.Owner.Owner.NormalizedValue,
            checked((parent?.Sequence ?? 0) + 1), SessionPlayEventTypes.ComplexFormThread, payload,
            DateTimeOffset.UtcNow, ParentEventId: parent?.EventId);
        var request = new SessionPatchRequest(frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion, [envelope])
            { OperationId = Guid.NewGuid().ToString("N") };
        var result = await client.PreviewCharacterThreadingAsync(frame.Context.Owner, frame.Context.CharacterId, request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        PublishScreen(frame.Context, result.Payload is { } review && result.Failure is null && result.NotImplemented is null
            ? new(frame, null, "Review the table result and your Fading. Nothing has been saved.") { ThreadingReview = review }
            : new(frame, null, ThreadingFailure(result.Failure)));
    }, ct);

    public void CancelThreadingReview(Sr5LocalPlayFrame frame)
    {
        if (!IsBusy && IsCurrent(frame) && _screen.Pending is null)
            PublishScreen(frame.Context, new(frame, null, "Threading cancelled. No result or Fading was saved."));
    }

    public Task ConfirmThreadingAsync(Sr5LocalPlayFrame frame, SessionPlayThreadingReview review,
        bool explicitlyConfirmed, CancellationToken ct) => RunAsync(async () =>
    {
        if (!explicitlyConfirmed || !IsCurrent(frame) || !ReferenceEquals(_screen.ThreadingReview, review)
            || _screen.Pending is not null || !frame.Context.CleanSaved) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        // Recheck the same read-only quote before making a durable local intent.
        // Live Play tracks can change without a canonical save or runtime revision.
        var refreshed = await client.PreviewCharacterThreadingAsync(frame.Context.Owner,
            frame.Context.CharacterId, review.Request, ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !ReferenceEquals(_screen.ThreadingReview, review)) return;
        if (refreshed.Payload is not { } verified || refreshed.Failure is not null
            || verified.PayloadDigest != review.PayloadDigest || verified.Outcome != review.Outcome
            || verified.Condition != review.Condition || verified.RawThreadingPool != review.RawThreadingPool)
        {
            PublishScreen(frame.Context, new(frame, null, ThreadingFailure(refreshed.Failure)));
            return;
        }
        ct.ThrowIfCancellationRequested();
        var pending = await Task.Run(() => journal.Prepare(frame.Context.Owner.Owner.NormalizedValue,
            frame.Context.CharacterId, review.Request, review.PayloadDigest), ct).ConfigureAwait(false);
        if (SameView(frame.Context)) PublishScreen(frame.Context, new(null, pending, "Original threading request saved. Applying that request…"));
        if (!Current(frame.Context) || ct.IsCancellationRequested) return;
        await DispatchOriginalAsync(frame.Context, pending).ConfigureAwait(false);
    }, ct);

    public static string ThreadingSummary(SessionPlayThreadingOutcome o)
        => $"{o.DisplayName} · Level {o.Level} · raw hits {o.ThreadingHits}/{o.ThreadingPool} → limited {o.LimitedHits}\n"
            + $"Target Willpower + Firewall: {o.OppositionHits}/{o.OppositionPool} · net hits {o.NetHits}\n"
            + $"Table result: {o.MatrixDamage} Matrix damage. No target character is changed.\n"
            + $"Fading {o.FadingValue} · resisted {o.FadingResistanceHits}/{o.FadingResistancePool} · {o.FadingDamage} {o.FadingTrack} damage\n"
            + $"Your {o.FadingTrack} track: {o.ConditionBefore} → {o.ConditionAfter}. Limited threading hits ({o.LimitedHits}) compared with Resonance ({o.Resonance}) determine damage type.";

    public static string ThreadingReviewSummary(SessionPlayThreadingReview review)
        => ThreadingConditionSummary(review.Condition)
            + $"Software + Resonance {review.RawThreadingPool} · threading pool {review.Outcome.ThreadingPool}\n"
            + ThreadingSummary(review.Outcome);

    public static string ThreadingConditionSummary(SessionPlayThreadingCondition? condition)
    {
        if (condition is not { } c) return "";
        var r = c.Rules;
        string physical = r.IgnorePhysical ? "ignored" : r.PhysicalThresholdOffset.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string stun = r.IgnoreStun ? "ignored" : r.StunThresholdOffset.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"Condition: Physical {c.PhysicalDamage}/{r.PhysicalMaximum}, Stun {c.StunDamage}/{r.StunMaximum}. "
            + $"Wound modifier {r.WoundModifier}; threshold {r.WoundThreshold}, current offsets Physical {physical}, Stun {stun}. "
            + "Fading resistance takes no wound penalty.\n";
    }

    private static string ThreadingFailure(SessionPlayFailure? failure) => failure?.Code switch
    {
        "threading-hits-outside-pool" => "Enter raw hits within each declared pool; Core applies the Level limit.",
        "threading-level-or-source-unsupported" => "Choose a Level from 1 to three times your current Resonance with a supported source.",
        "threading-fading-overflow-unavailable" => "This Fading exceeds the supported track. Resolve overflow at the table; no result was saved.",
        "threading-current-condition-unsupported" => "Current condition rules or conscious tracks could not be verified. No result was saved.",
        "threading-sustaining-unsupported" => "Active sustained effects need a contextual threading consumer. No result was saved.",
        "threading-review-changed" => "Play condition or history changed. Reopen Playtime and review again; no result was saved.",
        _ => "Current threading authority or declared rolls could not be verified. Reopen Playtime; no result was saved."
    };
}
