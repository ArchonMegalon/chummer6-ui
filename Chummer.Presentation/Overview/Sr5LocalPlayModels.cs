using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

// A live UI admission stamp, never game authority or a persisted authentication token.
// Gen45 item 4 (T108): RulesetId binds the context to its ruleset so the presenter
// can reject cross-ruleset overlay snapshots (SR6 contexts must not accept SR5 frames).
public sealed record Sr5LocalPlayContext(OwnerContextStamp Owner, string CharacterId, long Revision,
    string RuntimeFingerprint, long SelectionGeneration, long Appearance, bool CleanSaved,
    string RulesetId = "sr5");

public sealed record Sr5LocalPlayAction(string Id, string Label, string EventType,
    IReadOnlyDictionary<string, RulesetCapabilityValue> Payload, bool Partial = false);

public sealed record Sr5LocalPlayFrame(Sr5LocalPlayContext Context, SessionOverlaySnapshot Snapshot,
    IReadOnlyList<Sr5LocalPlayAction> Actions)
{
    public SessionPlayInitiativeUpgradeOffer? InitiativeUpgrade { get; init; }
    public SessionPlayMagicUpgradeOffer? MagicUpgrade { get; init; }
    public SessionPlayAmmunitionUpgradeOffer11207? AmmunitionUpgrade11207 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SessionPlayIndirectUpgradeOffer? IndirectUpgrade { get; init; }
    public SessionPlayElementalProjection? ElementalEffects { get; init; }
}

// Bounded metadata only: no exception text, paths, owner IDs or character contents.
public enum Sr5LocalPlayLoadStage { PendingRequests, RuntimeRefresh, Projection, RuntimeValidation, Actions }
public enum Sr5LocalPlayLoadError { Storage, InvalidState, InvalidData, InvalidArgument, Arithmetic }
public sealed record Sr5LocalPlayLoadFailure(Sr5LocalPlayLoadStage Stage, Sr5LocalPlayLoadError Error);

public sealed record Sr5LocalPlayScreen(Sr5LocalPlayFrame? Frame, Sr5LocalPlayPending? Pending,
    string Message, bool MayResumeOriginal = false)
{
    public CharacterInitiativeRollPreview? InitiativeReview { get; init; }
    public SessionPlaySustainingReview? SustainingReview { get; init; }
    public SessionPlayCastingReview? CastingReview { get; init; }
    public SessionPlayThreadingReview? ThreadingReview { get; init; }
    public SessionPlayThreadingOutcome? HistoricalThreadingResult { get; init; }
    public SessionPlayAmmunitionReview5701? AmmunitionReview5706 { get; init; }
    public SessionPlayAmmunitionUpgradeOffer11207? AmmunitionUpgradeReview11209 { get; init; }
    public SessionPlayElementalReview? ElementalReview { get; init; }
    public SessionPlayElementalOutcome? HistoricalElementalResult { get; init; }
    // Verified original receipt only. Never an action frame or current condition authority.
    public SessionPlayCastOutcome? HistoricalCastingResult { get; init; }
    // Display the validated durable receipt without another current-source projection.
    // This saved result never supplies actions or current condition authority.
    public SessionOverlaySnapshot? CommittedActionSnapshot { get; init; }
    // The journal verified this result, including a refusal with no snapshot.
    public bool HasVerifiedReceipt { get; init; }
    public Sr5LocalPlayLoadFailure? LoadFailure { get; init; }
    public Sr5LocalPlayProjectionFailure? ProjectionFailure { get; init; }
}

