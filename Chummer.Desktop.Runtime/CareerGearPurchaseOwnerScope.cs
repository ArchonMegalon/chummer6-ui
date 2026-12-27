using Chummer.Application.Characters;
using Chummer.Application.Owners;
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
        return scoped.RunWithOwnerLease(authority, expected, action);
    }
}
