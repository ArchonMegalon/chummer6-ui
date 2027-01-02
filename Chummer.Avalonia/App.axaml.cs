using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Chummer.Desktop.Runtime;
using Chummer.Application.AI;
using Chummer.Application.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Presentation;
using Chummer.Presentation.OriginBooks;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace Chummer.Avalonia;

public partial class App : global::Avalonia.Application
{
    private ServiceProvider? _serviceProvider;
    internal static IServiceProvider? Services { get; private set; }
    internal static DesktopInstallLinkingStartupContext? InstallLinkingStartupContext { get; set; }
    internal static string[] StartupArguments { get; set; } = [];
    internal static bool InstallLinkReturnRefused { get; set; }
    private static readonly TaskCompletionSource<MainWindow> InstallLinkActivationReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static async Task<bool> ReceiveInstallLinkReturnAsync(string callbackUri, CancellationToken cancellationToken)
    {
        if (!DesktopInstallLinkingRuntime.IsCurrentBrowserApprovalReturn(
                DesktopInstallLinkingRuntime.LoadOrCreateState("avalonia"), callbackUri))
            return false;
        MainWindow owner;
        try
        {
            owner = await InstallLinkActivationReady.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Recheck after readiness/dispatch: an unlink or a replacement
            // operation while this message was queued invalidates the return.
            if (cancellationToken.IsCancellationRequested || !owner.IsVisible) return false;
            DesktopInstallLinkingStartupContext context =
                DesktopInstallLinkingRuntime.HandleBrowserApprovalReturn("avalonia", callbackUri);
            if (context.PromptReason == "browser_return_rejected" || !owner.IsVisible)
                return false;
            if (!DesktopInstallLinkingWindow.IsCurrentBrowserReturnContext(
                    DesktopInstallLinkingRuntime.LoadOrCreateState("avalonia"), context)) return false;
            owner.ApplyInstallLinkingChrome(context.State);
            if (owner.WindowState == WindowState.Minimized)
                owner.WindowState = WindowState.Normal;
            owner.Activate();
            _ = ObserveInstallLinkReturnPresentationAsync(owner, context);
            return true;
        });
    }

    private static async Task ObserveInstallLinkReturnPresentationAsync(Window owner, DesktopInstallLinkingStartupContext context)
    {
        try
        {
            // The pipe acknowledges dispatch, not modal closure. This task
            // observes later presentation failures without holding the pipe.
            await DesktopInstallLinkingWindow.ShowIfNeededAsync(owner, context);
        }
        catch (Exception)
        {
            ShowInstallLinkReturnRefusal(owner);
        }
    }

    internal static void ShowInstallLinkReturnRefusal(Window? owner)
    {
        try
        {
            Window refusal = CreateInstallLinkReturnRefusalWindow();
            if (owner?.IsVisible == true) refusal.Show(owner);
            else refusal.Show();
        }
        catch (Exception)
        {
            Console.Error.WriteLine("The install-link return could not be displayed. Reopen Chummer and refresh the saved approval.");
        }
    }

    private static Window CreateInstallLinkReturnRefusalWindow()
    {
        string language = DesktopPreferenceRuntime.LoadOrCreateState("avalonia").Language;
        Window window = new()
        {
            Title = DesktopLocalizationCatalog.GetRequiredString("desktop.install_link.title", language),
            Width = 560, Height = 240, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        Button close = new() { Content = "OK" };
        close.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 20,
            Children =
            {
                new TextBlock
                {
                    Text = DesktopLocalizationCatalog.GetRequiredString("desktop.install_link.status.return_refused", language),
                    TextWrapping = global::Avalonia.Media.TextWrapping.Wrap
                },
                close
            }
        };
        return window;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        DesktopAppearance.LoadBeforeFirstWindow();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (DesktopInstallLinkingRuntime.TryExtractBrowserApprovalReturn(StartupArguments, out string? callbackUri)
                && !DesktopInstallLinkingRuntime.IsCurrentBrowserApprovalReturn(
                    DesktopInstallLinkingRuntime.LoadOrCreateState("avalonia"), callbackUri!))
                InstallLinkReturnRefused = true;
            if (InstallLinkReturnRefused)
            {
                // An unrecognized return must never open the workspace or any
                // account data. Only this generic, actionable refusal is shown.
                desktop.MainWindow = CreateInstallLinkReturnRefusalWindow();
                base.OnFrameworkInitializationCompleted();
                return;
            }
            _serviceProvider = BuildServiceProvider();
            Services = _serviceProvider;
            desktop.MainWindow = CreateDesktopWindow(_serviceProvider);
            desktop.MainWindow.Opened += MainWindow_OnOpened;
            desktop.Exit += (_, _) =>
            {
                if (desktop.MainWindow is not null)
                {
                    desktop.MainWindow.Opened -= MainWindow_OnOpened;
                }

                Services = null;
                InstallLinkingStartupContext = null;
                _serviceProvider?.Dispose();
                _serviceProvider = null;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static Window CreateDesktopWindow(IServiceProvider services)
    {
        MainWindow window = services.GetRequiredService<MainWindow>();
        DesktopUiMode mode = ClassicModePolicy.ResolveCurrentMode();
        switch (mode)
        {
            case DesktopUiMode.Classic:
                window.Title = "Chummer Desktop Classic";
                break;
            case DesktopUiMode.Modern:
                window.Title = "Chummer Desktop Modern";
                break;
            case DesktopUiMode.SupportRecovery:
                window.Title = "Chummer Desktop Support/Recovery";
                break;
            case DesktopUiMode.Developer:
                window.Title = "Chummer Desktop Developer";
                break;
        }

        return window;
    }

    private static ServiceProvider BuildServiceProvider()
    {
        ServiceCollection services = new();
        ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    // Only the paired Windows preview compiles the implementation.
    static partial void RegisterWorkspaceOrigin(IServiceCollection services);

    private static void ConfigureServices(IServiceCollection services)
    {
        RegisterWorkspaceOrigin(services);
        if (DesktopProbeEnvironmentGuard.IsProbeCommandLine(Environment.GetCommandLineArgs()))
        {
            // Probe-scoped environment isolation: a head launched under the two-process Windows
            // persistence probe must not inherit store-steering variables from the invoking shell
            // (CHUMMER_STATE_PATH would redirect the workspace store, CHUMMER_CLIENT_MODE /
            // CHUMMER_DESKTOP_CLIENT_MODE would flip the head off the local in-process client).
            IReadOnlyList<string> scopedVariables =
                DesktopProbeEnvironmentGuard.Scope(DesktopProbeEnvironmentGuard.HostileVariables);
            Console.WriteLine(
                $"persistence-probe env-scope: cleared [{string.Join(", ", scopedVariables)}]");
        }

        string contentRoot = DesktopRepoRootLocator.ResolveChummerPresentationRepoRootOrFallback(
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory());
        if (DesktopCoreContentRootResolver.TryResolve(
                contentRoot,
                out string coreContentRoot,
                appBaseDirectory: AppContext.BaseDirectory))
        {
            // The pinned core requires verified Core rules/content as its
            // content root for authoritative creation; the API host passes the
            // resolved content root as both directory parameters.
            // useLocalRosterMetadata routes workspace reads through the
            // supported owner-bound retained-source path (the closure-admitting
            // display-read composition), so played (closure-bound) workspaces
            // reopen after restart. InProcessLocalRosterTests prove this
            // composition is the supported owner-bound route.
            services.AddChummerLocalRuntimeClient(coreContentRoot, coreContentRoot, "avalonia", useLocalRosterMetadata: true);
        }
        else
        {
            services.AddChummerLocalRuntimeClient(AppContext.BaseDirectory, contentRoot, "avalonia", useLocalRosterMetadata: true);
        }
        services.AddSingleton(CreateApiHttpClient());
        if (UseHttpCoachSidecar())
        {
            services.AddSingleton<IAvaloniaCoachSidecarClient>(serviceProvider =>
                new HttpAvaloniaCoachSidecarClient(serviceProvider.GetRequiredService<HttpClient>()));
        }
        else
        {
            services.AddSingleton<IAvaloniaCoachSidecarClient, InProcessAvaloniaCoachSidecarClient>();
        }

        services.AddSingleton<IShellBootstrapDataProvider, ShellBootstrapDataProvider>();
        services.AddSingleton<IRulesetShellCatalogResolver, CatalogOnlyRulesetShellCatalogResolver>();
        services.AddSingleton<IWorkspaceOverviewStateFactory>(serviceProvider =>
            new WorkspaceOverviewStateFactory(
                serviceProvider.GetService<ICharacterCreationFoundationService>(),
                serviceProvider.GetRequiredService<ICharacterCreationContactsService>(),
                serviceProvider.GetService<ICharacterCreationQualitiesService>(),
                serviceProvider.GetService<ICharacterCreationMagicResonanceService>(),
                serviceProvider.GetService<ICharacterCreationLifestylesService>(),
                serviceProvider.GetService<ICharacterCreationFinalizationService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationContactsService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationFinalizationService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationLifestylesReader>(),
                // The desktop head runs under an install-bound owner context, so the
                // overview projection must use the owner-bound creation readers; the
                // local-single-user fallback never matches and would leave the wizard
                // with no legal options (authority pending).
                serviceProvider.GetService<IOwnerBoundCharacterCreationLifeModuleFinalizationService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationQualitiesService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationMagicResonanceService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationSkillsService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationResourcesService>(),
                serviceProvider.GetService<ICharacterCreationAttributesService>(),
                serviceProvider.GetService<IOwnerBoundCharacterCreationAttributesService>()));
        services.AddSingleton<ICharacterCreationContactsInteractionPresenter,
            CharacterCreationContactsInteractionPresenter>();
        services.AddSingleton<ICharacterCreationFoundationInteractionPresenter,
            CharacterCreationFoundationInteractionPresenter>();
        services.AddSingleton<ISr6CreationFoundationInteractionPresenter,
            Sr6CreationFoundationInteractionPresenter>();
        services.AddSingleton<ICharacterCreationLifeModuleJourneyInteractionPresenter,
            CharacterCreationLifeModuleJourneyInteractionPresenter>();
        services.AddSingleton<IAliceOriginBookChapterBridge>(serviceProvider =>
            new AliceOriginBookChapterBridge(
                serviceProvider.GetRequiredService<Chummer.Application.LifeModules.IOwnerBoundLifeModuleBookService>(),
                serviceProvider.GetRequiredService<Chummer.Application.Owners.IOwnerContextLeaseAccessor>()));
        services.AddSingleton<ICharacterCreationResourcesInteractionPresenter,
            CharacterCreationResourcesInteractionPresenter>();
        services.AddSingleton<ICharacterCreationLifestylesInteractionPresenter,
            CharacterCreationLifestylesInteractionPresenter>();
        services.AddSingleton<IWorkspaceOperationCoordinator, WorkspaceOperationCoordinator>();
        services.AddSingleton<ICharacterOverviewPresenter, CharacterOverviewPresenter>();
        services.AddSingleton<IShellPresenter, ShellPresenter>();
        services.AddSingleton<ICommandAvailabilityEvaluator, DefaultCommandAvailabilityEvaluator>();
        services.AddSingleton<IShellSurfaceResolver, ShellSurfaceResolver>();
        services.AddSingleton<CharacterOverviewViewModelAdapter>();
        // The HTTP runtime has no private journal. Classic treats an absent service as unavailable.
        if (services.Any(static descriptor => !descriptor.IsKeyedService
            && descriptor.ServiceType == typeof(Sr5LocalPlayJournal)))
        {
            services.AddSingleton<DesktopSr5LocalPlayService>();
        }
        services.AddSingleton<DesktopAnalyticsClient>();
        services.AddSingleton<Chummer.Avalonia.Creation.CreationAiFinishService>();
        services.AddSingleton<Chummer.Application.Owners.IOwnerContextLeaseAccessor>(static sp =>
            (Chummer.Application.Owners.IOwnerContextLeaseAccessor)sp.GetRequiredService<Chummer.Application.Owners.IOwnerContextAccessor>());
        services.AddSingleton<MainWindow>();
    }

    private static HttpClient CreateApiHttpClient()
    {
        Uri baseAddress = ResolveApiBaseAddress();
        HttpClient client = new()
        {
            BaseAddress = baseAddress,
            Timeout = TimeSpan.FromSeconds(20)
        };

        string? apiKey = Environment.GetEnvironmentVariable("CHUMMER_API_KEY");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        }

        return client;
    }

    private static Uri ResolveApiBaseAddress()
    {
        string? configured = Environment.GetEnvironmentVariable("CHUMMER_API_BASE_URL");
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = Environment.GetEnvironmentVariable("CHUMMER_WEB_BASE_URL");
        }

        if (string.IsNullOrWhiteSpace(configured))
        {
            return DesktopPublicPortalRuntime.ResolvePublicPortalBaseAddress();
        }

        string baseUrl = configured.Trim();
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? baseAddress))
        {
            throw new InvalidOperationException(
                $"Invalid CHUMMER_API_BASE_URL/CHUMMER_WEB_BASE_URL value '{baseUrl}'.");
        }

        return baseAddress;
    }

    private static bool UseHttpCoachSidecar()
    {
        string? mode = Environment.GetEnvironmentVariable("CHUMMER_CLIENT_MODE");
        string? legacyMode = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_CLIENT_MODE");
        return string.Equals(mode?.Trim(), "http", StringComparison.OrdinalIgnoreCase)
            || string.Equals(legacyMode?.Trim(), "http", StringComparison.OrdinalIgnoreCase);
    }

    private static async void MainWindow_OnOpened(object? sender, EventArgs e)
    {
        if (sender is not MainWindow owner)
        {
            return;
        }

        owner.Opened -= MainWindow_OnOpened;

        if (Environment.GetCommandLineArgs().Contains(DesktopPersistenceProbe.Argument, StringComparer.Ordinal))
        {
            await DesktopPersistenceProbe.RunAsync(owner);
            return;
        }

        if (DesktopMouseFirstJourneyRuntime.ShouldRun(Environment.GetCommandLineArgs()))
        {
            await DesktopMouseFirstJourneyRunner.RunAsync(owner, "avalonia");
            return;
        }

        try
        {
            bool updateHandoffStarted = await DesktopStartupUpdateWindow.TryRunStartupUpdateAsync(
                owner,
                "avalonia",
                StartupArguments);
            if (updateHandoffStarted)
            {
                // The update handoff (installer launch) requires this process to exit:
                // the helper waits for the parent process id before launching the staged
                // installer. Mirror the Blazor head contract (exit the process) by closing
                // the main window; with the default ShutdownMode this terminates the app.
                Console.Error.WriteLine("Desktop update handoff started; closing the main window so the installer can take over.");
                owner.Close();
                return;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to run the visible desktop startup update flow: {ex}");
        }

        bool crashRecoveryShown = false;
        try
        {
            crashRecoveryShown = await DesktopCrashRecoveryWindow.TryShowPendingAsync(owner);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to display the desktop crash recovery window: {ex}");
        }

        DesktopInstallLinkingStartupContext? installLinkingContext = InstallLinkingStartupContext;
        InstallLinkingStartupContext = null;
        InstallLinkActivationReady.TrySetResult(owner);
        if (installLinkingContext is not null)
        {
            try
            {
                await DesktopInstallLinkingWindow.ShowIfNeededAsync(owner, installLinkingContext);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop install linking window: {ex}");
            }

            DesktopInstallLinkingState currentInstallState = DesktopInstallLinkingRuntime.LoadOrCreateState(installLinkingContext.State.HeadId);
            owner.ApplyInstallLinkingChrome(currentInstallState);
            if (installLinkingContext.ShouldPrompt && !DesktopInstallLinkingRuntime.IsClaimed(currentInstallState))
            {
                DesktopInstallLinkingRuntime.MarkPromptDismissed(currentInstallState.HeadId);
                currentInstallState = DesktopInstallLinkingRuntime.LoadOrCreateState(currentInstallState.HeadId);
                owner.ApplyInstallLinkingChrome(currentInstallState);
            }

            try
            {
                bool startupLaunchHandled = await TryOpenStartupAccountLaunchAsync(owner, currentInstallState).ConfigureAwait(true);
                if (startupLaunchHandled)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to open the requested desktop surface from the account launch bridge: {ex}");
            }
        }

        if (DesktopUpdateRuntime.ShouldPromptForStartupUpdate("avalonia"))
        {
            try
            {
                await DesktopUpdateWindow.ShowAsync(owner, "avalonia");
                DesktopUpdateRuntime.MarkStartupUpdatePromptShown("avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop startup update window: {ex}");
            }
        }

        string? startupSurface = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_STARTUP_SURFACE");
        if (!IsStartupSurfaceAllowedInCurrentMode(startupSurface))
        {
            return;
        }

        if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.CampaignWorkspace))
        {
            try
            {
                await DesktopCampaignWorkspaceWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop campaign workspace window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.GmPrepPackets))
        {
            try
            {
                await DesktopCampaignWorkspaceWindow.ShowGmPrepAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop GM prep packets window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.GmRunboard))
        {
            try
            {
                await DesktopCampaignWorkspaceWindow.ShowGmRunboardAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop GM runboard window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.RosterMovement))
        {
            try
            {
                await DesktopCampaignWorkspaceWindow.ShowRosterMovementAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop roster movement window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.OrganizerOperations))
        {
            try
            {
                await DesktopOrganizerOperationsWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop organizer operations window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.OrganizerRoles))
        {
            try
            {
                await DesktopOrganizerOperationsWindow.ShowRolesAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop organizer roles window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.RuleEnvironmentStudio))
        {
            try
            {
                await DesktopRuleEnvironmentStudioWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop rule environment studio window: {ex}");
            }
        }
        else if (string.Equals(startupSurface, "update", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await DesktopUpdateWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop update window: {ex}");
            }
        }
        else if (string.Equals(startupSurface, "support", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await DesktopSupportWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop support window: {ex}");
            }
        }
        else if (string.Equals(startupSurface, "support_case", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await DesktopSupportCaseWindow.ShowPreviewAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop tracked support case window: {ex}");
            }
        }
        else if (string.Equals(startupSurface, "devices_access", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await DesktopDevicesAccessWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop devices window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.CampaignPrimer))
        {
            try
            {
                await DesktopCampaignArtifactWindow.ShowPrimerAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop campaign primer window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.MissionBriefing))
        {
            try
            {
                await DesktopCampaignArtifactWindow.ShowMissionBriefingAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop mission briefing window: {ex}");
            }
        }
        else if (string.Equals(startupSurface, "report_issue", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await DesktopReportIssueWindow.ShowAsync(owner, "avalonia");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop report window: {ex}");
            }
        }
        else if (string.Equals(startupSurface, "crash_recovery", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!crashRecoveryShown)
                {
                    await DesktopCrashRecoveryWindow.ShowPreviewAsync(owner, "avalonia");
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop crash recovery window: {ex}");
            }
        }
        else if (DesktopStartupSurfaceCatalog.Matches(startupSurface, DesktopStartupSurfaceCatalog.Settings))
        {
            try
            {
                await owner.OpenDesktopCommandFromSurfaceAsync("global_settings", "open global settings");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to display the desktop settings command surface: {ex}");
            }
        }
    }

    private static bool IsStartupSurfaceAllowedInCurrentMode(string? startupSurface)
    {
        if (string.IsNullOrWhiteSpace(startupSurface))
        {
            return true;
        }

        if (ClassicModePolicy.ResolveCurrentMode() != DesktopUiMode.Classic)
        {
            return true;
        }

        return startupSurface.Trim().ToLowerInvariant() switch
        {
            DesktopStartupSurfaceCatalog.Settings => true,
            DesktopStartupSurfaceCatalog.Update => true,
            DesktopStartupSurfaceCatalog.Support => true,
            DesktopStartupSurfaceCatalog.SupportCase => true,
            DesktopStartupSurfaceCatalog.DevicesAccess => true,
            DesktopStartupSurfaceCatalog.ReportIssue => true,
            DesktopStartupSurfaceCatalog.CrashRecovery => true,
            _ => false
        };
    }

    private static async Task<bool> TryOpenStartupAccountLaunchAsync(Window owner, DesktopInstallLinkingState installState)
    {
        DesktopStartupAccountLaunchResult? launch = await DesktopInstallLinkingRuntime.ResolveStartupAccountLaunchAsync(
            installState.HeadId,
            StartupArguments,
            installState,
            CancellationToken.None).ConfigureAwait(true);
        if (launch is null)
        {
            return false;
        }

        switch (launch.Kind)
        {
            case "character":
                await DesktopJackpointWindow.ShowAsync(owner, installState.HeadId).ConfigureAwait(true);
                return true;
            case "campaign":
                await DesktopCampaignWorkspaceWindow.ShowAsync(owner, installState.HeadId).ConfigureAwait(true);
                return true;
            case "group":
                await DesktopCommunityHubWindow.ShowAsync(owner, installState.HeadId).ConfigureAwait(true);
                return true;
            case "example-character":
                await DesktopAliceWindow.ShowAsync(owner, installState.HeadId).ConfigureAwait(true);
                return true;
            default:
                return false;
        }
    }
}