public static class Sr5LocalPlayActions
{
    public const string InitiativeEndConsequence = "Confirm only after the GM ends the encounter. Stop tracking this runner's initiative and return to ordinary checks. Keep all rolls, damage, effects and spent resources. A new initiative roll starts turn tracking again.";
    public const string MagicUpgradeConsequence = "Enable the reviewed source capabilities for future actions in this local history. "
        + "Keep the immutable original origin, damage, sustaining instances, initiative, notes and every old result. "
        + "This adoption casts no spell and changes no canonical character or source files.";
    public const string InitiativeUpgradeConsequence = "Enable the reviewed initiative modes for future rolls in this local history. "
        + "Keep the current score, original dice, notes, annotations and old results. This does not enter VR or astrally project.";
    public static RulesetCapabilityValue Text(string value) => new(RulesetCapabilityValueKinds.String, StringValue: value);
    public static RulesetCapabilityValue Integer(long value) => new(RulesetCapabilityValueKinds.Integer, IntegerValue: value);
    public static RulesetCapabilityValue Boolean(bool value) => new(RulesetCapabilityValueKinds.Boolean, BooleanValue: value);
    public static IReadOnlyList<Sr5LocalPlayAction> Project(SessionOverlaySnapshot snapshot)
    {
        var actions = new List<Sr5LocalPlayAction>();
        if (snapshot.Play is not { } play) return actions;
        foreach (var tracker in snapshot.Trackers.Where(t => t.Definition.SessionSafe))
        {
            var d = tracker.Definition;
            if (d.TrackerId == "edge" && d.MaximumValue is { } maximum
                && CharacterCareerEdgeUseRules.TryProject(true, maximum - tracker.CurrentValue, maximum, out var edge))
            {
                if (CharacterCareerEdgeUseRules.CanApply(edge!, CharacterCareerEdgeUseAction.Spend))
                    Add("edge-spend", "Spend 1 Edge", SessionEventTypes.ResourceSpend, "edge", 1);
                if (CharacterCareerEdgeUseRules.CanApply(edge!, CharacterCareerEdgeUseAction.Regain))
                    Add("edge-restore", "Restore 1 Edge", SessionEventTypes.ResourceRestore, "edge", 1);
            }
            if (d.TrackerId is "physical" or "stun" && d.MinimumValue is { } min && d.MaximumValue is { } max)
            {
                // Enumerate only service-returned bounds; no monitor formula or saved total is authority here.
                if (tracker.CurrentValue < max) Add(d.TrackerId + "-add", "Add 1 " + d.Label, SessionEventTypes.TrackerIncrement, d.TrackerId, 1);
                if (tracker.CurrentValue > min) Add(d.TrackerId + "-remove", "Remove 1 " + d.Label, SessionEventTypes.TrackerDecrement, d.TrackerId, 1);
            }
        }
        if (snapshot.Trackers.Any(t => t.Definition.TrackerId == "physical" && t.Definition.SessionSafe)
            && snapshot.Trackers.Any(t => t.Definition.TrackerId == "stun" && t.Definition.SessionSafe)
            && !play.Diagnostics.Any(d => d.Code == "initiative-authority-unavailable"))
            foreach (var mode in CharacterInitiativeModes.From(play.Derived).Where(m => m.IsAvailable))
                actions.Add(new(mode.Mode == CharacterInitiativeMode.Physical ? "initiative-roll" : "initiative-roll:" + mode.Mode,
                    "Roll " + CharacterInitiativeModes.Label(mode.Mode) + " initiative", SessionPlayEventTypes.InitiativeRoll,
                    new Dictionary<string, RulesetCapabilityValue> { ["mode"] = Text(mode.Mode.ToString()) }));
        if (play.InitiativeScore is > 0)
        {
            var mode = play.InitiativeMode ?? CharacterInitiativeMode.Physical;
            actions.Add(new("initiative-pass", "Next " + CharacterInitiativeModes.Label(mode) + " initiative pass", SessionPlayEventTypes.InitiativePass,
                new Dictionary<string, RulesetCapabilityValue> { ["mode"] = Text(mode.ToString()) }));
        }
        if (snapshot.BaseCharacterVersion.RulesetId == "sr5" && play.InitiativeScore is not null)
            actions.Add(new("initiative-end", "Leave turn tracking", SessionPlayEventTypes.InitiativeEnd,
                new Dictionary<string, RulesetCapabilityValue> { ["gmEndedEncounter"] = Boolean(true) }));
        foreach (var weapon in play.Weapons)
            foreach (var mode in weapon.Modes)
                if (CharacterWeaponFireRules.TryCreatePlan(weapon, weapon.Revision, mode.Mode, out var plan))
                    actions.Add(new("fire:" + weapon.Identity.WeaponId.ToString("D") + ":" + mode.Mode,
                        $"{weapon.DisplayName} · {mode.Mode} · {plan.RoundsConsumed} rounds · {weapon.AmmoRemaining} → {plan.NewAmmoRemaining}",
                        SessionPlayEventTypes.WeaponFire, new Dictionary<string, RulesetCapabilityValue>
                        {
                            ["weaponId"] = Text(weapon.Identity.WeaponId.ToString("D")), ["revision"] = Text(weapon.Revision),
                            ["mode"] = Text(mode.Mode.ToString()), ["confirmPartial"] = Boolean(plan.RequiresPartialConfirmation)
                        }, plan.RequiresPartialConfirmation));
        foreach (var effect in snapshot.ActiveEffects.Where(e => e.IsActive))
            actions.Add(new("remove-effect:" + effect.EffectId, "Remove annotation: " + effect.Label,
                SessionEventTypes.EffectRemove, new Dictionary<string, RulesetCapabilityValue> { ["effectId"] = Text(effect.EffectId) }));
        return actions;
        void Add(string id, string label, string type, string tracker, int amount) => actions.Add(new(id, label, type,
            new Dictionary<string, RulesetCapabilityValue> { ["trackerId"] = Text(tracker), ["amount"] = Integer(amount) }));
    }
}

