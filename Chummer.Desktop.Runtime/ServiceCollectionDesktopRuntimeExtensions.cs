using Chummer.Application.Owners;
using Chummer.Application.Characters;
using Chummer.Application.LifeModules;
using Chummer.Application.Workspaces;
using Chummer.Infrastructure.DependencyInjection;
using Chummer.Infrastructure.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Chummer.Presentation.OriginBooks;
using Chummer.Rulesets.Sr4;
using Chummer.Rulesets.Sr5;
using Chummer.Rulesets.Sr6;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Chummer.Desktop.Runtime;

public static class ServiceCollectionDesktopRuntimeExtensions
{
    private const string ClientModeEnvironmentVariable = "CHUMMER_CLIENT_MODE";
    private const string LegacyDesktopClientModeEnvironmentVariable = "CHUMMER_DESKTOP_CLIENT_MODE";
    private const string ApiBaseUrlEnvironmentVariable = "CHUMMER_API_BASE_URL";
    private const string ApiKeyEnvironmentVariable = "CHUMMER_API_KEY";
    private const string StatePathEnvironmentVariable = "CHUMMER_STATE_PATH";
    private const string WorkspaceStorePathEnvironmentVariable = "CHUMMER_WORKSPACE_STORE_PATH";
    private const string HttpClientMode = "http";

    public static IServiceCollection AddChummerLocalRuntimeClient(
        this IServiceCollection services,
        string baseDirectory,
        string currentDirectory,
        string? desktopHeadId = null)
        => AddChummerLocalRuntimeClient(services, baseDirectory, currentDirectory, desktopHeadId, false);

    public static IServiceCollection AddChummerLocalRuntimeClient(
        this IServiceCollection services,
        string baseDirectory,
        string currentDirectory,
        string? desktopHeadId,
        bool useLocalRosterMetadata)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.RemoveAll<Chummer.Presentation.Shell.LocalRosterMetadataOptions>();
        services.AddSingleton(new Chummer.Presentation.Shell.LocalRosterMetadataOptions(useLocalRosterMetadata));
        ConfigureDesktopStatePath(desktopHeadId);
        services.AddChummerHeadlessCore(baseDirectory, currentDirectory);
        services.AddSr4Ruleset();
        services.AddSr5Ruleset();
        services.AddSr6Ruleset();

        services.RemoveAll<IChummerClient>();
        services.RemoveAll<ISessionClient>();
        services.RemoveAll<HttpClient>();
        services.RemoveAll<IOwnerContextAccessor>();

        if (!string.IsNullOrWhiteSpace(desktopHeadId))
        {
            services.TryAddSingleton<IOwnerContextAccessor>(_ => new DesktopInstallOwnerContextAccessor(desktopHeadId));
        }
        else
        {
            services.TryAddSingleton<IOwnerContextAccessor, Chummer.Infrastructure.Owners.LocalOwnerContextAccessor>();
        }

        if (UseHttpClientMode())
        {
            services.TryAddSingleton(CreateApiHttpClient());
            services.TryAddSingleton<IDesktopWorkspaceRoamingSync, UnavailableDesktopWorkspaceRoamingSync>();
            services.TryAddSingleton<IChummerClient, HttpChummerClient>();
            services.TryAddSingleton(static provider => (IOriginDossierPublicationClient)provider.GetRequiredService<IChummerClient>());
            services.TryAddSingleton<ISessionClient, HttpSessionClient>();
            return services;
        }

        // Capture the effective state root once, at registration: the override is
        // read and normalized to an absolute path (Path.GetFullPath, old-store
        // semantics) so any later provider resolution reuses this captured root
        // instead of re-reading the environment and possibly picking up a
        // different installation's state root. Relative override directories keep
        // their historical meaning because they normalize against the startup
        // directory, exactly like the previous plain store constructor did.
        string effectiveStateRoot = ResolveEffectiveStateRoot();
        // Keep Core's durable ledger and the client recovery journal under the
        // same captured desktop state root, in separate owner-scoped stores.
        services.AddDurableSessionPlay(Path.Combine(effectiveStateRoot, "session-play"));
        services.TryAddSingleton(_ => new Sr5LocalPlayJournal(Path.Combine(effectiveStateRoot, "sr5-local-play")));

