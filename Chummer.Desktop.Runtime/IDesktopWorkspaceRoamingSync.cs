using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Application.Owners;

namespace Chummer.Desktop.Runtime;

public enum DesktopWorkspaceRoamingOutcome
{
    AlreadyCurrent = 0,
    Applied = 1,
    Conflict = 2,
    Unavailable = 3,
    Unauthorized = 4
}

public sealed record DesktopWorkspaceRoamingResult(
    DesktopWorkspaceRoamingOutcome Outcome,
    CharacterWorkspaceId? WorkspaceId = null,
    long? RemoteRevision = null,
    string? ServerToken = null)
{
    public bool Success => Outcome is DesktopWorkspaceRoamingOutcome.Applied
        or DesktopWorkspaceRoamingOutcome.AlreadyCurrent;

    /// <summary>Presentation-facing recovery hint; never a raw server error or payload.</summary>
    public string? SourceRecoveryMessage { get; init; }

    public static DesktopWorkspaceRoamingResult AlreadyCurrent(CharacterWorkspaceId? workspaceId = null)
        => new(DesktopWorkspaceRoamingOutcome.AlreadyCurrent, workspaceId);
}

internal static class DesktopWorkspaceRoamingPolicy
{
    public static TimeSpan DefaultOperationTimeout { get; } = TimeSpan.FromSeconds(10);
}

public interface IDesktopWorkspaceRoamingSync
{
    Task<DesktopWorkspaceRoamingResult> SynchronizeInboundAsync(OwnerScope owner, CancellationToken ct);

    Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(
        OwnerScope owner,
        CharacterWorkspaceId workspaceId,
        CancellationToken ct);
}

/// <summary>Preserves local work while the desktop roaming contract is being qualified.</summary>
public sealed class UnavailableDesktopWorkspaceRoamingSync : IDesktopWorkspaceRoamingSync
{
    public const string AvailabilityMessage = "Automatic character sync is unavailable in this preview. Linking your account does not enable character sync.";

    public Task<DesktopWorkspaceRoamingResult> SynchronizeInboundAsync(OwnerScope owner, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new DesktopWorkspaceRoamingResult(DesktopWorkspaceRoamingOutcome.Unavailable));
    }

    public Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(
        OwnerScope owner, CharacterWorkspaceId workspaceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new DesktopWorkspaceRoamingResult(DesktopWorkspaceRoamingOutcome.Unavailable, workspaceId));
    }
}

public interface IOwnerBoundDesktopWorkspaceRoamingSync
{
    Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId, CancellationToken ct);
}

/// <summary>Opt-in for adapters that durably admit one original before transferring it.</summary>
public interface IOwnerBoundPreparedDesktopWorkspaceRoamingSync : IOwnerBoundDesktopWorkspaceRoamingSync
{
    Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundWithinBudgetAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId, DesktopWorkspaceRoamingBudget budget);
}

/// <summary>One bounded validation stage, then at most one bounded original-transfer stage.</summary>
public sealed class DesktopWorkspaceRoamingBudget : IDisposable
{
    private readonly TimeSpan _stageTimeout;
    private readonly long _started = System.Diagnostics.Stopwatch.GetTimestamp();
    private readonly CancellationTokenSource _deadline;
    private int _transferStarted;

    public DesktopWorkspaceRoamingBudget(TimeSpan stageTimeout)
    {
        if (stageTimeout <= TimeSpan.Zero || stageTimeout > TimeSpan.FromMilliseconds(uint.MaxValue - 1))
            throw new ArgumentOutOfRangeException(nameof(stageTimeout));
        _stageTimeout = stageTimeout;
        _deadline = new(stageTimeout);
        Token = _deadline.Token;
    }

    public CancellationToken Token { get; }

    // Call only after local/owner/lineage/CAS validation and durable original
    // custody, immediately before its transport call. Transport includes signed
    // preparation, chunks/seals and publication/recovery; entry is NOT HTTP dispatch.
    // No phase after this can renew the deadline. Total observation <= two stages.
    public void BeginOriginalTransfer()
    {
        Token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _transferStarted, 1, 0) != 0)
            throw new InvalidOperationException("An original transfer budget cannot be renewed.");
        // A delayed timer callback cannot resurrect an expired validation stage.
        if (System.Diagnostics.Stopwatch.GetElapsedTime(_started) >= _stageTimeout)
        {
            _deadline.Cancel();
            Token.ThrowIfCancellationRequested();
        }
        _deadline.CancelAfter(_stageTimeout);
        Token.ThrowIfCancellationRequested();
    }

    public void Dispose() => _deadline.Dispose();
}

public sealed class NoOpDesktopWorkspaceRoamingSync : IDesktopWorkspaceRoamingSync, IOwnerBoundDesktopWorkspaceRoamingSync
{
    public Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(
        OwnerContextStamp originalOwner, CharacterWorkspaceId workspaceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(originalOwner.IsValid
            ? DesktopWorkspaceRoamingResult.AlreadyCurrent(workspaceId)
            : new DesktopWorkspaceRoamingResult(DesktopWorkspaceRoamingOutcome.Unavailable));
    }

    public Task<DesktopWorkspaceRoamingResult> SynchronizeInboundAsync(OwnerScope owner, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DesktopWorkspaceRoamingResult.AlreadyCurrent());
    }

    public Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(
        OwnerScope owner,
        CharacterWorkspaceId workspaceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DesktopWorkspaceRoamingResult.AlreadyCurrent(workspaceId));
    }
}
