using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation.Overview;

/// <summary>Runs synchronous gear work under the issuing authority's actual owner lease.</summary>
public interface ICareerGearPurchaseOwnerScope
{
    T Run<T>(OwnerContextStamp expected, Func<ICharacterCareerGearPurchaseService, T> action);
}

/// <summary>Persists the exact confirmed command before dispatch; recovery is lookup-only.</summary>
public sealed class CareerGearPurchaseCoordinator(
    ICareerGearPurchaseOwnerScope scope,
    ICareerGearPurchaseRecoveryStore store)
{
    public CharacterCareerGearPurchaseResult Commit(OwnerContextStamp owner, CharacterCareerGearPurchaseCommand command, CancellationToken cancellationToken)
    {
        if (!owner.IsValid || !CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(command)
            || command.Binding.OwnerId != owner.Owner.NormalizedValue)
            return new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_invalid_intent");
        return scope.Run(owner, service =>
        {
            var pending = new CareerGearPurchasePendingRecovery(Guid.NewGuid(), owner.Owner.NormalizedValue,
                owner.Owner.IsLocalSingleUser, command.Request.WorkspaceId, command,
                CharacterCareerGearPurchaseTransaction.CommandDigest(command));
            if (!pending.IsValid || !store.TryAdd(pending))
            {
                // A durable intent that blocks this admission stays fail-closed:
                // the intent resolves only through a digest-bound receipt
                // (Recover) or proven pre-dispatch cancellation
                // (TryClearIfPreDispatchCancelled) - never by silent
                // re-dispatch inside Commit.
                return new CharacterCareerGearPurchaseResult(CharacterCareerGearPurchaseOutcome.Unavailable, Error: "gear_intent_unavailable");
            }
            CharacterCareerGearPurchaseResult result;
            try { result = service.Commit(owner.Owner, command, cancellationToken); }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_commit_unresolved");
            }
            if (result.Outcome is CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed)
            {
                if (!pending.MatchesReceipt(result.Receipt) || !store.TryClear(pending))
                    return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_receipt_unresolved");
            }
            // All non-receipt outcomes remain durable, even apparent refusals: none is proof
            // that the operation was not committed before an interrupted response.
            return result;
        });
    }

    /// <summary>
    /// Gen40 item 1: read-only peek passthrough. Lets the on-open recovery
    /// probe distinguish "no durable intent" from "a durable intent exists"
    /// without touching Core or mutating the store. Returns false only when
    /// the store itself is unavailable.
    /// </summary>
    public bool TryPeekPendingIntent(OwnerContextStamp owner, CharacterWorkspaceId workspaceId, out CareerGearPurchasePendingRecovery? pending)
    {
        pending = null;
        if (!owner.IsValid) return false;
        return store.TryPeek(owner.Owner, workspaceId, out pending);
    }

    /// <summary>
    /// Gen40 item 1: proven pre-dispatch cancellation. The pending intent is
    /// cleared ONLY when the pending entry still binds the exact confirmed
    /// command (digest equality) AND a read-only owner-fresh Lookup proves the
    /// Core write never landed (NotFound). NotFound is the exact evidence that
    /// no commit exists to lose; any other lookup outcome keeps the intent
    /// durable. Never replays a mutation.
    /// </summary>
    public bool TryClearIfPreDispatchCancelled(OwnerContextStamp owner, CharacterWorkspaceId workspaceId, CharacterCareerGearPurchaseCommand command)
    {
        if (!owner.IsValid || command == default
            || !CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(command)
            || command.Binding.OwnerId != owner.Owner.NormalizedValue)
            return false;
        return scope.Run(owner, service =>
        {
            if (!store.TryRead(owner.Owner, workspaceId, out var pending))
                return false;
            if (pending is null || !pending.IsValid || !pending.BelongsTo(owner.Owner, workspaceId))
                return false;
            if (!string.Equals(pending.CommandDigest, CharacterCareerGearPurchaseTransaction.CommandDigest(command), StringComparison.Ordinal))
                return false;
            var lookup = service.Lookup(owner.Owner, workspaceId, pending.Command.Request.OperationId, pending.CommandDigest);
            if (lookup.Outcome is not CharacterCareerGearPurchaseOutcome.NotFound)
                return false;
            return store.TryClear(pending);
        });
    }

    public CharacterCareerGearPurchaseResult Recover(OwnerContextStamp owner, CharacterWorkspaceId workspaceId)
    {
        if (!owner.IsValid)
            return new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_owner_invalid");
        return scope.Run(owner, service =>
        {
            if (!store.TryRead(owner.Owner, workspaceId, out var pending))
                return new CharacterCareerGearPurchaseResult(CharacterCareerGearPurchaseOutcome.Unavailable, Error: "gear_intent_unavailable");
            if (pending is null) return new(CharacterCareerGearPurchaseOutcome.NotFound);
            if (!pending.IsValid || !pending.BelongsTo(owner.Owner, workspaceId))
                return new(CharacterCareerGearPurchaseOutcome.Corrupt, Error: "gear_intent_invalid");
            var result = service.Lookup(owner.Owner, workspaceId, pending.Command.Request.OperationId, pending.CommandDigest);
            if (result.Outcome is CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed)
            {
                if (!pending.MatchesReceipt(result.Receipt) || !store.TryClear(pending))
                    return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_receipt_unresolved");
            }
            return result;
        });
    }
}
