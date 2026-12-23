using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

// The Dec-20 ask item 1 (comment 7884843832) requires the recovered receipt to be reachable after a
// lost reply and a fresh reopen: recovery runs once, the journal keeps exactly one entry, Resume
// appears only when the original is provably recoverable, and unresolved writes stay blocked.
[TestClass]
public sealed class Sr5LocalPlayRecoveryPickerTests
{
    [TestMethod]
    public async Task Reopen_after_lost_reply_completes_the_original_receipt_exactly_once()
    {
        using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
        await f.LoadAsync();
        var frame = f.Presenter.Screen.Frame!;
        f.Client.AllowApply = true;
        await f.Presenter.AddTextAsync(frame, "Fictional private note", false, default);
        // Lost reply: the apply throws nothing but returns unavailable; the same-view
        // recovery has already run once and kept the request pending.
        Assert.AreEqual(1, f.Client.ApplyCalls);
        Assert.AreEqual(1, f.Client.RecoveryCalls);
        Assert.IsNotNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
        Assert.IsNull(f.Presenter.Screen.Frame, "An unresolved request blocks writes immediately.");

        // Fresh process: only the journal and the saved revision survive.
        f.Reopen();
        await f.LoadAsync();
        Assert.IsNotNull(f.Presenter.Screen.Pending, "The saved request must survive the reopen.");
        Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal,
            "Nothing has proven the original recoverable in this session yet.");
        Assert.IsNull(f.Presenter.Screen.Frame, "Unresolved writes stay blocked until the receipt returns.");
        Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot);

        // The recovery lookup completes the original receipt exactly once.
        f.Client.Recovery = operationId =>
        {
            Assert.AreEqual(f.SavedNote.OperationId, operationId);
            var result = new SessionPlayOperationResult(operationId, f.NoteDigest, f.SavedSnapshot(), null,
                null, DateTimeOffset.UnixEpoch);
            return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(result));
        };
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(2, f.Client.RecoveryCalls, "Recovery runs once and never replays the original.");
        Assert.AreEqual(1, f.Client.ApplyCalls, "Recovery must not redispatch the original.");
        Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
        Assert.IsNull(f.Presenter.Screen.Pending);
        Assert.IsNotNull(f.Presenter.Screen.CommittedActionSnapshot, "The verified receipt is displayed.");
        Assert.IsNull(f.Presenter.Screen.Frame, "A fresh Load owns the next action.");

        // One journal entry: exactly one intent plus one result file.
        Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.intent.json", System.IO.SearchOption.AllDirectories).Length);
        Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.result.json", System.IO.SearchOption.AllDirectories).Length);

        // A second reopen must not rediscover or replay anything.
        f.Reopen();
        await f.LoadAsync();
        Assert.IsNull(f.Presenter.Screen.Pending);
        Assert.AreEqual(2, f.Client.RecoveryCalls);
        Assert.AreEqual(1, f.Client.ApplyCalls);
    }

    [TestMethod]
    public async Task Recovery_refusal_keeps_custody_and_only_resume_reauthorizes_the_original()
    {
        using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
        await f.LoadAsync();
        var frame = f.Presenter.Screen.Frame!;
        f.Client.AllowApply = true;
        await f.Presenter.AddTextAsync(frame, "Fictional private note", false, default);
        Assert.AreEqual(1, f.Client.ApplyCalls);

        // Fresh reopen; the lookup cannot resolve the original (Core never prepared it).
        f.Reopen();
        await f.LoadAsync();
        f.Client.Recovery = _ => Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Failed(
            SessionPlayFailures.Unavailable("operation-not-prepared")));
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(2, f.Client.RecoveryCalls);
        Assert.IsNotNull(f.Presenter.Screen.Pending,
            "A refused lookup must keep the saved request available for explicit resume.");
        Assert.IsTrue(f.Presenter.Screen.MayResumeOriginal,
            "operation-not-prepared proves the original was never applied, so resume is authorized.");
        Assert.IsNull(f.Presenter.Screen.Frame);
        Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot);

        // Resume dispatches the original identity exactly once against the current runner.
        f.Client.Recovery = null;
        await f.Presenter.ResumeOriginalAsync(default);
        Assert.AreEqual(2, f.Client.ApplyCalls, "The original request was sent exactly once.");
        Assert.AreEqual(f.SavedNote.OperationId, f.Client.AppliedRequest!.OperationId);
        Assert.AreEqual(SessionEventTypes.NoteAppend, f.Client.AppliedRequest.Events.Single().EventType);

        // The terminal refusal keeps custody: the pending stays; recovery is again the only path.
        Assert.IsNotNull(f.Presenter.Screen.Pending);
        Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal,
            "A refused re-apply withdraws the resume authorization.");
        f.Reopen();
        await f.LoadAsync();
        Assert.IsNotNull(f.Presenter.Screen.Pending, "The unresolved request must survive every reopen.");
    }

    [TestMethod]
    public async Task Edge_spend_lost_reply_recovers_the_original_receipt_with_one_edge_spent()
    {
        using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
        // The default fixture dashboard has no edge tracker; supply one at 2/3 so
        // the action projector offers the edge-spend action (spend lands at 1/3).
        await f.LoadAsync(null, p => p with { Overlay = WithEdgeTracker(p.Overlay) });
        var frame = f.Presenter.Screen.Frame!;
        var action = frame.Actions.Single(a => a.Id == "edge-spend");

        // Review, then confirm the spend; the apply reply is lost.
        var review = await f.Presenter.ReviewEarlyEdgeAsync(f.Context, default);
        f.Client.AllowApply = true;
        await f.Presenter.ApplyAsync(review!, action, confirmed: true, default);
        Assert.AreEqual(1, f.Client.ApplyCalls, "The confirmed Edge spend was dispatched once.");
        var spent = f.Client.AppliedRequest!.Events.Single();
        Assert.AreEqual(SessionEventTypes.ResourceSpend, spent.EventType);
        Assert.AreEqual("edge", spent.Payload["trackerId"].StringValue, "The spent resource is Edge.");
        Assert.AreEqual(1, spent.Payload["amount"].IntegerValue, "Exactly one Edge was spent.");

        // Lost reply: the same-view recovery ran once and kept the request pending.
        Assert.AreEqual(1, f.Client.RecoveryCalls);
        Assert.IsNotNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));

        // Fresh reopen keeps custody without resume authorization. The reopen
        // reload resets the fixture projection, so re-supply the edge tracker
        // before the recovery receipt below is read from the same projection.
        f.Reopen();
        await f.LoadAsync();
        f.Client.Projection = f.Dashboard() with { Overlay = WithEdgeTracker(f.Dashboard().Overlay) };
        Assert.IsNotNull(f.Presenter.Screen.Pending);
        Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal);
        Assert.IsNull(f.Presenter.Screen.Frame);

        // Recovery returns the post-spend receipt: exactly one Edge spent.
        f.Client.Recovery = operationId =>
        {
            var snapshot = f.SavedSnapshot() with
            {
                Trackers = f.SavedSnapshot().Trackers.Select(t => t.Definition.TrackerId == "edge"
                    ? t with { CurrentValue = 1 }
                    : t).ToArray()
            };
            var result = new SessionPlayOperationResult(operationId, f.NoteDigest, snapshot, null, null,
                DateTimeOffset.UnixEpoch);
            return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(result));
        };
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(2, f.Client.RecoveryCalls, "Recovery runs once and never replays the original.");
        Assert.AreEqual(1, f.Client.ApplyCalls, "Recovery must not redispatch the original.");
        Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
        Assert.IsNotNull(f.Presenter.Screen.CommittedActionSnapshot, "The verified receipt is displayed.");
        Assert.AreEqual(1, f.Presenter.Screen.CommittedActionSnapshot!.Trackers.Single(
                t => t.Definition.TrackerId == "edge").CurrentValue,
            "The recovered receipt records exactly one Edge spent.");
        // One journal entry: exactly one intent plus one result file.
        Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.intent.json", System.IO.SearchOption.AllDirectories).Length);
        Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.result.json", System.IO.SearchOption.AllDirectories).Length);
    }

    private static SessionOverlaySnapshot WithEdgeTracker(SessionOverlaySnapshot overlay)
    {
        var edge = new TrackerSnapshot(
            new TrackerDefinition("edge", TrackerCategories.Resource, "Edge", 0, 0, 3, []), 2);
        return overlay with
        {
            Trackers = [edge, .. overlay.Trackers]
        };
    }
}

