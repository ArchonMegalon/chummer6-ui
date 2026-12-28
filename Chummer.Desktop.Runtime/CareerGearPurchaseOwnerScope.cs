using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Presentation.Overview;

namespace Chummer.Desktop.Runtime;

/// <summary>Uses the same authority and scoped service as Core, never a nested lease.</summary>
public sealed class CareerGearPurchaseOwnerScope(
    ICharacterCareerGearPurchaseService service,
    IOwnerContextAccessor owners) : ICareerGearPurchaseOwnerScope
{
    public T Run<T>(OwnerContextStamp expected, Func<ICharacterCareerGearPurchaseService, T> action)
    {
        if (service is not WorkspaceCharacterCareerGearPurchaseService scoped
            || owners is not IOwnerContextLeaseAccessor authority)
            throw new InvalidOperationException("The owner-bound gear purchase service is unavailable.");
        if (Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_GEAR_COMMIT_LOST_RESPONSE")
            is "1" or "true")
        {
            // Gen43 item 1 test seam: while armed, the coordinator sees a
            // decorator whose Commit runs the REAL Core commit to completion
            // (expense, gear row and receipt land in the store) and then
            // throws - the response is lost after the commit landed.
            return scoped.RunWithOwnerLease(authority, expected,
                core => action(new CareerGearPurchaseLostResponseSeam(core)));
        }
        return scoped.RunWithOwnerLease(authority, expected, action);
    }
}
/// <summary>
/// Gen43 item 1 (WIN-012) test seam: a decorator around the Core gear
/// purchase service used ONLY while CHUMMER_DESKTOP_GEAR_COMMIT_LOST_RESPONSE=1.
/// Commit runs the real Core commit to completion (expense, gear row and
/// receipt land durably in the workspace store) and then throws - the
/// response is lost after the commit landed. Lookup refuses while armed, so
/// the presenter in-process Recover cannot reconcile; only a fresh process
/// with the seam off proves the receipt-bound recovery. Env-gated (SR6
/// ADVANCE_LOST_RESPONSE precedent, gen33) - production behavior unchanged.
/// </summary>
public sealed class CareerGearPurchaseLostResponseSeam : ICharacterCareerGearPurchaseService
{
    private readonly ICharacterCareerGearPurchaseService _inner;

    public CareerGearPurchaseLostResponseSeam(ICharacterCareerGearPurchaseService inner)
    {
        _inner = inner;
    }

    public CharacterCareerGearPurchaseCatalogResult QueryCatalog(OwnerScope owner, CharacterCareerGearPurchaseCatalogQuery query)
        => _inner.QueryCatalog(owner, query);

    public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request)
        => _inner.Preview(owner, request);

    public CharacterCareerGearPurchasePreviewResult Preview(OwnerScope owner, CharacterCareerGearPurchaseRequest request,
        CharacterCareerGearPurchaseCatalogSelection selection)
        => _inner.Preview(owner, request, selection);

    public CharacterCareerGearPurchaseResult Commit(OwnerScope owner, CharacterCareerGearPurchaseCommand command,
        CancellationToken cancellationToken = default)
    {
        CharacterCareerGearPurchaseResult landed = _inner.Commit(owner, command, cancellationToken);
        if (landed.Outcome is not (CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed))
        {
            return landed;
        }
        throw new CareerGearPurchaseTransportLostException(
            "Gear purchase transport lost after commit (gen43 test seam).");
    }

    public CharacterCareerGearPurchaseResult Lookup(OwnerScope owner, CharacterWorkspaceId workspaceId,
        Guid operationId, string commandDigest)
    {
        throw new CareerGearPurchaseTransportLostException(
            "Gear purchase transport lost on lookup (gen43 test seam).");
    }
}

/// <summary>Gen43 item 1 (WIN-012) test seam exception (env-gated).</summary>
public sealed class CareerGearPurchaseTransportLostException : InvalidOperationException
{
    public CareerGearPurchaseTransportLostException(string message) : base(message) { }
}

