using Chummer.Application.Owners;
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
    private readonly Func<string> _runtimeFingerprint;
    private readonly ISessionClient _client;
    private readonly Sr5LocalPlayJournal _journal;
    private readonly SemaphoreSlim _mutations = new(1, 1);
    private readonly object _captureGate = new();
    private Sr5LocalPlayContext? _stickyCapture;

    public DesktopSr5LocalPlayService(
        Func<CharacterOverviewState> state,
        Func<string> runtimeFingerprint,
        ISessionClient client,
        Sr5LocalPlayJournal journal)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _runtimeFingerprint = runtimeFingerprint ?? throw new ArgumentNullException(nameof(runtimeFingerprint));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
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
        => Admit(ResolveWorkspace(_state(), null));

    private static OpenWorkspaceState? ResolveWorkspace(CharacterOverviewState state, string? workspaceIdValue)
    {
        if (workspaceIdValue is not { } wanted)
        {
            return state.ActiveWorkspace;
        }
        return state.Session.FindWorkspace(new CharacterWorkspaceId(wanted));
    }

    private static DesktopSr5LocalPlayAdmission Admit(OpenWorkspaceState? workspace)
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
        if (!string.Equals(workspace.RulesetId, "sr5", StringComparison.Ordinal))
        {
            return new DesktopSr5LocalPlayAdmission(false, "Local play is SR5-only; this runner uses " + workspace.RulesetId + ".", workspace.Id.Value);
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
        if (workspace is null || !Admit(workspace).IsAdmitted)
        {
            _stickyCapture = null;
            return null;
        }
        if (state.DisplayOwnerContext is not { } owner || !owner.IsValid)
        {
            _stickyCapture = null;
            return null;
        }
        lock (_captureGate)
        {
            if (_stickyCapture is { } existing
                && existing.Owner == owner
                && existing.CharacterId == workspace.Id.Value
                && existing.Revision == workspace.SavedRevision)
            {
                return existing;
            }
            Sr5LocalPlayContext captured = new(
                Owner: owner,
                CharacterId: workspace.Id.Value,
                Revision: workspace.SavedRevision,
                RuntimeFingerprint: _runtimeFingerprint(),
                SelectionGeneration: Environment.TickCount64,
                Appearance: workspace.ContentRevision,
                CleanSaved: true);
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
            refreshRuntime: () => Task.CompletedTask,
            runtimeCurrent: _ => true);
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