// Window-level: after a verified recovery the compact picker must offer the
// reload action instead of a dead end, with a stable per-item UIA id, and the
// reload must re-admit a current frame through the presenter's own checks.
[TestClass]
public sealed class Sr5LocalPlayRecoveryPickerWindowTests
{
    private static void ShowAndWaitForActions(Window window)
    {
        // Opened reads the private journal on a background thread. Pump the
        // dispatcher until the window admits actions or the test times out.
        window.Show();
        var wait = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            if (Descendant(window, "sr5-play-run") is Button { IsEnabled: true })
                return;
            Thread.Sleep(10);
        } while (wait.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Fail("Local Play did not offer an action after loading the saved runner.");
    }

    private static void WithHeadlessUi(Action action)
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(RecoveryPickerHeadlessAppBootstrap));
                session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                try { session?.Dispose(); }
                catch (NullReferenceException) { /* Avalonia headless teardown can throw after success. */ }
            }
        }
    }

    private sealed class RecoveryPickerHeadlessAppBootstrap
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<Chummer.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Recovered_screen_offers_reload_and_re_admits_the_frame(bool refused)
    {
        WithHeadlessUi(() =>
        {
            using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
            f.Client.Projection = f.Dashboard();
            var window = new global::Chummer.Avalonia.DesktopSr5LocalPlayWindow(
                f.Presenter, "Fixture Runner", f.Context.Owner, "fixture-runtime");
            try
            {
                ShowAndWaitForActions(window);

                Control ById(string id) => Descendant(window, id)
                    ?? throw new AssertFailedException("Control with id " + id + " must exist.");
                ComboBox Combo() => (ComboBox)ById("sr5-play-action");
                Button Run() => (Button)ById("sr5-play-run");
                List<string> Keys() => ((System.Collections.IEnumerable?)Combo().ItemsSource)
                    ?.Cast<ComboBoxItem>().Select(i => i.Tag as string ?? "").ToList() ?? new List<string>();
                string? SelectedItemAutomationId() =>
                    Combo().SelectedItem is ComboBoxItem selected
                        ? selected.GetValue(AutomationProperties.AutomationIdProperty)
                        : null;
                void Pump()
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                // 1) A loaded clean runner offers Add note and Run is enabled;
                //    the combo keeps its stable id while items carry per-item ids.
                var initial = Keys();
                CollectionAssert.Contains(initial, "add-note",
                    "A loaded clean runner must offer Add note.");
                Assert.IsTrue(Combo().SelectedIndex >= 0, "The picker preselects the first action.");
                Assert.AreEqual("sr5-play-action",
                    Combo().GetValue(AutomationProperties.AutomationIdProperty),
                    "The combo itself keeps its stable sr5-play-action id.");
                Assert.AreEqual("sr5-play-action-item-Add note", SelectedItemAutomationId(),
                    "The selected action item carries its stable per-item UIA id.");
                Assert.AreEqual("Add", Run().Content,
                    "The run button mirrors the selected verb.");
                Assert.IsTrue(Run().IsEnabled, "Run is enabled while actions exist.");

                // 2) Lost reply: the apply leaves the request pending in the
                //    same view; recovery is offered, and the fixture's default
                //    recovery result (operation-not-prepared) proves the
                //    original was never applied, so Resume is authorized at
                //    once. Reload stays unavailable while a request is open.
                var frame = f.Presenter.Screen.Frame!;
                f.Client.AllowApply = true;
                f.Presenter.AddTextAsync(frame, "Fictional private note", false, default)
                    .GetAwaiter().GetResult();
                window.RefreshAdmission();
                Pump();
                var pending = Keys();
                CollectionAssert.Contains(pending, "recover",
                    "An unresolved lost-reply request must offer recovery.");
                CollectionAssert.Contains(pending, "resume",
                    "operation-not-prepared proves the original was never applied.");
                CollectionAssert.DoesNotContain(pending, "reload",
                    "No reload is offered while a request is unresolved.");
                CollectionAssert.DoesNotContain(pending, "add-note",
                    "Unresolved writes stay blocked.");

                // 3) Recovery completes the original receipt; the picker then
                //    offers the reload action instead of a dead end.
                f.Client.Recovery = operationId =>
                {
                    var failure = refused
                        ? SessionPlayFailures.Unavailable("local-operation-not-applied") with { OperationId = operationId }
                        : null;
                    var result = new SessionPlayOperationResult(operationId, f.NoteDigest,
                        refused ? null : f.SavedSnapshot(), null, failure, DateTimeOffset.UnixEpoch);
                    return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(result));
                };
                f.Presenter.RecoverAsync(default).GetAwaiter().GetResult();
                window.RefreshAdmission();
                Pump();
                Assert.IsTrue(f.Presenter.Screen.HasVerifiedReceipt);
                Assert.AreEqual(refused, f.Presenter.Screen.CommittedActionSnapshot is null);
                int sends = f.Client.ApplyCalls;
                var recovered = Keys();
                CollectionAssert.Contains(recovered, "reload",
                    "The post-recovery dead-end must offer the reload action.");
                CollectionAssert.DoesNotContain(recovered, "recover");
                CollectionAssert.DoesNotContain(recovered, "resume");
                Assert.AreEqual("sr5-play-action-item-Reload current local play", SelectedItemAutomationId(),
                    "The preselected reload item carries its stable per-item UIA id.");
                Assert.AreEqual("Reload", Run().Content, "The run button mirrors the reload verb.");
                Assert.IsTrue(Run().IsEnabled, "Run stays enabled for the reload action.");

                // 4) Running the reload action re-admits a current frame via the
                //    presenter's own capture, admission and runtime checks.
                int reloadIndex = recovered.IndexOf("reload");
                Assert.IsTrue(reloadIndex >= 0, "The reload item must be selectable.");
                Combo().SelectedIndex = reloadIndex;
                var dispatch = (System.Threading.Tasks.Task)window.GetType()
                    .GetMethod("DispatchSelectedAsync", System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(window, Array.Empty<object>())!;
                // The reload chain hops through thread-pool continuations and
                // finishes with a dispatcher-posted render; give each hop real
                // time and pump the posted continuations instead of spinning.
                for (int i = 0; i < 40 && !dispatch.IsCompleted; i++)
                {
                    try { dispatch.Wait(25); } catch (AggregateException) { }
                    Pump();
                }
                Assert.IsTrue(dispatch.IsCompleted, "The reload dispatch must complete on the UI thread.");
                if (dispatch.IsCompleted && dispatch.Exception is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(dispatch.Exception).Throw();
                Assert.IsNotNull(f.Presenter.Screen.Frame, "Reload must re-admit a current frame.");
                Assert.AreEqual("Stored on this device. Remote sync is unavailable.", f.Presenter.Screen.Message,
                    "A reloaded screen reports the same clean-load message as a fresh open.");
                Assert.AreEqual(sends, f.Client.ApplyCalls, "Reload must never reapply the completed request.");
                Assert.IsFalse(f.Presenter.Screen.HasVerifiedReceipt);
                var resumed = Keys();
                CollectionAssert.Contains(resumed, "add-note",
                    "After reload the runner can act again.");
                CollectionAssert.DoesNotContain(resumed, "reload",
                    "The reload entry disappears once a current frame exists.");
                Assert.AreEqual("sr5-play-action", Combo().GetValue(AutomationProperties.AutomationIdProperty),
                    "The combo id stays stable across the whole round trip.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void Switching_runners_clears_the_offered_actions_and_never_relabels_the_title()
    {
        WithHeadlessUi(() =>
        {
            using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
            f.Client.Projection = f.Dashboard();
            var window = new global::Chummer.Avalonia.DesktopSr5LocalPlayWindow(
                f.Presenter, "Fixture Runner", f.Context.Owner, "fixture-runtime");
            try
            {
                ShowAndWaitForActions(window);
                Control ById(string id) => Descendant(window, id)
                    ?? throw new AssertFailedException("Control with id " + id + " must exist.");
                ComboBox Combo() => (ComboBox)ById("sr5-play-action");
                List<string> Keys() => ((System.Collections.IEnumerable?)Combo().ItemsSource)
                    ?.Cast<ComboBoxItem>().Select(i => i.Tag as string ?? "").ToList() ?? new List<string>();
                Assert.IsTrue(Keys().Contains("add-note"),
                    "The fixture runner must admit the Add note action before the switch.");

                // Switch to a different runner context. The presenter's Screen
                // getter re-evaluates against the new context: the frame loses
                // currency, so no actionable entries may remain, and the window
                // title keeps the opening runner's name (in the real app
                // MainWindow closes the window on a switch; it must not relabel).
                f.Context = f.Context with { CharacterId = "fictional-runner-b", SelectionGeneration = 2 };
                window.RefreshAdmission();
                Dispatcher.UIThread.RunJobs();
                Assert.IsFalse(Keys().Contains("add-note"),
                    "A non-current runner offers no Add note action.");
                Assert.IsFalse(Keys().Contains("edge-review"),
                    "A non-current runner offers no Edge review action.");
                Assert.AreEqual("Local Play \u2014 Fixture Runner", window.Title,
                    "The window keeps the opening runner's title.");
                Assert.AreEqual("sr5-play-action", Combo().GetValue(AutomationProperties.AutomationIdProperty),
                    "The combo id stays stable even after a runner switch.");
            }
            finally
            {
                window.Close();
            }
        });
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
