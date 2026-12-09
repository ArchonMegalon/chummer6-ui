#nullable enable annotations

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Owners;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Infrastructure.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public class ServiceCollectionDesktopRuntimeExtensionsTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void Committed_save_and_import_return_before_backoff_and_keep_a_bounded_transfer(bool import, bool shutdown)
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, root);
                    Environment.SetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable, root);
                    var remote = new RateLimitedPostCommitSync();
                    var services = new ServiceCollection();
                    services.AddSingleton<IDesktopWorkspaceRoamingSync>(remote);
                    services.AddChummerLocalRuntimeClient(root, ContentRoot);
                    using ServiceProvider provider = services.BuildServiceProvider();
                    var client = (InProcessChummerClient)provider.GetRequiredService<IChummerClient>();
                    var persistence = (IOwnerBoundWorkspacePersistenceClient)client;
                    var store = (FileWorkspaceStore)provider.GetRequiredService<IWorkspaceStore>();
                    var owner = client.CaptureOwnerContext();
                    const string xml = "<character><name>Backoff runner</name><metatype>Human</metatype><karma>7</karma><nuyen>200</nuyen></character>";
                    var document = new WorkspaceImportDocument(xml, RulesetDefaults.Sr5, WorkspaceDocumentFormat.NativeXml);
                    remote.Enabled = import;
                    var imported = client.ImportAsync(document, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                    if (!import)
                    {
                        remote.Enabled = true;
                        var revision = store.Get(imported.Id).Value!.ContentRevision;
                        var saved = persistence.SaveAsync(owner, imported.Id, revision, CancellationToken.None)
                            .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                        Assert.IsTrue(saved.Success, saved.Error);
                    }
                    remote.Clock.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    Assert.AreEqual(TimeSpan.FromSeconds(60), remote.Clock.Backoff);
                    Assert.AreEqual(1, remote.Sends, "the first backoff is still pending when the local result returns");
                    Assert.IsFalse(remote.TransferToken.IsCancellationRequested, "the save observation must not cancel the transfer");
                    var cold = new FileWorkspaceStore(root).Get(imported.Id);
                    Assert.IsTrue(cold.Success, cold.Error);
                    StringAssert.Contains(cold.Value!.Document.Content, "Backoff runner");
                    if (shutdown)
                    {
                        provider.Dispose();
                        remote.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                        Assert.IsTrue(remote.TransferToken.IsCancellationRequested);
                        Assert.AreEqual(1, remote.Sends, "shutdown cannot replay the pending operation");
                    }
                    else
                    {
                        remote.Clock.Release();
                        Assert.IsTrue(SpinWait.SpinUntil(() => client.LastWorkspaceRoamingResult.Outcome == DesktopWorkspaceRoamingOutcome.Applied,
                            TimeSpan.FromSeconds(5)), "the retained transfer should finish after backoff");
                        Assert.AreEqual(2, remote.Sends);
                        Assert.AreEqual(owner, remote.OriginalOwner);
                    }
                });
            }
            finally { DeleteTempDirectory(root); }
        }
    }

    private sealed class RateLimitedPostCommitSync : IDesktopWorkspaceRoamingSync, IOwnerBoundDesktopWorkspaceRoamingSync
    {
        public bool Enabled;
        public int Sends;
        public OwnerContextStamp OriginalOwner;
        public CancellationToken TransferToken;
        public readonly PausedBackoffClock Clock = new();
        public readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<DesktopWorkspaceRoamingResult> SynchronizeInboundAsync(OwnerScope owner, CancellationToken ct)
            => Task.FromResult(DesktopWorkspaceRoamingResult.AlreadyCurrent());
        public Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(OwnerScope owner, CharacterWorkspaceId id, CancellationToken ct)
            => throw new AssertFailedException("ordinary persistence must retain the complete original owner stamp");
        public async Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(OwnerContextStamp owner, CharacterWorkspaceId id, CancellationToken ct)
        {
            if (!Enabled) return DesktopWorkspaceRoamingResult.AlreadyCurrent(id);
            OriginalOwner = owner;
            TransferToken = ct;
            try
            {
                using var response = await WorkspaceTransferHttpRetry.SendAsync(_ => Task.FromResult(new HttpResponseMessage(
                    Interlocked.Increment(ref Sends) == 1 ? System.Net.HttpStatusCode.TooManyRequests : System.Net.HttpStatusCode.Created)), ct, timeProvider: Clock);
                return new(DesktopWorkspaceRoamingOutcome.Applied, id);
            }
            finally { Stopped.TrySetResult(); }
        }
    }

    // Only the retry delay is advanced by the test. Production cancellation and
    // request/transfer budgets still use real timers; no runtime evidence is emitted.
    private sealed class PausedBackoffClock : TimeProvider
    {
        public TimeSpan Backoff;
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private PausedTimer? _timer;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != TimeSpan.FromSeconds(60)) return base.CreateTimer(callback, state, dueTime, period);
            Backoff = dueTime;
            _timer = new PausedTimer(callback, state);
            Ready.TrySetResult();
            return _timer;
        }
        public void Release() => _timer!.Fire();
        private sealed class PausedTimer(TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public void Fire() { if (!_disposed) callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() => _disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private string ContentRoot
    {
        get
        {
            TestContext.Properties.TryGetValue("ChummerCoreContentRoot", out object? value);
            Assert.IsTrue(value is string path && Path.IsPathFullyQualified(path)
                && File.Exists(Path.Combine(path, "Chummer", "data", "lifemodules.xml")),
                "Supply the exact ChummerCoreContentRoot for real runtime composition.");
            return (string)value!;
        }
    }

    private static readonly object EnvironmentLock = new();
    private const string DefaultRulesetEnvironmentVariable = "CHUMMER_DEFAULT_RULESET";
    private const string DesktopStateRootEnvironmentVariable = "CHUMMER_DESKTOP_STATE_ROOT";
    private const string StatePathEnvironmentVariable = "CHUMMER_STATE_PATH";
    private const string WorkspaceStorePathEnvironmentVariable = "CHUMMER_WORKSPACE_STORE_PATH";

    [TestMethod]
    public void Default_mode_registers_inprocess_client()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, ContentRoot);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IChummerClient client = provider.GetRequiredService<IChummerClient>();
                    ISessionClient sessionClient = provider.GetRequiredService<ISessionClient>();
                    IOwnerContextAccessor ownerContextAccessor = provider.GetRequiredService<IOwnerContextAccessor>();
                    IDesktopWorkspaceRoamingSync roamingSync = provider.GetRequiredService<IDesktopWorkspaceRoamingSync>();
                    IWorkspaceStore workspaceStore = provider.GetRequiredService<IWorkspaceStore>();
                    IWorkspaceStoreReadinessProbe workspaceReadiness =
                        provider.GetRequiredService<IWorkspaceStoreReadinessProbe>();
                    IReadOnlyList<IRulesetPlugin> plugins = provider.GetServices<IRulesetPlugin>().ToArray();

                    Assert.IsInstanceOfType<InProcessChummerClient>(client);
                    Assert.IsInstanceOfType<FileSr6CareerAttributeRecoveryStore>(
                        provider.GetRequiredService<Chummer.Presentation.Overview.ISr6CareerAttributeRecoveryStore>());
                    Assert.IsInstanceOfType<FileCareerRewardRecoveryStore>(
                        provider.GetRequiredService<Chummer.Presentation.Overview.ICareerRewardRecoveryStore>());
                    Assert.IsInstanceOfType<Chummer.Presentation.Overview.ICareerQualityAtomicWorkspace>(client);
                    Assert.IsInstanceOfType<OwnerManagedCareerQualityAuthorityResolver>(
                        provider.GetRequiredService<ICharacterCareerQualityAuthorityResolver>());
                    Assert.IsNotNull(provider.GetRequiredService<OwnerBoundCharacterCareerQualityService>());
                    Assert.IsInstanceOfType<InProcessSessionClient>(sessionClient);
                    Assert.IsInstanceOfType<UnavailableDesktopWorkspaceRoamingSync>(roamingSync);
                    Assert.IsTrue(ReferenceEquals(workspaceStore, workspaceReadiness));
                    Assert.AreEqual(OwnerScope.LocalSingleUser.NormalizedValue, ownerContextAccessor.Current.NormalizedValue);
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr4, StringComparison.Ordinal)));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr5, StringComparison.Ordinal)));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr6, StringComparison.Ordinal)));
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Desktop_mode_registers_claim_aware_owner_context_and_shared_state_path()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            string desktopStateRoot = CreateTempDirectory();
            try
            {
                WriteClaimedInstallState(desktopStateRoot, "avalonia", subjectId: "subject-alpha", userId: "user-alpha");

                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, desktopStateRoot);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, null);

                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IOwnerContextAccessor ownerContextAccessor = provider.GetRequiredService<IOwnerContextAccessor>();
                    IDesktopWorkspaceRoamingSync roamingSync = provider.GetRequiredService<IDesktopWorkspaceRoamingSync>();

                    Assert.AreEqual("install-account:subject-alpha", ownerContextAccessor.Current.NormalizedValue);
                    Assert.IsInstanceOfType<GrantBoundDesktopWorkspaceRoamingSync>(roamingSync);
                    Assert.AreEqual(
                        Path.Combine(desktopStateRoot, "Chummer6", "state"),
                        Environment.GetEnvironmentVariable(StatePathEnvironmentVariable));
                });
            }
            finally
            {
                DeleteTempDirectory(root);
                DeleteTempDirectory(desktopStateRoot);
            }
        }
    }

    [TestMethod]
    public async Task Linked_installs_for_same_claimed_owner_share_workspace_catalog_on_shared_desktop_state()
    {
        lock (EnvironmentLock)
        {
            string avaloniaRoot = CreateTempDirectory();
            string blazorRoot = CreateTempDirectory();
            string desktopStateRoot = CreateTempDirectory();
            try
            {
                WriteClaimedInstallState(desktopStateRoot, "avalonia", subjectId: "subject-shared", userId: "user-shared");
                WriteClaimedInstallState(desktopStateRoot, "blazor-desktop", subjectId: "subject-shared", userId: "user-shared");

                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, desktopStateRoot);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, null);

                    WorkspaceImportResult imported;
                    using (ServiceProvider firstProvider = BuildProvider(avaloniaRoot, "avalonia"))
                    {
                        IChummerClient firstClient = firstProvider.GetRequiredService<IChummerClient>();
                        imported = firstClient.ImportAsync(
                                new WorkspaceImportDocument(
                                    "<character><name>Shared Runner</name></character>",
                                    RulesetDefaults.Sr6,
                                    WorkspaceDocumentFormat.NativeXml),
                                CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();
                    }

                    using ServiceProvider secondProvider = BuildProvider(blazorRoot, "blazor-desktop");
                    IChummerClient secondClient = secondProvider.GetRequiredService<IChummerClient>();
                    IReadOnlyList<WorkspaceListItem> workspaces = secondClient.ListWorkspacesAsync(CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();

                    Assert.IsTrue(workspaces.Any(item => string.Equals(item.Id.Value, imported.Id.Value, StringComparison.Ordinal)));
                });
            }
            finally
            {
                DeleteTempDirectory(avaloniaRoot);
                DeleteTempDirectory(blazorRoot);
                DeleteTempDirectory(desktopStateRoot);
            }
        }
    }

    [TestMethod]
    public void Claimed_linked_desktop_mode_registers_grant_bound_roaming_sync_fail_closed_without_hub()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            string desktopStateRoot = CreateTempDirectory();
            try
            {
                WriteClaimedInstallState(desktopStateRoot, "avalonia", subjectId: "subject-alpha", userId: "user-alpha");

                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, desktopStateRoot);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, null);

                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IDesktopWorkspaceRoamingSync roamingSync =
                        provider.GetRequiredService<IDesktopWorkspaceRoamingSync>();
                    IOwnerContextAccessor ownerContextAccessor =
                        provider.GetRequiredService<IOwnerContextAccessor>();

                    // The ordinary linked route resolves the grant-bound sync with the
                    // install-bound owner context; only unlinked modes stay on the
                    // unavailable fallback.
                    Assert.IsInstanceOfType<GrantBoundDesktopWorkspaceRoamingSync>(roamingSync);
                    Assert.IsInstanceOfType<DesktopInstallOwnerContextAccessor>(ownerContextAccessor);
                    Assert.AreEqual("install-account:subject-alpha", ownerContextAccessor.Current.NormalizedValue);

                    // Without a configured Hub the grant-bound sync stays fail-closed
                    // per call: Unavailable without a request or an exception.
                    DesktopWorkspaceRoamingResult inbound = roamingSync
                        .SynchronizeInboundAsync(ownerContextAccessor.Current, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                    Assert.AreEqual(DesktopWorkspaceRoamingOutcome.Unavailable, inbound.Outcome);

                    DesktopWorkspaceRoamingResult outbound = roamingSync
                        .SynchronizeOutboundAsync(
                            ownerContextAccessor.Current,
                            new CharacterWorkspaceId("ws-roaming-di"),
                            CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                    Assert.AreEqual(DesktopWorkspaceRoamingOutcome.Unavailable, outbound.Outcome);
                });
            }
            finally
            {
                DeleteTempDirectory(root);
                DeleteTempDirectory(desktopStateRoot);
            }
        }
    }

    [TestMethod]
    public void Linked_desktop_mode_registers_retained_rule_source_workspace_store_factory()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            string desktopStateRoot = CreateTempDirectory();
            try
            {
                WriteClaimedInstallState(desktopStateRoot, "avalonia", subjectId: "subject-alpha", userId: "user-alpha");

                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, desktopStateRoot);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, root);

                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IWorkspaceStore store = provider.GetRequiredService<IWorkspaceStore>();

                    // Complete workspace transfer requires the store's retained
                    // rule-source storage. The linked route must opt the store into
                    // the public retained factory; the concrete type stays the
                    // Core-plane FileWorkspaceStore.
                    Assert.IsInstanceOfType<FileWorkspaceStore>(store);
                    Assert.IsTrue(
                        ((FileWorkspaceStore)store).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "linked route must register the retained rule-source factory");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
                DeleteTempDirectory(desktopStateRoot);
            }
        }
    }

    [TestMethod]
    public void Unlinked_desktop_mode_keeps_plain_workspace_store_fail_closed_for_retained_sources()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, root);
                    // No claimed install state: the unlinked fallback must keep the
                    // plain store (no retained storage) so a closure export cannot
                    // produce a source-bound transfer payload.
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, desktopHeadId: null!);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IWorkspaceStore store = provider.GetRequiredService<IWorkspaceStore>();
                    Assert.IsInstanceOfType<FileWorkspaceStore>(store);
                    Assert.IsFalse(
                        ((FileWorkspaceStore)store).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "unlinked route must keep the plain store without retained storage");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Guest_install_does_not_see_claimed_owner_workspace_lane()
    {
        lock (EnvironmentLock)
        {
            string claimedRoot = CreateTempDirectory();
            string guestRoot = CreateTempDirectory();
            string desktopStateRoot = CreateTempDirectory();
            try
            {
                WriteClaimedInstallState(desktopStateRoot, "avalonia", subjectId: "subject-private", userId: "user-private");

                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, desktopStateRoot);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, null);

                    using (ServiceProvider claimedProvider = BuildProvider(claimedRoot, "avalonia"))
                    {
                        IChummerClient claimedClient = claimedProvider.GetRequiredService<IChummerClient>();
                        claimedClient.ImportAsync(
                                new WorkspaceImportDocument(
                                    "<character><name>Private Runner</name></character>",
                                    RulesetDefaults.Sr6,
                                    WorkspaceDocumentFormat.NativeXml),
                                CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();
                    }

                    using ServiceProvider guestProvider = BuildProvider(guestRoot, "blazor-desktop");
                    IChummerClient guestClient = guestProvider.GetRequiredService<IChummerClient>();
                    IReadOnlyList<WorkspaceListItem> guestWorkspaces = guestClient.ListWorkspacesAsync(CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();

                    Assert.AreEqual(0, guestWorkspaces.Count);
                });
            }
            finally
            {
                DeleteTempDirectory(claimedRoot);
                DeleteTempDirectory(guestRoot);
                DeleteTempDirectory(desktopStateRoot);
            }
        }
    }

    [TestMethod]
    public void Linked_desktop_mode_resolves_relative_state_path_override_to_absolute_before_retained_factory()
    {
        lock (EnvironmentLock)
        {
            string root = CreateRelativePathTestDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    // The controller's exact repro: a RELATIVE state path override. The
                    // previous plain store constructor accepted it (Path.GetFullPath
                    // normalization); the retained factory rejected it with
                    // ArgumentException. Registration now resolves the override to an
                    // absolute path BEFORE the factory is called.
                    string relativeStatePath = Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(root, "state"));
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, relativeStatePath);

                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IWorkspaceStore store = provider.GetRequiredService<IWorkspaceStore>();

                    Assert.IsInstanceOfType<FileWorkspaceStore>(store);
                    Assert.IsTrue(
                        ((FileWorkspaceStore)store).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "relative state override must still register the retained factory");
                    string expectedAbsolute = Path.GetFullPath(relativeStatePath);
                    Assert.IsFalse(Path.IsPathRooted(relativeStatePath));
                    Assert.AreEqual(expectedAbsolute, Environment.GetEnvironmentVariable(StatePathEnvironmentVariable));
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Linked_desktop_mode_reopens_existing_runner_at_the_same_relative_override_path()
    {
        lock (EnvironmentLock)
        {
            string root = CreateRelativePathTestDirectory();
            string relativeStatePath = Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(root, "state"));
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    // A relative override keeps its historical meaning (normalized
                    // against the startup directory). Two INDEPENDENT providers -
                    // registration, provider resolution, teardown, then a second
                    // registration - must land on the SAME store directory so an
                    // existing runner is reopened at the same path instead of
                    // being silently re-rooted.
                    string absoluteStatePath = Path.GetFullPath(relativeStatePath);
                    Directory.CreateDirectory(absoluteStatePath);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, relativeStatePath);

                    List<WorkspaceListItem> imported = new List<WorkspaceListItem>();
                    using (ServiceProvider first = BuildProvider(root, "avalonia"))
                    {
                        IChummerClient firstClient = first.GetRequiredService<IChummerClient>();
                        firstClient.ImportAsync(
                                new WorkspaceImportDocument(
                                    "<character><name>Reopen Probe</name></character>",
                                    RulesetDefaults.Sr6,
                                    WorkspaceDocumentFormat.NativeXml),
                                CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();
                        imported.AddRange(firstClient.ListWorkspacesAsync(CancellationToken.None)
                            .GetAwaiter()
                            .GetResult());
                    }

                    Assert.AreEqual(1, imported.Count, "the first provider must own exactly one workspace after the import");
                    Assert.IsTrue(Directory.Exists(absoluteStatePath), "the relative override must materialize under the startup directory");

                    using ServiceProvider second = BuildProvider(root, "avalonia");
                    IChummerClient secondClient = second.GetRequiredService<IChummerClient>();
                    IReadOnlyList<WorkspaceListItem> reopened = secondClient.ListWorkspacesAsync(CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();

                    Assert.AreEqual(1, reopened.Count, "the second provider must reopen the existing runner at the same path");
                    Assert.AreEqual(imported[0].Id.Value, reopened[0].Id.Value, "the reopened workspace id must match the imported workspace");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Linked_desktop_mode_resolves_relative_workspace_store_override_before_retained_factory()
    {
        lock (EnvironmentLock)
        {
            string root = CreateRelativePathTestDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    string absoluteStatePath = Path.Combine(root, "state-absolute");
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, absoluteStatePath);
                    // Relative STORE override wins over the absolute state path and is
                    // normalized before the retained factory sees it.
                    string relativeStorePath = Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(root, "store"));
                    Environment.SetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable, relativeStorePath);

                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IWorkspaceStore store = provider.GetRequiredService<IWorkspaceStore>();

                    Assert.IsInstanceOfType<FileWorkspaceStore>(store);
                    Assert.IsTrue(
                        ((FileWorkspaceStore)store).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "relative store override must still register the retained factory");
                    Assert.IsFalse(Path.IsPathRooted(relativeStorePath));
                    Assert.AreEqual(Path.Combine(root, "store"), Environment.GetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable));
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Linked_desktop_mode_captures_effective_state_root_at_registration_for_recovery_stores()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            string otherInstallationRoot = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, root);
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    // Registration happened above; now MUTATE the state override so a
                    // resolution-time re-read would point at a different installation's
                    // state root. The captured root must win.
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, otherInstallationRoot);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    ISr6CareerAttributeRecoveryStore sr6Recovery =
                        provider.GetRequiredService<ISr6CareerAttributeRecoveryStore>();
                    ICareerRewardRecoveryStore rewardRecovery =
                        provider.GetRequiredService<ICareerRewardRecoveryStore>();
                    IWorkspaceStore store = provider.GetRequiredService<IWorkspaceStore>();

                    Assert.IsInstanceOfType<FileWorkspaceStore>(store);
                    Assert.IsInstanceOfType<FileSr6CareerAttributeRecoveryStore>(sr6Recovery);
                    Assert.IsInstanceOfType<FileCareerRewardRecoveryStore>(rewardRecovery);

                    // The recovery stores bind to the state root captured at
                    // registration: their files must land under the ORIGINAL root.
                    Directory.CreateDirectory(Path.Combine(root, "sr6-attribute-recovery"));
                    Directory.CreateDirectory(Path.Combine(root, "career-reward-recovery"));
                    string wrongSr6 = Path.Combine(otherInstallationRoot, "sr6-attribute-recovery");
                    string wrongReward = Path.Combine(otherInstallationRoot, "career-reward-recovery");
                    Assert.IsFalse(
                        Directory.Exists(wrongSr6) || Directory.Exists(wrongReward),
                        "recovery stores must bind to the state root captured at registration");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
                DeleteTempDirectory(otherInstallationRoot);
            }
        }
    }

    [TestMethod]
    public void Guest_install_with_avalonia_head_keeps_local_workflow_and_reports_sync_unavailable()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            string desktopStateRoot = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, desktopStateRoot);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, root);
                    // NO claimed install state: the ordinary guest. The app still
                    // supplies the real desktop head id "avalonia" (never null), so
                    // the linked branch registers the grant-bound sync; its fail-closed
                    // owner capture must report Unavailable without any HTTP traffic
                    // and the local workflow keeps working.
                    using ServiceProvider provider = BuildProvider(root, "avalonia");

                    IOwnerContextAccessor accessor = provider.GetRequiredService<IOwnerContextAccessor>();
                    Assert.IsInstanceOfType<DesktopInstallOwnerContextAccessor>(accessor);
                    // A guest (no claimed install state) resolves to the local
                    // single-user scope - never an install-account identity.
                    Assert.AreEqual(OwnerScope.LocalSingleUser, accessor.Current);

                    IDesktopWorkspaceRoamingSync sync = provider.GetRequiredService<IDesktopWorkspaceRoamingSync>();
                    Assert.IsInstanceOfType<GrantBoundDesktopWorkspaceRoamingSync>(sync);

                    OwnerScope guestScope = OwnerScope.LocalSingleUser;
                    DesktopWorkspaceRoamingResult inboundResult = sync.SynchronizeInboundAsync(guestScope, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                    Assert.AreEqual(DesktopWorkspaceRoamingOutcome.Unavailable, inboundResult.Outcome);
                    Assert.IsFalse(inboundResult.Success);

                    CharacterWorkspaceId workspaceId = new CharacterWorkspaceId("ws-guest-probe");
                    DesktopWorkspaceRoamingResult outboundResult = sync.SynchronizeOutboundAsync(guestScope, workspaceId, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                    Assert.AreEqual(DesktopWorkspaceRoamingOutcome.Unavailable, outboundResult.Outcome);
                    Assert.IsFalse(outboundResult.Success);

                    IChummerClient client = provider.GetRequiredService<IChummerClient>();
                    IReadOnlyList<WorkspaceListItem> workspaces = client.ListWorkspacesAsync(CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                    Assert.AreEqual(0, workspaces.Count);
                });
            }
            finally
            {
                DeleteTempDirectory(root);
                DeleteTempDirectory(desktopStateRoot);
            }
        }
    }

    [TestMethod]
    public void Guest_install_with_avalonia_head_differs_from_null_head_construction_path()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, root);

                    // Null head: the OTHER construction path (headless/local owner
                    // accessor + always-unavailable static sync + plain store).
                    var nullHeadServices = new ServiceCollection();
                    nullHeadServices.AddChummerLocalRuntimeClient(root, root, desktopHeadId: null!);
                    using ServiceProvider nullHeadProvider = nullHeadServices.BuildServiceProvider();

                    // Real head id "avalonia": the linked guest route (desktop owner
                    // accessor + grant-bound sync + retained store).
                    var avaloniaHeadServices = new ServiceCollection();
                    avaloniaHeadServices.AddChummerLocalRuntimeClient(root, root, "avalonia");
                    using ServiceProvider avaloniaHeadProvider = avaloniaHeadServices.BuildServiceProvider();

                    IOwnerContextAccessor nullAccessor =
                        nullHeadProvider.GetRequiredService<IOwnerContextAccessor>();
                    Assert.IsInstanceOfType<Chummer.Infrastructure.Owners.LocalOwnerContextAccessor>(nullAccessor);
                    IDesktopWorkspaceRoamingSync nullSync =
                        nullHeadProvider.GetRequiredService<IDesktopWorkspaceRoamingSync>();
                    Assert.IsInstanceOfType<UnavailableDesktopWorkspaceRoamingSync>(nullSync);
                    IWorkspaceStore nullStore = nullHeadProvider.GetRequiredService<IWorkspaceStore>();
                    Assert.IsInstanceOfType<FileWorkspaceStore>(nullStore);
                    Assert.IsFalse(
                        ((FileWorkspaceStore)nullStore).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "null head keeps the plain store construction path");

                    IOwnerContextAccessor avaloniaAccessor =
                        avaloniaHeadProvider.GetRequiredService<IOwnerContextAccessor>();
                    Assert.IsInstanceOfType<DesktopInstallOwnerContextAccessor>(avaloniaAccessor);
                    IDesktopWorkspaceRoamingSync avaloniaSync =
                        avaloniaHeadProvider.GetRequiredService<IDesktopWorkspaceRoamingSync>();
                    Assert.IsInstanceOfType<GrantBoundDesktopWorkspaceRoamingSync>(avaloniaSync);
                    IWorkspaceStore avaloniaStore = avaloniaHeadProvider.GetRequiredService<IWorkspaceStore>();
                    Assert.IsInstanceOfType<FileWorkspaceStore>(avaloniaStore);
                    Assert.IsTrue(
                        ((FileWorkspaceStore)avaloniaStore).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "the avalonia head registers the retained store even for a guest");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Linked_mode_store_override_precedence_over_state_path_is_preserved_for_absolute_paths()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, () =>
                {
                    Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, root);
                    string statePath = Path.Combine(root, "state-precedence");
                    string storeOverride = Path.Combine(root, "store-override");
                    Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, statePath);
                    Environment.SetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable, storeOverride);

                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root, "avalonia");

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IWorkspaceStore store = provider.GetRequiredService<IWorkspaceStore>();
                    Assert.IsInstanceOfType<FileWorkspaceStore>(store);
                    Assert.IsTrue(
                        ((FileWorkspaceStore)store).SupportsWorkspacePrivateRuleSourceClosureRestore,
                        "absolute store override precedence must be preserved");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Http_mode_requires_explicit_api_base_url()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: "http", baseUrl: null, apiKey: null, () =>
                {
                    var services = new ServiceCollection();

                    InvalidOperationException? ex = null;
                    try
                    {
                        services.AddChummerLocalRuntimeClient(root, root);
                    }
                    catch (InvalidOperationException captured)
                    {
                        ex = captured;
                    }

                    Assert.IsNotNull(ex);
                    StringAssert.Contains(ex.Message, "CHUMMER_API_BASE_URL");
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Http_mode_registers_http_client_and_api_key_header_when_configured()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: "http", baseUrl: "https://api.example.invalid/", apiKey: "test-key", () =>
                {
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IChummerClient client = provider.GetRequiredService<IChummerClient>();
                    ISessionClient sessionClient = provider.GetRequiredService<ISessionClient>();
                    HttpClient httpClient = provider.GetRequiredService<HttpClient>();
                    IReadOnlyList<IRulesetPlugin> plugins = provider.GetServices<IRulesetPlugin>().ToArray();

                    Assert.IsInstanceOfType<HttpChummerClient>(client);
                    Assert.IsInstanceOfType<HttpSessionClient>(sessionClient);
                    Assert.IsNotNull(httpClient.BaseAddress);
                    Assert.AreEqual("https://api.example.invalid/", httpClient.BaseAddress!.ToString());
                    Assert.IsTrue(httpClient.DefaultRequestHeaders.Contains("X-Api-Key"));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr4, StringComparison.Ordinal)));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr5, StringComparison.Ordinal)));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr6, StringComparison.Ordinal)));
                    string[] expectedApiKeyValues = ["test-key"];
                    CollectionAssert.AreEqual(
                        expectedApiKeyValues,
                        new List<string>(httpClient.DefaultRequestHeaders.GetValues("X-Api-Key")));
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Legacy_desktop_client_mode_environment_variable_remains_supported()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, legacyMode: "http", baseUrl: "https://legacy.example.invalid/", apiKey: null, () =>
                {
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IChummerClient client = provider.GetRequiredService<IChummerClient>();
                    ISessionClient sessionClient = provider.GetRequiredService<ISessionClient>();
                    HttpClient httpClient = provider.GetRequiredService<HttpClient>();
                    IReadOnlyList<IRulesetPlugin> plugins = provider.GetServices<IRulesetPlugin>().ToArray();

                    Assert.IsInstanceOfType<HttpChummerClient>(client);
                    Assert.IsInstanceOfType<HttpSessionClient>(sessionClient);
                    Assert.IsNotNull(httpClient.BaseAddress);
                    Assert.AreEqual("https://legacy.example.invalid/", httpClient.BaseAddress!.ToString());
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr4, StringComparison.Ordinal)));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr5, StringComparison.Ordinal)));
                    Assert.IsTrue(plugins.Any(plugin => string.Equals(plugin.Id.NormalizedValue, RulesetDefaults.Sr6, StringComparison.Ordinal)));
                });
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Default_ruleset_environment_variable_controls_shell_catalog_resolution()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, action: () =>
                {
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IRulesetSelectionPolicy selectionPolicy = provider.GetRequiredService<IRulesetSelectionPolicy>();
                    IRulesetShellCatalogResolver shellCatalogResolver = provider.GetRequiredService<IRulesetShellCatalogResolver>();

                    Assert.AreEqual(RulesetDefaults.Sr6, selectionPolicy.GetDefaultRulesetId());

                    IReadOnlyList<AppCommandDefinition> commands = shellCatalogResolver.ResolveCommands(null);
                    IReadOnlyList<NavigationTabDefinition> tabs = shellCatalogResolver.ResolveNavigationTabs(null);

                    Assert.IsNotEmpty(commands, "Expected SR6 to expose shell commands.");
                    Assert.IsNotEmpty(tabs, "Expected SR6 to expose navigation tabs.");
                    Assert.IsTrue(commands.All(command => string.Equals(command.RulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal)));
                    Assert.IsTrue(tabs.All(tab => string.Equals(tab.RulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal)));
                }, defaultRulesetId: RulesetDefaults.Sr6);
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Default_ruleset_environment_variable_supports_sr4_when_registered()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, action: () =>
                {
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IRulesetSelectionPolicy selectionPolicy = provider.GetRequiredService<IRulesetSelectionPolicy>();
                    IRulesetShellCatalogResolver shellCatalogResolver = provider.GetRequiredService<IRulesetShellCatalogResolver>();

                    Assert.AreEqual(RulesetDefaults.Sr4, selectionPolicy.GetDefaultRulesetId());
                    IReadOnlyList<AppCommandDefinition> commands = shellCatalogResolver.ResolveCommands(null);
                    IReadOnlyList<NavigationTabDefinition> tabs = shellCatalogResolver.ResolveNavigationTabs(null);

                    Assert.IsNotEmpty(commands, "Expected SR4 to expose shell commands.");
                    Assert.IsNotEmpty(tabs, "Expected SR4 to expose navigation tabs.");
                    Assert.IsTrue(commands.All(command => string.Equals(command.RulesetId, RulesetDefaults.Sr4, StringComparison.Ordinal)));
                    Assert.IsTrue(tabs.All(tab => string.Equals(tab.RulesetId, RulesetDefaults.Sr4, StringComparison.Ordinal)));
                }, defaultRulesetId: RulesetDefaults.Sr4);
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    [TestMethod]
    public void Default_ruleset_environment_variable_fails_when_ruleset_is_unknown()
    {
        lock (EnvironmentLock)
        {
            string root = CreateTempDirectory();
            try
            {
                ApplyEnvironment(mode: null, baseUrl: null, apiKey: null, action: () =>
                {
                    var services = new ServiceCollection();
                    services.AddChummerLocalRuntimeClient(root, root);

                    using ServiceProvider provider = services.BuildServiceProvider();
                    IRulesetSelectionPolicy selectionPolicy = provider.GetRequiredService<IRulesetSelectionPolicy>();
                    IRulesetShellCatalogResolver shellCatalogResolver = provider.GetRequiredService<IRulesetShellCatalogResolver>();

                    InvalidOperationException selectionPolicyEx = Assert.ThrowsExactly<InvalidOperationException>(() =>
                        selectionPolicy.GetDefaultRulesetId());
                    InvalidOperationException shellCatalogEx = Assert.ThrowsExactly<InvalidOperationException>(() =>
                        shellCatalogResolver.ResolveCommands(null));

                    StringAssert.Contains(selectionPolicyEx.Message, "Configured default ruleset 'sr0'");
                    StringAssert.Contains(selectionPolicyEx.Message, $"environment:{DefaultRulesetEnvironmentVariable}");
                    StringAssert.Contains(shellCatalogEx.Message, "Configured default ruleset 'sr0'");
                    StringAssert.Contains(shellCatalogEx.Message, $"environment:{DefaultRulesetEnvironmentVariable}");
                }, defaultRulesetId: "sr0");
            }
            finally
            {
                DeleteTempDirectory(root);
            }
        }
    }

    private static void ApplyEnvironment(string? mode, string? baseUrl, string? apiKey, Action action, string? defaultRulesetId = null)
        => ApplyEnvironment(mode, legacyMode: mode, baseUrl, apiKey, action, defaultRulesetId);

    private static void ApplyEnvironment(
        string? mode,
        string? legacyMode,
        string? baseUrl,
        string? apiKey,
        Action action,
        string? defaultRulesetId = null)
    {
        string? previousMode = Environment.GetEnvironmentVariable("CHUMMER_CLIENT_MODE");
        string? previousLegacyMode = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_CLIENT_MODE");
        string? previousBaseUrl = Environment.GetEnvironmentVariable("CHUMMER_API_BASE_URL");
        string? previousApiKey = Environment.GetEnvironmentVariable("CHUMMER_API_KEY");
        string? previousDefaultRulesetId = Environment.GetEnvironmentVariable(DefaultRulesetEnvironmentVariable);
        string? previousDesktopStateRoot = Environment.GetEnvironmentVariable(DesktopStateRootEnvironmentVariable);
        string? previousStatePath = Environment.GetEnvironmentVariable(StatePathEnvironmentVariable);
        string? previousStoreOverride = Environment.GetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable);

        try
        {
            Environment.SetEnvironmentVariable("CHUMMER_CLIENT_MODE", mode);
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_CLIENT_MODE", legacyMode);
            Environment.SetEnvironmentVariable("CHUMMER_API_BASE_URL", baseUrl);
            Environment.SetEnvironmentVariable("CHUMMER_API_KEY", apiKey);
            Environment.SetEnvironmentVariable(DefaultRulesetEnvironmentVariable, defaultRulesetId);
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable("CHUMMER_CLIENT_MODE", previousMode);
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_CLIENT_MODE", previousLegacyMode);
            Environment.SetEnvironmentVariable("CHUMMER_API_BASE_URL", previousBaseUrl);
            Environment.SetEnvironmentVariable("CHUMMER_API_KEY", previousApiKey);
            Environment.SetEnvironmentVariable(DefaultRulesetEnvironmentVariable, previousDefaultRulesetId);
            Environment.SetEnvironmentVariable(DesktopStateRootEnvironmentVariable, previousDesktopStateRoot);
            Environment.SetEnvironmentVariable(StatePathEnvironmentVariable, previousStatePath);
            Environment.SetEnvironmentVariable(WorkspaceStorePathEnvironmentVariable, previousStoreOverride);
        }
    }

    private ServiceProvider BuildProvider(string root, string desktopHeadId)
    {
        var services = new ServiceCollection();
        services.AddChummerLocalRuntimeClient(root, ContentRoot, desktopHeadId);
        return services.BuildServiceProvider();
    }

    private static void WriteClaimedInstallState(string desktopStateRoot, string headId, string subjectId, string userId)
    {
        string platform = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS()
                ? "macos"
                : OperatingSystem.IsLinux()
                    ? "linux"
                    : "unknown";
        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            _ => RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()
        };

        string stateDirectory = Path.Combine(desktopStateRoot, "Chummer6", "install-linking", headId, platform, arch);
        Directory.CreateDirectory(stateDirectory);

        DesktopInstallLinkingState state = new(
            InstallationId: $"ins-{headId}",
            HeadId: headId,
            ApplicationVersion: "6.0.1-preview",
            ChannelId: "preview",
            Platform: platform,
            Arch: arch,
            Status: "claimed",
            CreatedAtUtc: DateTimeOffset.Parse("2026-06-03T12:00:00+00:00"),
            UpdatedAtUtc: DateTimeOffset.Parse("2026-06-03T12:00:00+00:00"),
            LaunchCount: 1,
            LastStartedAtUtc: DateTimeOffset.Parse("2026-06-03T12:00:00+00:00"),
            ClaimedAtUtc: DateTimeOffset.Parse("2026-06-03T12:00:00+00:00"),
            LastPromptDismissedAtUtc: null,
            PublicKey: "public-key",
            PrivateKey: OperatingSystem.IsWindows() ? string.Empty : "private-key",
            ClaimTicketId: "ticket-1",
            LastClaimCode: null,
            LastClaimMessage: "linked",
            LastClaimError: null,
            LastClaimAttemptUtc: DateTimeOffset.Parse("2026-06-03T12:00:00+00:00"),
            GrantId: "grant-1",
            GrantToken: "grant-token",
            GrantIssuedAtUtc: DateTimeOffset.Parse("2026-06-03T12:00:00+00:00"),
            GrantExpiresAtUtc: DateTimeOffset.Parse("2026-07-03T12:00:00+00:00"),
            UserId: userId,
            SubjectId: subjectId);
        File.WriteAllText(Path.Combine(stateDirectory, "state.json"), JsonSerializer.Serialize(state));
    }

    private static string CreateRelativePathTestDirectory()
    {
        // Keep relative overrides on the current drive, even if TEMP is on another drive.
        string path = Path.Combine(Environment.CurrentDirectory, "chummer-path-test-" + Guid.NewGuid().ToString("N"));
        return Directory.CreateDirectory(path).FullName;
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "chummer-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup failures in tests.
        }
    }
}
