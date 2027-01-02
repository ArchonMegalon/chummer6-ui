using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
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

[TestClass]
public sealed class Sr5LocalPlayPresenterIsolationTests
{
    private const string SuccessorCode = "local-operation-not-applied";
    private const string IndirectNotApplied = "The original indirect cast was not applied. It made no changes. Choose Reload current local play to continue.";
    private const string LocalNotApplied = "The original local action was not applied. It made no changes. Choose Reload current local play to continue.";
    [TestMethod]
    public async Task Damaged_request_stays_private_and_never_admits_an_action()
    {
        foreach (bool missingText in new[] { false, true })
        {
            using var f = new Fixture();
            var pending = f.PrepareNote();
            var path = Directory.GetFiles(f.Directory, "*.intent.json", SearchOption.AllDirectories).Single();
            var damaged = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(missingText
                ? pending with { RequestJson = null! }
                : pending with { RequestSha256 = "synthetic-bad-checksum" });
            File.WriteAllBytes(path, damaged);
            f.Reopen();

            await f.Presenter.LoadAsync(default);
            var screen = f.Presenter.Screen;
            Assert.AreEqual(new Sr5LocalPlayLoadFailure(Sr5LocalPlayLoadStage.PendingRequests,
                Sr5LocalPlayLoadError.InvalidData), screen.LoadFailure);
            Assert.IsNull(screen.Frame);
            Assert.IsNull(screen.Pending);
            Assert.IsFalse(screen.MayResumeOriginal);
            Assert.IsFalse(screen.Message.Contains(pending.OwnerId, StringComparison.Ordinal));
            Assert.IsFalse(screen.Message.Contains(pending.OperationId, StringComparison.Ordinal));
            await f.Presenter.RecoverAsync(default);
            await f.Presenter.ResumeOriginalAsync(default);
            Assert.IsFalse(f.Presenter.IsBusy);
            Assert.AreEqual(0, f.Client.RecoveryCalls);
            Assert.AreEqual(0, f.Client.InspectionCalls);
            Assert.AreEqual(0, f.Client.ApplyCalls);
            CollectionAssert.AreEqual(damaged, File.ReadAllBytes(path));
            Assert.AreEqual(0, Directory.GetFiles(f.Directory, "*.result.json", SearchOption.AllDirectories).Length);
        }
    }

    [TestMethod]
    public async Task Failed_initial_owner_capture_releases_the_shared_gate_for_a_fresh_load()
    {
        using var f = new Fixture();
        using var gate = new SemaphoreSlim(1, 1);
        f.Client.Projection = f.Dashboard();
        bool fail = true;
        var presenter = new Sr5LocalPlayPresenter(f.Client, f.Journal,
            () => fail ? throw new IOException("private fixture") : f.Context,
            gate, () => Task.CompletedTask, _ => true);
        await presenter.LoadAsync(default);
        Assert.IsFalse(presenter.IsBusy);
        Assert.AreEqual(1, gate.CurrentCount);
        fail = false;
        await presenter.LoadAsync(default);
        Assert.IsNotNull(presenter.Screen.Frame);
        fail = true;
        await presenter.LoadAsync(default);
        Assert.IsNull(presenter.Screen.Frame);
        Assert.IsFalse(presenter.IsBusy);
        Assert.AreEqual(1, gate.CurrentCount);
        fail = false;
        Assert.IsNull(presenter.Screen.Frame);
        await presenter.LoadAsync(default);
        Assert.IsNotNull(presenter.Screen.Frame);
        f.AssertNoDispatch();
    }

    [TestMethod]
    public async Task Resume_rechecks_the_private_original_after_refresh_and_never_resends_a_settled_note()
    {
        foreach (bool settle in new[] { true, false })
        {
            using var f = new Fixture();
            using var gate = new SemaphoreSlim(1, 1);
            var pending = f.PrepareNote();
            var presenter = new Sr5LocalPlayPresenter(f.Client, f.Journal, () => f.Context, gate, () =>
            {
                if (settle) f.Journal.Complete(pending, new(pending.OperationId, f.NoteDigest,
                    f.Dashboard().Overlay, null, null, DateTimeOffset.UnixEpoch));
                return Task.CompletedTask;
            }, _ => true);
            f.Client.AllowApply = !settle;
            await presenter.RecoverAsync(default);
            Assert.IsTrue(presenter.Screen.MayResumeOriginal);
            await presenter.ResumeOriginalAsync(default);
            Assert.IsFalse(presenter.Screen.MayResumeOriginal);
            await presenter.ResumeOriginalAsync(default);
            Assert.AreEqual(settle ? 0 : 1, f.Client.ApplyCalls);
            Assert.AreEqual(settle ? 1 : 2, f.Client.RecoveryCalls);
            var retained = f.Journal.ReadPending(pending.OwnerId, pending.CharacterId);
            if (settle)
            {
                Assert.IsNull(retained);
                Assert.IsNull(presenter.Screen.Pending);
                Assert.AreEqual(1, Directory.GetFiles(f.Directory, "*.result.json", SearchOption.AllDirectories).Length);
            }
            else
            {
                Assert.AreEqual(pending, retained);
                Assert.AreEqual(pending.OperationId, f.Client.AppliedRequest?.OperationId);
            }
        }
    }

