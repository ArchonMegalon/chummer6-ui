using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    public Task PreviewCastingAsync(Sr5LocalPlayFrame frame, SessionPlayCastingOption option,
        int force, int oppositionPool, int castingHits, int oppositionHits, int drainHits, bool ordinaryNoGlitch,
        CancellationToken ct, bool setupOnly = false, SessionPlayIndirectInput? indirect = null)
    {
        if (frame.Snapshot.Play?.Casting is not { } casting || !casting.Choices.Contains(option)) return Task.CompletedTask;
        var payload = new Dictionary<string, RulesetCapabilityValue> {
            ["authority"] = Sr5LocalPlayActions.Text(casting.AuthorityDigest),
            ["cursor"] = Sr5LocalPlayActions.Text(frame.Snapshot.Play.ReplicaCursor),
            ["capability"] = Sr5LocalPlayActions.Text(option.Choice.CapabilityId),
            ["force"] = Sr5LocalPlayActions.Integer(force),
            ["rolls"] = new(RulesetCapabilityValueKinds.List) { Items = setupOnly ? [] : new[] { oppositionPool, castingHits, oppositionHits, drainHits }
                .Select(v => Sr5LocalPlayActions.Integer(v)).ToArray() },
            ["ordinary"] = new(RulesetCapabilityValueKinds.Boolean) { BooleanValue = ordinaryNoGlitch }
        };
        if (option.Choice.IndirectKind is not null)
            payload["indirect"] = setupOnly ? new(RulesetCapabilityValueKinds.Boolean, BooleanValue: false)
                : indirect is null ? new(RulesetCapabilityValueKinds.List, Items: []) : EncodeIndirect5338(indirect);
        return PreviewCasting5296Async(frame, option.Choice.IndirectKind is null
            ? SessionPlayEventTypes.SpellCast : SessionPlayEventTypes.IndirectSpellCast, payload, ct);
    }

    // Typed transport only. All legality, pools, threshold, scatter, damage/AP,
    // resistance and drain calculations belong to Core.
    private static RulesetCapabilityValue EncodeIndirect5338(SessionPlayIndirectInput input)
    {
        RulesetCapabilityValue L(IEnumerable<RulesetCapabilityValue> values) => new(RulesetCapabilityValueKinds.List, Items: values.ToArray());
        RulesetCapabilityValue N(int value) => Sr5LocalPlayActions.Integer(value);
        RulesetCapabilityValue Target(SessionPlayIndirectTargetInput t)
        {
            var fields = new List<RulesetCapabilityValue> { Sr5LocalPlayActions.Text(t.Label),
                N(t.Reaction), N(t.Intuition), N(t.DefenseHits), N(t.Body), N(t.Armor), N(t.SoakHits) };
            if (t.Elemental is { } e)
            {
                var effect = new List<RulesetCapabilityValue> { N(e.ProtectionRating), new(RulesetCapabilityValueKinds.Boolean, BooleanValue: e.EquipmentComplete),
                    L(e.Items.Select(i => L([Sr5LocalPlayActions.Text(i.Label), N(i.Armor), N(i.FireResistance), N(i.IgnitionHits), N(i.ExistingFireDamage)]))),
                    L(e.ElectricalTurnsRemaining.HasValue && e.InitiativeScore.HasValue ? [N(e.ElectricalTurnsRemaining.Value), N(e.InitiativeScore.Value)] : []),
                    Sr5LocalPlayActions.Text(e.AcidSmoke ?? "") };
                if (e.ColdItems is { } cold)
                    effect.Add(L(cold.Select(i => L([Sr5LocalPlayActions.Text(i.Label), N(i.Armor), N(i.Hits), Sr5LocalPlayActions.Text(i.RollOutcome)]))));
                fields.Add(L(effect));
            }
            return L(fields);
        }
        return L([Sr5LocalPlayActions.Text(input.Aim), new(RulesetCapabilityValueKinds.Boolean, BooleanValue: input.OrdinaryTargetsConfirmed),
            L(input.ScatterDice.Select(N)), L(input.Targets.Select(Target))]);
    }

    public Task AdoptIndirectCastingAsync(Sr5LocalPlayFrame frame, bool confirmed, CancellationToken ct)
        => !confirmed ? Task.CompletedTask : MutateAsync(frame, () => {
            if (frame.IndirectUpgrade is not { } offer) throw new InvalidOperationException("Review the indirect casting offer first.");
            return (SessionPlayEventTypes.IndirectCastingAdopt, offer.Payload);
        }, ct);

    private Task PreviewCasting5296Async(Sr5LocalPlayFrame frame, string type,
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
        var review = await client.PreviewCharacterCastingAsync(frame.Context.Owner, frame.Context.CharacterId, request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        PublishScreen(frame.Context, review.Payload is { } reviewed && review.Failure is null && review.NotImplemented is null
            ? new(frame, null, "Review the declared rolls and Core drain result. No action has been saved or sent.") { CastingReview = reviewed }
            : new(frame, null, CastingFailure5296(review.Failure)));
    }, ct);

    public void CancelCastingReview(Sr5LocalPlayFrame frame)
    {
        if (!IsBusy && IsCurrent(frame) && _screen.Pending is null)
            PublishScreen(frame.Context, new(frame, null, "Casting review cancelled. No action was saved or sent."));
    }

    public Task ConfirmCastingAsync(Sr5LocalPlayFrame frame, SessionPlayCastingReview review,
        bool explicitlyConfirmed, CancellationToken ct) => RunAsync(async () =>
    {
        if (!explicitlyConfirmed || review.Outcome is null || !IsCurrent(frame) || !ReferenceEquals(_screen.CastingReview, review)
            || _screen.Pending is not null || !frame.Context.CleanSaved) return;
        await refreshRuntime().ConfigureAwait(false);
        bool current = await Task.Run(() => runtimeCurrent(frame.Context), ct).ConfigureAwait(false);
        if (!IsCurrent(frame) || !current) return;
        ct.ThrowIfCancellationRequested();
        var pending = await Task.Run(() => journal.Prepare(frame.Context.Owner.Owner.NormalizedValue, frame.Context.CharacterId, review.Request, review.PayloadDigest), ct).ConfigureAwait(false);
        if (SameView(frame.Context)) PublishScreen(frame.Context, new(null, pending, "Original casting request saved. Applying this exact request…"));
        if (!Current(frame.Context) || ct.IsCancellationRequested) return;
        await DispatchOriginalAsync(frame.Context, pending).ConfigureAwait(false);
    }, ct);

    private static string CastingFailure5296(SessionPlayFailure? failure) => failure?.Code switch
    {
        "casting-force-outside-magic-bound" => "Force must be between 1 and twice current Magic (maximum supported Force 200).",
        "casting-manual-hits-outside-pool" => "Enter raw hits within the displayed casting and drain pools. Direct casts also need a target pool of 1–100 and resistance hits within it.",
        "casting-ordinary-no-glitch-declaration-required" => "This action requires the ordinary casting conditions and no glitches. Other cases need their own rules support.",
        "casting-condition-incapacitated-or-unavailable" => "Casting is unavailable with a full or unsupported condition track.",
        "casting-drain-overflow-conversion-unavailable" => "This drain crosses a condition-track boundary. Overflow/conversion is not supported; no damage has been applied.",
        "casting-pool-outside-supported-bound" => "The casting pool must be 1–200 and drain resistance 0–200 for this route.",
        "indirect-scatter-required" => "For area casts below 3 limited hits, enter four d6 faces: two for distance and two for direction. Otherwise leave scatter empty.",
        "indirect-defense-input-invalid" => "Single targets need Reaction, Intuition and valid defense hits. Area targets have no opposed defense roll.",
        "indirect-resistance-input-invalid" => "Enter Body 1–100 and ordinary Armor 0–100 for every declared target.",
        "indirect-soak-hits-invalid" => "Soak hits must fit the Core Body + adjusted Armor pool. A missed single target has no soak roll: enter 0.",
        "indirect-ordinary-targets-required" => "Confirm clear line of fire and the complete ordinary living-target declaration. Special defenses and caster exposure need separate rules support.",
        "elemental-source-unavailable" => "The retained source has no verified elemental consumer. No cast was applied.",
        "elemental-protection-invalid" => "Enter the target's Fire Resistance, Nonconductivity or Insulation rating, including explicit 0. Core acid has no Chemical Protection bonus.",
        "elemental-equipment-declaration-required" => "Confirm the complete GM-declared equipment and secondary-effect inputs for each target.",
        "elemental-fire-subjects-required" => "Add the worn armor or exposed clothing/body as an ignition subject, plus any separately tested items required by the GM.",
        "elemental-cold-test-required" => "Supply each directly hit item's Armor, test hits and ordinary/glitch/critical-glitch result. A miss has 0 hits and no glitch; a critical glitch has 0 hits. Include worn Armor when present.",
        "elemental-item-invalid" => "Use unique item labels and ratings within the displayed supported bounds.",
        "elemental-ignition-hits-invalid" => "Ignition hits must fit Core's item Armor plus Fire Resistance minus spell Force pool. Enter 0 for a miss or an already-burning item.",
        "elemental-acid-armor-required" => "Declare one worn-first Armor item for corrosion, or no item for an unarmored target. Do not enter fire-only fields.",
        "elemental-acid-smoke-decision-required" => "Select the GM's acid smoke decision. A missed target has no acid smoke from this contact.",
        "elemental-initiative-required" => "Declare the target's current initiative score, including 0 or a negative score, and remaining electricity turns.",
        "indirect-label-required" => "Enter a target/location description of 1–120 characters with no control characters or surrounding spaces.",
        "indirect-target-duplicate" => "Give every declared target a different label.",
        "indirect-input-shape" or "indirect-integer-required" => "Complete the indirect inputs: one single target or up to 12 area targets, with whole numbers and valid dice faces.",
        _ => Failure(failure)
    };
}