// Finite service-projected weapon/feed/source combinations. Quantity remains bounded by Core custody.
public sealed record Sr5LocalPlayAmmoChoice(string Id, string Label, SessionPlayAmmoTransfer Transfer, int MaximumRounds,
    int LoadedRounds, int AvailableRounds)
{
    public static IReadOnlyList<Sr5LocalPlayAmmoChoice> Project(SessionOverlaySnapshot snapshot)
    {
        var result = new List<Sr5LocalPlayAmmoChoice>();
        if (snapshot.Play?.Ammunition is not { } ammo) return result;
        foreach (var clip in ammo.Weapons)
        {
            var fire = snapshot.Play.Weapons.SingleOrDefault(w => w.Identity.WeaponId == clip.WeaponId);
            if (fire is null) continue;
            string weaponLabel = clip.DisplayName + " [" + clip.WeaponId.ToString("N")[..8] + "]";
            if (clip.LoadedRounds > 0)
                Add(SessionPlayAmmoTransferKind.Unload, clip.LoadedGearId, clip.Feed ?? "", clip.LoadedRounds,
                    weaponLabel + " · Unload to original inventory", 0);
            foreach (var id in clip.CompatibleGearIds)
            {
                var source = ammo.Inventory.Single(a => a.GearId == id);
                foreach (var feed in clip.Feeds)
                {
                    string label = weaponLabel + " · " + source.DisplayName + " [" + id.ToString("N")[..8] + "] · " + FeedLabel(feed);
                    if ((clip.LoadedRounds == 0 || clip.LoadedGearId == id) && (clip.LoadedRounds == 0 || clip.Feed is null || clip.Feed == feed.Id))
                        Add(SessionPlayAmmoTransferKind.Reload, id, feed.Id, Math.Min(source.AvailableRounds, feed.Capacity - clip.LoadedRounds),
                            label + " · Load/top up", source.AvailableRounds);
                    if (clip.LoadedRounds > 0)
                        Add(SessionPlayAmmoTransferKind.Replace, id, feed.Id,
                            Math.Min(checked(source.AvailableRounds + (clip.LoadedGearId == id ? clip.LoadedRounds : 0)), feed.Capacity),
                            label + " · Replace (return all loaded rounds)", source.AvailableRounds);
                }
            }
            void Add(SessionPlayAmmoTransferKind kind, Guid gear, string feed, int maximum, string label, int available)
            {
                if (maximum <= 0) return;
                var transfer = new SessionPlayAmmoTransfer(kind, clip.WeaponId, gear, feed, 0, fire.Revision, ammo.Revision);
                result.Add(new(clip.WeaponId.ToString("D") + ":" + kind + ":" + gear.ToString("D") + ":" + feed,
                    label, transfer, maximum, clip.LoadedRounds, available));
            }
        }
        return result;
    }
    public static string FeedLabel(SessionPlayAmmoFeed feed)
    {
        string kind = feed.Id.EndsWith("(c)", StringComparison.Ordinal) ? "clip"
            : feed.Id.EndsWith("(cy)", StringComparison.Ordinal) ? "cylinder"
            : feed.Id.EndsWith("(m)", StringComparison.Ordinal) ? "internal magazine"
            : feed.Id.EndsWith("(d)", StringComparison.Ordinal) ? "drum"
            : feed.Id.EndsWith("(belt)", StringComparison.Ordinal) ? "belt" : "feed";
        return $"{kind}: {feed.Capacity} rounds ({feed.Id})";
    }
    public static string ConfigurationLabel(SessionPlayAmmoWeapon weapon) => weapon.Configuration is { } configuration
        ? string.Join(", ", configuration.Attachments.Select(a => a.DisplayName
            + (a.Rating > 0 ? $" (rating {a.Rating})" : "") + (a.Equipped ? "" : " (unequipped)"))) : "";
    public string Review(int rounds) => Transfer.Kind switch
    {
        SessionPlayAmmoTransferKind.Unload => $"{Label}: return {rounds} rounds; loaded {LoadedRounds} → {LoadedRounds - rounds}.",
        SessionPlayAmmoTransferKind.Replace => $"{Label}: return {LoadedRounds} rounds to their original gear, then load {rounds} rounds from the selected source.",
        _ => $"{Label}: move {rounds} rounds from inventory; loaded {LoadedRounds} → {LoadedRounds + rounds}."
    };
}
