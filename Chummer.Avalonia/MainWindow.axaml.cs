using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Chummer.Application.Characters;
using Chummer.Avalonia.Creation;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Chummer.Presentation.UiKit;
using System.IO;
using Microsoft.Extensions.DependencyInjection;

namespace Chummer.Avalonia;

public partial class MainWindow : Window
{
    private static readonly string UiKitShellChromeAdapterMarker = ShellChromeBoundary.RootClass;
    private const string DesktopHeadId = "avalonia";
    private readonly IShellPresenter _shellPresenter;
    private readonly ICommandAvailabilityEvaluator _commandAvailabilityEvaluator;
    private readonly IShellSurfaceResolver _shellSurfaceResolver;
    private readonly IAvaloniaCoachSidecarClient _coachSidecarClient;
    private readonly DesktopAnalyticsClient _desktopAnalyticsClient;
    private readonly ICharacterCreationContactsInteractionPresenter? _creationContactsInteractionPresenter;
    private readonly ICharacterCreationLifestylesInteractionPresenter? _creationLifestylesInteractionPresenter;
    private readonly ICharacterCreationFoundationInteractionPresenter? _creationFoundationInteractionPresenter;
    private readonly ICharacterCreationResourcesInteractionPresenter? _creationResourcesInteractionPresenter;
    private ISr6CreationFoundationInteractionPresenter? _creationSr6FoundationInteractionPresenter;
    private readonly ICharacterCreationLifeModuleJourneyInteractionPresenter? _creationLifeModuleJourneyInteractionPresenter;
    private readonly ICharacterCreationFinalizationService? _creationFinalizationService;
    private readonly ICharacterCreationPrerequisiteService? _creationPrerequisiteService;
    private readonly CreationAiFinishService? _aiFinishService;
    private readonly CharacterOverviewViewModelAdapter _adapter;
    private readonly MainWindowActionExecutionCoordinator _actionExecutionCoordinator;
    private readonly MainWindowInteractionCoordinator _interactionCoordinator;
    private readonly MainWindowLifecycleCoordinator _lifecycleCoordinator;
    private readonly MainWindowTransientStateCoordinator _transientStateCoordinator;
    private readonly MainWindowControls _controls;
    private DesktopPreferenceState _persistedPreferences;
    private bool _preferPersistedPreferencesOnNextRefresh;
    private DesktopInstallLinkingState _installLinkingState;

    // Gen9 WIN-012: once the window begins closing, queued dispatcher refreshes
    // must no-op; a late refresh would otherwise re-route the creation wizard and
    // Show it against a closed owner ('Cannot show a window with a closed owner').
    private bool _isShutdownRefreshSuppressed;

    public MainWindow()
        : this(
            ResolveService<ICharacterOverviewPresenter>(),
            ResolveService<IShellPresenter>(),
            ResolveService<ICommandAvailabilityEvaluator>(),
            ResolveService<IShellSurfaceResolver>(),
            ResolveService<IAvaloniaCoachSidecarClient>(),
            ResolveService<DesktopAnalyticsClient>(),
            ResolveService<CharacterOverviewViewModelAdapter>(),
            ResolveService<ICharacterCreationContactsInteractionPresenter>(),
            ResolveService<ICharacterCreationFoundationInteractionPresenter>(),
            ResolveService<ICharacterCreationResourcesInteractionPresenter>(),
            ResolveService<ICharacterCreationFinalizationService>(),
            ResolveService<ICharacterCreationPrerequisiteService>(),
            ResolveService<CreationAiFinishService>(),
            ResolveService<ICharacterCreationLifestylesInteractionPresenter>(),
            ResolveService<ISr6CreationFoundationInteractionPresenter>(),
            ResolveService<ICharacterCreationLifeModuleJourneyInteractionPresenter>())
    {
    }

    public MainWindow(
        ICharacterOverviewPresenter presenter,
        IShellPresenter shellPresenter,
        ICommandAvailabilityEvaluator commandAvailabilityEvaluator,
        IShellSurfaceResolver shellSurfaceResolver,
        IAvaloniaCoachSidecarClient coachSidecarClient,
        CharacterOverviewViewModelAdapter adapter)
        : this(
            presenter,
            shellPresenter,
            commandAvailabilityEvaluator,
            shellSurfaceResolver,
            coachSidecarClient,
            new DesktopAnalyticsClient(
                App.Services?.GetService<HttpClient>()
                ?? new HttpClient { BaseAddress = DesktopPublicPortalRuntime.ResolvePublicPortalBaseAddress() }),
            adapter)
    {
    }

