using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Presentation;

/// <summary>
/// Optional display reuse. Each read must retain its live owner, record and source
/// checks; cancellation or failure retires the scope. It grants no mutation authority.
/// </summary>
public interface IOwnerBoundWorkspaceDisplayObservationClient
{
    bool SupportsNestedDisplayObservations => false;
    Task<T> ObserveWorkspaceDisplayAsync<T>(OwnerContextStamp expectedOwner, CharacterWorkspaceId id,
        Func<CancellationToken, Task<T>> project, CancellationToken cancellationToken);
}

/// <summary>Optional shared startup evaluation; never an owner lease or open authority.</summary>
public interface IOwnerBoundWorkspaceStartupObservationClient
{
    Task<T> ObserveStartupDisplayAsync<T>(OwnerContextStamp expectedOwner,
        Func<CancellationToken, Task<T>> project, CancellationToken cancellationToken);
}

/// <summary>Optional evaluation reuse for one awaited refresh, including its fresh roster.</summary>
public interface IOwnerBoundWorkspaceRefreshObservationClient
{
    Task<T> ObserveWorkspaceRefreshAsync<T>(OwnerContextStamp expectedOwner, CharacterWorkspaceId id,
        Func<CancellationToken, Task<T>> refresh, CancellationToken cancellationToken);
}
