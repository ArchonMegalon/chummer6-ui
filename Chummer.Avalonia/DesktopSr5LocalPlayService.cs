using Chummer.Application.Owners;
using Chummer.Application.Content;
using Chummer.Application.Session;
using Chummer.Desktop.Runtime;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

/// <summary>
/// Desktop host for local SR5 Play (work order #644 comment 7671773703 item 2).
/// Opens the selected saved SR5 runner directly into a labelled Play window, wiring the
/// production <see cref="Sr5LocalPlayPresenter"/>, current <see cref="ISessionClient"/> and the
/// private <see cref="Sr5LocalPlayJournal"/> through the existing desktop owner, activation,
/// revision and mutation controls. SR6, unsaved and conflicting runners stay out of the SR5
/// mutation path with explicit reasons.
/// </summary>
internal sealed class DesktopSr5LocalPlayService
{
    private readonly Func<CharacterOverviewState> _state;
    private readonly Func<OwnerContextStamp, string, string?> _runtimeFingerprint;
    private readonly IOwnerContextLeaseAccessor _owners;
    private readonly CharacterOverviewViewModelAdapter _adapter;
    private readonly IWorkspaceOperationCoordinator _workspaceOperations;
    private readonly ISessionClient _client;
    private readonly Sr5LocalPlayJournal _journal;
    private readonly SemaphoreSlim _mutations = new(1, 1);
    private readonly object _captureGate = new();
    private Sr5LocalPlayContext? _stickyCapture;
    private long _selectionGeneration;

    public DesktopSr5LocalPlayService(
        CharacterOverviewViewModelAdapter adapter,
        IOwnerContextLeaseAccessor owners,
        IActiveRuntimeStatusService runtime,
        ISessionProfileSelectionStore profiles,
        IWorkspaceOperationCoordinator workspaceOperations,
        ISessionClient client,
        Sr5LocalPlayJournal journal)
    {
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _state = () => adapter.State;
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(profiles);
        // Gen45 item 4 (T108): the runtime fingerprint is ruleset-parameterized. The
        // admission ruleset of the workspace being captured is resolved from the live
        // overview state so SR6 runners fingerprint against the SR6 runtime profile.
        _runtimeFingerprint = (owner, characterId) =>
        {
            if (_owners.Capture() != owner) return null;
            var workspace = _state().Session.FindWorkspace(new CharacterWorkspaceId(characterId))
                ?? ( _state().ActiveWorkspace?.Id.Value == characterId ? _state().ActiveWorkspace : null);
            var ruleset = workspace?.RulesetId;
            if (string.IsNullOrWhiteSpace(ruleset)
                || (ruleset != "sr5" && ruleset != "sr6")) return null;
            var active = runtime.GetActiveProfileStatus(owner.Owner, ruleset);
            if (active is null || active.RulesetId != ruleset || string.IsNullOrWhiteSpace(active.RuntimeFingerprint)) return null;
            var selected = profiles.Get(owner.Owner, characterId);
            if (selected is not null && (selected.RulesetId != ruleset || selected.RuntimeFingerprint != active.RuntimeFingerprint)) return null;
            return _owners.Capture() == owner ? active.RuntimeFingerprint : null;
        };
        _workspaceOperations = workspaceOperations ?? throw new ArgumentNullException(nameof(workspaceOperations));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _adapter.Updated += OnOverviewUpdated;
    }

    private void OnOverviewUpdated(object? sender, EventArgs args)
    {
        lock (_captureGate)
        {
            if (_stickyCapture is not { } captured) return;
            var state = _state();
            var workspace = state.ActiveWorkspace;
            if (workspace is null || workspace.Id.Value != captured.CharacterId
                || !Admit(workspace).IsAdmitted || workspace.SavedRevision != captured.Revision
                || workspace.ContentRevision != captured.Appearance || state.DisplayOwnerContext != captured.Owner
                || state.Profile?.Created != true)
                _stickyCapture = null;
        }
    }


    /// <summary>Labelled Play admission for the classic character workspace strip.</summary>
    public DesktopSr5LocalPlayAdmission Evaluate(string? workspaceIdValue)
    {
        CharacterOverviewState state = _state();
        OpenWorkspaceState? workspace = ResolveWorkspace(state, workspaceIdValue);
        return Admit(workspace);
    }

    /// <summary>Structured admission the strip button binds to (enabled/disabled with reason).</summary>
    public DesktopSr5LocalPlayAdmission EvaluateActive()
    {
        var state = _state();
        var admission = Admit(state.ActiveWorkspace);
        if (admission.IsAdmitted && state.Profile?.Created != true)
            return new(false, "Finish character creation before opening local play.", admission.WorkspaceIdValue);
        return admission;
    }

    private static OpenWorkspaceState? ResolveWorkspace(CharacterOverviewState state, string? workspaceIdValue)
    {
        if (workspaceIdValue is not { } wanted)
        {
            return state.ActiveWorkspace;
        }
        return state.Session.FindWorkspace(new CharacterWorkspaceId(wanted));
    }