    public MainWindow(
        ICharacterOverviewPresenter presenter,
        IShellPresenter shellPresenter,
        ICommandAvailabilityEvaluator commandAvailabilityEvaluator,
        IShellSurfaceResolver shellSurfaceResolver,
        IAvaloniaCoachSidecarClient coachSidecarClient,
        DesktopAnalyticsClient desktopAnalyticsClient,
        CharacterOverviewViewModelAdapter adapter)
        : this(
            presenter,
            shellPresenter,
            commandAvailabilityEvaluator,
            shellSurfaceResolver,
            coachSidecarClient,
            desktopAnalyticsClient,
            adapter,
            creationContactsInteractionPresenter: null,
            creationLifestylesInteractionPresenter: null,
            creationFoundationInteractionPresenter: null,
            creationResourcesInteractionPresenter: null,
            creationFinalizationService: null,
            creationAiFinishService: null)
    {
    }

    public MainWindow(
        ICharacterOverviewPresenter presenter,
        IShellPresenter shellPresenter,
        ICommandAvailabilityEvaluator commandAvailabilityEvaluator,
        IShellSurfaceResolver shellSurfaceResolver,
        IAvaloniaCoachSidecarClient coachSidecarClient,
        DesktopAnalyticsClient desktopAnalyticsClient,
        CharacterOverviewViewModelAdapter adapter,
        ICharacterCreationContactsInteractionPresenter? creationContactsInteractionPresenter,
        ICharacterCreationFoundationInteractionPresenter? creationFoundationInteractionPresenter,
        ICharacterCreationResourcesInteractionPresenter? creationResourcesInteractionPresenter,
        ICharacterCreationFinalizationService? creationFinalizationService,
        ICharacterCreationPrerequisiteService? creationPrerequisiteService = null,
        CreationAiFinishService? creationAiFinishService = null,
        ICharacterCreationLifestylesInteractionPresenter? creationLifestylesInteractionPresenter = null,
        ISr6CreationFoundationInteractionPresenter? creationSr6FoundationInteractionPresenter = null,
        ICharacterCreationLifeModuleJourneyInteractionPresenter? creationLifeModuleJourneyInteractionPresenter = null)
    {
        _persistedPreferences = DesktopPreferenceRuntime.LoadOrCreateState(DesktopHeadId);
        DesktopPreferenceStateRuntime.SetCurrent(_persistedPreferences);
        DesktopAppearance.Apply(_persistedPreferences.Theme);
        DesktopLocalizationCatalog.SetCurrentLanguageOverride(_persistedPreferences.Language);
        _installLinkingState = DesktopInstallLinkingRuntime.LoadOrCreateState(DesktopHeadId);
        InitializeComponent();
        InitializeCreationWizard();
        ApplyInstallLinkingChrome(_installLinkingState);
        TryApplyWindowIcon();

        _shellPresenter = shellPresenter;
        _commandAvailabilityEvaluator = commandAvailabilityEvaluator;
        _shellSurfaceResolver = shellSurfaceResolver;
        _coachSidecarClient = coachSidecarClient;
        _desktopAnalyticsClient = desktopAnalyticsClient;
        _creationContactsInteractionPresenter = creationContactsInteractionPresenter;
        _creationLifestylesInteractionPresenter = creationLifestylesInteractionPresenter;
        _creationSr6FoundationInteractionPresenter = creationSr6FoundationInteractionPresenter;
        _creationLifeModuleJourneyInteractionPresenter = creationLifeModuleJourneyInteractionPresenter;
        _creationFoundationInteractionPresenter = creationFoundationInteractionPresenter;
        _creationResourcesInteractionPresenter = creationResourcesInteractionPresenter;
        _creationFinalizationService = creationFinalizationService;
        _creationPrerequisiteService = creationPrerequisiteService;
        _aiFinishService = creationAiFinishService;
        _adapter = adapter;
        ObserveCareerDisplayContext(this, EventArgs.Empty);
        _adapter.Updated += ObserveCareerDisplayContext;
        _actionExecutionCoordinator = new MainWindowActionExecutionCoordinator(
            adapter,
            shellPresenter,
            ApplyUiActionFailure);
        _interactionCoordinator = new MainWindowInteractionCoordinator(presenter, shellPresenter, adapter);
        _transientStateCoordinator = new MainWindowTransientStateCoordinator();

        _controls = MainWindowControlBinder.Bind(
            toolStrip: ToolStripControl,
            classicToolStrip: ClassicToolStripControl,
            summaryHeader: SummaryHeaderControl,
            menuBar: ShellMenuBarControl,
            classicMenuBar: ClassicMenuBarControl,
            characterRoster: CharacterRosterControl,
            navigatorPane: NavigatorPaneControl,
            classicFormPortHost: ClassicFormPortHostControl,
            sectionHost: SectionHostControl,
            commandDialogPane: CommandDialogPaneControl,
            coachSidecar: CoachSidecarControl,
            statusStrip: StatusStripControl,
            classicStatusStrip: ClassicStatusStripControl,
            onImportFileRequested: ToolStrip_OnImportFileRequested,
            onOpenForPrintingRequested: ToolStrip_OnOpenForPrintingRequested,
            onOpenForExportRequested: ToolStrip_OnOpenForExportRequested,
            onImportRawRequested: ToolStrip_OnImportRawRequested,
            onAutoAliceRequested: ToolStrip_OnAutoAliceRequested,
            onSaveRequested: ToolStrip_OnSaveRequested,
            onPrintRequested: ToolStrip_OnPrintRequested,
            onCopyRequested: ToolStrip_OnCopyRequested,
            onDesktopHomeRequested: ToolStrip_OnDesktopHomeRequested,
            onHorizonsRequested: ToolStrip_OnHorizonsRequested,
            onGmPrepRequested: ToolStrip_OnGmPrepRequested,
            onRosterMovementRequested: ToolStrip_OnRosterMovementRequested,
            onRuleEnvironmentStudioRequested: ToolStrip_OnRuleEnvironmentStudioRequested,
            onCloseWorkspaceRequested: ToolStrip_OnCloseWorkspaceRequested,
            onCampaignWorkspaceRequested: ToolStrip_OnCampaignWorkspaceRequested,
            onUpdateStatusRequested: ToolStrip_OnUpdateStatusRequested,
            onInstallLinkingRequested: ToolStrip_OnInstallLinkingRequested,
            onSupportRequested: ToolStrip_OnSupportRequested,
            onReportIssueRequested: ToolStrip_OnReportIssueRequested,
            onSettingsRequested: ToolStrip_OnSettingsRequested,
            onLoadDemoRunnerRequested: ToolStrip_OnLoadDemoRunnerRequested,
            onStartOriginRequested: ToolStrip_OnStartOriginRequested,
            onKeepLocalWorkRequested: SummaryHeader_OnKeepLocalWorkRequested,
            onWorkspaceSupportRequested: SummaryHeader_OnWorkspaceSupportRequested,
            onMenuSelected: MenuBar_OnMenuSelected,
            onRosterWorkspaceSelected: NavigatorPane_OnWorkspaceSelected,
            onWorkspaceSelected: NavigatorPane_OnWorkspaceSelected,
            onNavigationTabSelected: NavigatorPane_OnNavigationTabSelected,
            onSectionActionSelected: NavigatorPane_OnSectionActionSelected,
            onWorkflowSurfaceSelected: NavigatorPane_OnWorkflowSurfaceSelected,
            onSectionQuickActionRequested: SectionHost_OnQuickActionRequested,
            onSectionAttributeEditRequested: SectionHost_OnAttributeEditRequested,
            onSectionCareerAttributeAdvanceRequested: SectionHost_OnCareerAttributeAdvanceRequested,
            onSectionCareerSkillAdvanceRequested: SectionHost_OnCareerSkillAdvanceRequested,
            onSectionCareerKarmaAwardRequested: SectionHost_OnCareerKarmaAwardRequested,
            onSectionCareerNuyenAdjustRequested: SectionHost_OnCareerNuyenAdjustRequested,
            onCoachLaunchOpenRequested: CoachSidecar_OnOpenLaunchRequested,
            onCoachLaunchCopyRequested: CoachSidecar_OnCopyLaunchRequested,
            onCommandSelected: CommandDialogPane_OnCommandSelected,
            onDialogActionSelected: CommandDialogPane_OnDialogActionSelected,
            onDialogFieldValueChanged: CommandDialogPane_OnDialogFieldValueChanged,
            onMenuCommandSelected: MenuBar_OnMenuCommandSelected);
        _lifecycleCoordinator = new MainWindowLifecycleCoordinator(
            this,
            adapter,
            shellPresenter,
            RefreshState,
            OnOpened);
        _lifecycleCoordinator.Attach();
        _controls.ApplyDesktopModeChrome(ClassicModePolicy.ResolveCurrentMode() == DesktopUiMode.Classic);

        RefreshState();
    }

