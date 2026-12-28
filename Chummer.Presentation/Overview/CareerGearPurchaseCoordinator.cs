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
    // Gen43 item 1: admission custody of THIS coordinator instance, keyed
    // by (owner, workspace). A restarted process holds no admission
    // custody, so an older entry cannot be cancelled from a new process
    // even with a reconstructed token.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string OwnerId, string WorkspaceId), Guid> _admissionCustody = new();
    public CharacterCareerGearPurchaseResult Commit(OwnerContextStamp owner, CharacterCareerGearPurchaseCommand command, CancellationToken cancellationToken,
        out CareerGearPurchasePendingRecovery? createdIntent)
    {
        createdIntent = null;
        if (!owner.IsValid || !CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(command)
            || command.Binding.OwnerId != owner.Owner.NormalizedValue)
            return new(CharacterCareerGearPurchaseOutcome.Conflict, Error: "gear_invalid_intent");
        // Gen43 item 1: cancellation custody. Only the attempt that CREATED
        // the durable entry may later prove-and-clear it. A duplicate
        // admission (TryAdd refused) holds no custody: the stored intent
        // belongs to another attempt - possibly paused after dispatch or
        // UnknownOutcome - and a missing receipt alone cannot establish that
        // the first writer never dispatched.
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
            // This attempt created the entry; it alone holds the custody
            // token for proven pre-dispatch cancellation.
            created = pending;
            _admissionCustody[(owner.Owner.NormalizedValue, command.Request.WorkspaceId.Value)] = pending.EntryId;
            CharacterCareerGearPurchaseResult inner;
            try { inner = service.Commit(owner.Owner, command, cancellationToken); }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_commit_unresolved");
            }
            if (inner.Outcome is CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed)
            {
                if (!pending.MatchesReceipt(inner.Receipt) || !store.TryClear(pending))
                    return new(CharacterCareerGearPurchaseOutcome.UnknownOutcome, Error: "gear_receipt_unresolved");
            }
            // All non-receipt outcomes remain durable, even apparent refusals: none is proof
            // that the operation was not committed before an interrupted response.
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

    /// <summary>
    /// Gen40 item 1, gen43 item 1: proven pre-dispatch cancellation bound to
    /// attempt custody. The pending intent is cleared ONLY when (a) the
    /// dispatch outcome is a refusal the service itself DECLARED - an
    /// ambiguous outcome or a success never authorizes cancellation, because
    /// a missing receipt alone cannot establish that the first writer never
    /// dispatched - and (b) the caller passes the custody token THIS
    /// coordinator's Commit created for THAT attempt (a restarted process or
    /// a duplicate admission - whose TryAdd was refused - holds none), (c)
    /// the stored entry is exactly that incarnation (instance admission
    /// custody plus EntryId equality, checked before any Lookup), (d) the
    /// entry still binds the exact confirmed command (digest equality), and
    /// (e) a read-only owner-fresh Lookup proves the Core write never landed
    /// (NotFound). Any other case keeps the intent durable. Never replays a
    /// mutation.
    /// </summary>
    public bool TryClearIfPreDispatchCancelled(OwnerContextStamp owner, CharacterWorkspaceId workspaceId, CharacterCareerGearPurchaseCommand command, CareerGearPurchasePendingRecovery? createdIntent,
        CharacterCareerGearPurchaseOutcome dispatchOutcome)
    {
        if (!owner.IsValid || command == default
            || !CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(command)
            || command.Binding.OwnerId != owner.Owner.NormalizedValue)
            return false;
        // Gen43 item 1: only a declared refusal authorizes cancellation. An
        // ambiguous outcome (UnknownOutcome) or a success (Applied /
        // Replayed) never does; the allowlist is fail-closed for any other
        // outcome. Unavailable is the coordinator's own admission refusal -
        // a custody-less caller passes it and is refused below anyway.
        if (dispatchOutcome is not CharacterCareerGearPurchaseOutcome.Conflict
            and not CharacterCareerGearPurchaseOutcome.NotFound
            and not CharacterCareerGearPurchaseOutcome.Unavailable)
            return false;
        // No custody, no cancellation - even on a digest match. The token
        // must be the one this attempt created, and THIS instance must have
        // admitted it; a restarted coordinator or a duplicate admission is
        // refused here, before any Lookup, preserving uncertain and older
        // entries.
        if (createdIntent is null || !createdIntent.IsValid)
            return false;
        if (!_admissionCustody.TryGetValue((owner.Owner.NormalizedValue, workspaceId.Value), out var custodyEntryId)
            || custodyEntryId != createdIntent.EntryId)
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
