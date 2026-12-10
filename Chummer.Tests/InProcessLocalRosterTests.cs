using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Owners;
using Chummer.Application.Tools;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Infrastructure.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Shell;
using Chummer.Rulesets.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
[DoNotParallelize] // Runtime registration observes the existing process environment.
public sealed class InProcessLocalRosterTests
{
    [TestMethod]
    public void Registration_preserves_default_and_resolves_explicit_local_roster_policy()
    {
        using var f = new Fixture();
        using (var ordinary = f.Provider(false))
            Assert.IsFalse(((ILocalRosterMetadataClient)ordinary.GetRequiredService<IChummerClient>()).UsesLocalRosterMetadata);
        using (var phone = f.Provider(true))
            Assert.IsTrue(((ILocalRosterMetadataClient)phone.GetRequiredService<IChummerClient>()).UsesLocalRosterMetadata);
    }

    [TestMethod]
    public async Task Saved_roster_refresh_notifies_and_cold_open_preserves_owner_records()
    {
        using var f = new Fixture();
        var first = f.Create("First runner");
        using (var provider = f.Provider(true))
        {
            var client = provider.GetRequiredService<IChummerClient>();
            var shell = new ShellPresenter(client);
            int notifications = 0;
            shell.StateChanged += (_, _) => notifications++;
            await shell.InitializeAsync(CancellationToken.None);
            Assert.IsNull(shell.State.Error);
            Assert.AreEqual(1, shell.State.OpenWorkspaces.Count);
            int before = notifications;
            var second = f.Create("Second runner");
            await shell.SyncWorkspaceContextAsync(f.Owners.Capture(), second, CancellationToken.None);
            Assert.IsNull(shell.State.Error);
            Assert.AreEqual(2, shell.State.OpenWorkspaces.Count);
            Assert.IsTrue(notifications > before);
        }
        var protectedBytes = f.ProtectedBytes();
        f.Reopen(); // Fresh store, provider and client, with the same on-disk custody domain.
        using (var provider = f.Provider(true))
        {
            var client = (InProcessChummerClient)provider.GetRequiredService<IChummerClient>();
            Assert.AreEqual(2, (await client.ListWorkspacesAsync(CancellationToken.None)).Count);
            var document = await client.GetWorkspaceAsync(first, CancellationToken.None);
            Assert.IsTrue(document.Success, document.Error);
            var overview = await client.GetWorkspaceOverviewAsync(first, CancellationToken.None);
            // This minimal catalog supports labels/documents, not an admitted
            // rules overview. Metadata must never authorize an ambient fallback.
            Assert.IsFalse(overview.Success);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.GetSectionAsync(first, "profile", CancellationToken.None));
        }
        f.AssertProtectedBytes(protectedBytes);
    }

    [TestMethod]
    public async Task Account_transition_clears_roster_and_refuses_foreign_and_ABA_reads()
    {
        using var f = new Fixture();
        var id = f.Create("Owner A runner");
        var original = f.Owners.Capture();
        var protectedBytes = f.ProtectedBytes();
        using var provider = f.Provider(true);
        var client = (InProcessChummerClient)provider.GetRequiredService<IChummerClient>();
        var shell = new ShellPresenter(client);
        await shell.InitializeAsync(CancellationToken.None);
        Assert.AreEqual(1, shell.State.OpenWorkspaces.Count);
        f.Owners.Set(new OwnerScope("roster-test-b"));
        await shell.InitializeAsync(CancellationToken.None);
        Assert.IsNull(shell.State.Error);
        Assert.AreEqual(0, shell.State.OpenWorkspaces.Count);
        Assert.AreEqual(f.Owners.Capture(), shell.State.OwnerContext);
        Assert.IsFalse((await client.GetWorkspaceAsync(id, CancellationToken.None)).Success);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.ListWorkspacesAsync(original, CancellationToken.None));
        f.Owners.Set(original.Owner);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.GetWorkspaceAsync(original, id, CancellationToken.None));
        await shell.InitializeAsync(CancellationToken.None);
        Assert.IsNull(shell.State.Error);
        Assert.AreEqual(1, shell.State.OpenWorkspaces.Count);
        f.AssertProtectedBytes(protectedBytes);
    }

    [TestMethod]
    public async Task Local_roster_requires_metadata_capability_and_honors_cancellation()
    {
        using var f = new Fixture();
        using var provider = f.Provider(true);
        var service = provider.GetRequiredService<IWorkspaceService>();
        var catalogs = provider.GetRequiredService<IRulesetShellCatalogResolver>();
        using var unavailable = new InProcessChummerClient(new LocalRosterMetadataOptions(true), service, catalogs,
            ownerContextAccessor: f.Owners);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => unavailable.ListWorkspacesAsync(CancellationToken.None));
        using var oldConstructor = new InProcessChummerClient(service, catalogs, ownerContextAccessor: f.Owners);
        Assert.IsFalse(oldConstructor.UsesLocalRosterMetadata);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => unavailable.ListWorkspacesAsync(canceled.Token));
    }

    [TestMethod]
    public async Task Owner_transition_during_inbound_rejects_roster_and_queued_open()
    {
        using var f = new Fixture();
        var id = f.Create("Queued runner");
        var original = f.Owners.Capture();
        var roaming = new PausedInbound();
        using var provider = f.Provider(true, roaming);
        var client = (InProcessChummerClient)provider.GetRequiredService<IChummerClient>();
        Task<IReadOnlyList<WorkspaceListItem>> listing = client.ListWorkspacesAsync(original, CancellationToken.None);
        await roaming.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var queuedOpen = client.GetWorkspaceAsync(original, id, CancellationToken.None);
        f.Owners.Set(new OwnerScope("roster-test-b"));
        f.Owners.Set(original.Owner);
        roaming.Continue.TrySetResult();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => listing);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => queuedOpen);
    }

    private sealed class PausedInbound : IDesktopWorkspaceRoamingSync
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<DesktopWorkspaceRoamingResult> SynchronizeInboundAsync(OwnerScope owner, CancellationToken ct)
        {
            Entered.TrySetResult();
            await Continue.Task.WaitAsync(ct);
            return DesktopWorkspaceRoamingResult.AlreadyCurrent();
        }
        public Task<DesktopWorkspaceRoamingResult> SynchronizeOutboundAsync(OwnerScope owner, CharacterWorkspaceId id, CancellationToken ct)
            => Task.FromResult(DesktopWorkspaceRoamingResult.AlreadyCurrent(id));
    }

    [TestMethod]
    public async Task Refused_queued_import_preserves_the_runner_store_and_original_owner()
    {
        using var fixture = new Fixture();
        fixture.Create("Existing");
        var before = fixture.ProtectedBytes();
        var owner = new RefusingImportOwner(fixture.Owners);
        using var services = fixture.Provider(true, owner: owner);
        var client = services.GetRequiredService<IChummerClient>();
        using var cancellation = new CancellationTokenSource();
        var stamp = owner.Capture();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            client.ImportAsync(new WorkspaceImportDocument("<character><name>New</name></character>", "sr5"), cancellation.Token));

        Assert.AreEqual(1, owner.ImportCalls);
        Assert.AreEqual(stamp, owner.ImportOwner);
        Assert.AreEqual(cancellation.Token, owner.ImportCancellation);
        fixture.AssertProtectedBytes(before);
    }

    private sealed class RefusingImportOwner(Owners owner) : IQueuedWorkspaceImportOwnerAccessor
    {
        public int ImportCalls { get; private set; }
        public OwnerContextStamp ImportOwner { get; private set; }
        public CancellationToken ImportCancellation { get; private set; }
        public OwnerScope Current => owner.Current;
        public OwnerContextStamp Capture() => owner.Capture();

        public bool TryAcquire(OwnerContextStamp expected, [NotNullWhen(true)] out IOwnerContextLease? lease)
            => owner.TryAcquire(expected, out lease);

        public bool TryAcquireForImport(OwnerContextStamp expected, CancellationToken cancellationToken,
            [NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            ImportCalls++;
            ImportOwner = expected;
            ImportCancellation = cancellationToken;
            lease = null;
            return false;
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "chummer-ui-roster-" + Guid.NewGuid().ToString("N"));
        private readonly Dictionary<string, string?> _environment = new();
        internal readonly Owners Owners = new();
        internal FileWorkspaceStore Store { get; private set; } = null!;
        private string WorkspaceRoot => Path.Combine(_root, "workspaces");

        internal Fixture()
        {
            Directory.CreateDirectory(_root);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(Path.Combine(_root, "data"));
            File.WriteAllText(Path.Combine(_root, "data", "lifemodules.xml"), "<chummer />");
            foreach (string key in new[] { "CHUMMER_CLIENT_MODE", "CHUMMER_DESKTOP_CLIENT_MODE", "CHUMMER_STATE_PATH", "CHUMMER_WORKSPACE_STORE_PATH" })
            {
                _environment[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, null);
            }
            Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", Path.Combine(_root, "state"));
            Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", WorkspaceRoot);
            Reopen();
        }

        internal void Reopen() => Store = FileWorkspaceStore.CreateWithRetainedRuleSources(WorkspaceRoot,
            new Chummer.Infrastructure.Xml.XmlCharacterFileQueries(new Chummer.Infrastructure.Xml.CharacterFileService()),
            new FileWorkspaceStore.OriginTrustDomain(Path.Combine(_root, "trust")));

        internal ServiceProvider Provider(bool metadata, IDesktopWorkspaceRoamingSync? roaming = null, IOwnerContextAccessor? owner = null)
        {
            var services = new ServiceCollection();
            if (metadata) ServiceCollectionDesktopRuntimeExtensions.AddChummerLocalRuntimeClient(services, _root, _root, "android", useLocalRosterMetadata: true);
            else ServiceCollectionDesktopRuntimeExtensions.AddChummerLocalRuntimeClient(services, _root, _root);
            services.Replace(ServiceDescriptor.Singleton<IWorkspaceStore>(Store));
            services.Replace(ServiceDescriptor.Singleton<IOwnerContextAccessor>(owner ?? Owners));
            // Network-independent fixture. The runtime registration itself is exercised above.
            services.Replace(ServiceDescriptor.Singleton<IDesktopWorkspaceRoamingSync>(roaming ?? new UnavailableDesktopWorkspaceRoamingSync()));
            return services.BuildServiceProvider();
        }

        internal CharacterWorkspaceId Create(string name)
        {
            var result = Store.CreateWorkspaceDocument(Owners.Current, new WorkspaceDocument(
                new WorkspacePayloadEnvelope("sr5", 1, "sr5/chum5-xml", $"<character><name>{name}</name><alias>Roster</alias><gameedition>SR5</gameedition><buildmethod>Priority</buildmethod><created>True</created></character>")));
            Assert.IsTrue(result.Success, result.Error);
            var entry = result.Entry!.Value;
            Assert.IsTrue(Store.SaveCheckpoint(Owners.Current, entry.Id, entry.ContentRevision).Success);
            return entry.Id;
        }

        internal Dictionary<string, string> ProtectedBytes() => Directory.GetFiles(WorkspaceRoot, "*", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith(".lock", StringComparison.Ordinal))
            .ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
        internal void AssertProtectedBytes(Dictionary<string, string> before)
        {
            var after = ProtectedBytes();
            CollectionAssert.AreEquivalent(before.Keys.ToArray(), after.Keys.ToArray());
            foreach (var (path, hash) in before) Assert.AreEqual(hash, after[path]);
        }
        public void Dispose()
        {
            foreach (var (key, value) in _environment) Environment.SetEnvironmentVariable(key, value);
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }

    internal sealed class Owners : IOwnerContextLeaseAccessor
    {
        private readonly object _gate = new();
        private OwnerContextStamp _stamp = new(new OwnerScope("roster-test-a"), Guid.NewGuid().ToString("N"), 0);
        public OwnerScope Current => Capture().Owner;
        public OwnerContextStamp Capture() { lock (_gate) return _stamp; }
        internal void Set(OwnerScope owner) { lock (_gate) _stamp = _stamp with { Owner = owner, TransitionRevision = _stamp.TransitionRevision + 1 }; }
        public bool TryAcquire(OwnerContextStamp expected, [NotNullWhen(true)] out IOwnerContextLease? lease)
        {
            lease = null;
            if (!Monitor.TryEnter(_gate)) return false;
            if (expected != _stamp || !expected.IsValid) { Monitor.Exit(_gate); return false; }
            lease = new Lease(_gate, expected);
            return true;
        }
        private sealed class Lease(object gate, OwnerContextStamp stamp) : IOwnerContextLease
        {
            public OwnerContextStamp Stamp => stamp;
            public void Dispose() => Monitor.Exit(gate);
        }
    }
}
