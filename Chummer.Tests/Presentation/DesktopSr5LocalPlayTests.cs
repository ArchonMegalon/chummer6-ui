using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Avalonia;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class DesktopSr5LocalPlayTests
{
    [TestMethod]
    public void Admission_requires_a_clean_saved_nonrecovered_shipping_ruleset_workspace()
    {
        var id = new CharacterWorkspaceId("runner");
        var saved = new OpenWorkspaceState(id, "Runner", "R", DateTimeOffset.UtcNow, "sr5", 2, 2);
        Assert.IsTrue(DesktopSr5LocalPlayService.Admit(saved).IsAdmitted);
        // Gen45 item 4 (T108): SR6 saved runners are admitted; play mechanics are Core-dependent.
        Assert.IsTrue(DesktopSr5LocalPlayService.Admit(saved with { RulesetId = "sr6" }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(null).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { RulesetId = "sr4" }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { ContentRevision = 3 }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { SavedRevision = 0 }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { ConflictState = new WorkspaceConflictState("save", 2, 3, "changed") }).IsAdmitted);
    }

    [TestMethod]
    [DataRow(null, null, true)]
    [DataRow("http", null, false)]
    [DataRow("local", " HTTP ", false)]
    public void Avalonia_resolves_local_play_only_for_the_local_runtime(
        string? mode, string? legacyMode, bool local)
    {
        var root = Directory.CreateTempSubdirectory("chummer-play-");
        var settings = new (string Name, string? Value)[]
        {
            ("CHUMMER_CLIENT_MODE", mode),
            ("CHUMMER_DESKTOP_CLIENT_MODE", legacyMode),
            ("CHUMMER_STATE_PATH", root.FullName),
            ("CHUMMER_WORKSPACE_STORE_PATH", null),
            ("CHUMMER_API_BASE_URL", "http://127.0.0.1:1/"),
            ("CHUMMER_API_KEY", null)
        };
        var original = Array.ConvertAll(settings, setting => Environment.GetEnvironmentVariable(setting.Name));
        try
        {
            foreach (var setting in settings)
                Environment.SetEnvironmentVariable(setting.Name, setting.Value);

            var build = typeof(global::Chummer.Avalonia.App).GetMethod("BuildServiceProvider",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(build);
            using var provider = (ServiceProvider)build.Invoke(null, null)!;
            Assert.AreEqual(local, provider.GetService<Sr5LocalPlayJournal>() is not null);
            // Classic resolves the optional service even when no runner is open.
            Assert.AreEqual(local, provider.GetService<DesktopSr5LocalPlayService>() is not null);
        }
        finally
        {
            for (int i = 0; i < settings.Length; i++)
                Environment.SetEnvironmentVariable(settings[i].Name, original[i]);
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void Desktop_di_registers_both_durable_core_ledger_and_client_journal()
    {
        var services = new ServiceCollection();
        services.AddChummerLocalRuntimeClient(AppContext.BaseDirectory, Environment.CurrentDirectory);
        using var provider = services.BuildServiceProvider();
        Assert.IsNotNull(provider.GetRequiredService<Sr5LocalPlayJournal>());
        Assert.IsNotNull(provider.GetRequiredService<DurableSessionPlayService>());
        Assert.IsNotNull(provider.GetRequiredService<ISessionPlayStore>());
    }

    [TestMethod]
    public async Task Shared_workspace_gate_serializes_play_and_invalidates_waiting_old_activation()
    {
        using var coordinator = new WorkspaceOperationCoordinator();
        var id = new CharacterWorkspaceId("runner");
        coordinator.SetActiveWorkspace(id);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var save = coordinator.RunCurrentAsync(id, async ct => { held.SetResult(); await release.Task; return true; }, CancellationToken.None);
        await held.Task;
        bool ran = false;
        var play = coordinator.RunCurrentAsync(id, ct => { ran = true; return Task.FromResult(true); }, CancellationToken.None);
        Assert.IsFalse(ran, "Play cannot run concurrently with the workspace mutation.");
        coordinator.SetActiveWorkspace(new CharacterWorkspaceId("other"));
        release.SetResult();
        await save;
        var result = await play;
        Assert.IsFalse(ran, "A queued old runner must never dispatch after selection changes.");
        Assert.IsFalse(result.CanPublish);
    }
}