    internal static DesktopSr5LocalPlayAdmission Admit(OpenWorkspaceState? workspace)
    {
        if (workspace is null)
        {
            return new DesktopSr5LocalPlayAdmission(false, "Open a saved runner to play it locally.", null);
        }
        if (!workspace.HasSavedWorkspace)
        {
            return new DesktopSr5LocalPlayAdmission(false, "Save the runner before opening local play.", workspace.Id.Value);
        }
        if (workspace.IsDirty)
        {
            return new DesktopSr5LocalPlayAdmission(false, "Save the runner first: local play binds to the saved revision.", workspace.Id.Value);
        }
        if (workspace.ConflictState is not null)
        {
            return new DesktopSr5LocalPlayAdmission(false, "Resolve the workspace conflict before opening local play.", workspace.Id.Value);
        }
        // Gen45 item 4 (T108): local play admits both shipping rulesets. SR5 keeps its
        // full durable-play mechanics; SR6 admission is real but its play mechanics are
        // Core-dependent (Core 219 durable-play authority is SR5-only) and surface the
        // typed projection failure in the window. SR5-only operations stay refused.
        if (!string.Equals(workspace.RulesetId, "sr5", StringComparison.Ordinal)
            && !string.Equals(workspace.RulesetId, "sr6", StringComparison.Ordinal))
        {
            return new DesktopSr5LocalPlayAdmission(false, "Local play supports SR5 and SR6; this runner uses " + workspace.RulesetId + ".", workspace.Id.Value);
        }
        return new DesktopSr5LocalPlayAdmission(true, null, workspace.Id.Value);
    }


    /// <summary>
    /// Capture the live local-play context for the admitted runner. Null when admission lapsed.
    /// Sticky per (owner, character, saved revision): repeated captures return an equal context so
    /// the presenter's record-equality IsCurrent gate holds across mutations. Only a real state
    /// change (new save, different owner, different runner) yields a new generation.
    /// </summary>
    public Sr5LocalPlayContext? TryCapture(string workspaceIdValue)
    {
        CharacterOverviewState state = _state();
        OpenWorkspaceState? workspace = ResolveWorkspace(state, workspaceIdValue);
        if (workspace is null || state.ActiveWorkspace?.Id != workspace.Id
            || state.Profile?.Created != true || !Admit(workspace).IsAdmitted)
        {
            lock (_captureGate) _stickyCapture = null;
            return null;
        }
        if (state.DisplayOwnerContext is not { } owner || !owner.IsValid || _owners.Capture() != owner)
        {
            lock (_captureGate) _stickyCapture = null;
            return null;
        }
        string? fingerprint = _runtimeFingerprint(owner, workspace.Id.Value);
        if (string.IsNullOrWhiteSpace(fingerprint))
        {
            lock (_captureGate) _stickyCapture = null;
            return null;
        }
        lock (_captureGate)
        {
            if (_stickyCapture is { } existing
                && existing.Owner == owner
                && existing.CharacterId == workspace.Id.Value
                && existing.Revision == workspace.SavedRevision
                && existing.Appearance == workspace.ContentRevision
                && existing.RuntimeFingerprint == fingerprint)
            {
                return existing;
            }
            Sr5LocalPlayContext captured = new(
                Owner: owner,
                CharacterId: workspace.Id.Value,
                Revision: workspace.SavedRevision,
                RuntimeFingerprint: fingerprint,
                SelectionGeneration: checked(++_selectionGeneration),
                Appearance: workspace.ContentRevision,
                CleanSaved: true,
                RulesetId: workspace.RulesetId ?? "sr5");
            _stickyCapture = captured;
            return captured;
        }
    }

    /// <summary>Build the production presenter wired to the shared mutation gate.</summary>
    public Sr5LocalPlayPresenter CreatePresenter(Func<Sr5LocalPlayContext?> capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        return new Sr5LocalPlayPresenter(
            _client,
            _journal,
            capture,
            _mutations,
            refreshRuntime: () =>
            {
                if (capture() is { } current) _ = _runtimeFingerprint(current.Owner, current.CharacterId);
                return Task.CompletedTask;
            },
            runtimeCurrent: current => _runtimeFingerprint(current.Owner, current.CharacterId) == current.RuntimeFingerprint,
            workspaceOperation: async (action, ct) =>
            {
                var original = capture();
                if (original is null) return;
                await _workspaceOperations.RunCurrentAsync(new CharacterWorkspaceId(original.CharacterId), async token =>
                {
                    token.ThrowIfCancellationRequested();
                    if (capture() != original) return false;
                    await action().ConfigureAwait(false);
                    return true;
                }, ct).ConfigureAwait(false);
            });
    }

    public Sr5LocalPlayJournal Journal => _journal;

    public ISessionClient Client => _client;
}


/// <summary>Admission decision for the labelled Play action (enabled with reason when disabled).</summary>
internal sealed record DesktopSr5LocalPlayAdmission(bool IsAdmitted, string? DisabledReason, string? WorkspaceIdValue)
{
    /// <summary>Admission for the strip button when no workspace selection is available.</summary>
    public static DesktopSr5LocalPlayAdmission NotOpen { get; } = new(false, "Open a saved runner to play it locally.", null);
}
