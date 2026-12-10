using Chummer.Application.Characters;
using Chummer.Application.Session;
using System.Security.Cryptography;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public sealed partial class Sr5LocalPlayPresenter
{
    public Task RollDroneAttackAsync(Sr5LocalPlayFrame frame, SessionDroneAttackLoadoutReview review, CancellationToken ct)
        => RollDroneAttackAsync(frame, review, null, ct);

    public Task RollSharedDroneAttackAsync(Sr5LocalPlayFrame frame, SessionDroneAttackLoadoutReview review,
        CharacterCareerGearEquipmentCatalog catalog, CancellationToken ct)
        => RollDroneAttackAsync(frame, review, catalog, ct);

    private Task RollDroneAttackAsync(Sr5LocalPlayFrame frame, SessionDroneAttackLoadoutReview review,
        CharacterCareerGearEquipmentCatalog? sharedCatalog, CancellationToken ct)
        => MutateAsync(frame, () =>
        {
            if (sharedCatalog is null)
            {
                if (!review.CanRoll)
                    throw new InvalidOperationException("Preview the current owned drone before rolling.");
            }
            else
            {
                var confirmed = SessionDroneAttackLoadoutQuery.ReviewSharedTargeting(
                    frame.Snapshot.BaseCharacterVersion.RulesetId, sharedCatalog, review.Selection, frame.Snapshot);
                if (confirmed.AttackBlocker is not null || confirmed.DicePool is not (> 0 and <= 100)
                    || confirmed.Source?.Accuracy is not > 0 || !CharacterCareerGearEquipmentTransaction.Same(confirmed, review))
                    throw new InvalidOperationException("The shared Targeting setup changed. Preview the current drone again.");
            }
            if (review.Binding.WorkspaceId.Value != frame.Context.CharacterId
                || review.Binding.ContentRevision != frame.Context.Revision
                || review.Binding.SavedRevision != frame.Context.Revision
                || !CharacterCareerGearEquipmentTransaction.MatchesOwner(
                    frame.Context.Owner.Owner, review.Binding))
                throw new InvalidOperationException("Preview the current owned drone before rolling.");
            int[] dice = Enumerable.Range(0, review.DicePool!.Value)
                .Select(_ => RandomNumberGenerator.GetInt32(1, 7)).ToArray();
            int hits = dice.Count(d => d >= 5), ones = dice.Count(d => d == 1);
            // SR5 glitches require MORE than half the dice to be ones (including even pools).
            bool glitch = ones > dice.Length / 2;
            string targeting = sharedCatalog is null
                ? $"Local Targeting {review.Program!.Rating}, only running program; no RCC."
                : $"Shared Targeting {review.Program!.Rating} from RCC {review.Selection.ConsoleId:D}.";
            string result = $"Autonomous drone test · {review.Drone!.Name} · {review.Weapon!.Name}\n"
                + $"{targeting} {review.Selection.Range} range. "
                + $"Pilot {review.Source!.Pilot}; pool {dice.Length}; Accuracy {review.Source.Accuracy}. "
                + $"Dice [{string.Join(", ", dice)}]; hits {hits}; limited hits {Math.Min(hits, review.Source.Accuracy!.Value)}"
                + (glitch ? hits == 0 ? "; critical glitch" : "; glitch" : "")
                + $". Drone {review.Selection.DroneId:D}; weapon {review.Selection.WeaponId:D}; Targeting {review.Selection.ProgramId:D}. "
                + "Standard unopposed SS/SA test only; situational modifiers, defense and ammunition handled separately.";
            // Use the existing durable note envelope. Its exact dice survive uncertain dispatch/recovery.
            return (SessionEventTypes.NoteAppend, (IReadOnlyDictionary<string, RulesetCapabilityValue>)
                new Dictionary<string, RulesetCapabilityValue> { ["text"] = Sr5LocalPlayActions.Text(result) });
        }, ct);
}
