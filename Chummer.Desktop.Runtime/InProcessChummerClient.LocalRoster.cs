using System.Text.Json;
using System.Text.Json.Nodes;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Shell;

namespace Chummer.Desktop.Runtime;

public sealed partial class InProcessChummerClient : ILocalRosterMetadataClient
{
    public bool UsesLocalRosterMetadata { get; }

    private static readonly System.Diagnostics.ActivitySource StartupActivities8910 =
        new("Chummer.Startup.Shell8910");

    private IReadOnlyList<WorkspaceListItem> ListLocalRoster(
        OwnerContextStamp original, IOwnerContextLease lease, int? maxCount, CancellationToken ct)
    {
        // Metadata is an authenticated label-only read. Never replace a refused
        // inventory with an ambient list, or use these rows as open authority.
        if (_workspaceStore is not IWorkspaceLocalRosterMetadataCapability metadata)
            throw new InvalidOperationException("The local runner roster is unavailable.");
        var result = metadata.ListLocalRosterMetadata(_ownerContextAccessor, original, lease, maxCount, ct);
        if (!result.Success || result.Outcome != WorkspaceOperationOutcome.Success || result.Value is null)
            throw new InvalidOperationException("The local runner roster is unavailable.");
        return result.Value;
    }

    private IWorkspaceCurrentRuleEnvironmentReadCapability RequireLocalRosterDisplay()
        => _workspaceService as IWorkspaceCurrentRuleEnvironmentReadCapability
            ?? throw new NotSupportedException("Owner-bound current-rule workspace reads are unavailable.");

    private Task<CommandResult<WorkspaceDocumentSnapshot>> GetLocalRosterWorkspaceAsync(
        OwnerContextStamp original, CharacterWorkspaceId id, CancellationToken ct)
    {
        var observation = CaptureDisplayObservation6178(original, id);
        return _workspaceOperations.ExecuteAsync(() => WithReadOwnerLeaseAsync(original,
            lease => observation is not null
                ? observation.GetWorkspace(lease, ct)
                : RequireLocalRosterDisplay().GetCurrentDisplayWorkspace(
                    _ownerContextAccessor, original, lease, id, ct), ct), ct);
    }

    private Task<CommandResult<WorkspaceOverviewProjection>> GetLocalRosterOverviewAsync(
        OwnerContextStamp original, CharacterWorkspaceId id, CancellationToken ct)
    {
        var observation = CaptureDisplayObservation6178(original, id);
        return _workspaceOperations.ExecuteAsync(() => WithReadOwnerLeaseAsync(original,
            lease => observation is not null
                ? observation.GetOverview(lease, ct)
                : RequireLocalRosterDisplay().GetCurrentDisplayOverview(
                    _ownerContextAccessor, original, lease, id, ct), ct), ct);
    }

    private Task<JsonNode> GetLocalRosterSectionAsync(
        OwnerContextStamp original, CharacterWorkspaceId id, string sectionId, CancellationToken ct)
    {
        var observation = CaptureDisplayObservation6178(original, id);
        return _workspaceOperations.ExecuteAsync(() => WithReadOwnerLeaseAsync(original, lease =>
        {
            object section;
            if (sectionId == "conditionmonitor")
            {
                if (_workspaceService is not IWorkspaceCurrentConditionMonitorCapability conditions)
                    throw new NotSupportedException("Owner-bound condition reads are unavailable.");
                var result = observation is IWorkspaceCurrentConditionMonitorObservation { SupportsConditionMonitor: true } observed
                    ? observed.GetConditionMonitor(lease, ct)
                    : conditions.GetCurrentDisplayConditionMonitor(_ownerContextAccessor, original, lease, id, ct);
                if (!result.Success || result.Outcome != WorkspaceOperationOutcome.Success || result.Value is null)
                    throw new InvalidOperationException("The current condition tracks could not be admitted.");
                section = result.Value;
            }
            else if (sectionId is "profile" or "progress" or "skills" or "rules" or "build" or "movement" or "awakening")
            {
                var result = observation is not null
                    ? observation.GetOverview(lease, ct)
                    : RequireLocalRosterDisplay().GetCurrentDisplayOverview(_ownerContextAccessor, original, lease, id, ct);
                if (!result.Success || result.Outcome != WorkspaceOperationOutcome.Success || result.Value is null)
                    throw new InvalidOperationException("The current-rule overview could not be admitted.");
                var overview = result.Value.Overview;
                section = sectionId switch
                {
                    "profile" => overview.Profile,
                    "progress" => overview.Progress,
                    "skills" => overview.Skills,
                    "rules" => overview.Rules,
                    "build" => overview.Build,
                    "movement" => overview.Movement,
                    "awakening" => overview.Awakening,
                    _ => throw new InvalidOperationException("The overview section is unavailable.")
                };
            }
            else
            {
                // Other sections retain Core's strict admission. A private rule
                // environment that this API cannot admit stays unavailable.
                section = _workspaceService.GetSection(lease.Stamp.Owner, id, sectionId)
                    ?? throw new InvalidOperationException("The workspace section is unavailable.");
            }
            return JsonSerializer.SerializeToNode(section, SectionJsonOptions)
                ?? throw new InvalidOperationException("The workspace section returned an empty payload.");
        }, ct), ct);
    }

    private Task<TResult> WithReadOwnerLeaseAsync<TResult>(
        OwnerContextStamp original, Func<IOwnerContextLease, TResult> read, CancellationToken ct)
        => WithLocalRosterReadLeaseAsync(original, read, ct);

    private async Task<TResult> WithLocalRosterReadLeaseAsync<TResult>(
        OwnerContextStamp original, Func<IOwnerContextLease, TResult> read, CancellationToken ct)
    {
        var owners = RequireOwnerLeaseAccessor();
        TimeSpan budget = TimeSpan.FromSeconds(2);
        TimeSpan interval = TimeSpan.FromMilliseconds(10);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        const string refused = "Owner authority changed before dispatch. Reopen the operation before editing.";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan remaining = budget - System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (!original.IsValid || owners.Capture() != original || remaining <= TimeSpan.Zero)
                throw new InvalidOperationException(refused);
            if (owners.TryAcquire(original, out IOwnerContextLease? lease))
            {
                TResult result;
                // Owner leases are thread-affine. No await occurs while held.
                using (lease)
                {
                    ct.ThrowIfCancellationRequested();
                    if (lease is null || lease.Stamp != original)
                        throw new InvalidOperationException(refused);
                    result = read(lease);
                    ct.ThrowIfCancellationRequested();
                }
                ct.ThrowIfCancellationRequested();
                if (owners.Capture() != original)
                    throw new InvalidOperationException(refused);
                return result;
            }
            // Only lease admission may wait. Never replay a store read.
            remaining = budget - System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
                throw new InvalidOperationException(refused);
            await Task.Delay(remaining < interval ? remaining : interval, ct).ConfigureAwait(false);
        }
    }
}
