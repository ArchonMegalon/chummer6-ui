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
    // A caller can read an entry back from disk or supply any outcome enum.
    // Only the original returned object carries proof of a first-hand refusal.
    // Weak keys let abandoned attempts expire without retaining runner data.
    private sealed record Refusal(OwnerContextStamp Owner, CharacterCareerGearPurchaseOutcome Outcome);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CareerGearPurchasePendingRecovery, Refusal> _refusals = new();

    public CharacterCareerGearPurchaseResult Commit(OwnerContextStamp owner, CharacterCareerGearPurchaseCommand command, CancellationToken cancellationToken,
        out CareerGearPurchasePendingRecovery? createdIntent)
    {
        createdIntent = null;
        if (!owner.IsValid || !CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(command)
            || command.Binding.OwnerId != owner.Owner.NormalizedValue)
            return new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_invalid_intent");
        CareerGearPurchasePendingRecovery? created = null;
        var result = scope.Run(owner, service =>
        {
            var pending = new CareerGearPurchasePendingRecovery(Guid.NewGuid(), owner.Owner.NormalizedValue,
                owner.Owner.IsLocalSingleUser, command.Request.WorkspaceId, command,
                CharacterCareerGearPurchaseTransaction.CommandDigest(command));
            if (!pending.IsValid || !store.TryAdd(pending))
            {
                // A durable intent that blocks this admission stays fail-closed:
                // the intent resolves only through a digest-bound receipt
                // (Recover) or proven pre-dispatch cancellation by its
                // creating attempt - never by silent re-dispatch inside
                // Commit, and never by a duplicate admission's failure branch.
                return new CharacterCareerGearPurchaseResult(CharacterCareerGearPurchaseOutcome.Unavailable, Error: "gear_intent_unavailable");
            }
            created = pending;
            CharacterCareerGearPurchaseResult inner;
            try
            {
                inner = cancellationToken.IsCancellationRequested
                    ? new(CharacterCareerGearPurchaseOutcome.Canceled)
                    : service.Commit(owner.Owner, command, cancellationToken);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_commit_unresolved");
            }
            if (inner.Outcome is CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed)
            {
                if (!pending.MatchesReceipt(inner.Receipt) || !store.TryClear(pending))
                    return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_receipt_unresolved");
            }
            else if (inner.Receipt is null && inner.Outcome is
                CharacterCareerGearPurchaseOutcome.Canceled or CharacterCareerGearPurchaseOutcome.Conflict)
            {
                // Core refuses these before the write. A timeout, unavailable
                // service, missing receipt or lost response grants no proof.
                _refusals.Add(pending, new Refusal(owner, inner.Outcome));
            }
            return inner;
        });
        createdIntent = created;
        return result;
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

    /// <summary>Clear only a refusal observed for this invocation, under its original owner.</summary>
    public bool TryClearIfPreDispatchCancelled(OwnerContextStamp owner, CharacterWorkspaceId workspaceId, CharacterCareerGearPurchaseCommand command, CareerGearPurchasePendingRecovery? createdIntent,
        CharacterCareerGearPurchaseOutcome dispatchOutcome)
    {
        if (!owner.IsValid || command == default
            || !CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(command)
            || command.Binding.OwnerId != owner.Owner.NormalizedValue)
            return false;
        if (createdIntent is null || !createdIntent.IsValid || !createdIntent.BelongsTo(owner.Owner, workspaceId)
            || !_refusals.TryGetValue(createdIntent, out var proof)
            || proof.Owner != owner || proof.Outcome != dispatchOutcome)
            return false;
        return scope.Run(owner, service =>
        {
            if (!store.TryRead(owner.Owner, workspaceId, out var pending))
                return false;
            if (pending is null || !pending.IsValid || !pending.BelongsTo(owner.Owner, workspaceId))
                return false;
            if (pending.EntryId != createdIntent.EntryId)
                return false;
            if (!string.Equals(pending.CommandDigest, CharacterCareerGearPurchaseTransaction.CommandDigest(command), StringComparison.Ordinal))
                return false;
            var lookup = service.Lookup(owner.Owner, workspaceId, pending.Command.Request.OperationId, pending.CommandDigest);
            if (lookup.Outcome is not CharacterCareerGearPurchaseOutcome.NotFound)
                return false;
            if (!store.TryClear(pending)) return false;
            _refusals.Remove(createdIntent);
            return true;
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
