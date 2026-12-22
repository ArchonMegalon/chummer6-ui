using System;
using System.IO;
using System.Threading.Tasks;
using Chummer.Application.Owners;
using Chummer.Contracts.Session;
using Chummer.Desktop.Runtime;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

// WIN-012 gen28 item 2 (ask 7948063197) - retained-source SR5 Play opening leg.
// Gen27 observed the supported amended runner fixture failing Play-open (admission
// refused while an amend overlay enabled canonical-consumption refusal). On the 219
// package plane (Core #185 retained-source replay route) the same fixture opens
// cleanly: the workspace's own retained rule-source archive replays through all
// admission domains with failure = null, proven by the diagnostic probe
// (_scratch/gen28_r256/item2/probe_run_nopack.log, failure = null, 33 stages).
//
// THIS LEG pins that resolution through the app's exact DI chain, READ-ONLY:
// - it stages its own fresh disposable synthetic copy of the scratch fixture root
//   per run (never touches preserved state, deletes nothing in the fixture);
// - it only calls GetLocalCharacterProjectionAsync (the app's play-open chain:
//   InProcessSessionClient -> GetCharacterProjectionWithOwnerLease ->
//   DurableSessionPlayService enrollment -> admission) and asserts the projection
//   re-admits with the original overlay identity;
// - diagnostic-only by design: it depends on a scratch synthetic fixture root and
//   is not part of regular discovery (focused-lane compile only).
// No authority check is bypassed: the persisted guest authority loads through the
// normal DesktopInstallOwnerContextAccessor route and admission runs unmodified.
[TestClass]
public sealed class Sr5LocalPlayRetainedSourceLegTests
{
    // Scratch synthetic fixture root (disposable copy of gen27 factory_state2,
    // created fresh for gen28 item 2). The leg copies THIS to its own per-run
    // destination and never mutates the source.
    private const string FixtureRootSource = @"D:\sources\chummer\_scratch\gen28_r256\item2\factory_state3";
    private const string FixtureId = "2f95918d8dc34396b3dd71a945a9bd68";
    private const string Owner = "local-single-user";
    private const string PersistedAuthorityInstance = "ins-b88b9c9566124ff98a02558f35219d07";
    private const string ExpectedOverlayId = "local-sr5-984b7132f5dbf1a8089834122dd27c2fb9998e9aeb4ae2982fee372dacadb4ce";
    private const string ExpectedRuntimeFingerprint = "sha256:2971566ee5198e906dcde99ecbeb20060635c51ded20cc7e17954a88d932fe12";

    private static string LegDestRoot => FixtureRootSource + "_leg4";

    [TestCleanup]
    public void RestoreLegEnvironment()
    {
        // The leg sets process-wide env before DI registration; restore them so
        // later test classes in the assembly see the default environment.
        Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_PERSISTENCE_ROOT", null);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", null);
        Environment.SetEnvironmentVariable("CHUMMER_AMENDS_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
    }

    [TestMethod]
    public async Task Retained_source_amended_fixture_opens_play_without_authority_bypass()
    {
        // ---- preflight: the scratch fixture source must exist; stage a fresh
        // disposable copy so every run starts from the identical synthetic state.
        // ISOLATION GUARD (controller gen29 directive): this leg is diagnostic-only
        // and depends on a fixed scratch path. Outside the maintained lane (no
        // fixture root) it must self-ignore instead of failing regular discovery.
        if (!Directory.Exists(FixtureRootSource))
        {
            Assert.Inconclusive("Diagnostic fixture root not present (isolated leg): " + FixtureRootSource);
            return;
        }
        Assert.IsTrue(Directory.Exists(FixtureRootSource),
            "Diagnostic fixture root missing (scratch precondition): " + FixtureRootSource);
        Assert.IsTrue(Directory.Exists(Path.Combine(FixtureRootSource, "Chummer6", "state")),
            "Fixture root must carry Chummer6\\state.");
        Assert.IsTrue(Directory.Exists(Path.Combine(FixtureRootSource, "Chummer6", "install-linking")),
            "Fixture root must carry the persisted install-linking authority.");

        if (Directory.Exists(LegDestRoot))
        {
            Directory.Delete(LegDestRoot, recursive: true);
        }
        CopyDirectory(FixtureRootSource, LegDestRoot);
        var stateRoot = Path.Combine(LegDestRoot, "Chummer6", "state");
        Assert.IsTrue(Directory.Exists(stateRoot), "The staged copy must carry the state dir.");

        // ---- env: point the runtime at the disposable copy (root + state dir pair).
        Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", stateRoot);
        Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", stateRoot);
        Environment.SetEnvironmentVariable("CHUMMER_PERSISTENCE_ROOT", LegDestRoot);
        // The install-linking runtime derives <root>\Chummer6\install-linking\... from
        // CHUMMER_DESKTOP_STATE_ROOT - it needs the ROOT (not the state dir), so the
        // persisted guest authority loads instead of a fresh mint.
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", LegDestRoot);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", "0");
        // The supported amended-fixture route is pack-free: no amend overlay env.
        Assert.IsNull(Environment.GetEnvironmentVariable("CHUMMER_AMENDS_PATH"),
            "The supported retained-source route must run without an amend overlay.");