    private Task TrackDesktopShellEventAsync(
        string eventName,
        string surface,
        IReadOnlyDictionary<string, string?>? properties = null,
        CancellationToken ct = default)
        => _desktopAnalyticsClient.TrackShellEventAsync(DesktopHeadId, eventName, surface, properties, ct);

    private static T ResolveService<T>()
        where T : notnull
    {
        IServiceProvider services = App.Services
            ?? throw new InvalidOperationException("Avalonia services are not initialized. Use DI startup to construct MainWindow.");
        return services.GetRequiredService<T>();
    }

    private void TryApplyWindowIcon()
    {
        try
        {
            using Stream stream = AssetLoader.Open(new Uri("avares://Chummer.Avalonia/Assets/chummer.ico"));
            Icon = new WindowIcon(stream);
        }
        catch
        {
            string fallbackIconPath = Path.Combine(AppContext.BaseDirectory, "chummer.ico");
            if (File.Exists(fallbackIconPath))
            {
                try
                {
                    Icon = new WindowIcon(fallbackIconPath);
                }
                catch
                {
                }
            }

            // Keep startup resilient if the icon payload is unavailable in a local dev build.
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        // Gen9 WIN-012: suppress refreshes BEFORE detaching so any refresh that is
        // already queued on the dispatcher becomes inert; later posts see the same flag.
        _isShutdownRefreshSuppressed = true;
        DetachCreationWizard();
        _adapter.Updated -= ObserveCareerDisplayContext;
        _careerDisplayContext.Invalidate();
        _lifecycleCoordinator.Detach(_transientStateCoordinator.DetachDialogWindow());
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled)
        {
            Window_OnKeyDown(this, e);
        }
    }