        // Claimed linked route (ordinary local Windows DI): the roaming sync runs
        // under the install-bound owner lease with the real workspace store and the
        // Core-plane continuation exporter. Fail-closed on unlinked modes: without a
        // claimed grant or API base address the sync reports Unavailable per call.
        // Issuer trust stays OFF (source-only origin authority; Root proof pending).
        if (!string.IsNullOrWhiteSpace(desktopHeadId))
        {
            // Complete workspace transfer requires the store's retained rule-source
            // storage (frozen source bytes + settings + ordered amendment bound to the
            // runner). The headless-core registration uses the plain store constructor,
            // which leaves retained storage disabled and fails the closure export closed.
            // Opt the linked route into the public retained factory; http and unlinked
            // modes keep the plain store so fail-closed semantics are unchanged.
            // Registration-time root resolution: the retained factory rejects relative
            // directories while the previous plain constructor normalized them with
            // Path.GetFullPath. Read the overrides once here (keeping the store
            // override's precedence over the state path), normalize to absolute, and
            // capture the effective root at registration so resolving a provider later
            // cannot pick up a different installation's state root.
            string effectiveWorkspaceRoot = ResolveWorkspaceStoreRoot(effectiveStateRoot);
            services.RemoveAll<IWorkspaceStore>();
            services.AddSingleton<IWorkspaceStore>(provider =>
            {
                FileWorkspaceStore store = FileWorkspaceStore.CreateWithRetainedRuleSources(
                    effectiveWorkspaceRoot,
                    provider.GetRequiredService<ICharacterFileQueries>(),
                    provider.GetRequiredService<FileWorkspaceStore.OriginTrustDomain>());
                return store.WithSessionPlaySettlementJournal5712(
                    provider.GetService<Chummer.Application.Session.ISessionPlayStore>());
            });
            services.TryAddSingleton<GrantBoundDesktopWorkspaceContinuationExporter>();
            services.TryAddSingleton<IDesktopWorkspaceRoamingSync>(provider => new GrantBoundDesktopWorkspaceRoamingSync(
                desktopHeadId,
                provider.GetRequiredService<IWorkspaceStore>(),
                provider.GetRequiredService<IWorkspaceService>(),
                stateLoader: null,
                ownerContext: (IOwnerContextLeaseAccessor)provider.GetRequiredService<IOwnerContextAccessor>(),
                continuationExporter: (stamp, id, ct) => provider
                    .GetRequiredService<GrantBoundDesktopWorkspaceContinuationExporter>()
                    .ExportAsync(stamp, id, ct),
                sources: provider.GetRequiredService<ICharacterSourceDataResolver>(),
                queries: provider.GetRequiredService<ICharacterFileQueries>()));
        }
        else
        {
            services.TryAddSingleton<IDesktopWorkspaceRoamingSync, UnavailableDesktopWorkspaceRoamingSync>();
        }

