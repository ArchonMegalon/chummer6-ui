using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Chummer.Application.Owners;
using Chummer.Contracts.Owners;

namespace Chummer.Desktop.Runtime;

/// <summary>Admits a queued local import against the owner captured at dispatch.</summary>
public interface IQueuedWorkspaceImportOwnerAccessor : IOwnerContextLeaseAccessor
{
    bool TryAcquireForImport(OwnerContextStamp expected, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IOwnerContextLease? lease);
}

internal static class WorkspaceOwnerLeaseAdmission
{
    internal static TResult Execute<TResult>(IOwnerContextLeaseAccessor accessor,
        OwnerContextStamp expected, Func<OwnerScope, TResult> operation,
        CancellationToken? importAdmission = null)
    {
        IOwnerContextLease? lease = null;
        bool acquired = false;
        if (expected.IsValid)
        {
            if (importAdmission is { } token && accessor is IQueuedWorkspaceImportOwnerAccessor queued)
                acquired = queued.TryAcquireForImport(expected, token, out lease);
            else
                acquired = accessor.TryAcquire(expected, out lease);
        }
        if (!acquired || lease is null)
            throw new InvalidOperationException("Owner authority changed before dispatch. Reopen the operation before editing.");
        using (lease)
        {
            OwnerContextStamp admitted = lease.Stamp;
            if (admitted != expected)
                throw new InvalidOperationException("The acquired owner authority does not match the requested operation.");
            // This synchronous scope never recaptures Current or crosses an await.
            return operation(admitted.Owner);
        }
    }
}
