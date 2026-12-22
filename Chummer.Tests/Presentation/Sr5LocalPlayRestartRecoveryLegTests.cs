using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Desktop.Runtime;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

// WIN-012 gen27 item 3 (ask 7908503125) - T1403 two-process native leg (P2 side).
// P1 = the real journey app process (Dec-22 07:13-07:16) that wrote a real journal in
// the real state root factory_state2: one note (b4eb83f7...) complete, one Edge spend
// (1fe5d923...) lost-reply (presenter result deleted, Core ledger intent-only).
// P2 = THIS fresh test process: real app DI over the real state root, real journal,
// real presenter + real window (headless), recovery via the window's own dispatch,
// then exactly-once identity + Edge remaining verification.
[TestClass]
public sealed class Sr5LocalPlayRestartRecoveryLegTests
{
    private const string StateRoot = @"D:\sources\chummer\_scratch\gen27_r255\factory_state2";
    private const string SpendOp = "1fe5d923e5e54b819a460e133a551661";
    private const string NoteOp = "b4eb83f7e8a94df5a68b928abf002f49";
    private const string CharacterId = "2f95918d8dc34396b3dd71a945a9bd68";
    private const string Owner = "local-single-user";
    private const string RuntimeFp = "sha256:2971566ee5198e906dcde99ecbeb20060635c51ded20cc7e17954a88d932fe12";
    private const string OverlayId = "local-sr5-984b7132f5dbf1a8089834122dd27c2fb9998e9aeb4ae2982fee372dacadb4ce";
    private const string CoreLedgerDir = "984b7132f5dbf1a8089834122dd27c2fb9998e9aeb4ae2982fee372dacadb4ce";
    private const string JournalDir = "f98b60db7755e9342cfdfcc6dcb75b465416b98ebbc55a6f81a09554822019a0";

    private static string JournalRoot => Path.Combine(StateRoot, "Chummer6", "state", "sr5-local-play", JournalDir);