    internal static string BuildDesktopWindowTitle(string shellTitle, string claimTitle, DesktopInstallLinkingState state)
        => DesktopInstallLinkingRuntime.IsClaimed(state)
            ? DesktopInstallLinkingRuntime.BuildShellWindowTitle(shellTitle, claimTitle, state)
            : shellTitle.Trim();

    internal void ApplyInstallLinkingChrome(DesktopInstallLinkingState state)
    {
        _installLinkingState = state;
        string shellTitle = DesktopLocalizationCatalog.GetRequiredString(
            "desktop.shell.window_title",
            _persistedPreferences.Language);
        string claimTitle = DesktopLocalizationCatalog.GetRequiredString(
            "desktop.install_link.title",
            _persistedPreferences.Language);
        Title = BuildDesktopWindowTitle(shellTitle, claimTitle, state);
        if (_adapter is not null) CharacterCreationWizardControl.SetFinishWithAiAvailability(
            _adapter.State.CreationWizard is not null && _creationWizardBuildGhostPreferenceEnabled
            && CreationWizard_HasLinkedAiOwner(_adapter.State));
    }

    internal DesktopDialogWindow? PeekDialogWindowForTesting()
        => _transientStateCoordinator.PeekDialogWindowForTesting();

    internal MainWindowControls ControlsForAutomation => _controls;

    internal CharacterOverviewState SnapshotStateForAutomation() => _adapter.State;

    internal Task SaveWorkspaceForAutomationAsync(CancellationToken ct)
        => _interactionCoordinator.SaveAsync(ct);

    internal Task ImportPayloadForAutomationAsync(byte[] payload, CancellationToken ct)
        => RunUiActionAsync(() => _adapter.ImportAsync(payload, ct), "open bundled sample character");

    /// <summary>
    /// T108 item 4 (gen45): format-aware import for automation legs. Routes the
    /// payload through the same production import coordinator as the ordinary open
    /// flow but lets the leg pin the document format and ruleset explicitly:
    /// Json payloads resolve through the Core Json codec plane (Hero Lab Online SR6
    /// JSON imports; portable export bundles are export-only in Core 219 and must
    /// fail closed with a typed error).
    /// </summary>
    internal Task ImportJsonPayloadForAutomationAsync(
        byte[] payload,
        string rulesetId,
        string sourceLabel,
        CancellationToken ct)
    {
        return RunUiActionAsync(() => _adapter.ImportAsync(
            new WorkspaceImportDocument(
                DesktopCharacterFileReader.Decode(payload),
                rulesetId,
                WorkspaceDocumentFormat.Json),
            ct), sourceLabel);
    }

    internal byte[] CaptureScreenshotBytesForAutomation()
    {
        TopLevel? dialogWindow = PeekDialogWindowForTesting();
        PixelSize pixelSize = new(
            Math.Max(1, (int)Math.Ceiling(Bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(Bounds.Height)));

        for (int attempt = 0; attempt < 3; attempt++)
        {
            dialogWindow?.InvalidateMeasure();
            dialogWindow?.InvalidateArrange();
            dialogWindow?.InvalidateVisual();
            InvalidateMeasure();
            InvalidateArrange();
            InvalidateVisual();
            Measure(new Size(pixelSize.Width, pixelSize.Height));
            Arrange(new Rect(0d, 0d, pixelSize.Width, pixelSize.Height));
            Dispatcher.UIThread.RunJobs();
        }

        using RenderTargetBitmap bitmap = new(pixelSize, new Vector(96d, 96d));
        bitmap.Render(this);
        if (dialogWindow is not null)
        {
            bitmap.Render(dialogWindow);
        }

        using MemoryStream output = new();
        bitmap.Save(output);
        return output.ToArray();
    }

    internal async Task ReloadStateForAutomationAsync(CancellationToken ct)
    {
        if (_adapter.State.WorkspaceId is not { } workspaceId)
        {
            return;
        }

        await _adapter.LoadAsync(workspaceId, ct).ConfigureAwait(true);
    }
}