        services.TryAddSingleton<WorkspaceContinuationExportService>();
        services.TryAddSingleton<ICharacterCareerQualityAuthorityResolver, OwnerManagedCareerQualityAuthorityResolver>();
        services.TryAddSingleton<OwnerBoundCharacterCareerQualityService>();
        services.TryAddSingleton<ISr6CareerAttributeAdvancementService, Sr6CareerAttributeAdvancementService>();
        // All local desktop heads sharing the workspace store share its pending
        // map as well. Do not persist process-local owner authorization stamps.
        // Both recovery stores reuse the state root captured at registration so a
        // later provider resolution cannot pick up a different installation's root.
        services.TryAddSingleton<ISr6CareerAttributeRecoveryStore>(_ =>
            new FileSr6CareerAttributeRecoveryStore(Path.Combine(effectiveStateRoot, "sr6-attribute-recovery")));
        DecorateSr6RecoveryStoreWhenRequested(services);
        // Career reward pending intents share the same durability contract as the SR6
        // advancement recovery ledger: one durable intent per owner/workspace, written
        // before dispatch, cleared only by confirmed resolution or explicit review.
        services.TryAddSingleton<ICareerRewardRecoveryStore>(_ =>
            new FileCareerRewardRecoveryStore(Path.Combine(effectiveStateRoot, "career-reward-recovery")));
        services.TryAddSingleton<WorkspaceContinuationRestoreService>(provider => new(
            provider.GetRequiredService<IWorkspaceStore>(),
            provider.GetRequiredService<IOwnerContextAccessor>(),
            provider.GetRequiredService<ICharacterSourceDataResolver>(),
            provider.GetRequiredService<ICharacterFileQueries>(),
            provider.GetRequiredService<ILifeModulesCatalogService>(),
            InProcessChummerClient.MaximumWorkspaceContinuationBytes));
        services.TryAddSingleton<IChummerClient, InProcessChummerClient>();
        services.TryAddSingleton<IOwnerBoundWorkspaceContinuationClient>(provider =>
            provider.GetRequiredService<IChummerClient>() as IOwnerBoundWorkspaceContinuationClient
                ?? throw new InvalidOperationException("The local client does not support complete workspace continuations."));
        services.TryAddSingleton<ISessionClient, InProcessSessionClient>();
        return services;
    }

    [Obsolete("Use AddChummerLocalRuntimeClient instead.")]
    public static IServiceCollection AddChummerDesktopRuntimeClient(
        this IServiceCollection services,
        string baseDirectory,
        string currentDirectory)
        => AddChummerLocalRuntimeClient(services, baseDirectory, currentDirectory);

    private static void ConfigureDesktopStatePath(string? desktopHeadId)
    {
        if (string.IsNullOrWhiteSpace(desktopHeadId))
        {
            return;
        }

        // The Core plane's own registration (AddChummerHeadlessCore) captures the
        // state-directory override from the environment into a deferred
        // OriginTrustDomain factory. A relative override reaches that factory at
        // provider-resolution time and is rejected (RequireRetainedStateRoot),
        // while the previous plain store constructor normalized it with
        // Path.GetFullPath. Normalize both overrides to absolute paths right here
        // - before AddChummerHeadlessCore runs - so every consumer (the Core
        // deferred lambda, our captured registration root, and the retained
        // factory) observes the same absolute root. Relative overrides keep their
        // historical meaning by normalizing against the startup directory.
        string? configuredStatePath = Environment.GetEnvironmentVariable(StatePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredStatePath))
        {
            string sharedDesktopRoot = DesktopStateRootResolver.Resolve("Chummer6", "Chummer6");
            configuredStatePath = Path.Combine(sharedDesktopRoot, "state");
            Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, configuredStatePath);
        }
        else
        {
            string absoluteStatePath = Path.GetFullPath(configuredStatePath);
            if (!string.Equals(absoluteStatePath, configuredStatePath, StringComparison.Ordinal))
            {
                Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, absoluteStatePath);
            }
        }

        // The workspace-store override keeps precedence over the state path; it is
        // observed through the same environment by the Core plane's deferred
        // factory, so it is normalized here as well.
        string? workspaceStoreOverride = Environment.GetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(workspaceStoreOverride))
        {
            string absoluteStorePath = Path.GetFullPath(workspaceStoreOverride);
            if (!string.Equals(absoluteStorePath, workspaceStoreOverride, StringComparison.Ordinal))
            {
                Environment.SetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable, absoluteStorePath);
            }
        }
    }

    private static string ResolveEffectiveStateRoot()
    {
        string? configuredStatePath = Environment.GetEnvironmentVariable(StatePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredStatePath))
        {
            // ConfigureDesktopStatePath sets CHUMMER_STATE_PATH for desktop heads;
            // headless callers without it fall back to the shared desktop root,
            // exactly like the previous per-provider resolution did.
            return Path.GetFullPath(Path.Combine(
                DesktopStateRootResolver.Resolve("Chummer6", "Chummer6"), "state"));
        }

        return Path.GetFullPath(configuredStatePath);
    }

    private static string ResolveWorkspaceStoreRoot(string effectiveStateRoot)
    {
        // Registration-time resolution for the linked workspace store: the store
        // override keeps precedence over the captured state root and is normalized
        // with Path.GetFullPath exactly like the previous plain store constructor
        // did, so a relative directory keeps its historical meaning instead of
        // being rejected by the retained factory.
        string? workspaceStoreOverride = Environment.GetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(workspaceStoreOverride))
        {
            return Path.GetFullPath(workspaceStoreOverride);
        }

        return effectiveStateRoot;
    }

    private static HttpClient CreateApiHttpClient()
    {
        HttpClient client = new()
        {
            BaseAddress = ResolveApiBaseAddress(),
            Timeout = TimeSpan.FromSeconds(20)
        };

        string? apiKey = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        }

        return client;
    }

    private static Uri ResolveApiBaseAddress()
    {
        string? configured = Environment.GetEnvironmentVariable(ApiBaseUrlEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured) && Uri.TryCreate(configured, UriKind.Absolute, out Uri? uri))
        {
            return uri;
        }

        throw new InvalidOperationException(
            $"Set {ApiBaseUrlEnvironmentVariable} when {ClientModeEnvironmentVariable}=http (legacy: {LegacyDesktopClientModeEnvironmentVariable}=http). " +
            $"HTTP desktop client mode requires {ApiBaseUrlEnvironmentVariable} to be set to an absolute URL.");
    }

    private static bool UseHttpClientMode()
        => string.Equals(NormalizeMode(Environment.GetEnvironmentVariable(ClientModeEnvironmentVariable)), HttpClientMode, StringComparison.Ordinal)
            || string.Equals(NormalizeMode(Environment.GetEnvironmentVariable(LegacyDesktopClientModeEnvironmentVariable)), HttpClientMode, StringComparison.Ordinal);

    private static string? NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return null;
        }

        return mode.Trim().ToLowerInvariant();
    }


    private static void DecorateSr6RecoveryStoreWhenRequested(IServiceCollection services)
    {
        // Gen34 controller review (of bad422fc): when the mismatch-QA mode is
        // requested, wrap the real file store in the counting decorator so the
        // runner observes real TryRead/TryAdd/TryClear counts at the real boundary.
        // A later AddSingleton registration replaces the earlier TryAddSingleton.
        string? scenario = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.Sr6OfflineRecoverMismatchScenarioEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(scenario))
        {
            return;
        }

        services.AddSingleton<ISr6CareerAttributeRecoveryStore>(provider =>
            new CountingSr6CareerAttributeRecoveryStore(
                new FileSr6CareerAttributeRecoveryStore(Path.Combine(
                    ResolveEffectiveStateRoot(), "sr6-attribute-recovery"))));
    }}
