using System.Security.Cryptography;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    public Task RollMeleeTestAsync(Sr5LocalPlayFrame frame, CharacterMeleeWeaponTest quote, CancellationToken ct)
        => MutateAsync(frame, () =>
        {
            if (frame.Snapshot.Play?.Derived.MeleeWeaponTests?.Count(t => t == quote) != 1
                || quote.UnavailableReason is not null || quote.UnpenalizedDicePool is null
                || quote.DicePool is not (>= 1 and <= 100)
                || frame.Snapshot.Play.Condition5412 is { Current.Health: not SessionPlayCrashHealth.Conscious })
                throw new InvalidOperationException("Review an available current melee dice pool before rolling.");
            int[] dice = Enumerable.Range(0, quote.DicePool.Value)
                .Select(_ => RandomNumberGenerator.GetInt32(1, 7)).ToArray();
            string result = $"Melee dice · {quote.WeaponName} · {quote.Skill}; pool {dice.Length}; focus +{quote.FocusDice}. "
                + $"Dice [{string.Join(", ", dice)}]"
                + $". Weapon {quote.WeaponId:D}; focus {quote.FocusId?.ToString("D") ?? "none"}. "
                + "Ordinary dice only; apply limits, defense, damage and situational modifiers separately.";
            // Existing note journal freezes the dice before dispatch and recovers the same request.
            return (SessionEventTypes.NoteAppend, (IReadOnlyDictionary<string, RulesetCapabilityValue>)
                new Dictionary<string, RulesetCapabilityValue> { ["text"] = Sr5LocalPlayActions.Text(result) });
        }, ct);
}
