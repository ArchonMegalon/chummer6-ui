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
    public void Admission_requires_a_clean_saved_nonrecovered_sr5_workspace()
    {
        var id = new CharacterWorkspaceId("runner");
        var saved = new OpenWorkspaceState(id, "Runner", "R", DateTimeOffset.UtcNow, "sr5", 2, 2);
        Assert.IsTrue(DesktopSr5LocalPlayService.Admit(saved).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(null).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { RulesetId = "sr6" }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { ContentRevision = 3 }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { SavedRevision = 0 }).IsAdmitted);
        Assert.IsFalse(DesktopSr5LocalPlayService.Admit(saved with { ConflictState = new WorkspaceConflictState("save", 2, 3, "changed") }).IsAdmitted);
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