    [TestMethod]
    public async Task Empty_recovery_discards_the_entire_previous_view_and_review()
    {
        foreach (var change in ViewChanges())
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            var review = await f.ReviewAsync(frame);
            f.Context = change(f.Context);
            await f.Presenter.RecoverAsync(default);
            AssertEmpty(f.Presenter.Screen);
            await f.Presenter.ConfirmCastingAsync(frame, review, true, default);
            AssertEmpty(f.Presenter.Screen);
            f.AssertNoDispatch();
        }
    }

    [TestMethod]
    public async Task Same_view_empty_recovery_retains_history_but_cannot_renew_revision_admission()
    {
        using var f = new Fixture();
        var frame = await f.LoadAsync();
        var review = await f.ReviewAsync(frame);
        await f.Presenter.RecoverAsync(default);
        Assert.AreSame(frame, f.Presenter.Screen.Frame);
        Assert.AreSame(review, f.Presenter.Screen.CastingReview);

        f.Context = f.Context with { Revision = 2 };
        await f.Presenter.RecoverAsync(default);
        Assert.AreSame(frame, f.Presenter.Screen.Frame, "Same-view historical display remains available.");
        Assert.IsNull(f.Presenter.Screen.CastingReview);
        Assert.IsFalse(f.Presenter.IsCurrent(frame));
        await f.Presenter.ConfirmCastingAsync(frame, review, true, default);
        await f.Presenter.ApplyAsync(frame, frame.Actions[0], true, default);
        f.AssertNoDispatch();
    }

    [TestMethod]
    public async Task Old_callbacks_cannot_relabel_the_previous_runner_screen()
    {
        using var f = new Fixture();
        var frame = await f.LoadAsync();
        var review = await f.ReviewAsync(frame);
        f.Context = OtherView(f.Context);
        // Do not read Screen first: the callback itself starts the new command.
        await f.Presenter.ConfirmCastingAsync(frame, review, true, default);
        AssertEmpty(f.Presenter.Screen);
        f.Presenter.CancelCastingReview(frame);
        await f.Presenter.ApplyAsync(frame, frame.Actions[0], true, default);
        AssertEmpty(f.Presenter.Screen);
        f.AssertNoDispatch();
    }

    [TestMethod]
    public async Task Pending_and_resume_permission_stay_with_the_original_owner_and_ids()
    {
        using var f = new Fixture();
        var original = f.Context;
        var pending = f.PrepareNote();
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(pending, f.Presenter.Screen.Pending);
        Assert.IsTrue(f.Presenter.Screen.MayResumeOriginal);

        f.Context = original with { Revision = 2 };
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(pending, f.Presenter.Screen.Pending);
        Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal);
        await f.Presenter.ResumeOriginalAsync(default);

        f.Context = original with { Owner = OtherOwner(original.Owner) };
        await f.Presenter.RecoverAsync(default);
        await f.Presenter.ResumeOriginalAsync(default);
        AssertEmpty(f.Presenter.Screen);
        Assert.AreEqual(pending, f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId));
        Assert.AreEqual(pending.RequestJson, f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId)!.RequestJson);
        Assert.AreEqual(0, f.Client.ApplyCalls);
        Assert.AreEqual(2, f.Client.RecoveryCalls);
    }

    [TestMethod]
    public async Task Completed_snapshot_and_message_do_not_survive_another_runners_empty_recovery()
    {
        using var f = new Fixture();
        var pending = f.PrepareNote();
        f.Client.RecoveryResult = SessionApiResult<SessionPlayOperationResult>.Implemented(
            new(pending.OperationId, f.NoteDigest, Dashboard(f.Context).Overlay, null, null, DateTimeOffset.UnixEpoch));
        await f.Presenter.RecoverAsync(default);
        Assert.IsNotNull(f.Presenter.Screen.CommittedActionSnapshot);
        string previousMessage = f.Presenter.Screen.Message;
        f.Context = f.Context with { CharacterId = "fictional-runner-b" };
        await f.Presenter.RecoverAsync(default);
        AssertEmpty(f.Presenter.Screen);
        Assert.AreNotEqual(previousMessage, f.Presenter.Screen.Message);
        Assert.AreEqual(0, f.Client.ApplyCalls);
    }

    [TestMethod]
    public async Task Frame_and_pending_provenance_are_checked_independently_of_the_screen_stamp()
    {
        foreach (bool pendingOnly in new[] { false, true })
        {
            using var f = new Fixture();
            if (pendingOnly) { f.PrepareNote(); await f.Presenter.RecoverAsync(default); }
            else await f.LoadAsync();
            f.Context = OtherView(f.Context);
            // Reproduce the old relabeling separately from RunAsync: an admission
            // stamp alone cannot prove the identity of content already retained.
            typeof(Sr5LocalPlayPresenter).GetField("_screenContext", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(f.Presenter, f.Context);
            AssertEmpty(f.Presenter.Screen);
            Assert.AreEqual(0, f.Client.ApplyCalls);
        }
    }

    [TestMethod]
    public async Task Preview_rejects_a_review_from_another_owner_or_runner_despite_current_frame()
    {
        foreach (bool changeOwner in new[] { false, true })
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            f.Client.Preview = request =>
            {
                var foreign = changeOwner
                    ? request with { Events = [request.Events[0] with { ActorId = "fictional-owner-b" }] }
                    : request with { BaseCharacterVersion = request.BaseCharacterVersion with { CharacterId = "fictional-runner-b" } };
                return Task.FromResult(SessionApiResult<SessionPlayCastingReview>.Implemented(Review(foreign)));
            };
            await f.PreviewAsync(frame);
            Assert.AreSame(frame, f.Presenter.Screen.Frame);
            Assert.IsNull(f.Presenter.Screen.CastingReview);
            f.AssertNoDispatch();
        }
    }

    [TestMethod]
    public async Task Cancelled_or_late_preview_cannot_publish_a_review()
    {
        foreach (var (switchView, cancelPreview) in new[] { (false, true), (true, false), (true, true) })
        {
            using var f = new Fixture();
            using var cancel = new CancellationTokenSource();
            var frame = await f.LoadAsync();
            var release = new TaskCompletionSource<SessionApiResult<SessionPlayCastingReview>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Client.Preview = _ => release.Task; // Simulates a transport that ignores cancellation.
            var preview = f.PreviewAsync(frame, cancel.Token);
            await f.Client.PreviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (switchView) f.Context = OtherView(f.Context);
            if (cancelPreview) cancel.Cancel();
            release.SetResult(SessionApiResult<SessionPlayCastingReview>.Implemented(Review(f.Client.LastPreview!)));
            await preview.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsNull(f.Presenter.Screen.CastingReview);
            if (switchView) AssertEmpty(f.Presenter.Screen);
            else Assert.AreSame(frame, f.Presenter.Screen.Frame);
            f.AssertNoDispatch();
        }
    }

    [TestMethod]
    public async Task Late_cancelled_recovery_completes_only_the_original_without_exposing_its_result()
    {
        using var f = new Fixture();
        using var cancel = new CancellationTokenSource();
        var original = f.Context;
        var frame = await f.LoadAsync();
        var review = await f.ReviewAsync(frame);
        var pending = f.Prepare(review);
        var release = new TaskCompletionSource<SessionApiResult<SessionPlayOperationLookup>>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Client.Inspection = _ => release.Task;
        var recovery = f.Presenter.RecoverAsync(cancel.Token);
        await f.Client.InspectionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Context = OtherView(f.Context);
        cancel.Cancel();
        release.SetResult(Completed(frame, review));
        await recovery.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Presenter.RecoverAsync(default); // B has no pending request.
        AssertEmpty(f.Presenter.Screen);
        Assert.IsNull(f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId));
        Assert.AreEqual(original.Owner, f.Client.InspectedOwner);
        Assert.AreEqual(pending.RequestJson, System.Text.Json.JsonSerializer.Serialize(f.Client.InspectedRequest));
        Assert.AreEqual(0, f.Client.ApplyCalls);
    }

    [TestMethod]
    public async Task Same_view_recovery_keeps_original_cast_history_after_save_without_new_actions_or_replay()
    {
        using var f = new Fixture();
        var frame = await f.LoadAsync();
        var review = await f.ReviewAsync(frame);
        var pending = f.Prepare(review);
        f.Context = f.Context with { Revision = 2, RuntimeFingerprint = "changed-runtime", CleanSaved = false };
        f.Client.Inspection = _ => Task.FromResult(Completed(frame, review));
        await f.Presenter.RecoverAsync(default);
        await f.Presenter.RecoverAsync(default); // Empty same-view recovery must preserve this history.
        Assert.AreEqual(review.Outcome, f.Presenter.Screen.HistoricalCastingResult);
        Assert.AreEqual(pending.Request().Events[0].EventId, f.Presenter.Screen.HistoricalCastingResult!.EventId);
        Assert.IsNull(f.Presenter.Screen.Frame);
        Assert.IsNull(f.Presenter.Screen.Pending);
        Assert.IsNull(f.Presenter.Screen.CastingReview);
        Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal);
        await f.Presenter.ConfirmCastingAsync(frame, review, true, default);
        Assert.AreEqual(0, f.Client.ApplyCalls);
        Assert.AreEqual(1, f.Client.InspectionCalls);
        Assert.AreEqual(pending.RequestJson, System.Text.Json.JsonSerializer.Serialize(f.Client.InspectedRequest));
        f.Context = OtherView(f.Context);
        await f.Presenter.RecoverAsync(default);
        AssertEmpty(f.Presenter.Screen);
    }

    [TestMethod]
    public async Task Current_confirmation_sends_the_reviewed_original_once_and_recovery_never_replays_it()
    {
        using var f = new Fixture();
        var frame = await f.LoadAsync();
        Assert.IsTrue(f.Presenter.IsCurrent(frame));
        var review = await f.ReviewAsync(frame);
        f.Client.AllowApply = true;
        await f.Presenter.ConfirmCastingAsync(frame, review, true, default);
        await f.Presenter.RecoverAsync(default);
        Assert.AreEqual(1, f.Client.ApplyCalls);
        Assert.AreEqual(review.Request.OperationId, f.Client.AppliedRequest!.OperationId);
        Assert.AreEqual(review.Request.Events[0].EventId, f.Client.AppliedRequest.Events[0].EventId);
        var pending = f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId);
        Assert.IsNotNull(pending);
        Assert.AreEqual(review.PayloadDigest, pending.PayloadDigest);
        Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(review.Request), pending.RequestJson);
        Assert.AreEqual(pending.RequestJson, System.Text.Json.JsonSerializer.Serialize(f.Client.AppliedRequest));
    }

    [TestMethod]
    public async Task Cancelled_admission_or_failed_journal_read_cannot_retain_another_view()
    {
        foreach (bool cancelBeforeAdmission in new[] { false, true })
        {
            using var f = new Fixture();
            await f.LoadAsync();
            f.Context = OtherView(f.Context);
            using var cancel = new CancellationTokenSource();
            if (cancelBeforeAdmission) cancel.Cancel();
            else
            {
                File.Delete(Path.Combine(f.Directory, "store.lock"));
                System.IO.Directory.CreateDirectory(Path.Combine(f.Directory, "store.lock"));
            }
            try { await f.Presenter.RecoverAsync(cancel.Token); }
            catch (OperationCanceledException) when (cancelBeforeAdmission) { }
            AssertEmpty(f.Presenter.Screen);
            f.AssertNoDispatch();
        }
    }

    [TestMethod]
    public async Task Unconfirmed_Play_save_explains_the_original_check_without_exposing_or_retrying_the_operation()
    {
        const string code = "condition-transfer-requires-original-recovery";
        const string operation = "private-operation-id";
        using var f = new Fixture();
        f.Client.ProjectionFailure = SessionPlayFailures.Unavailable(code) with { OperationId = operation };
        await f.Presenter.LoadAsync(default);
        var screen = f.Presenter.Screen;
        Assert.AreEqual(code, screen.ProjectionFailure?.Code);
        Assert.AreEqual("sr5-local-play-projection-failure-unavailable-" + code, screen.ProjectionFailure?.AutomationId);
        StringAssert.Contains(screen.Message, "Check the original save result");
        StringAssert.Contains(screen.Message, "Do not save those changes again");
        Assert.IsFalse(screen.Message.Contains(operation, StringComparison.Ordinal));
        Assert.IsNull(screen.Frame);
        Assert.IsNull(screen.Pending);
        f.AssertNoDispatch();

        foreach (var other in new[] { SessionPlayFailures.Invalid(code), SessionPlayFailures.Unavailable(code + operation) })
        {
            var detail = Sr5LocalPlayProjectionFailure.From(other);
            Assert.AreEqual("unrecognized", detail.Code);
            Assert.IsFalse(detail.Message.Contains(operation, StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task Empty_recovery_does_not_relabel_a_refused_projection_after_a_save()
    {
        using var f = new Fixture();
        f.Client.ProjectionFailure = SessionPlayFailures.Invalid("session-initial-condition-counters-missing");
        await f.Presenter.LoadAsync(default);
        Assert.IsNotNull(f.Presenter.Screen.ProjectionFailure);
        f.Context = f.Context with { Revision = 2 };
        await f.Presenter.RecoverAsync(default);
        Assert.IsNull(f.Presenter.Screen.ProjectionFailure);
        Assert.IsNull(f.Presenter.Screen.Frame);
        f.AssertNoDispatch();
    }

    private static void AssertEmpty(Sr5LocalPlayScreen screen)
    {
        Assert.IsNull(screen.Frame);
        Assert.IsNull(screen.Pending);
        Assert.IsNull(screen.InitiativeReview);
        Assert.IsNull(screen.SustainingReview);
        Assert.IsNull(screen.CastingReview);
        Assert.IsNull(screen.ThreadingReview);
        Assert.IsNull(screen.ElementalReview);
        Assert.IsNull(screen.AmmunitionReview5706);
        Assert.IsNull(screen.AmmunitionUpgradeReview11209);
        Assert.IsNull(screen.HistoricalCastingResult);
        Assert.IsNull(screen.HistoricalThreadingResult);
        Assert.IsNull(screen.HistoricalElementalResult);
        Assert.IsNull(screen.CommittedActionSnapshot);
        Assert.IsNull(screen.ProjectionFailure);
        Assert.IsFalse(screen.MayResumeOriginal);
    }

    private static OwnerContextStamp OtherOwner(OwnerContextStamp owner)
        => owner with { Owner = new OwnerScope("fictional-owner-b"), TransitionRevision = owner.TransitionRevision + 1 };
    private static Sr5LocalPlayContext OtherView(Sr5LocalPlayContext context)
        => context with { Owner = OtherOwner(context.Owner), CharacterId = "fictional-runner-b", SelectionGeneration = 2 };
    private static IEnumerable<Func<Sr5LocalPlayContext, Sr5LocalPlayContext>> ViewChanges()
    {
        yield return OtherView;
        yield return c => c with { Owner = OtherOwner(c.Owner) };
        yield return c => c with { CharacterId = "fictional-runner-b" };
        yield return c => c with { Owner = c.Owner with { TransitionRevision = 2 } };
        yield return c => c with { SelectionGeneration = 2 };
        yield return c => c with { Appearance = 2 };
    }

    internal static SessionDashboardProjection Dashboard(Sr5LocalPlayContext context)
    {
        var version = new CharacterVersionReference(context.CharacterId, context.Revision.ToString(), "sr5", context.RuntimeFingerprint);
        var tracker = new TrackerSnapshot(new TrackerDefinition("physical", TrackerCategories.Condition, "Physical", 0, 0, 10, []), 0);
        var option = new SessionPlayCastingOption(new("fictional-spell", Guid.Empty, Guid.Empty, "Fictional spell", "fixture", "1",
            "fictional-source", "Willpower", "Stun", "F", 0, 6, 10, 10), 10);
        var overlay = new SessionOverlaySnapshot("fictional-overlay", version, [tracker], [], [], [], new("local", 0, null))
        {
            Play = new("", "", new([], [], null, null, null, null, null, null, null), null, [], [],
                [new("initiative-authority-unavailable", "initiative", "Unavailable in this focused fixture")])
                { Casting = new("fixture-authority", [option], [], []) }
        };
        var bundle = new SessionRuntimeBundle("local", version, "fixture", DateTimeOffset.UnixEpoch, "", [], [],
            new Dictionary<string, string>()) { ProjectionOnly = true };
        return new("fictional-overlay", version, context.RuntimeFingerprint, overlay, bundle, [], [], [], [], []);
    }

    private static SessionPlayCastingReview Review(SessionPatchRequest request)
        => new(request, "fictional-reviewed-digest", null!, new(request.Events[0].EventId, Guid.Empty, "Fictional private cast",
            3, 10, 3, 3, 4, 1, 2, "Stun", 3, 10, 2, "Stun", 1, 0, 1, "fictional-original"));

    private static SessionApiResult<SessionPlayOperationLookup> Completed(Sr5LocalPlayFrame frame, SessionPlayCastingReview review)
    {
        var snapshot = frame.Snapshot with
        {
            Play = frame.Snapshot.Play! with
            {
                History = review.Request.Events,
                Casting = frame.Snapshot.Play.Casting! with { History = [review.Outcome!] }
            }
        };
        return SessionApiResult<SessionPlayOperationLookup>.Implemented(new(SessionPlayLookupStatus.Completed,
            review.Request.OperationId!, review.PayloadDigest,
            new(review.Request.OperationId!, review.PayloadDigest, snapshot, null, null, DateTimeOffset.UnixEpoch)));
    }

    [TestMethod]
    public async Task Verified_no_effect_receipts_explain_the_action_and_offer_existing_reload()
    {
        foreach (var (eventType, code, expected) in NoEffectCases())
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            var review = await f.ReviewAsync(frame);
            var request = review.Request with { Events = [review.Request.Events[0] with { EventType = eventType }] };
            var pending = f.Journal.Prepare(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId, request, review.PayloadDigest);
            f.Client.Inspection = _ => Task.FromResult(TerminalFailure(pending, code));
            await f.Presenter.RecoverAsync(default);
            Assert.AreEqual(expected, f.Presenter.Screen.Message);
            Assert.IsNull(f.Presenter.Screen.Pending);
            Assert.IsNull(f.Presenter.Screen.Frame, "Reload must obtain current action authority.");
            Assert.IsNull(f.Presenter.Screen.CommittedActionSnapshot);
            Assert.IsNull(f.Presenter.Screen.HistoricalCastingResult);
            Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal);
            Assert.AreEqual(0, f.Client.ApplyCalls, "Recovery must only inspect the original.");
            Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
            Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.intent.json", SearchOption.AllDirectories).Length);
            Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.result.json", SearchOption.AllDirectories).Length);
            // The existing reload admits a fresh action; it does not replay the failed request.
            var reloaded = await f.LoadAsync();
            f.Client.AllowApply = true;
            await f.Presenter.AddTextAsync(reloaded, "a new action", false, default);
            Assert.AreEqual(1, f.Client.ApplyCalls);
            Assert.AreNotEqual(pending.OperationId, f.Client.AppliedRequest!.OperationId);
            Assert.AreEqual(SessionEventTypes.NoteAppend, f.Client.AppliedRequest.Events.Single().EventType);
        }
    }

    [TestMethod]
    public async Task Indirect_single_and_area_no_effect_feedback_survives_apply_and_fresh_reopen_without_replay()
    {
        foreach (var kind in new[] { "indirect-single", "indirect-area" })
        foreach (bool reopen in new[] { false, true })
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync(kind);
            var review = await f.ReviewAsync(frame);
            Assert.AreEqual(SessionPlayEventTypes.IndirectSpellCast, review.Request.Events.Single().EventType);
            f.Client.Inspection = _ => Task.FromResult(TerminalFailure(
                f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId)!, SuccessorCode));
            if (reopen)
            {
                f.Prepare(review);
                f.Reopen();
                await f.LoadAsync(kind);
                await f.Presenter.RecoverAsync(default);
            }
            else
            {
                f.Client.AllowApply = true;
                await f.Presenter.ConfirmCastingAsync(frame, review, true, default);
            }
            AssertNoEffect(f.Presenter.Screen, IndirectNotApplied);
            Assert.AreEqual(reopen ? 0 : 1, f.Client.ApplyCalls);
            Assert.AreEqual(1, f.Client.InspectionCalls);
            Assert.AreEqual(0, f.Client.RecoveryCalls);
            Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
            // Reopening again must not redispatch the terminal original.
            f.Reopen();
            await f.LoadAsync(kind);
            Assert.IsNull(f.Presenter.Screen.Pending);
            Assert.AreEqual(reopen ? 0 : 1, f.Client.ApplyCalls);
            Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal);
        }
    }

    [TestMethod]
    public async Task Ordinary_offered_actions_use_the_same_verified_no_effect_feedback_after_apply_or_reopen()
    {
        foreach (bool tracker in new[] { false, true })
        foreach (bool reopen in new[] { false, true })
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            Sr5LocalPlayPending? original = null;
            f.Client.Recovery = _ =>
            {
                original = f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId)!;
                return Task.FromResult(SessionApiResult<SessionPlayOperationResult>.Implemented(
                    TerminalFailure(original, SuccessorCode).Payload!.Result!));
            };
            if (reopen)
            {
                f.PrepareNote(tracker ? SessionEventTypes.TrackerIncrement : SessionEventTypes.NoteAppend);
                f.Reopen();
                await f.LoadAsync();
                await f.Presenter.RecoverAsync(default);
            }
            else
            {
                f.Client.AllowApply = true;
                if (tracker)
                    await f.Presenter.ApplyAsync(frame, frame.Actions.Single(a => a.Id == "physical-add"), true, default);
                else await f.Presenter.AddTextAsync(frame, "Fictional note", false, default);
            }
            AssertNoEffect(f.Presenter.Screen, LocalNotApplied);
            Assert.IsNotNull(original);
            Assert.AreEqual(reopen ? 0 : 1, f.Client.ApplyCalls);
            Assert.AreEqual(0, f.Client.InspectionCalls);
            Assert.AreEqual(1, f.Client.RecoveryCalls);
            Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
            Assert.AreEqual(1, System.IO.Directory.GetFiles(f.Directory, "*.result.json", SearchOption.AllDirectories).Length);
            f.Reopen();
            var reloaded = await f.LoadAsync();
            await f.Presenter.ResumeOriginalAsync(default);
            Assert.IsTrue(f.Presenter.IsCurrent(reloaded));
            Assert.AreEqual(reopen ? 0 : 1, f.Client.ApplyCalls);
        }
    }

    private static void AssertNoEffect(Sr5LocalPlayScreen screen, string message)
    {
        Assert.AreEqual(message, screen.Message);
        Assert.IsNull(screen.Pending);
        Assert.IsNull(screen.Frame);
        Assert.IsNull(screen.CommittedActionSnapshot);
        Assert.IsNull(screen.HistoricalCastingResult);
        Assert.IsFalse(screen.MayResumeOriginal);
    }

    [TestMethod]
    public async Task No_effect_codes_on_uncertain_or_unverified_lookups_keep_original_custody()
    {
        foreach (var code in new[] { "casting-operation-not-applied", SuccessorCode })
        foreach (var state in new[] { "outer-failure", "prepared", "unknown-status", "wrong-digest", "wrong-operation", "wrong-result-digest", "wrong-result-operation", "wrong-failure-operation", "unknown-failure" })
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            var pending = f.Prepare(await f.ReviewAsync(frame));
            var lookup = TerminalFailure(pending, code).Payload!;
            f.Client.Inspection = _ => Task.FromResult(state switch
            {
                "outer-failure" => SessionApiResult<SessionPlayOperationLookup>.Failed(SessionPlayFailures.Unavailable(code)),
                "prepared" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { Status = SessionPlayLookupStatus.PreparedOnly, Result = null }),
                "unknown-status" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { Status = (SessionPlayLookupStatus)999 }),
                "wrong-digest" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { PayloadDigest = "another-digest" }),
                "wrong-operation" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { OperationId = Guid.NewGuid().ToString("N") }),
                "wrong-result-digest" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { Result = lookup.Result! with { PayloadDigest = "another-digest" } }),
                "wrong-result-operation" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { Result = lookup.Result! with { OperationId = Guid.NewGuid().ToString("N") } }),
                "wrong-failure-operation" => SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { Result = lookup.Result! with { Failure = lookup.Result.Failure! with { OperationId = Guid.NewGuid().ToString("N") } } }),
                _ => SessionApiResult<SessionPlayOperationLookup>.Failed(SessionPlayFailures.Unavailable("unknown-result"))
            });
            await f.Presenter.RecoverAsync(default);
            Assert.AreEqual(pending.RequestJson, f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId)!.RequestJson, state);
            Assert.AreEqual(pending, f.Presenter.Screen.Pending, state);
            Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal, state);
            Assert.IsFalse(f.Presenter.Screen.Message.Contains("No damage or drain was applied", StringComparison.Ordinal), state);
            Assert.IsFalse(f.Presenter.Screen.Message.Contains("condition tracks were not changed", StringComparison.Ordinal), state);
            Assert.IsFalse(f.Presenter.Screen.Message.Contains("It made no changes", StringComparison.Ordinal), state);
            Assert.AreEqual(0, f.Client.ApplyCalls);
            Assert.AreEqual(0, System.IO.Directory.GetFiles(f.Directory, "*.result.json", SearchOption.AllDirectories).Length);
        }
    }

    [TestMethod]
    public async Task Terminal_codes_for_different_actions_or_without_failure_attribution_stay_generic()
    {
        foreach (var (eventType, code, attributed) in new[] {
            (SessionPlayEventTypes.IndirectSpellCast, "casting-operation-not-applied", true),
            (SessionPlayEventTypes.SpellCast, "condition-operation-not-applied", true),
            (SessionPlayConditionCommand5412.EventType, "casting-operation-not-applied", true),
            (SessionPlayEventTypes.SpellCast, "casting-operation-not-applied", false),
            (SessionPlayEventTypes.SpellCast, "future-result", true) })
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            var review = await f.ReviewAsync(frame);
            var pending = f.Journal.Prepare(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId,
                review.Request with { Events = [review.Request.Events[0] with { EventType = eventType }] }, review.PayloadDigest);
            f.Client.Inspection = _ => Task.FromResult(TerminalFailure(pending, code, attributed));
            await f.Presenter.RecoverAsync(default);
            Assert.IsTrue(f.Presenter.Screen.Message.StartsWith("Current local play authority is unavailable.", StringComparison.Ordinal));
            Assert.AreEqual(0, f.Client.ApplyCalls);
        }
    }

    [TestMethod]
    public async Task Successor_code_requires_an_attributed_rejected_receipt_and_matching_digest_in_both_paths()
    {
        foreach (bool ordinary in new[] { false, true })
        foreach (var state in new[] { "unattributed", "wrong-kind", "snapshot", "wrong-digest", "wrong-failure-operation", "wrong-result-operation", "outer-failure", "unrelated-code" })
        {
            using var f = new Fixture();
            var frame = await f.LoadAsync();
            var pending = ordinary ? f.PrepareNote() : f.Prepare(await f.ReviewAsync(frame));
            var lookup = TerminalFailure(pending, SuccessorCode).Payload!;
            var result = lookup.Result!;
            result = state switch
            {
                "unattributed" => result with { Failure = result.Failure! with { OperationId = null } },
                "wrong-kind" => result with { Failure = result.Failure! with { Kind = "validation" } },
                "snapshot" => result with { Snapshot = frame.Snapshot },
                "wrong-digest" => result with { PayloadDigest = "another-digest" },
                "wrong-failure-operation" => result with { Failure = result.Failure! with { OperationId = Guid.NewGuid().ToString("N") } },
                "wrong-result-operation" => result with { OperationId = Guid.NewGuid().ToString("N") },
                "unrelated-code" => result with { Failure = result.Failure! with { Code = "future-result" } },
                _ => result
            };
            f.Client.Inspection = _ => Task.FromResult(state == "outer-failure"
                ? SessionApiResult<SessionPlayOperationLookup>.Failed(result.Failure!)
                : SessionApiResult<SessionPlayOperationLookup>.Implemented(lookup with { Result = result }));
            f.Client.RecoveryResult = state == "outer-failure"
                ? SessionApiResult<SessionPlayOperationResult>.Failed(result.Failure!)
                : SessionApiResult<SessionPlayOperationResult>.Implemented(result);
            await f.Presenter.RecoverAsync(default);
            Assert.IsFalse(f.Presenter.Screen.Message.Contains("It made no changes", StringComparison.Ordinal), state);
            Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal, state);
            Assert.AreEqual(0, f.Client.ApplyCalls);
        }
    }

    [TestMethod]
    public async Task Late_no_effect_receipt_never_becomes_feedback_for_another_owner()
    {
        foreach (var code in new[] { "casting-operation-not-applied", SuccessorCode })
        foreach (bool ordinary in new[] { false, true })
        foreach (var change in ViewChanges())
        {
            using var f = new Fixture();
            var original = f.Context;
            var frame = await f.LoadAsync();
            var pending = ordinary ? f.PrepareNote() : f.Prepare(await f.ReviewAsync(frame));
            var release = new TaskCompletionSource<SessionApiResult<SessionPlayOperationLookup>>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Client.Inspection = _ => release.Task;
            f.Client.Recovery = async _ => SessionApiResult<SessionPlayOperationResult>.Implemented((await release.Task).Payload!.Result!);
            var recovery = f.Presenter.RecoverAsync(default);
            await (ordinary ? f.Client.RecoveryStarted : f.Client.InspectionStarted).Task.WaitAsync(TimeSpan.FromSeconds(5));
            f.Context = change(f.Context);
            release.SetResult(TerminalFailure(pending, code));
            await recovery.WaitAsync(TimeSpan.FromSeconds(5));
            AssertEmpty(f.Presenter.Screen);
            Assert.IsNull(f.Journal.ReadPending(original.Owner.Owner.NormalizedValue, original.CharacterId));
            Assert.IsNull(f.Journal.ReadPending(f.Context.Owner.Owner.NormalizedValue, f.Context.CharacterId));
            Assert.AreEqual(0, f.Client.ApplyCalls);
        }
    }

    private static IEnumerable<(string EventType, string Code, string Message)> NoEffectCases()
    {
        yield return (SessionPlayEventTypes.SpellCast, "casting-operation-not-applied",
            "The original direct cast was not applied. No damage or drain was applied. Choose Reload current local play to continue.");
        const string condition = "The original condition change was not applied. Your condition tracks were not changed. Choose Reload current local play to continue.";
        yield return (SessionPlayConditionCommand5412.EventType, "condition-operation-not-applied", condition);
        yield return (SessionPlayAiDamageCommand.EventType, "condition-operation-not-applied", condition);
        yield return (SessionPlayEventTypes.IndirectSpellCast, SuccessorCode, IndirectNotApplied);
        yield return (SessionPlayEventTypes.SpellCast, SuccessorCode, LocalNotApplied);
        yield return (SessionPlayEventTypes.SustainingEnd, SuccessorCode, LocalNotApplied);
        yield return (SessionPlayEventTypes.ElementalFollowup, SuccessorCode, LocalNotApplied);
        yield return (SessionPlayEventTypes.WeaponReload, SuccessorCode, LocalNotApplied);
    }

    private static SessionApiResult<SessionPlayOperationLookup> TerminalFailure(Sr5LocalPlayPending pending, string code, bool attributed = true)
    {
        var failure = SessionPlayFailures.Unavailable(code) with { OperationId = attributed ? pending.OperationId : null };
        var request = pending.Request();
        var digest = pending.PayloadDigest ?? Chummer.Application.Session.SessionPlayEncoding.OperationDigest(
            "apply", request.OverlayId, request.BaseCharacterVersion, request.Events, null);
        var result = new SessionPlayOperationResult(pending.OperationId, digest, null, null, failure, DateTimeOffset.UnixEpoch);
        return SessionApiResult<SessionPlayOperationLookup>.Implemented(new(SessionPlayLookupStatus.Completed, pending.OperationId, digest, result));
    }

    internal sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "sr5-presenter-isolation-" + Guid.NewGuid().ToString("N"));
        public Sr5LocalPlayContext Context { get; set; } = new(new(new OwnerScope("fictional-owner-a"), "fixture-authority", 1),
            "fictional-runner-a", 1, "fixture-runtime", 1, 1, true);
        public Client Client { get; } = new();
        public Sr5LocalPlayJournal Journal { get; }
        public Sr5LocalPlayPresenter Presenter { get; private set; }
        private readonly SemaphoreSlim mutations = new(1, 1);
        public Fixture()
        {
            if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(Directory);
            else System.IO.Directory.CreateDirectory(Directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Journal = new(Directory);
            Presenter = new(Client, Journal, () => Context, mutations, () => Task.CompletedTask, _ => true);
        }
        public void Reopen() => Presenter = new(Client, Journal, () => Context, mutations, () => Task.CompletedTask, _ => true);
        private Sr5LocalPlayPending? savedNote;
        public Sr5LocalPlayPending SavedNote
        {
            get
            {
                if (savedNote is null)
                    savedNote = Journal.ReadPending(Context.Owner.Owner.NormalizedValue, Context.CharacterId)
                        ?? throw new InvalidOperationException("No saved note was prepared.");
                return savedNote;
            }
            private set => savedNote = value;
        }
        public string Digest => SavedNote.PayloadDigest ?? "";
        public SessionDashboardProjection Dashboard() => Sr5LocalPlayPresenterIsolationTests.Dashboard(Context);
        public async Task<Sr5LocalPlayFrame> LoadAsync(string? indirectKind = null,
            Func<SessionDashboardProjection, SessionDashboardProjection>? mutate = null)
        {
            Client.Projection = mutate is null ? Dashboard() : mutate(Dashboard());
            if (indirectKind is not null)
            {
                var overlay = Client.Projection.Overlay;
                var casting = overlay.Play!.Casting!;
                var option = casting.Choices.Single();
                Client.Projection = Client.Projection with { Overlay = overlay with { Play = overlay.Play with
                { Casting = casting with { Choices = [option with { Choice = option.Choice with { IndirectKind = indirectKind } }] } } } };
            }
            await Presenter.LoadAsync(default);
            if (Presenter.Screen.Pending is null) Assert.IsNotNull(Presenter.Screen.Frame);
            return Presenter.Screen.Frame;
        }
        public Task PreviewAsync(Sr5LocalPlayFrame frame, CancellationToken ct = default)
            => Presenter.PreviewCastingAsync(frame, frame.Snapshot.Play!.Casting!.Choices[0], 3, 4, 3, 1, 2, true, ct);
        public async Task<SessionPlayCastingReview> ReviewAsync(Sr5LocalPlayFrame frame)
        {
            await PreviewAsync(frame);
            Assert.IsNotNull(Presenter.Screen.CastingReview);
            return Presenter.Screen.CastingReview;
        }
        public Sr5LocalPlayPending Prepare(SessionPlayCastingReview review)
            => Journal.Prepare(Context.Owner.Owner.NormalizedValue, Context.CharacterId, review.Request, review.PayloadDigest);
        public Sr5LocalPlayPending PrepareNote(string eventType = SessionEventTypes.NoteAppend)
        {
            var snapshot = Dashboard().Overlay;
            var payload = new Dictionary<string, Chummer.Contracts.Rulesets.RulesetCapabilityValue>();
            if (eventType == SessionEventTypes.TrackerIncrement)
            {
                payload["trackerId"] = Sr5LocalPlayActions.Text("physical");
                payload["amount"] = Sr5LocalPlayActions.Integer(1);
            }
            else payload["text"] = Sr5LocalPlayActions.Text("Fictional private note");
            var request = new SessionPatchRequest(snapshot.OverlayId, snapshot.BaseCharacterVersion,
                [new("fictional-original-event", snapshot.OverlayId, snapshot.BaseCharacterVersion, "fixture-device",
                    Context.Owner.Owner.NormalizedValue, 1, eventType, payload, DateTimeOffset.UnixEpoch)])
                { OperationId = "1234567890abcdef1234567890abcdef" };
            SavedNote = Journal.Prepare(Context.Owner.Owner.NormalizedValue, Context.CharacterId, request);
            return SavedNote;
        }

        public string NoteDigest => SavedNote.PayloadDigest ?? Chummer.Application.Session.SessionPlayEncoding.OperationDigest(
            "apply", SavedNote.Request().OverlayId, SavedNote.Request().BaseCharacterVersion, SavedNote.Request().Events, null);

        public Chummer.Contracts.Session.SessionOverlaySnapshot SavedSnapshot() => Client.Projection.Overlay;
        public void AssertNoDispatch()
        {
            Assert.AreEqual(0, Client.ApplyCalls);
            Assert.AreEqual(0, System.IO.Directory.GetFiles(Directory, "*.intent.json", SearchOption.AllDirectories).Length);
        }
        public void Dispose() { mutations.Dispose(); System.IO.Directory.Delete(Directory, true); }
    }

    internal sealed class Client : ISessionClient
    {
        public bool SupportsDurableLocalPlay => true;
        public SessionDashboardProjection Projection { get; set; } = null!;
        public SessionPlayFailure? ProjectionFailure { get; set; }
        public int ApplyCalls { get; private set; }
        public bool AllowApply { get; set; }
        public SessionApiResult<SessionOverlaySnapshot> ApplyResult { get; set; }
            = SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Unavailable("fixture-lost-acknowledgement"));
        public SessionPatchRequest? AppliedRequest { get; private set; }
        public int RecoveryCalls { get; private set; }
        public int InspectionCalls { get; private set; }
        public SessionPatchRequest? LastPreview { get; private set; }
        public SessionPatchRequest? InspectedRequest { get; private set; }
        public OwnerContextStamp InspectedOwner { get; private set; }
        public TaskCompletionSource PreviewStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource InspectionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource RecoveryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<SessionPatchRequest, Task<SessionApiResult<SessionPlayCastingReview>>> Preview { get; set; }
            = r => Task.FromResult(SessionApiResult<SessionPlayCastingReview>.Implemented(Review(r)));
        public Func<SessionPatchRequest, Task<SessionApiResult<SessionPlayOperationLookup>>> Inspection { get; set; }
            = _ => Task.FromResult(SessionApiResult<SessionPlayOperationLookup>.Failed(SessionPlayFailures.Unavailable("fixture-unavailable")));
        public SessionApiResult<SessionPlayOperationResult> RecoveryResult { get; set; }
            = SessionApiResult<SessionPlayOperationResult>.Failed(SessionPlayFailures.Unavailable("operation-not-prepared"));
        public Func<string, Task<SessionApiResult<SessionPlayOperationResult>>>? Recovery { get; set; }
        public Task<SessionApiResult<SessionDashboardProjection>> GetLocalCharacterProjectionAsync(OwnerContextStamp owner, string id, CancellationToken ct)
            => Task.FromResult(ProjectionFailure is { } failure
                ? SessionApiResult<SessionDashboardProjection>.Failed(failure)
                : SessionApiResult<SessionDashboardProjection>.Implemented(Projection));
        public Task<SessionApiResult<SessionPlayCastingReview>> PreviewCharacterCastingAsync(OwnerContextStamp owner, string id, SessionPatchRequest request, CancellationToken ct)
        { LastPreview = request; PreviewStarted.TrySetResult(); return Preview(request); }
        public Task<SessionApiResult<SessionPlayOperationLookup>> InspectCharacterOperationAsync(OwnerContextStamp owner, string id, SessionPatchRequest request, CancellationToken ct)
        { InspectionCalls++; InspectedOwner = owner; InspectedRequest = request; InspectionStarted.TrySetResult(); return Inspection(request); }
        public Task<SessionApiResult<SessionPlayOperationResult>> RecoverCharacterOperationAsync(OwnerContextStamp owner, string id, string operationId, CancellationToken ct)
        { RecoveryCalls++; RecoveryStarted.TrySetResult(); return Recovery?.Invoke(operationId) ?? Task.FromResult(RecoveryResult); }
        public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyLocalCharacterPatchesAsync(OwnerContextStamp owner, string id, SessionPatchRequest request, Func<bool> admission, CancellationToken ct)
        {
            ApplyCalls++;
            Assert.IsTrue(AllowApply, "This isolation test must not dispatch an action.");
            Assert.IsTrue(admission());
            AppliedRequest = request;
            return Task.FromResult(ApplyResult);
        }
        private static T Unexpected<T>() => throw new AssertFailedException("Generic session routes must not be used by local Play.");
        public Task<SessionApiResult<SessionCharacterCatalog>> ListCharactersAsync(CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionCharacterCatalog>>>();
        public Task<SessionApiResult<SessionDashboardProjection>> GetCharacterProjectionAsync(string id, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionDashboardProjection>>>();
        public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyCharacterPatchesAsync(string id, SessionPatchRequest request, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionOverlaySnapshot>>>();
        public Task<SessionApiResult<SessionSyncReceipt>> SyncCharacterLedgerAsync(string id, SessionSyncBatch batch, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionSyncReceipt>>>();
        public Task<SessionApiResult<SessionProfileCatalog>> ListProfilesAsync(CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionProfileCatalog>>>();
        public Task<SessionApiResult<SessionRuntimeStatusProjection>> GetRuntimeStateAsync(string id, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionRuntimeStatusProjection>>>();
        public Task<SessionApiResult<SessionRuntimeBundleIssueReceipt>> GetRuntimeBundleAsync(string id, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionRuntimeBundleIssueReceipt>>>();
        public Task<SessionApiResult<SessionRuntimeBundleRefreshReceipt>> RefreshRuntimeBundleAsync(string id, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionRuntimeBundleRefreshReceipt>>>();
        public Task<SessionApiResult<SessionProfileSelectionReceipt>> SelectProfileAsync(string id, SessionProfileSelectionRequest request, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionProfileSelectionReceipt>>>();
        public Task<SessionApiResult<RulePackCatalog>> ListRulePacksAsync(CancellationToken ct) => Unexpected<Task<SessionApiResult<RulePackCatalog>>>();
        public Task<SessionApiResult<SessionOverlaySnapshot>> UpdatePinsAsync(SessionPinUpdateRequest request, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionOverlaySnapshot>>>();
    }
}