        // ---- real app DI in this fresh test process over the disposable copy.
        var services = new ServiceCollection();
        // The headId is REQUIRED: without it DI registers Core's LocalOwnerContextAccessor
        // (fresh per-process authority mint) instead of DesktopInstallOwnerContextAccessor,
        // which loads the persisted install-linking authority the fixture was written under.
        services.AddChummerLocalRuntimeClient(AppContext.BaseDirectory, Environment.CurrentDirectory, "avalonia");
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ISessionClient>();
        Assert.IsTrue(client.SupportsDurableLocalPlay, "The in-process client must support durable local play.");

        // ---- live stamp from the REAL accessor (loads the persisted guest authority).
        var leaseAccessor = (IOwnerContextLeaseAccessor)provider.GetRequiredService<IOwnerContextAccessor>();
        var stamp = leaseAccessor.Capture();
        Assert.AreEqual(PersistedAuthorityInstance, stamp.AuthorityInstanceId,
            "The persisted guest authority must load (no fresh mint) so the retained sources resolve under their original authority.");
        Assert.IsTrue(stamp.IsValid, "The loaded authority stamp must be valid.");

        // ---- read-only pre-check: the fixture journal must not rediscover a pending op.
        var journal = provider.GetRequiredService<Sr5LocalPlayJournal>();
        Assert.IsNull(journal.ReadPending(Owner, FixtureId),
            "The supported amended fixture is a completed workspace: no pending op before open.");

        // ---- the app's play-open chain against the retained-source workspace.
        // The real client materializes the runner runtime (retained archive replay);
        // that can outlast a short budget, so await with a generous ceiling and
        // report the last known screen-stage-style diagnostic on timeout.
        var openTask = client.GetLocalCharacterProjectionAsync(stamp, FixtureId, System.Threading.CancellationToken.None);
        var finished = await Task.WhenAny(openTask, Task.Delay(TimeSpan.FromSeconds(180)));
        Assert.AreSame(openTask, finished, "The play-open chain must complete (retained-source replay).");
        var result = (await openTask)!;

        // ---- THE RESOLUTION ASSERT: the retained-source Play opening succeeds
        // without any authority bypass (normal admission, normal authority).
        Assert.IsTrue(result.IsImplemented, "Play-open must be implemented for the supported amended fixture.");
        Assert.IsNull(result.Failure,
            "The retained-source Play opening failure must stay resolved on the 219 plane. Failure="
            + (result.Failure is null ? "null" : result.Failure.Code + " :: " + result.Failure.Kind));
        Assert.IsNotNull(result.Payload, "A successful open must carry the dashboard projection.");

        // ---- identity: the original overlay identity is preserved through replay.
        Assert.AreEqual(ExpectedOverlayId, result.Payload!.OverlayId,
            "The replayed overlay must keep the fixture's original overlay identity.");
        Assert.AreEqual(ExpectedRuntimeFingerprint, result.Payload.RuntimeFingerprint,
            "The replayed runtime must keep the fixture's original runtime fingerprint.");
        Assert.IsNotNull(result.Payload.Overlay, "The projection must carry the overlay snapshot.");

        // ---- read-only post-check: opening does not journal a pending op.
        Assert.IsNull(journal.ReadPending(Owner, FixtureId),
            "A read-only play-open must not create pending recovery work.");
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
        }
    }
}
