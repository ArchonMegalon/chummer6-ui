using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using System.Text.Json.Serialization;

namespace Chummer.Presentation.Overview;

/// <summary>Exact confirmed command persisted before a gear purchase dispatch.</summary>
public sealed record CareerGearPurchasePendingRecovery(
    Guid EntryId,
    string OriginalOwnerId,
    bool OriginalOwnerIsLocalSingleUser,
    CharacterWorkspaceId WorkspaceId,
    CharacterCareerGearPurchaseCommand Command,
    string CommandDigest)
{
    public bool BelongsTo(OwnerScope owner, CharacterWorkspaceId workspaceId)
        => OriginalOwnerId == owner.NormalizedValue
           && OriginalOwnerIsLocalSingleUser == owner.IsLocalSingleUser
           && WorkspaceId == workspaceId;

    [JsonIgnore]
    public bool IsValid => EntryId != Guid.Empty
        && !string.IsNullOrWhiteSpace(OriginalOwnerId)
        && OriginalOwnerId == new OwnerScope(OriginalOwnerId).NormalizedValue
        && (!OriginalOwnerIsLocalSingleUser || OriginalOwnerId == OwnerScope.LocalSingleUser.NormalizedValue)
        && CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(Command)
        && Command.Binding.OwnerId == OriginalOwnerId
        && Command.Request.WorkspaceId == WorkspaceId
        && CommandDigest == CharacterCareerGearPurchaseTransaction.CommandDigest(Command);

    public bool MatchesReceipt(CharacterCareerGearPurchaseReceipt? receipt)
        => IsValid && receipt is not null
           && CharacterCareerGearPurchaseTransaction.IsConfirmedCommand(receipt.Command)
           && receipt.CommandDigest == CommandDigest
           && CharacterCareerGearPurchaseTransaction.CommandDigest(receipt.Command) == CommandDigest
           && receipt.ReceiptDigest == CharacterCareerGearPurchaseTransaction.ReceiptDigest(receipt);
}

/// <summary>False means unavailable or corrupt; it never authorizes dispatch.</summary>
public interface ICareerGearPurchaseRecoveryStore
{
    bool TryRead(OwnerScope owner, CharacterWorkspaceId workspaceId, out CareerGearPurchasePendingRecovery? pending);

    /// <summary>
    /// Read-only peek used by the on-open recovery probe to distinguish
    /// "no pending intent" (normal open, stays silent) from "a durable intent
    /// exists" (the unresolved purchase the user must see). Returns false
    /// only when the store itself is unavailable; a store that answers with
    /// no entry returns true with a null entry.
    /// </summary>
    bool TryPeek(OwnerScope owner, CharacterWorkspaceId workspaceId, out CareerGearPurchasePendingRecovery? pending);

    bool TryAdd(CareerGearPurchasePendingRecovery pending);
    bool TryClear(CareerGearPurchasePendingRecovery expected);
}

public sealed class UnavailableCareerGearPurchaseRecoveryStore : ICareerGearPurchaseRecoveryStore
{
    public bool TryRead(OwnerScope owner, CharacterWorkspaceId workspaceId, out CareerGearPurchasePendingRecovery? pending)
    {
        pending = null;
        return false;
    }
    public bool TryPeek(OwnerScope owner, CharacterWorkspaceId workspaceId, out CareerGearPurchasePendingRecovery? pending)
    {
        pending = null;
        return false;
    }
    public bool TryAdd(CareerGearPurchasePendingRecovery pending) => false;
    public bool TryClear(CareerGearPurchasePendingRecovery expected) => false;
}
