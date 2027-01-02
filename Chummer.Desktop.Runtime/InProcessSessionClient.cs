using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Infrastructure.Owners;
using Chummer.Presentation;

namespace Chummer.Desktop.Runtime;

public sealed partial class InProcessSessionClient : ISessionClient
{
    private readonly ISessionService _sessionService;
    private readonly IOwnerContextAccessor _ownerContextAccessor;
    private readonly DurableSessionPlayService? _ammunitionPlay5706;
    private readonly SemaphoreSlim _sessionOperations = new(1, 1);

    // Retain the existing constructor signature for already compiled clients.
    public InProcessSessionClient(
        ISessionService sessionService,
        IOwnerContextAccessor? ownerContextAccessor = null)
        : this(sessionService, ownerContextAccessor, null)
    {
    }

    public InProcessSessionClient(
        ISessionService sessionService,
        IOwnerContextAccessor? ownerContextAccessor,
        DurableSessionPlayService? localPlay)
    {
        _sessionService = sessionService;
        _ownerContextAccessor = ownerContextAccessor ?? new LocalOwnerContextAccessor();
        _ammunitionPlay5706 = localPlay;
    }

    public bool SupportsDurableLocalPlay => true;

    private readonly AsyncLocal<EquipmentOpening?> _equipmentOpening = new();

    private sealed class EquipmentOpening(OwnerContextStamp owner, CharacterWorkspaceId id,
        IWorkspacePlayEquipmentObservation display)
    {
        private int started;
        internal bool Accepted { get; private set; }

        internal SessionApiResult<SessionDashboardProjection> Load(IOwnerContextLeaseAccessor accessor,
            OwnerContextStamp expected, IOwnerContextLease lease, string characterId,
            Func<SessionApiResult<SessionDashboardProjection>> project, CancellationToken token)
        {
            if (owner != expected || id.Value != characterId || Interlocked.Exchange(ref started, 1) != 0)
                throw new InvalidOperationException("This Play opening has ended.");
            SessionApiResult<SessionDashboardProjection>? result = null;
            Accepted = display.ObservePlayOpening(accessor, expected, lease, id, () =>
            {
                result = project();
                return result is { IsImplemented: true, Failure: null, Payload: not null };
            }, token);
            return Accepted || result is { Failure: not null } or { IsImplemented: false }
                ? result! : SessionApiResult<SessionDashboardProjection>.Failed(SessionPlayFailures.Conflict("native-view-changed"));
        }

        internal void End() => Interlocked.Exchange(ref started, 1);
    }

    internal bool SharesPlayOwner(IOwnerContextAccessor owners) => ReferenceEquals(owners, _ownerContextAccessor);

    internal async Task<bool> ObserveEquipmentOpeningAsync(OwnerContextStamp owner, CharacterWorkspaceId id,
        IWorkspacePlayEquipmentObservation display, Func<Task> load, CancellationToken token)
    {
        if (_equipmentOpening.Value is not null) throw new InvalidOperationException("Nested Play opening.");
        var opening = new EquipmentOpening(owner, id, display);
        _equipmentOpening.Value = opening;
        try
        {
            await load().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return opening.Accepted;
        }
        finally
        {
            opening.End();
            _equipmentOpening.Value = null;
        }
    }

    public Task<SessionApiResult<SessionDashboardProjection>> GetLocalCharacterProjectionAsync(
        OwnerContextStamp owner, string characterId, CancellationToken ct)
    {
        var opening = _equipmentOpening.Value;
        return ExecuteOriginalOwnerWithLeaseAsync(owner, lease =>
        {
            var accessor = RequireOwnerLeaseAccessor();
            SessionApiResult<SessionDashboardProjection> Project() =>
                _sessionService.GetCharacterProjectionWithOwnerLease(accessor, owner, lease, characterId, ct);
            return opening is null ? Project() : opening.Load(accessor, owner, lease, characterId, Project, ct);
        }, ct);
    }