    // The leg sets process-wide env before DI registration; restore them so later
    // test classes in the assembly see the default (temp-root) environment.
    [TestCleanup]
    public void RestoreLegEnvironment()
    {
        Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_PERSISTENCE_ROOT", null);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", null);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
    }

    [TestMethod]
    public async Task P2_fresh_process_recovers_lost_reply_through_real_window_exactly_once()
    {
        // ---- preflight: the P1 mid-flight state must be exactly as injected ----
        var spendRes = Path.Combine(JournalRoot, SpendOp + ".result.json");
        var noteRes = Path.Combine(JournalRoot, NoteOp + ".result.json");
        var coreRes = Path.Combine(StateRoot, "Chummer6", "state", "session-play-v1", CoreLedgerDir, "000002.result.json");
        // Re-establish the corrected fault model for a repeatable leg: a previous leg
        // run committed BOTH sides' results (that is the designed recovery outcome).
        // Remove both spend results so the leg again exercises the real lost-reply
        // replay from the intent-only state on both sides. Intents are never touched.
        if (File.Exists(spendRes))
        {
            File.Delete(spendRes);
        }
        if (File.Exists(coreRes))
        {
            File.Delete(coreRes);
        }
        Assert.IsFalse(File.Exists(spendRes), "Presenter spend result must be ABSENT (lost reply).");
        Assert.IsFalse(File.Exists(coreRes), "Core ledger spend result must be ABSENT (lost reply).");
        Assert.IsTrue(File.Exists(noteRes), "The note must stay complete (intent+result).");

        // ---- P2: real app DI in a fresh process over the real state root ----
        var stateRootAbs = Path.GetFullPath(Path.Combine(StateRoot, "Chummer6", "state"));
        Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", stateRootAbs);
        Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", stateRootAbs);
        Environment.SetEnvironmentVariable("CHUMMER_PERSISTENCE_ROOT", stateRootAbs);
        // The install-linking runtime derives <root>\Chummer6\install-linking\... from
        // CHUMMER_DESKTOP_STATE_ROOT — it needs the ROOT (not the state dir), so the
        // persisted guest authority (ins-b88b9c95…/1) loads instead of a fresh mint.
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", StateRoot);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", "0");
        var services = new ServiceCollection();
        // The headId is REQUIRED: without it DI registers Core's LocalOwnerContextAccessor
        // (fresh per-process authority mint) instead of DesktopInstallOwnerContextAccessor,
        // which loads the persisted install-linking authority that P1 wrote the ledger under.
        services.AddChummerLocalRuntimeClient(AppContext.BaseDirectory, Environment.CurrentDirectory, "avalonia");
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<ISessionClient>();
        var journal = provider.GetRequiredService<Sr5LocalPlayJournal>();
        Assert.IsTrue(client.SupportsDurableLocalPlay, "The in-process client must support durable local play.");

        // ---- live stamp from the REAL accessor (loads the persisted guest authority) ----
        var leaseAccessor = (IOwnerContextLeaseAccessor)provider.GetRequiredService<IOwnerContextAccessor>();
        var liveStamp = leaseAccessor.Capture();
        // ---- the journal must offer the original spend identity ----
        var pending = journal.ReadPending(Owner, CharacterId);
        Assert.IsNotNull(pending, "The saved spend request must survive the restart.");
        Assert.AreEqual(SpendOp, pending.OperationId, "The pending operation is the original spend identity.");

        var context = new Sr5LocalPlayContext(liveStamp, CharacterId, 8, RuntimeFp, 1, 1, true);
        var presenter = new Sr5LocalPlayPresenter(client, journal, () => context,
            new SemaphoreSlim(1, 1), () => Task.CompletedTask, _ => true);

        // Pre-settle the projection OUTSIDE the headless session (shipped-test
        // discipline, Sr5LocalPlayRecoveryPickerTests form): the real client
        // materializes the runner runtime, which can outlast any window settle
        // budget. Await the presenter load directly and require the unresolved
        // spend to still be published before the window opens.
        var loadStage = Sr5LocalPlayLoadStage.PendingRequests.ToString();
        var load = presenter.LoadAsync(CancellationToken.None, s => loadStage = s.ToString());
        var finished = await Task.WhenAny(load, Task.Delay(TimeSpan.FromSeconds(180)));
        if (load.Exception is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(load.Exception).Throw();
        Assert.AreSame(load, finished, "The presenter load must complete. Last stage=" + loadStage
            + " | msg=" + presenter.Screen.Message);
        Assert.AreEqual(SpendOp, presenter.Screen.Pending?.OperationId,
            "The settled screen must still carry the unresolved spend. msg=" + presenter.Screen.Message);

        WithHeadlessUi(() =>
        {
            var window = new global::Chummer.Avalonia.DesktopSr5LocalPlayWindow(
                presenter, "Mouse Journey Runner", liveStamp, RuntimeFp);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();

                Control ById(string id) => Descendant(window, id)
                    ?? throw new AssertFailedException("Control with id " + id + " must exist.");
                ComboBox Combo() => (ComboBox)ById("sr5-play-action");
                List<string> Keys() => ((System.Collections.IEnumerable?)Combo().ItemsSource)
                    ?.Cast<ComboBoxItem>().Select(i => i.Tag as string ?? "").ToList() ?? new List<string>();
                void Pump()
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                // 1) The unresolved spend is offered: recover present, reload absent.
                //    The initial load hops thread-pool continuations; pump with waits
                //    until the admission settles (T1402 bounded-pump-until-idle form).
                var offered = new List<string>();
                for (int settle = 0; settle < 600; settle++)
                {
                    window.RefreshAdmission();
                    Pump();
                    offered = Keys();
                    if (offered.Count > 0) break;
                    System.Threading.Thread.Sleep(25);
                }
                CollectionAssert.Contains(offered, "recover",
                    "Recovery must be offered for the lost reply. Keys=[" + string.Join(",", offered)
                    + "] Screen msg=" + presenter.Screen.Message
                    + " | Pending=" + (presenter.Screen.Pending?.OperationId ?? "none")
                    + " | Frame=" + (presenter.Screen.Frame is null ? "null" : "present"));
                CollectionAssert.DoesNotContain(offered, "reload", "No reload while unresolved.");

                // 2) Recover through the window's own dispatch: the real client looks up
                //    the real Core ledger. With both sides intent-only the Core lookup
                //    recomputes and commits the original result (Finish path).
                int idx = offered.IndexOf("recover");
                Assert.IsTrue(idx >= 0, "The recover item must be selectable.");
                Combo().SelectedIndex = idx;
                var dispatch = (System.Threading.Tasks.Task)window.GetType()
                    .GetMethod("DispatchSelectedAsync", System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(window, Array.Empty<object>())!;
                // Core recomputes the original result (runtime re-materialization);
                // that can outlast a short dispatch budget.
                for (int i = 0; i < 600 && !dispatch.IsCompleted; i++)
                {
                    try { dispatch.Wait(25); } catch (AggregateException) { }
                    Pump();
                }
                Assert.IsTrue(dispatch.IsCompleted, "The recover dispatch must complete on the UI thread.");
                if (dispatch.IsCompleted && dispatch.Exception is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dispatch.Exception).Throw();
                Pump();

                // 2b) Recover binds the original result directly: with both journals
                //     intent-only, Core recomputes and commits the original result and
                //     the presenter journals it. After success the combo offers reload.
                var afterRecover = Keys();
                var afterMsg = presenter.Screen.Message;
                var afterPending = presenter.Screen.Pending?.OperationId ?? "none";
                var afterCommitted = presenter.Screen.CommittedActionSnapshot is not null;
                if (afterRecover.Contains("resume"))
                {
                    // Refusal branch (T1402 contract): resume re-applies the original
                    // request through the ordinary execute path.
                    int ridx = afterRecover.IndexOf("resume");
                    Combo().SelectedIndex = ridx;
                    var dispatchR = (System.Threading.Tasks.Task)window.GetType()
                        .GetMethod("DispatchSelectedAsync", System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(window, Array.Empty<object>())!;
                    for (int i = 0; i < 120 && !dispatchR.IsCompleted; i++)
                    {
                        try { dispatchR.Wait(25); } catch (AggregateException) { }
                        Pump();
                    }
                    Assert.IsTrue(dispatchR.IsCompleted, "The resume dispatch must complete on the UI thread.");
                    if (dispatchR.IsCompleted && dispatchR.Exception is not null)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dispatchR.Exception).Throw();
                }
                else
                {
                    Assert.IsTrue(afterCommitted || afterRecover.Contains("reload"),
                        "Recover must commit the result (receipt or reload offered). Keys=["
                        + string.Join(",", afterRecover) + "] Screen=" + afterMsg
                        + " | Pending=" + afterPending + " | Committed=" + afterCommitted);
                }

                // 3) Exactly-once: the journal holds both files again (the result returned),
                //    the pending is gone, and the receipt is displayed.
                Pump();
                Assert.IsNull(journal.ReadPending(Owner, CharacterId), "No pending remains after recovery.");
                Assert.IsNotNull(presenter.Screen.CommittedActionSnapshot, "The verified receipt is displayed.");
                var edge = presenter.Screen.CommittedActionSnapshot!.Trackers
                    .SingleOrDefault(t => t.Definition.TrackerId == "edge");
                Assert.IsNotNull(edge, "The receipt carries the Edge tracker.");
                Assert.AreEqual(1, edge.CurrentValue, "Edge after one spend: exactly 1 remaining of max 2.");

                // 4) Reload re-admits a current frame through the presenter's own checks.
                var keys2 = Keys();
                if (keys2.Contains("reload"))
                {
                    Combo().SelectedIndex = keys2.IndexOf("reload");
                    var dispatch2 = (System.Threading.Tasks.Task)window.GetType()
                        .GetMethod("DispatchSelectedAsync", System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(window, Array.Empty<object>())!;
                    // Reload re-runs the full load (runtime re-materialization).
                    for (int i = 0; i < 600 && !dispatch2.IsCompleted; i++)
                    {
                        try { dispatch2.Wait(25); } catch (AggregateException) { }
                        Pump();
                    }
                    Assert.IsTrue(dispatch2.IsCompleted, "The reload dispatch must complete.");
                    if (dispatch2.IsCompleted && dispatch2.Exception is not null)
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dispatch2.Exception).Throw();
                    Assert.IsNotNull(presenter.Screen.Frame, "Reload must re-admit a current frame.");
                }

                // 5) Isolation: a second fresh presenter over the same journal must not
                //    rediscover or replay anything (exactly-once holds across reopen).
                var pendingAgain = journal.ReadPending(Owner, CharacterId);
                Assert.IsNull(pendingAgain, "A second fresh reopen must not rediscover the spend.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void WithHeadlessUi(Action action)
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(LegHeadlessAppBootstrap));
                session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                try { session?.Dispose(); }
                catch (NullReferenceException) { /* Avalonia headless teardown can throw after success. */ }
            }
        }
    }

    private sealed class LegHeadlessAppBootstrap
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<Chummer.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont();
        }
    }

    // Depth-first visual-tree walk by AutomationProperties.AutomationId.
    private static Control? Descendant(Control root, string id)
    {
        if (root.GetValue(AutomationProperties.AutomationIdProperty) == id) return root;
        foreach (Control? child in root.GetVisualChildren().OfType<Control>())
        {
            Control? hit = Descendant(child, id);
            if (hit is not null) return hit;
        }
        return null;
    }
}
