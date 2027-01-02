using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Presentation;

namespace Chummer.Desktop.Runtime;

public sealed partial class InProcessChummerClient : IOwnerBoundWorkspaceDisplayObservationClient,
    IOwnerBoundWorkspaceStartupObservationClient, IOwnerBoundWorkspaceRefreshObservationClient,
    IOwnerBoundWorkspaceWeaponsDisplayClient, IOwnerBoundWorkspaceWeaponsSnapshotDisplayClient,
    IOwnerBoundPlayEquipmentDisplayClient
{
    // Only these display-read entry points consult the invocation-local value.
    // Capture it before queueing; do not depend on the executor's ambient context.
    // Core receives an explicit, closed observation and repeats live admission.
    private readonly AsyncLocal<DisplayObservation6178?> _displayObservation6178 = new();
    private sealed class DisplayObservation6178(OwnerContextStamp owner, CharacterWorkspaceId id,
        IWorkspaceCurrentDisplayObservation observation, CancellationToken cancellationToken)
        : IWorkspaceCurrentDisplayObservation, IWorkspaceCurrentConditionMonitorObservation,
            IWorkspaceCurrentWeaponsObservation, IWorkspaceCurrentWeaponsSnapshotObservation
    {
        public OwnerContextStamp Owner { get; } = owner;
        public CharacterWorkspaceId Id { get; } = id;
        public IWorkspaceCurrentDisplayObservation Observation { get; } = observation;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        private int retired;

        public void RequireActive()
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref retired) != 0)
                throw new InvalidOperationException("The display observation has ended.");
        }

        public CommandResult<WorkspaceDocumentSnapshot> GetWorkspace(
            IOwnerContextLease lease, CancellationToken ct = default)
            => Read(ct, token => Observation.GetWorkspace(lease, token));

        public CommandResult<WorkspaceOverviewProjection> GetOverview(
            IOwnerContextLease lease, CancellationToken ct = default)
            => Read(ct, token => Observation.GetOverview(lease, token));

        public bool SupportsConditionMonitor => Observation is
            IWorkspaceCurrentConditionMonitorObservation { SupportsConditionMonitor: true };

        public CommandResult<CharacterConditionMonitorSection> GetConditionMonitor(
            IOwnerContextLease lease, CancellationToken ct = default)
            => Read(ct, token => Observation is
                IWorkspaceCurrentConditionMonitorObservation { SupportsConditionMonitor: true } conditions
                    ? conditions.GetConditionMonitor(lease, token)
                    : new CommandResult<CharacterConditionMonitorSection>(false, null,
                        "Condition projection is unavailable in this display observation.",
                        WorkspaceOperationOutcome.Unavailable));

        public bool SupportsWeaponsSnapshot =>
            Observation is DisplayObservation6178 nested
                ? nested.SupportsWeaponsSnapshot
                : Observation is IWorkspaceCurrentWeaponsSnapshotObservation && SupportsWeapons;

        public CommandResult<WorkspaceWeaponsSnapshot> GetWeaponsSnapshot(
            IOwnerContextLease lease, CancellationToken ct)
            => Read(ct, token => Observation is IWorkspaceCurrentWeaponsSnapshotObservation paired && SupportsWeaponsSnapshot
                ? paired.GetWeaponsSnapshot(lease, token)
                : new CommandResult<WorkspaceWeaponsSnapshot>(false, null,
                    "The equipment observation is unavailable.", WorkspaceOperationOutcome.Unavailable));

        public bool SupportsWeapons => Observation is IWorkspaceCurrentWeaponsObservation { SupportsWeapons: true };

        public CommandResult<CharacterWeaponsSection> GetWeapons(
            IOwnerContextLease lease, CancellationToken ct = default)
            => Read(ct, token => Observation is IWorkspaceCurrentWeaponsObservation { SupportsWeapons: true } weapons
                ? weapons.GetWeapons(lease, token)
                : new CommandResult<CharacterWeaponsSection>(false, null,
                    "Weapons projection unavailable in this display observation.", WorkspaceOperationOutcome.Unavailable));

        private CommandResult<T> Read<T>(CancellationToken ct, Func<CancellationToken, CommandResult<T>> read)
            where T : class
        {
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, ct);
                RequireActive();
                linked.Token.ThrowIfCancellationRequested();
                CommandResult<T> result = read(linked.Token);
                linked.Token.ThrowIfCancellationRequested();
                if (!result.Success || result.Value is null || result.Outcome != WorkspaceOperationOutcome.Success)
                    Dispose();
                else RequireActive();
                return result;
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref retired, 1);
            Observation.Dispose();
        }
    }

    public bool SupportsCurrentWeaponsDisplay => UsesLocalRosterMetadata
        && _workspaceService is IWorkspaceCurrentWeaponsCapability;

    public Task<CommandResult<CharacterWeaponsSection>> GetCurrentWeaponsAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!UsesLocalRosterMetadata || _workspaceService is not IWorkspaceCurrentWeaponsCapability current)
            throw new NotSupportedException("Owner-bound weapons reads are unavailable.");

        // Capture the closed observation before queueing. The actual owner lease is
        // acquired on the queue and held only for the synchronous Core read.
        var observation = CaptureDisplayObservation6178(expectedOwner, id);
        return _workspaceOperations.ExecuteAsync(() => WithReadOwnerLeaseAsync(expectedOwner, lease =>
            observation is IWorkspaceCurrentWeaponsObservation { SupportsWeapons: true } weapons
                ? weapons.GetWeapons(lease, ct)
                : current.GetCurrentDisplayWeapons(_ownerContextAccessor, expectedOwner, lease, id, ct), ct), ct);
    }

    public bool SupportsCurrentWeaponsSnapshot => SupportsCurrentWeaponsDisplay
        && _displayObservation6178.Value is { SupportsWeaponsSnapshot: true };

    public Task<CommandResult<WorkspaceWeaponsSnapshot>> GetCurrentWeaponsSnapshotAsync(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Never start a new observation, borrow from another scope, or switch to
        // the ordinary section reader after the paired read has been selected.
        if (!SupportsCurrentWeaponsSnapshot
            || CaptureDisplayObservation6178(expectedOwner, id) is not DisplayObservation6178 current)
            throw new InvalidOperationException("The equipment observation is unavailable.");
        return _workspaceOperations.ExecuteAsync(() => WithReadOwnerLeaseAsync(expectedOwner,
            lease => current.GetWeaponsSnapshot(lease, ct), ct), ct);
    }

    public async Task<IPlayEquipmentDisplay?> ObservePlayOpeningAsync(ISessionClient session, OwnerContextStamp owner,
        CharacterWorkspaceId id, Func<Task> load, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(load);
        token.ThrowIfCancellationRequested();
        if (session is not InProcessSessionClient local || !local.SharesPlayOwner(_ownerContextAccessor)
            || !SupportsCurrentWeaponsDisplay || _displayObservation6178.Value is not null
            || _startupObservation8161.Value is not null
            || _workspaceService is not IWorkspaceCurrentRuleEnvironmentReadCapability capability)
        {
            await load().ConfigureAwait(false);
            return null;
        }
        var observation = capability.BeginCurrentDisplayObservation(_ownerContextAccessor, owner, id);
        try
        {
            if (observation is not IWorkspacePlayEquipmentObservation display)
            {
                await load().ConfigureAwait(false);
                return null;
            }
            if (!await local.ObserveEquipmentOpeningAsync(owner, id, display, load, token).ConfigureAwait(false))
                return null;
            var result = new PlayEquipmentDisplay(this, owner, id, observation);
            observation = null;
            return result;
        }
        finally { observation?.Dispose(); }
    }

    private sealed class PlayEquipmentDisplay(InProcessChummerClient client, OwnerContextStamp owner,
        CharacterWorkspaceId id, IWorkspaceCurrentDisplayObservation observation) : IPlayEquipmentDisplay
    {
        private IWorkspaceCurrentDisplayObservation? pending = observation;
        private WorkspaceAmmunitionPreviewRead? preview;
        private readonly object gate = new();
        private bool disposed;

        public WorkspaceAmmunitionPreviewRead? TakeAmmunitionPreview()
        {
            lock (gate)
            {
                var value = preview;
                preview = null;
                return value;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                preview?.Dispose();
                preview = null;
            }
            Interlocked.Exchange(ref pending, null)?.Dispose();
        }

        public async Task<CommandResult<WorkspaceWeaponsSnapshot>> ReadAsync(OwnerContextStamp expected,
            CharacterWorkspaceId workspace, CancellationToken token)
        {
            using var current = Interlocked.Exchange(ref pending, null);
            token.ThrowIfCancellationRequested();
            if (owner != expected || id != workspace || current is not IWorkspacePlayEquipmentObservation display
                || client._displayObservation6178.Value is not null || client._startupObservation8161.Value is not null
                || !client.SupportsCurrentWeaponsDisplay)
                throw new InvalidOperationException("The Play equipment observation has ended.");
            WorkspaceAmmunitionPreviewRead? next = null;
            try
            {
                var result = await client._workspaceOperations.ExecuteAsync(() => client.WithReadOwnerLeaseAsync(expected,
                    lease => display.GetWeaponsForPreview(lease, out next, token), token), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (client.RequireOwnerLeaseAccessor().Capture() != expected)
                    throw new InvalidOperationException("The original equipment display owner changed.");
                lock (gate)
                {
                    if (disposed) throw new InvalidOperationException("The Play equipment observation has ended.");
                    if (result.Success && result.Value is not null)
                    {
                        preview = next;
                        next = null;
                    }
                }
                return result;
            }
            finally { next?.Dispose(); }
        }
    }

    public bool SupportsNestedDisplayObservations => true;

    public async Task<T> ObserveWorkspaceDisplayAsync<T>(OwnerContextStamp expectedOwner, CharacterWorkspaceId id,
        Func<CancellationToken, Task<T>> project, CancellationToken cancellationToken)
    {
        // Nested overview/section readers may join only this exact invocation.
        // A failed child poisons the shared Core observation even if its caller
        // catches the failure; it must never revive after restored bytes/identity.
        if (_displayObservation6178.Value is { } active)
        {
            try
            {
                ArgumentNullException.ThrowIfNull(project);
                _ = CaptureDisplayObservation6178(expectedOwner, id);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    active.CancellationToken, cancellationToken);
                linked.Token.ThrowIfCancellationRequested();
                if (!expectedOwner.IsValid || RequireOwnerLeaseAccessor().Capture() != expectedOwner)
                    throw new InvalidOperationException("The original display owner changed.");
                T nestedResult = await project(linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                active.RequireActive();
                if (RequireOwnerLeaseAccessor().Capture() != expectedOwner)
                    throw new InvalidOperationException("The original display owner changed.");
                return nestedResult;
            }
            catch
            {
                active.Dispose();
                _startupObservation8161.Value?.Dispose();
                throw;
            }
        }
        ArgumentNullException.ThrowIfNull(project);
        var startup = CaptureStartupObservation8161(expectedOwner);
        using var startupCancellation = startup is null ? null
            : CancellationTokenSource.CreateLinkedTokenSource(startup.CancellationToken, cancellationToken);
        cancellationToken = startupCancellation?.Token ?? cancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        if (!expectedOwner.IsValid || RequireOwnerLeaseAccessor().Capture() != expectedOwner)
            throw new InvalidOperationException("The original display owner changed.");
        var observation = startup?.Borrow(id)
            ?? (_workspaceService as IWorkspaceCurrentRuleEnvironmentReadCapability)
                ?.BeginCurrentDisplayObservation(_ownerContextAccessor, expectedOwner, id);
        if (observation is null)
        {
            try
            {
                T result = await project(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (RequireOwnerLeaseAccessor().Capture() != expectedOwner)
                    throw new InvalidOperationException("The original display owner changed.");
                return result;
            }
            catch { startup?.Dispose(); throw; }
        }
        using var current = new DisplayObservation6178(expectedOwner, id, observation, cancellationToken);
        _displayObservation6178.Value = current;
        try
        {
            T result = await project(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            current.RequireActive();
            if (RequireOwnerLeaseAccessor().Capture() != expectedOwner)
                throw new InvalidOperationException("The original display owner changed.");
            return result;
        }
        catch { startup?.Dispose(); throw; }
        finally
        {
            // Inherited contexts can retain only a retired Core object after this.
            // They cannot use it to initialize a later observation or mutation.
            _displayObservation6178.Value = null;
        }
    }

    private IWorkspaceCurrentDisplayObservation? CaptureDisplayObservation6178(
        OwnerContextStamp expectedOwner, CharacterWorkspaceId id)
    {
        var startup = CaptureStartupObservation8161(expectedOwner);
        var current = _displayObservation6178.Value;
        if (current is null) return startup?.Borrow(id);
        if (current.Owner != expectedOwner || current.Id != id)
        {
            current.Dispose();
            startup?.Dispose();
            throw new InvalidOperationException("The display observation's owner or workspace changed.");
        }
        current.RequireActive();
        return current;
    }
    private readonly AsyncLocal<StartupObservation8161?> _startupObservation8161 = new();

    private sealed class StartupObservation8161(OwnerContextStamp owner,
        IWorkspaceStartupDisplayObservation observation, CancellationToken cancellationToken) : IDisposable
    {
        public OwnerContextStamp Owner { get; } = owner;
        public IWorkspaceStartupDisplayObservation Observation { get; } = observation;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        private int retired;

        public void RequireActive()
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref retired) != 0)
                throw new InvalidOperationException("The startup display observation has ended.");
        }

        public IWorkspaceCurrentDisplayObservation? Borrow(CharacterWorkspaceId id)
        {
            RequireActive();
            var borrowed = Observation.BorrowWorkspace(id);
            // Direct queued reads also carry the outer cancellation token, even
            // when their caller supplied a different token. Core root disposal
            // invalidates inherited/queued views after this invocation ends.
            return borrowed is null ? null : new DisplayObservation6178(Owner, id, borrowed, CancellationToken);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref retired, 1);
            Observation.Dispose();
        }
    }

    public async Task<T> ObserveWorkspaceRefreshAsync<T>(OwnerContextStamp expectedOwner, CharacterWorkspaceId id,
        Func<CancellationToken, Task<T>> refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        cancellationToken.ThrowIfCancellationRequested();
        if (_startupObservation8161.Value is not null || _displayObservation6178.Value is not null)
        {
            _startupObservation8161.Value?.Dispose();
            _displayObservation6178.Value?.Dispose();
            throw new InvalidOperationException("A workspace refresh is already nested in another observation.");
        }
        RequireStartupOwner8161(expectedOwner);
        var observation = (_workspaceService as IWorkspaceCurrentDisplayRosterCapability)
            ?.BeginWorkspaceRefreshObservation(_ownerContextAccessor, expectedOwner, id);
        if (observation is null)
        {
            T result = await refresh(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            RequireStartupOwner8161(expectedOwner);
            return result;
        }
        // No owner lease crosses this callback. The explicit workspace's first
        // read and every subsequent display/roster read still admit live bytes.
        using var current = new StartupObservation8161(expectedOwner, observation, cancellationToken);
        _startupObservation8161.Value = current;
        try
        {
            T result = await refresh(cancellationToken).ConfigureAwait(false);
            current.RequireActive();
            RequireStartupOwner8161(expectedOwner);
            return result;
        }
        finally
        {
            _startupObservation8161.Value = null;
        }
    }

    public async Task<T> ObserveStartupDisplayAsync<T>(OwnerContextStamp expectedOwner,
        Func<CancellationToken, Task<T>> project, CancellationToken cancellationToken)
    {
        using var prepareTiming = StartupActivities8910.StartActivity("startup-observation-prepare");
        ArgumentNullException.ThrowIfNull(project);
        cancellationToken.ThrowIfCancellationRequested();
        if (_startupObservation8161.Value is not null || _displayObservation6178.Value is not null)
        {
            _startupObservation8161.Value?.Dispose();
            _displayObservation6178.Value?.Dispose();
            throw new InvalidOperationException("A startup display observation is already nested in another observation.");
        }
        RequireStartupOwner8161(expectedOwner);
        var capability = _workspaceService as IWorkspaceCurrentDisplayRosterCapability;
        // Preserve the caller's context until invoking its UI startup callback.
        // The serialized read itself still runs on the background executor.
        var preferredHint = capability is null ? (Admitted: false, WorkspaceId: (string?)null)
            : await _workspaceOperations.ExecuteAsync(() => Task.FromResult(
                ReadPreferredStartupHint(expectedOwner, cancellationToken)), cancellationToken);
        CharacterWorkspaceId? preferred = NormalizeWorkspaceId(preferredHint.WorkspaceId) is { } selected
            ? new CharacterWorkspaceId(selected) : null;
        cancellationToken.ThrowIfCancellationRequested();
        RequireStartupOwner8161(expectedOwner);
        // The optional hint grants no workspace authority. A transient denial
        // must not disable this invocation's display observation: bootstrap uses
        // bounded read admission and may recover while retaining the same owner.
        // Without a hint, Core binds its existing first-successful-row observation
        // under the live leases; every subsequent read retains the fresh fences.
        var observation = capability?.BeginStartupDisplayObservation(
            _ownerContextAccessor, expectedOwner, preferred);
        prepareTiming?.Stop();
        if (observation is null)
        {
            T result = await project(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            RequireStartupOwner8161(expectedOwner);
            return result;
        }
        using var current = new StartupObservation8161(expectedOwner, observation, cancellationToken);
        _startupObservation8161.Value = current;
        try
        {
            T result = await project(cancellationToken).ConfigureAwait(false);
            current.RequireActive();
            RequireStartupOwner8161(expectedOwner);
            return result;
        }
        finally
        {
            // Children must be awaited. Any inherited context holds only this
            // retired holder after completion, never a new startup authority.
            _startupObservation8161.Value = null;
        }
    }

    private (bool Admitted, string? WorkspaceId) ReadPreferredStartupHint(
        OwnerContextStamp expectedOwner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireStartupOwner8161(expectedOwner);
        if (!RequireOwnerLeaseAccessor().TryAcquire(expectedOwner, out IOwnerContextLease? lease))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireStartupOwner8161(expectedOwner);
            // This is only a roster-order hint. Denial must leave the normal
            // owner-bound initialization free to report Pending and recover.
            // No saved state is read without a lease, and actual workspace
            // reads retain their existing admission and retry policy.
            return (false, null);
        }

        string? preferred;
        using (lease)
        {
            if (lease.Stamp != expectedOwner)
                throw new InvalidOperationException("The acquired startup owner does not match the requested operation.");
            cancellationToken.ThrowIfCancellationRequested();
            preferred = _shellSessionService.Load(lease.Stamp.Owner).ActiveWorkspaceId;
            cancellationToken.ThrowIfCancellationRequested();
        }
        cancellationToken.ThrowIfCancellationRequested();
        RequireStartupOwner8161(expectedOwner);
        return (true, preferred);
    }

    private void RequireStartupOwner8161(OwnerContextStamp expectedOwner)
    {
        if (!expectedOwner.IsValid || RequireOwnerLeaseAccessor().Capture() != expectedOwner)
            throw new InvalidOperationException("The original startup owner changed.");
    }

    private StartupObservation8161? CaptureStartupObservation8161(OwnerContextStamp expectedOwner)
    {
        var current = _startupObservation8161.Value;
        if (current is null) return null;
        try
        {
            current.RequireActive();
            if (current.Owner != expectedOwner)
                throw new InvalidOperationException("The startup display observation's owner changed.");
            RequireStartupOwner8161(expectedOwner);
            return current;
        }
        catch { current.Dispose(); throw; }
    }

}