    public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyLocalCharacterPatchesAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _sessionService.ApplyCharacterPatchesWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, request), ct);

    public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyLocalCharacterPatchesAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, Func<bool> isCurrent, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => isCurrent()
            ? _sessionService.ApplyCharacterPatchesWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, request)
            : SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Conflict("native-view-changed")), ct);

    public Task<SessionApiResult<SessionPlaySustainingReview>> PreviewCharacterSustainingAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _sessionService.PreviewCharacterSustainingWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, request), ct);
    public Task<SessionApiResult<SessionPlayThreadingReview>> PreviewCharacterThreadingAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _sessionService.PreviewCharacterThreadingWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, request), ct);

    public Task<SessionApiResult<SessionPlayCastingReview>> PreviewCharacterCastingAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _sessionService.PreviewCharacterCastingWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, request), ct);
    public Task<SessionApiResult<SessionPlayElementalReview>> PreviewCharacterElementalFollowupAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _sessionService.PreviewCharacterElementalFollowupWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, request), ct);
    public Task<SessionApiResult<SessionPlayOperationLookup>> InspectCharacterOperationAsync(
        OwnerContextStamp owner, string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOriginalOwnerAsync(owner, scope => _sessionService.InspectCharacterOperation(scope, characterId, request), ct);

    public Task<SessionApiResult<SessionPlayOperationResult>> RecoverCharacterOperationAsync(
        OwnerContextStamp owner, string characterId, string operationId, CancellationToken ct)
        => ExecuteOriginalOwnerWithLeaseAsync(owner, lease => _sessionService.RecoverCharacterOperationWithOwnerLease(RequireOwnerLeaseAccessor(), owner, lease, characterId, operationId), ct);

    private Task<T> ExecuteOriginalOwnerWithLeaseAsync<T>(OwnerContextStamp owner, Func<IOwnerContextLease, T> operation, CancellationToken ct)
    {
        if (!owner.IsValid) throw new InvalidOperationException("A valid original session owner is required.");
        return ExecuteOwnerBoundCoreAsync(RequireOwnerLeaseAccessor(), owner, (_, lease) => operation(lease), ct);
    }

    private Task<T> ExecuteOriginalOwnerAsync<T>(OwnerContextStamp owner, Func<OwnerScope, T> operation, CancellationToken ct)
    {
        if (!owner.IsValid) throw new InvalidOperationException("A valid original session owner is required.");
        return ExecuteOwnerBoundCoreAsync(RequireOwnerLeaseAccessor(), owner, (scope, _) => operation(scope), ct);
    }

    public Task<SessionApiResult<SessionCharacterCatalog>> ListCharactersAsync(CancellationToken ct)
        => ExecuteOwnerBoundAsync(_sessionService.ListCharacters, ct);

    public Task<SessionApiResult<SessionDashboardProjection>> GetCharacterProjectionAsync(string characterId, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.GetCharacterProjection(owner, characterId), ct);

    public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyCharacterPatchesAsync(string characterId, SessionPatchRequest request, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.ApplyCharacterPatches(owner, characterId, request), ct);

    public Task<SessionApiResult<SessionSyncReceipt>> SyncCharacterLedgerAsync(string characterId, SessionSyncBatch batch, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.SyncCharacterLedger(owner, characterId, batch), ct);

    public Task<SessionApiResult<SessionProfileCatalog>> ListProfilesAsync(CancellationToken ct)
        => ExecuteOwnerBoundAsync(_sessionService.ListProfiles, ct);

    public Task<SessionApiResult<SessionRuntimeStatusProjection>> GetRuntimeStateAsync(string characterId, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.GetRuntimeState(owner, characterId), ct);

    public Task<SessionApiResult<SessionRuntimeBundleIssueReceipt>> GetRuntimeBundleAsync(string characterId, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.GetRuntimeBundle(owner, characterId), ct);

    public Task<SessionApiResult<SessionRuntimeBundleRefreshReceipt>> RefreshRuntimeBundleAsync(string characterId, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.RefreshRuntimeBundle(owner, characterId), ct);

    public Task<SessionApiResult<SessionProfileSelectionReceipt>> SelectProfileAsync(string characterId, SessionProfileSelectionRequest request, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.SelectProfile(owner, characterId, request), ct);

    public Task<SessionApiResult<RulePackCatalog>> ListRulePacksAsync(CancellationToken ct)
        => ExecuteOwnerBoundAsync(_sessionService.ListRulePacks, ct);

    public Task<SessionApiResult<SessionOverlaySnapshot>> UpdatePinsAsync(SessionPinUpdateRequest request, CancellationToken ct)
        => ExecuteOwnerBoundAsync(owner => _sessionService.UpdatePins(owner, request), ct);

    private Task<TResult> ExecuteOwnerBoundAsync<TResult>(
        Func<OwnerScope, TResult> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        IOwnerContextLeaseAccessor accessor = RequireOwnerLeaseAccessor();
        OwnerContextStamp expected = accessor.Capture();
        if (!expected.IsValid)
        {
            throw new InvalidOperationException(
                "Owner authority is unavailable. Reopen the session operation before continuing.");
        }

        return ExecuteOwnerBoundCoreAsync(accessor, expected, (scope, _) => operation(scope), cancellationToken);
    }

    private async Task<TResult> ExecuteOwnerBoundCoreAsync<TResult>(
        IOwnerContextLeaseAccessor accessor,
        OwnerContextStamp expected,
        Func<OwnerScope, IOwnerContextLease, TResult> operation,
        CancellationToken cancellationToken)
    {
        await _sessionOperations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The queue may discard work before dispatch. A projection can also
            // stop its reads inside the lease. Never abandon a running mutation.
            return await Task.Run(() =>
            {
                if (!accessor.TryAcquire(expected, out IOwnerContextLease? lease))
                {
                    throw new InvalidOperationException(
                        "Owner authority changed before session dispatch. Reopen the operation before continuing.");
                }

                // Acquire, use and dispose the writer lease on this worker thread.
                // Session services are synchronous; no await or network call may
                // be added inside this lease boundary.
                using (lease)
                {
                    OwnerContextStamp admitted = lease.Stamp;
                    if (admitted != expected)
                    {
                        throw new InvalidOperationException(
                            "The acquired owner authority does not match the requested session operation.");
                    }

                    return operation(admitted.Owner, lease);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sessionOperations.Release();
        }
    }

    private IOwnerContextLeaseAccessor RequireOwnerLeaseAccessor()
        => _ownerContextAccessor as IOwnerContextLeaseAccessor
            ?? throw new InvalidOperationException(
                "This owner authority does not support safe local session dispatch.");
}
