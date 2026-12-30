using System.Globalization;
using System.Security.Cryptography;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

/// <summary>Local typed overlay controller. The host supplies live owner/selection/runtime/appearance admission.</summary>
public sealed partial class Sr5LocalPlayPresenter(ISessionClient client, Sr5LocalPlayJournal journal,
    Func<Sr5LocalPlayContext?> capture, SemaphoreSlim mutations,
    Func<Task> refreshRuntime, Func<Sr5LocalPlayContext, bool> runtimeCurrent,
    Func<Func<Task>, CancellationToken, Task>? workspaceOperation = null)
{
    private Sr5LocalPlayScreen _screen = new(null, null, "Load local play.");
    private Sr5LocalPlayContext? _screenContext;
    private SessionPlayElementalOutcome? _historicalElementalResult;
    private SessionPlayCastOutcome? _historicalCastingResult;
    private SessionPlayThreadingOutcome? _historicalThreadingResult;
    private Sr5LocalPlayContext? _historicalCastingContext;
    public void ClearHistoricalCastingResult()
    { _historicalCastingResult = null; _historicalElementalResult = null; _historicalThreadingResult = null; _historicalCastingContext = null; }
    public Sr5LocalPlayScreen Screen
    {
        get
        {
            DiscardUnrelatedScreen();
            if (_screen.AmmunitionUpgradeReview11209 is not null && _screen.Frame is { } reviewedFrame
                && SameView(reviewedFrame.Context) && !Current(reviewedFrame.Context))
                return new(null, _screen.Pending, "The runner, runtime or local history changed. Reload current play. History was not overwritten.");
            // A refused projection has no frame to invalidate after a save.
            // Its recovery guidance still belongs only to that saved revision.
            return _screenContext is { } context && SameView(context)
                && (_screen.ProjectionFailure is null
                    || CaptureForView() is { CleanSaved: true } saved && saved.Revision == context.Revision)
                ? _screen with { HistoricalThreadingResult = _historicalThreadingResult, HistoricalCastingResult = _historicalCastingResult, HistoricalElementalResult = _historicalElementalResult,
                MayResumeOriginal = _screen.MayResumeOriginal && PendingIsCurrent(context, _screen.Pending),
                InitiativeReview = _screen.InitiativeReview is not null && PendingIsCurrent(context, _screen.Pending) ? _screen.InitiativeReview : null,
                SustainingReview = HasCurrentFrame() ? _screen.SustainingReview : null,
                CastingReview = HasCurrentFrame() ? _screen.CastingReview : null,
                ThreadingReview = HasCurrentFrame() ? _screen.ThreadingReview : null,
                ElementalReview = HasCurrentFrame() ? _screen.ElementalReview : null,
                CommittedActionSnapshot = Current(context) ? _screen.CommittedActionSnapshot : null,
                AmmunitionUpgradeReview11209 = _screen.Frame is { } adoptionFrame && Current(adoptionFrame.Context) ? _screen.AmmunitionUpgradeReview11209 : null,
                    AmmunitionReview5706 = _screen.Frame is { } frame && Current(frame.Context) ? _screen.AmmunitionReview5706 : null }
                : new(null, null, "The runner or owner changed. Reopen local play.");
        }
    }
    public bool IsBusy { get; private set; }
    public bool IsCurrent(Sr5LocalPlayFrame frame) => ReferenceEquals(Screen.Frame, frame) && Current(frame.Context);
    // Rendering, stale-view checks and gate cleanup must also work while the
    // owner store is unavailable. No view is current without a fresh capture.
    private Sr5LocalPlayContext? CaptureForView()
    {
        try { return capture(); }
        catch (Exception error) when (Expected(error) || error is InvalidDataException) { return null; }
    }
    private bool Current(Sr5LocalPlayContext context) => CaptureForView() == context;
    private bool HasCurrentFrame() => _screen.Frame is { } frame && Current(frame.Context);

    private static bool PendingBelongsTo(Sr5LocalPlayContext context, Sr5LocalPlayPending pending)
        => pending.OwnerId == context.Owner.Owner.NormalizedValue && pending.CharacterId == context.CharacterId;

    // The durable journal is keyed by owner and runner. A different edition
    // under that identity must leave the original intact and unexposed.
    private bool RejectOtherEdition(Sr5LocalPlayContext context, Sr5LocalPlayPending? pending)
    {
        if (pending is null || pending.Request().BaseCharacterVersion.RulesetId == context.RulesetId) return false;
        PublishScreen(context, new(null, null, "A pending request belongs to a different edition. Reopen the original runner to recover it."));
        return true;
    }

    private bool PendingIsCurrent(Sr5LocalPlayContext context, Sr5LocalPlayPending? pending)
    {
        if (!Current(context) || !context.CleanSaved || pending is null || !PendingBelongsTo(context, pending)) return false;
        var version = pending.Request().BaseCharacterVersion;
        return version.RulesetId == context.RulesetId && version.VersionId == context.Revision.ToString(CultureInfo.InvariantCulture)
            && version.RuntimeFingerprint == context.RuntimeFingerprint;
    }

    private static bool ReviewBelongsTo(Sr5LocalPlayFrame? frame, SessionPatchRequest request)
        => frame is not null && request.OverlayId == frame.Snapshot.OverlayId
            && request.BaseCharacterVersion == frame.Snapshot.BaseCharacterVersion
            && request.Events.Count == 1 && request.Events.All(e => e.OverlayId == request.OverlayId
                && e.BaseCharacterVersion == request.BaseCharacterVersion
                && e.ActorId == frame.Context.Owner.Owner.NormalizedValue);

    private static bool ContentBelongsTo(Sr5LocalPlayContext context, Sr5LocalPlayScreen screen)
        => (screen.Pending is not { } pending || PendingBelongsTo(context, pending))
            && (screen.SustainingReview is not { } sustaining || ReviewBelongsTo(screen.Frame, sustaining.Request))
            && (screen.CastingReview is not { } casting || ReviewBelongsTo(screen.Frame, casting.Request))
            && (screen.ThreadingReview is not { } threading || ReviewBelongsTo(screen.Frame, threading.Request))
            && (screen.ElementalReview is not { } elemental || ReviewBelongsTo(screen.Frame, elemental.Request))
            && (screen.AmmunitionReview5706 is not { } ammunition || ReviewBelongsTo(screen.Frame, ammunition.Request));

    // This stamp describes the published content, not the latest command admission.
    // An empty recovery or an old callback must never relabel retained private data.
    private void PublishScreen(Sr5LocalPlayContext? context, Sr5LocalPlayScreen screen)
    {
        if (context is null || !SameView(context)
            || screen.Frame is { } frame && !SameView(frame.Context)
            || !ContentBelongsTo(context, screen)) return;
        _screenContext = context;
        _screen = screen;
    }

    private void DiscardUnrelatedScreen()
    {
        if (_historicalCastingContext is { } historical && !SameView(historical)) ClearHistoricalCastingResult();
        if (_screenContext is { } context && SameView(context)
            && (_screen.Frame is not { } frame || SameView(frame.Context))
            && ContentBelongsTo(context, _screen)) return;
        _screen = new(null, null, "The runner or owner changed. Reopen local play.");
        _screenContext = null;
        _ammunitionReviewedRequest5706 = null;
        ClearHistoricalCastingResult();
    }
    private bool SameView(Sr5LocalPlayContext original)
    {
        var now = CaptureForView();
        return now is not null && now.Owner == original.Owner && now.CharacterId == original.CharacterId && now.RulesetId == original.RulesetId
            && now.SelectionGeneration == original.SelectionGeneration && now.Appearance == original.Appearance;
    }
    private static bool Matches(Sr5LocalPlayContext context, SessionOverlaySnapshot s)
        => s.BaseCharacterVersion.CharacterId == context.CharacterId
            && s.BaseCharacterVersion.RulesetId == context.RulesetId
            && s.BaseCharacterVersion.VersionId == context.Revision.ToString(CultureInfo.InvariantCulture)
            && s.BaseCharacterVersion.RuntimeFingerprint == context.RuntimeFingerprint && s.Play is not null;

    public Task LoadAsync(CancellationToken ct)
        => LoadAsync(ct, null);

    public Task LoadAsync(CancellationToken ct, Action<Sr5LocalPlayLoadStage>? stageChanged)
        => LoadAsync(ct, stageChanged, null);

    public Task LoadAsync(CancellationToken ct, Action<Sr5LocalPlayLoadStage>? stageChanged,
        Func<Sr5LocalPlayContext, Task>? offerEarlyEdgeReview)
    {
        var stage = Sr5LocalPlayLoadStage.PendingRequests;
        return RunAsync(async () =>
        {
            var context = capture();
            PublishScreen(context, new(null, null, "Local play is unavailable for the current runner."));
            if (context is null || !client.SupportsDurableLocalPlay) return;
            void ReportStage(Sr5LocalPlayLoadStage value)
            {
                stage = value;
                if (!ct.IsCancellationRequested && SameView(context)) stageChanged?.Invoke(value);
            }
            ReportStage(Sr5LocalPlayLoadStage.PendingRequests);
            var pending = await Task.Run(() => journal.ReadPending(context.Owner.Owner.NormalizedValue, context.CharacterId), ct).ConfigureAwait(false);
            if (!Current(context) || RejectOtherEdition(context, pending)) return;
            PublishScreen(context, new(null, pending, pending is null ? "Loading current local play…" : "A saved original request needs recovery. No action was sent."));
            ReportStage(Sr5LocalPlayLoadStage.RuntimeRefresh);
            await refreshRuntime().ConfigureAwait(false);
            if (!SameView(context) || capture() is not { } refreshed) return;
            context = refreshed;
            if (!context.CleanSaved || string.IsNullOrWhiteSpace(context.RuntimeFingerprint)) return;
            var screen = await ReadCurrentProjectionAsync(context, pending, ct, ReportStage,
                pending is null && offerEarlyEdgeReview is not null ? () => offerEarlyEdgeReview(context) : null).ConfigureAwait(false);
            if (screen is not null && SameView(context))
            {
                // The first projection may materialize the effective runtime.
                // A returned frame has been admitted against that fresh runtime,
                // never against the provisional choice shown while loading.
                if (screen.Frame is { } frame && !Current(frame.Context)) return;
                PublishScreen(screen.Frame?.Context ?? context, screen);
            }
        }, ct, () => stage);
    }

    private async Task<Sr5LocalPlayScreen?> ReadCurrentProjectionAsync(Sr5LocalPlayContext context,
        Sr5LocalPlayPending? pending, CancellationToken ct, Action<Sr5LocalPlayLoadStage>? stageChanged = null,
        Func<Task>? offerEarlyEdgeReview = null)
    {
        if (RejectOtherEdition(context, pending)) return null;
        stageChanged?.Invoke(Sr5LocalPlayLoadStage.Projection);
        // Publish the nonbinding choice before Core acquires its owner lease.
        // UI acknowledgement does not replace any projection or admission read.
        if (offerEarlyEdgeReview is not null) await offerEarlyEdgeReview().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!Current(context)) return null;
        var result = await client.GetLocalCharacterProjectionAsync(context.Owner, context.CharacterId, ct).ConfigureAwait(false);
        if (result.Failure is { } failure)
        {
            // A refused read has no frame to admit. Preserve its typed cause
            // before a second source/runtime observation can mask that cause.
            // Display only for the same clean saved owner, runner and revision.
            if (ct.IsCancellationRequested || !SameView(context)
                || capture() is not { CleanSaved: true } failedContext
                || failedContext.Revision != context.Revision) return null;
            var detail = Sr5LocalPlayProjectionFailure.From(failure);
            return new(null, pending, detail.Message) { ProjectionFailure = detail };
        }
        stageChanged?.Invoke(Sr5LocalPlayLoadStage.RuntimeValidation);
        bool runtimeMatches = await Task.Run(() => runtimeCurrent(context), ct).ConfigureAwait(false);
        if (!SameView(context)) return null;
        if (!Current(context) || !runtimeMatches)
        {
            // Only a read may re-admit the same clean saved runner. The result
            // below must independently match the newly observed runtime; no
            // old frame, review, pending request or mutation crosses this edge.
            if (pending is null && capture() is { CleanSaved: true } fresh && context.CleanSaved
                && fresh.RulesetId == context.RulesetId && fresh.Owner == context.Owner && fresh.CharacterId == context.CharacterId
                && fresh.SelectionGeneration == context.SelectionGeneration && fresh.Appearance == context.Appearance
                && fresh.Revision == context.Revision && fresh.RuntimeFingerprint != context.RuntimeFingerprint
                && !string.IsNullOrWhiteSpace(fresh.RuntimeFingerprint))
                context = fresh;
            else return new(null, pending,
                "Local play changed while loading. Reload current local play for a fresh review. No action was sent.");
        }
        if (result.Failure is not null || result.NotImplemented is not null || result.Payload is not { } dashboard
            || dashboard.RuntimeFingerprint != context.RuntimeFingerprint || !dashboard.RuntimeBundle.ProjectionOnly
            || !Matches(context, dashboard.Overlay))
        {
            return new(null, pending, result.Failure is not null || result.NotImplemented is not null
                ? "Local play could not load the saved runner. " + Failure(result.Failure, pending is not null)
                : "Runner rules changed while loading. Reload current local play for a fresh review. No action was sent.");
        }
        stageChanged?.Invoke(Sr5LocalPlayLoadStage.Actions);
        if (pending is not null)
            return new(null, pending, "Recover the saved original request before another action.");
        return new(new(context, dashboard.Overlay, Sr5LocalPlayActions.Project(dashboard.Overlay)) {
                AmmunitionUpgrade11207 = dashboard.AmmunitionUpgrade11207,
            InitiativeUpgrade = dashboard.InitiativeUpgrade, MagicUpgrade = dashboard.MagicUpgrade, IndirectUpgrade = dashboard.IndirectUpgrade, ElementalEffects = dashboard.ElementalEffects }, pending,
            pending is null ? "Stored on this device. Remote sync is unavailable." : "Recover the saved original request before another action.");
    }

    public async Task<Sr5LocalPlayFrame?> ReviewEarlyEdgeAsync(Sr5LocalPlayContext context, CancellationToken ct)
    {
        Sr5LocalPlayFrame? review = null;
        await RunAsync(async () =>
        {
            if (!context.CleanSaved || _screen.Pending is not null || _screen.Frame is not { } frame
                || frame.Context != context || !IsCurrent(frame)) return;
            // A choice may wait through a long projection. Reconcile any original
            // request that appeared in the meantime before presenting confirmation.
            var pending = await Task.Run(() => journal.ReadPending(context.Owner.Owner.NormalizedValue,
                context.CharacterId), ct).ConfigureAwait(false);
            if (!IsCurrent(frame) || RejectOtherEdition(context, pending)) return;
            if (pending is not null)
                PublishScreen(context, new(null, pending, "A saved original request needs recovery. No action was sent."));
            else review = frame;
        }, ct).ConfigureAwait(false);
        return review is not null && !ct.IsCancellationRequested && IsCurrent(review) ? review : null;
    }

    public Task ApplyAsync(Sr5LocalPlayFrame frame, Sr5LocalPlayAction action, bool confirmed, CancellationToken ct)
        => MutateAsync(frame, () =>
        {
            if (!confirmed || !frame.Actions.Any(a => ReferenceEquals(a, action)))
                throw new InvalidOperationException("Review the current action first.");
            var payload = action.Payload.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            if (action.EventType == SessionPlayEventTypes.InitiativeRoll)
            {
                if (!payload.TryGetValue("mode", out var requested)
                    || !CharacterInitiativeModes.TryParse(requested.StringValue, out var mode)
                    || CharacterInitiativeModes.Find(frame.Snapshot.Play!.Derived, mode) is not { } option)
                    throw new InvalidOperationException("The requested initiative mode is unavailable.");
                int dice = option.Dice!.Value;
                payload["dice"] = new(RulesetCapabilityValueKinds.List,
                    Items: Enumerable.Range(0, dice).Select(_ => Sr5LocalPlayActions.Integer(RandomNumberGenerator.GetInt32(1, 7))).ToArray());
            }
            return (action.EventType, (IReadOnlyDictionary<string, RulesetCapabilityValue>)payload);
        }, ct, prepareInitiative: action.EventType == SessionPlayEventTypes.InitiativeRoll);

    public void ReviewAmmunitionUpgrade11209(Sr5LocalPlayFrame frame)
    {
        if (IsBusy || !IsCurrent(frame) || !frame.Context.CleanSaved || _screen.Pending is not null
            || _screen.AmmunitionReview5706 is not null || frame.AmmunitionUpgrade11207 is not { } offer) return;
        PublishScreen(frame.Context, _screen with { AmmunitionUpgradeReview11209 = offer });
    }

    public void CancelAmmunitionUpgrade11209(Sr5LocalPlayFrame frame)
    {
        if (!IsBusy && IsCurrent(frame)) PublishScreen(frame.Context, _screen with { AmmunitionUpgradeReview11209 = null });
    }

    public Task ConfirmAmmunitionUpgrade11209Async(Sr5LocalPlayFrame frame,
        SessionPlayAmmunitionUpgradeOffer11207 review, bool confirmed, CancellationToken ct)
    {
        if (!confirmed || !IsCurrent(frame) || !ReferenceEquals(_screen.AmmunitionUpgradeReview11209, review)
            || !ReferenceEquals(frame.AmmunitionUpgrade11207, review)) return Task.CompletedTask;
        return MutateAsync(frame, () =>
        {
            if (!ReferenceEquals(_screen.AmmunitionUpgradeReview11209, review))
                throw new InvalidOperationException("Review the current ammunition adoption first.");
            PublishScreen(frame.Context, _screen with { AmmunitionUpgradeReview11209 = null });
            return ("ammunition-capabilities-adopt/v1", review.Payload);
        }, ct, ammunitionUpgrade: true);
    }

    public Task AdoptMagicCapabilitiesAsync(Sr5LocalPlayFrame frame, bool confirmed, CancellationToken ct)
        => !confirmed ? Task.CompletedTask : MutateAsync(frame, () =>
        {
            if (!confirmed || frame.MagicUpgrade is not { } offer)
                throw new InvalidOperationException("Review the current magic capability offer first.");
            return (SessionPlayEventTypes.MagicCapabilitiesAdopt, offer.Payload);
        }, ct);

    public Task AdoptInitiativeModesAsync(Sr5LocalPlayFrame frame, bool confirmed, CancellationToken ct)
        => MutateAsync(frame, () =>
        {
            if (!confirmed || frame.InitiativeUpgrade is not { } offer)
                throw new InvalidOperationException("Review the current initiative capability offer first.");
            return (SessionPlayEventTypes.InitiativeCapabilitiesAdopt, offer.Payload);
        }, ct);

    public Task ApplyAmmunitionAsync(Sr5LocalPlayFrame frame, Sr5LocalPlayAmmoChoice choice, int rounds, bool confirmed, CancellationToken ct)
        => MutateAsync(frame, () =>
        {
            if (!confirmed || rounds <= 0 || rounds > choice.MaximumRounds
                || !Sr5LocalPlayAmmoChoice.Project(frame.Snapshot).Contains(choice))
                throw new InvalidOperationException("Review a current ammunition choice and quantity first.");
            var r = choice.Transfer with { Rounds = rounds };
            IReadOnlyDictionary<string, RulesetCapabilityValue> payload = new Dictionary<string, RulesetCapabilityValue>
            {
                ["weaponId"] = Sr5LocalPlayActions.Text(r.WeaponId.ToString("D")),
                ["gearId"] = Sr5LocalPlayActions.Text(r.GearId.ToString("D")), ["feed"] = Sr5LocalPlayActions.Text(r.Feed),
                ["rounds"] = Sr5LocalPlayActions.Integer(r.Rounds), ["kind"] = Sr5LocalPlayActions.Text(r.Kind.ToString()),
                ["revision"] = Sr5LocalPlayActions.Text(r.WeaponRevision), ["ammoRevision"] = Sr5LocalPlayActions.Text(r.AmmunitionRevision)
            };
            return (r.Kind == SessionPlayAmmoTransferKind.Unload ? SessionPlayEventTypes.WeaponUnload : SessionPlayEventTypes.WeaponReload, payload);
        }, ct);

    public Task RecordAiDamage10904Async(Sr5LocalPlayFrame frame, SessionPlayAiDamageCommand command,
        bool confirmed, CancellationToken ct)
        => !confirmed ? Task.CompletedTask : MutateAsync(frame, () =>
        {
            if (frame.Snapshot.Play?.AiCondition10904 is not { } before
                || command.Cursor != frame.Snapshot.Play.ReplicaCursor)
                throw new InvalidOperationException("Reload the current AI condition before reviewing damage.");
            _ = Chummer.Application.Session.SessionPlayAiCondition10904.Preview(before, command);
            return (SessionPlayAiDamageCommand.EventType,
                Chummer.Application.Session.SessionPlayAiCondition10904.Encode(command));
        }, ct);

    public Task RecordCondition5412Async(Sr5LocalPlayFrame frame, SessionPlayConditionCommand5412 command,
        bool confirmed, CancellationToken ct)
        => !confirmed ? Task.CompletedTask : MutateAsync(frame, () =>
        {
            if (frame.Snapshot.Play?.Condition5412 is not { } before || command.Cursor != frame.Snapshot.Play.ReplicaCursor)
                throw new InvalidOperationException("Reload the current condition before reviewing treatment.");
            _ = Chummer.Application.Session.SessionPlayConditionRecovery5412.Preview(before, command);
            return (SessionPlayConditionCommand5412.EventType,
                Chummer.Application.Session.SessionPlayConditionRecovery5412.Encode(command));
        }, ct);

    public Task AddTextAsync(Sr5LocalPlayFrame frame, string text, bool annotation, CancellationToken ct)
        => MutateAsync(frame, () =>
        {
            string value = text.Trim();
            if (value.Length == 0 || value.Length > (annotation ? 256 : 2048))
                throw new InvalidOperationException("Enter a shorter note or annotation.");
            var payload = new Dictionary<string, RulesetCapabilityValue>();
            if (annotation)
            {
                payload["effectId"] = Sr5LocalPlayActions.Text(Guid.NewGuid().ToString("N"));
                payload["label"] = Sr5LocalPlayActions.Text(value);
            }
            else payload["text"] = Sr5LocalPlayActions.Text(value);
            return (annotation ? SessionEventTypes.EffectAdd : SessionEventTypes.NoteAppend,
                (IReadOnlyDictionary<string, RulesetCapabilityValue>)payload);
        }, ct);

    private Task MutateAsync(Sr5LocalPlayFrame frame,
        Func<(string Type, IReadOnlyDictionary<string, RulesetCapabilityValue> Payload)> create, CancellationToken ct,
        bool prepareInitiative = false, bool ammunitionUpgrade = false)
        => RunAsync(async () =>
        {
            if (!IsCurrent(frame) || !frame.Context.CleanSaved || _screen.Pending is not null || _screen.AmmunitionReview5706 is not null
                || (_screen.AmmunitionUpgradeReview11209 is not null && !ammunitionUpgrade)) return;
            await refreshRuntime().ConfigureAwait(false);
            bool runtimeMatches = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
            if (!IsCurrent(frame) || !runtimeMatches) return;
            ct.ThrowIfCancellationRequested();
            var (type, payload) = create();
            var history = frame.Snapshot.Play!.History;
            var parent = history.LastOrDefault();
            var envelope = new SessionEventEnvelope(Guid.NewGuid().ToString("N"), frame.Snapshot.OverlayId,
                frame.Snapshot.BaseCharacterVersion, "native-local", frame.Context.Owner.Owner.NormalizedValue,
                checked((parent?.Sequence ?? 0) + 1), type,
                payload.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
                DateTimeOffset.UtcNow, ParentEventId: parent?.EventId);
            var request = new SessionPatchRequest(frame.Snapshot.OverlayId, frame.Snapshot.BaseCharacterVersion, [envelope])
                { OperationId = Guid.NewGuid().ToString("N") };
            var pending = await Task.Run(() => journal.Prepare(frame.Context.Owner.Owner.NormalizedValue,
                frame.Context.CharacterId, request), ct).ConfigureAwait(false);
            // From this point cancellation/navigation never deletes the only request or invents a retry.
            if (SameView(frame.Context)) PublishScreen(frame.Context, new(null, pending, "Original request saved. Applying local action…"));
            if (!Current(frame.Context) || ct.IsCancellationRequested) return;
            if (prepareInitiative)
            {
                bool stillCurrent = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
                if (!Current(frame.Context) || !stillCurrent) return;
                var review = InitiativePreview(frame, pending);
                PublishScreen(frame.Context, new(null, pending, "Review the saved initiative roll. Confirm to apply this exact result.", true)
                    { InitiativeReview = review });
                return;
            }
            await DispatchOriginalAsync(frame.Context, pending).ConfigureAwait(false);
        }, ct);

    private static CharacterInitiativeRollPreview InitiativePreview(Sr5LocalPlayFrame frame, Sr5LocalPlayPending pending)
    {
        var e = pending.Request().Events.Single();
        if (e.EventType != SessionPlayEventTypes.InitiativeRoll
            || !CharacterInitiativeModes.TryParse(e.Payload["mode"].StringValue, out var mode)
            || CharacterInitiativeModes.Find(frame.Snapshot.Play!.Derived, mode) is not { } option)
            throw new InvalidOperationException("The saved initiative mode is unavailable.");
        return CharacterInitiativeModes.Preview(option,
            e.Payload["dice"].Items!.Select(d => checked((int)d.IntegerValue!.Value)).ToArray(), frame.Snapshot.Play.InitiativeScore);
    }

    // Recovery may resolve an old version after a later save. It never becomes a current action frame.
    public async Task RecoverAsync(CancellationToken ct)
    {
        Sr5LocalPlayContext? reloadContext = null;
        await RunAsync(async () =>
        {
            var context = capture();
            if (context is null || !client.SupportsDurableLocalPlay) return;
            var pending = await Task.Run(() => journal.ReadPending(context.Owner.Owner.NormalizedValue, context.CharacterId), ct).ConfigureAwait(false);
            if (!SameView(context) || pending is null || RejectOtherEdition(context, pending)) return;
            await RecoverOriginalAsync(context, pending).ConfigureAwait(false);
            if (pending.HasReviewedAmmunition5706() && _verifiedReceiptApplied && Current(context) && _screen.Pending is null)
                reloadContext = context;
        }, ct).ConfigureAwait(false);
        if (reloadContext is { } admitted && Current(admitted)) await LoadAsync(ct).ConfigureAwait(false);
    }


    public Task ResumeOriginalAsync(CancellationToken ct)
    {
        // Retain the review admission before RunAsync captures a possibly changed
        // owner/selection. A new capture cannot reauthorize an old dialog.
        var admitted = _screenContext;
        var reviewed = Screen;
        if (admitted is null || !Current(admitted) || !reviewed.MayResumeOriginal) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            if (admitted is null || !Current(admitted) || !reviewed.MayResumeOriginal || reviewed.Pending is not { } pending) return;
            await refreshRuntime().ConfigureAwait(false);
            var context = admitted;
            if (!Current(context)) return;
            var request = pending.Request();
            if (pending.OwnerId != context.Owner.Owner.NormalizedValue || pending.CharacterId != context.CharacterId
                || request.BaseCharacterVersion.RulesetId != context.RulesetId
                || !context.CleanSaved || request.BaseCharacterVersion.VersionId != context.Revision.ToString(CultureInfo.InvariantCulture)
                || request.BaseCharacterVersion.RuntimeFingerprint != context.RuntimeFingerprint)
            {
                PublishScreen(context, new(null, pending, "The saved request was never prepared, but the runner changed. It cannot be sent against this version."));
                return;
            }
            bool runtimeMatches = await Task.Run(() => runtimeCurrent(context), ct).ConfigureAwait(false);
            if (!Current(context) || !runtimeMatches) return;
            ct.ThrowIfCancellationRequested();
            if (IsMechanical5262(pending)
                && !await InspectMechanicalOriginal5262Async(context, pending, ct).ConfigureAwait(false)) return;
            // Another view may have settled or replaced the original while this
            // review was open. A previous permission cannot authorize its successor.
            var retained = await Task.Run(() => journal.ReadPending(pending.OwnerId, pending.CharacterId), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!Current(context)) return;
            if (retained != pending)
            {
                PublishScreen(context, new(null, null, "The saved request changed. Reload current play. No action was sent."));
                return;
            }
            PublishScreen(context, new(null, pending, "Applying the saved original request…"));
            await DispatchOriginalAsync(context, pending, resumeLeg: true).ConfigureAwait(false);
        }, ct);
    }

    private async Task DispatchOriginalAsync(Sr5LocalPlayContext context, Sr5LocalPlayPending pending, bool resumeLeg = false)
    {
        try
        {
            // Guard runs on the service worker thread immediately before dispatch, under its original-owner lease.
            await client.ApplyLocalCharacterPatchesAsync(context.Owner, context.CharacterId, pending.Request(),
                () => Current(context) && runtimeCurrent(context) && Current(context), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (Expected(e)) { /* Lost acknowledgement: only the original identity is recoverable. */ }
        await RecoverOriginalAsync(context, pending, authorizeResumeOnRefusal: !resumeLeg).ConfigureAwait(false);
    }

    private bool _verifiedReceiptApplied;

    private static bool RecoveryOutcomeBinds(Sr5LocalPlayPending pending, SessionPlayOperationResult outcome)
    {
        if (outcome.OperationId != pending.OperationId)
            return false;
        var request = pending.Request();
        var digest = pending.PayloadDigest ?? Chummer.Application.Session.SessionPlayEncoding.OperationDigest(
            "apply", request.OverlayId, request.BaseCharacterVersion, request.Events, null);
        if (outcome.PayloadDigest != digest)
            return false;
        if (outcome.Failure is { } failure)
            return failure.OperationId == pending.OperationId && outcome.Snapshot is null;
        return outcome.Snapshot is { } snapshot
            && snapshot.OverlayId == request.OverlayId
            && snapshot.BaseCharacterVersion == request.BaseCharacterVersion;
    }

    private async Task RecoverOriginalAsync(Sr5LocalPlayContext context, Sr5LocalPlayPending pending, bool authorizeResumeOnRefusal = true)
    {
        _verifiedReceiptApplied = false;
        if (IsMechanical5262(pending))
        {
            await InspectMechanicalOriginal5262Async(context, pending).ConfigureAwait(false);
            return;
        }
        var result = await client.RecoverCharacterOperationAsync(context.Owner, context.CharacterId,
            pending.OperationId, CancellationToken.None).ConfigureAwait(false);
        if (result.Payload is { } outcome && result.Failure is null && result.NotImplemented is null
            && RecoveryOutcomeBinds(pending, outcome))
        {
            await Task.Run(() => journal.Complete(pending, outcome)).ConfigureAwait(false);
            _verifiedReceiptApplied = outcome.Failure is null;
            if (SameView(context)) PublishScreen(context, new(null, null, outcome.Failure is null
                ? "Original local action recovered. Reload current play to continue."
                : VerifiedOriginalFailure(pending, outcome))
            {
                HasVerifiedReceipt = true,
                // Complete above verifies and durably retains the original result.
                // Show its accepted values now; a fresh Load still owns new actions.
                CommittedActionSnapshot = outcome.Failure is null && Current(context)
                    && outcome.Snapshot is { } snapshot && Matches(context, snapshot) ? snapshot : null
            });
        }
        else if (SameView(context)) PublishScreen(context, new(null, pending, result.Failure?.Code == "operation-not-prepared"
            ? "Core has no prepared operation for this ID. You may explicitly send the saved original request if its runner version is still current."
            : Failure(result.Failure, hasPending: true), result.Failure?.Code == "operation-not-prepared" && authorizeResumeOnRefusal));
    }

    private async Task RunAsync(Func<Task> action, CancellationToken ct,
        Func<Sr5LocalPlayLoadStage>? loadStage = null)
    {
        DiscardUnrelatedScreen();
        if (!await mutations.WaitAsync(0, ct).ConfigureAwait(false)) return;
        IsBusy = true;
        Sr5LocalPlayContext? original = null;
        try
        {
            original = capture();
            if (workspaceOperation is null) await action().ConfigureAwait(false);
            else await workspaceOperation(action, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* A journaled request stays available for recovery. */ }
        catch (Exception e) when (Expected(e) || e is InvalidDataException)
        {
            // Never render source digests, serialized payloads, account identifiers or raw exception text.
            var pending = original is not null && SameView(original) ? Screen.Pending : null;
            if (loadStage is not null)
            {
                var stage = loadStage();
                PublishScreen(original, new(null, pending, pending is not null
                    ? "Local play could not load. Recover the saved original request before another action."
                    : stage == Sr5LocalPlayLoadStage.PendingRequests
                        ? "Local play could not read its saved requests. Reload this runner to try again. No action was sent."
                        : "Local play could not load. Reload this runner to try again. No action was sent.")
                { LoadFailure = new(stage, LoadError(e)) });
            }
            else PublishScreen(original, new(null, pending, pending is null
                ? "Local play could not finish. Reload current play."
                : "Local play could not finish. Reload this runner, then recover its original saved request."));
        }
        finally
        {
            try { DiscardUnrelatedScreen(); }
            finally { IsBusy = false; mutations.Release(); }
        }
    }
    private static Sr5LocalPlayLoadError LoadError(Exception e) => e switch
    {
        IOException or UnauthorizedAccessException => Sr5LocalPlayLoadError.Storage,
        InvalidDataException or System.Text.Json.JsonException => Sr5LocalPlayLoadError.InvalidData,
        ArgumentException => Sr5LocalPlayLoadError.InvalidArgument,
        OverflowException => Sr5LocalPlayLoadError.Arithmetic,
        _ => Sr5LocalPlayLoadError.InvalidState
    };
    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or InvalidOperationException
        or System.Text.Json.JsonException or OperationCanceledException or ArgumentException or OverflowException or TimeoutException;
    private static string Failure(SessionPlayFailure? failure, bool hasPending = false) => (failure?.Kind switch
    {
        "conflict" => "The runner, runtime or local history changed. Reload current play. History was not overwritten.",
        "validation" => "This action lacks current source authority or is outside its supported bounds. Reload the available actions.",
        _ => "Current local play authority is unavailable. An equipment source, selected option or unsupported effect may need attention."
    }) + (hasPending ? " Recover the saved original request before another action." : "");
}
