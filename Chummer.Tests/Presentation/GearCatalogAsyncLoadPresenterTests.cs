using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation
{
    /// <summary>
    /// Gen39 item 2 presenter-level contract: career-path gear_add opens publish the
    /// pending empty picker FIRST (never legacy rows first), load catalog rows
    /// off-thread through the governed Core input, and reject results that raced
    /// a workspace switch or a content-bumping change. Service-absent construction
    /// keeps the legacy creation quick-add posture.
    /// </summary>
    [TestClass]
    public sealed class GearCatalogAsyncLoadPresenterTests
    {
        [TestMethod]
        public async Task Career_open_publishes_pending_first_never_legacy_rows()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-1", "Name", "GCAL",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-1"),
                CancellationToken.None);
            // Park the catalog query: the pending assert below must observe the
            // SYNCHRONOUS first publish, never a completed background load.
            service.HoldQuery = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg, "career open must publish a dialog");
            Assert.IsFalse(
                dlg.Fields.Any(f =>
                    f.Id == "uiGearCost" && f.Value != null && f.Value != string.Empty),
                "the first published dialog must not carry populated legacy prices");
            Assert.IsFalse(
                dlg.Fields.Any(f =>
                    f.Id == "uiGearCandidateList" &&
                    f.Value != null &&
                    f.Value.Contains("Ares Predator V")),
                "the first published dialog must not offer the legacy sample catalog");
            var status = dlg.Fields.FirstOrDefault(
                f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.IsNotNull(status, "career open must carry the catalog status field");
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusLoading, status.Value,
                "the first published dialog must be the pending (loading) state");
            var cand = dlg.Fields.FirstOrDefault(f => f.Id == "uiGearCandidateList");
            Assert.IsNotNull(cand);
            Assert.AreEqual(
                "(no catalog rows)", cand.Value,
                "the pending picker renders the empty state, not sample rows");
            service.HoldQuery.TrySetResult(true);
            await WaitForCatalogAsync(presenter);
        }

        [TestMethod]
        public async Task Career_open_service_absent_keeps_legacy_posture()
        {
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-2", "Name", "GCAL2",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(client);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-2"),
                CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await Task.Delay(150);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg);
            var cand = dlg.Fields.FirstOrDefault(f => f.Id == "uiGearCandidateList");
            Assert.IsNotNull(cand);
            Assert.IsTrue(
                cand.Value.Contains("Ares Predator V"),
                "service-absent (creation quick-add) keeps the legacy sample catalog");
            Assert.IsNull(
                dlg.Fields.FirstOrDefault(
                    f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId),
                "legacy posture must not carry the catalog status field");
        }
        [TestMethod]
        public async Task Career_open_rejects_stale_result_after_workspace_switch()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-1", "Name", "GCAL",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            client.SeedWorkspace(
                "ws-gcal-3", "Other", "GCAL3",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            int publishedStates = 0;
            presenter.StateChanged += (s, e) => publishedStates++;
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-1"), CancellationToken.None);
            // Park the catalog query: the stale load builds its rows INSIDE the
            // fake, after the workspace switch, so a broken CAS would publish
            // rows named with the stale-generation prefix.
            service.HoldQuery = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await service.QueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsNotNull(presenter.State.ActiveDialog, "pending picker open");
            // Switch workspaces while the load is parked inside the fake.
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-3"), CancellationToken.None);
            int afterSwitch = publishedStates;
            service.RowNamePrefix = "STALE";
            service.HoldQuery.TrySetResult(true);
            await WaitForCatalogAsync(presenter);
            Assert.AreEqual(
                afterSwitch, publishedStates,
                "a stale generation must not publish any further state");
            // And the displayed dialog carries no stale rows either.
            var dlg = presenter.State.ActiveDialog;
            var cand = dlg?.Fields.FirstOrDefault(f => f.Id == "uiGearCandidateList");
            Assert.IsFalse(
                cand is not null && cand.Value is not null &&
                cand.Value.Contains("STALE"),
                "a stale load must never surface its rows in the dialog");
        }
        // Wait for the presenter's real operation drain, including any queued
        // publication, without disposing it or depending on machine timing.
        private static Task WaitForCatalogAsync(CharacterOverviewPresenter presenter)
        {
            var field = typeof(CharacterOverviewPresenter).GetField("_presenterOperationsDrained",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var drained = (TaskCompletionSource)field!.GetValue(presenter)!;
            return drained.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [TestMethod]
        public async Task Reopening_same_picker_rejects_late_catalog_and_stops_obsolete_pricing()
        {
            var service = new FakeGearPurchaseService(2, true);
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace("ws-reopen", "Name", "GCAL", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            await using var presenter = new CharacterOverviewPresenter(
                client, gearCatalogSource: service, workspaceStore: new FakeWorkspaceStore());
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-reopen"), CancellationToken.None);
            var parked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.HoldQuery = parked;
            presenter.StateChanged += (_, _) =>
            {
                if (presenter.State.ActiveDialog?.Fields.Any(f =>
                    f.Id == DesktopDialogFactory.GearCatalogStatusFieldId && f.Value == DesktopDialogFactory.GearCatalogStatusReady) == true)
                    ready.TrySetResult(true);
            };
            object? reopened;
            try
            {
                await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
                await service.QueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await presenter.CloseDialogAsync(CancellationToken.None);
                service.HoldQuery = null;
                await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                reopened = presenter.State.ActiveDialog;
                Assert.IsNotNull(reopened);
                service.RowNamePrefix = "STALE";
            }
            finally { parked.TrySetResult(true); }
            await WaitForCatalogAsync(presenter);
            Assert.AreSame(reopened, presenter.State.ActiveDialog);
            Assert.AreEqual(2, service.QueryCalls);
            Assert.AreEqual(2, service.PreviewCalls, "the abandoned load must not price a single row");
        }

        [TestMethod]
        public async Task Career_open_load_failure_marks_unavailable()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore(failRead: true);
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-4", "Name", "GCAL4",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-4"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg);
            var status = dlg.Fields.FirstOrDefault(
                f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.IsNotNull(status);
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusUnavailable, status.Value,
                "a failed load must mark the picker unavailable");
            Assert.AreEqual(1, dlg.Actions.Count, "unavailable must be close-only");
            Assert.AreEqual("cancel", dlg.Actions[0].Id);
        }

        [TestMethod]
        public async Task Career_open_loads_rows_and_publishes_ready()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-5", "Name", "GCAL5",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-5"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg);
            var status = dlg.Fields.FirstOrDefault(
                f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.IsNotNull(status);
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusReady, status.Value,
                "a successful load must flip the status to ready");
            var cand = dlg.Fields.FirstOrDefault(f => f.Id == "uiGearCandidateList");
            Assert.IsNotNull(cand);
            Assert.IsTrue(
                cand.Value.Contains("GCA Row A"),
                "resolver-priced rows must appear after the async load");
            Assert.IsFalse(
                cand.Value.Contains("Ares Predator V"),
                "legacy sample rows must never leak into the ready picker");
        }
        [TestMethod]
        public async Task Career_picker_add_publishes_governed_review_dialog()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-6", "Name", "GCAL6",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-6"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var picker = presenter.State.ActiveDialog;
            Assert.IsNotNull(picker);
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusReady,
                picker.Fields.First(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId).Value,
                "the picker must be ready before the governed add");
            int previewsBeforeAdd = service.PreviewCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = presenter.State.ActiveDialog;
            Assert.IsNotNull(review, "the governed add must publish the review dialog");
            Assert.AreEqual("dialog.ui.gear_purchase_review", review.Id);
            Assert.AreEqual(
                "GCA Row A",
                review.Fields.First(f => f.Id == "uiPurchaseGearName").Value,
                "the review must name the selected resolver-priced row");
            Assert.AreEqual("\u00a510", review.Fields.First(f => f.Id == "uiPurchaseUnitCost").Value);
            Assert.AreEqual("\u00a510", review.Fields.First(f => f.Id == "uiPurchaseTotalCost").Value);
            Assert.AreEqual("\u00a5990", review.Fields.First(f => f.Id == "uiPurchaseNuyenAfter").Value);
            string digest = review.Fields.First(f => f.Id == "uiPurchaseDigest").Value ?? "";
            Assert.IsFalse(string.IsNullOrWhiteSpace(digest), "the review must carry the frozen preview digest");
            Assert.IsFalse(string.IsNullOrWhiteSpace(
                review.Fields.First(f => f.Id == "uiPurchaseSourceId").Value), "review carries row identity");
            Assert.IsFalse(string.IsNullOrWhiteSpace(
                review.Fields.First(f => f.Id == "uiPurchaseOperationId").Value), "review carries operation identity");
            Assert.AreEqual(previewsBeforeAdd + 1, service.PreviewCalls, "preview is the read-only quote stage");
            Assert.AreEqual(0, service.CommitCalls, "no commit may happen before explicit confirm");
        }
        [TestMethod]
        public async Task Career_review_confirm_commits_and_reloads_state()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-7", "Name", "GCAL7",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-7"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            int previewsBeforeAdd = service.PreviewCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = presenter.State.ActiveDialog;
            Assert.IsNotNull(review);
            Assert.AreEqual("dialog.ui.gear_purchase_review", review.Id);
            long reviewedDateTicks = long.Parse(review.Fields.First(f => f.Id == "uiPurchaseExpenseDateTicks").Value!, System.Globalization.CultureInfo.InvariantCulture);
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            Assert.AreEqual(1, service.CommitCalls, "confirm commits exactly once");
            Assert.IsNotNull(service.LastCommand, "the commit must carry a command");
            Assert.AreEqual(reviewedDateTicks, service.LastCommand.Request.ExpenseDateLocal.Ticks, "confirmation must preserve the reviewed request date");
            Assert.AreEqual(DateTimeKind.Unspecified, service.LastCommand.Request.ExpenseDateLocal.Kind);
            Assert.IsTrue(service.LastCommand.ExplicitlyConfirmed,
                "the commit must be explicitly confirmed");
            Assert.IsNotNull(service.LastCommand.ExpectedPreviewDigest,
                "the commit must carry the expected preview digest");
            var after = presenter.State.ActiveDialog;
            Assert.IsNull(after,
                "the review dialog must close after a committed purchase");
            string notice = presenter.State.Notice ?? string.Empty;
            Assert.IsTrue(
                notice.Contains("GCA Row A", StringComparison.Ordinal),
                "the post-commit notice must name the purchased row, got: " + notice);
            Assert.IsTrue(
                notice.Contains("\u00a510", StringComparison.Ordinal),
                "the post-commit notice must carry the total cost, got: " + notice);
            Assert.IsNull(presenter.State.Error,
                "a committed purchase must not surface an error");
            Assert.IsFalse(presenter.State.IsBusy,
                "a committed purchase must clear the busy flag");
        }

        [TestMethod]
        public async Task Career_review_replayed_receipt_reloads_state()
        {
            var service = new FakeGearPurchaseService(2, true) { CommitOutcome = CharacterCareerGearPurchaseOutcome.Replayed };
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-7", "Name", "GCAL7",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-7"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            int previewsBeforeAdd = service.PreviewCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = presenter.State.ActiveDialog;
            Assert.IsNotNull(review);
            Assert.AreEqual("dialog.ui.gear_purchase_review", review.Id);
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            Assert.AreEqual(1, service.CommitCalls, "confirm commits exactly once");
            Assert.IsNotNull(service.LastCommand, "the commit must carry a command");
            Assert.IsTrue(service.LastCommand.ExplicitlyConfirmed,
                "the commit must be explicitly confirmed");
            Assert.IsNotNull(service.LastCommand.ExpectedPreviewDigest,
                "the commit must carry the expected preview digest");
            var after = presenter.State.ActiveDialog;
            Assert.IsNull(after,
                "the review dialog must close after a committed purchase");
            string notice = presenter.State.Notice ?? string.Empty;
            Assert.IsTrue(
                notice.Contains("GCA Row A", StringComparison.Ordinal),
                "the post-commit notice must name the purchased row, got: " + notice);
            Assert.IsTrue(
                notice.Contains("\u00a510", StringComparison.Ordinal),
                "the post-commit notice must carry the total cost, got: " + notice);
            Assert.IsNull(presenter.State.Error,
                "a committed purchase must not surface an error");
            Assert.IsFalse(presenter.State.IsBusy,
                "a committed purchase must clear the busy flag");
        }

        [DataTestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task Career_committed_reload_never_overwrites_new_workspace_or_dialog(bool switchWorkspace, bool failReload)
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace("ws-postcommit-a", "Original", "A", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            client.SeedWorkspace("ws-postcommit-b", "Other", "B", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(client, gearCatalogSource: service, workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-postcommit-a"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.AreEqual("dialog.ui.gear_purchase_review", presenter.State.ActiveDialog?.Id);

            client.BlockNextWorkspaceRead("ws-postcommit-a");
            Task confirm = presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, service.CommitCalls, "the actual commit must precede the blocked reload");
            if (switchWorkspace)
                await presenter.LoadAsync(new CharacterWorkspaceId("ws-postcommit-b"), CancellationToken.None);
            else
            {
                await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
                await WaitForCatalogAsync(presenter);
                Assert.AreEqual("dialog.ui.gear_add", presenter.State.ActiveDialog?.Id);
            }
            var current = presenter.State;
            if (failReload) client.ThrowGetWorkspaceId = "ws-postcommit-a";
            client.ReleaseWorkspaceRead.TrySetResult(true);
            await confirm.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(current.WorkspaceId, presenter.State.WorkspaceId);
            Assert.AreSame(current.ActiveDialog, presenter.State.ActiveDialog, "the newer dialog must remain untouched");
            Assert.AreEqual(current.Notice, presenter.State.Notice, "the old receipt must not overwrite the newer display");
            Assert.AreEqual(current.Error, presenter.State.Error);
            Assert.AreEqual(1, service.CommitCalls, "reload must not replay the purchase");
        }

        /// <summary>
        /// Gen53 item 2: maintained stale-dialog regression. A's post-purchase
        /// reload is held inside the fake; the operator switches to B and opens
        /// a dialog there; A's read then fails (or, in the delayed-success row,
        /// completes late). B must retain its dialog, selection and notice, and
        /// A must hold exactly one receipt (no replay, no overwrite).
        /// </summary>
        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Gen53_stale_dialog_on_B_retains_dialog_selection_and_notice(bool delayedSuccess)
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace("ws-sd-a", "Original", "A", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            client.SeedWorkspace("ws-sd-b", "Other", "B", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(client, gearCatalogSource: service, workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-sd-a"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.AreEqual("dialog.ui.gear_purchase_review", presenter.State.ActiveDialog?.Id);

            // Hold A's post-purchase reload inside the fake.
            client.BlockNextWorkspaceRead("ws-sd-a");
            Task confirm = presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            await client.WorkspaceReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(1, service.CommitCalls, "the commit must precede the held reload");

            // Switch to B and OPEN a dialog there while A's read is parked.
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-sd-b"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var dialogB = presenter.State.ActiveDialog;
            Assert.IsNotNull(dialogB);
            Assert.AreEqual("dialog.ui.gear_purchase_review", dialogB.Id, "B must hold its own review dialog");
            Assert.IsNotNull(dialogB.Fields.FirstOrDefault(f => f.Id == "uiPurchaseSourceId"),
                "B's dialog carries its row-identity selection field");
            string noticeB = presenter.State.Notice ?? string.Empty;
            string selectionDigestB = dialogB.Fields.FirstOrDefault(f => f.Id == "uiPurchaseDigest")?.Value ?? string.Empty;

            // Fail A's late read (delayedSuccess row: let it complete instead).
            if (!delayedSuccess) client.ThrowGetWorkspaceId = "ws-sd-a";
            client.ReleaseWorkspaceRead.TrySetResult(true);
            await confirm.WaitAsync(TimeSpan.FromSeconds(10));

            // B retains dialog, selection and notice; A has exactly one receipt.
            Assert.AreSame(dialogB, presenter.State.ActiveDialog, "B's dialog must remain untouched");
            Assert.IsNotNull(presenter.State.ActiveDialog?.Fields.FirstOrDefault(f => f.Id == "uiPurchaseSourceId"),
                "B's row identity survives the stale read");
            var digestNow = presenter.State.ActiveDialog.Fields.FirstOrDefault(f => f.Id == "uiPurchaseDigest")?.Value;
            Assert.AreEqual(selectionDigestB, digestNow, "B's selection digest is untouched");
            Assert.AreEqual(noticeB, presenter.State.Notice, "B's notice must not be overwritten");
            Assert.AreEqual("ws-sd-b", presenter.State.WorkspaceId?.Value, "the stale reload must not switch workspaces");
            Assert.AreEqual(1, service.CommitCalls, "exactly one receipt - the reload must not replay");
            Assert.IsNull(presenter.State.Error, "a stale superseded read must not surface as an error on B");
        }

        /// <summary>
        /// Gen55 item 1 (reworked from gen53): Core's 2-arg store read refuses ANY
        /// local-single-user-VALUED owner (IsInvalidScopedOwner is value-based), so the
        /// attach must route TRUSTED local single-user custody through the sanctioned
        /// 1-arg flat read exactly like Core's own gear service ReadStore
        /// (owner.IsLocalSingleUser ? _store.Get(id) : _store.Get(owner, id)). Trust,
        /// not the normalized string, decides: only the authority-issued trusted static
        /// satisfies IsLocalSingleUser. The Core-faithful fake store models the refusal:
        /// value-based routing (pre-gen55) would route a merely LSU-VALUED stamp into
        /// the refused 2-arg read (or an untrusted stamp into the flat read).
        /// </summary>
        [TestMethod]
        public async Task Gen55_trusted_local_single_user_custody_attaches_via_flat_store_read()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new CountedOwnerScopeStore();
            var client = new CharacterOverviewPresenterTests.OwnerBoundFakeChummerClient();
            client.TransitionToTrustedLocalSingleUserOwner();
            client.SeedWorkspace("ws-owner-bound", "Owner", "LSU", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            await using var presenter = new CharacterOverviewPresenter(
                client, gearCatalogSource: service, workspaceStore: store,
                workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client));
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg, "career open must publish a dialog");
            var status = dlg.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusReady, status?.Value,
                "local single-user custody must attach through the flat read");
            Assert.IsGreaterThanOrEqualTo(1, store.FlatGetCalls,
                $"the flat read must serve local single-user custody (status={status?.Value}, error={presenter.State.Error}, flat={store.FlatGetCalls}, scoped={store.ScopedGetCalls})");
            Assert.AreEqual(0, store.ScopedGetCalls,
                $"the refused owner-scoped read must never run (status={status?.Value}, error={presenter.State.Error})");
        }

        /// <summary>
        /// Gen55 item 1 (from gen53): claimed (non-local-single-user) custody keeps the
        /// owner-scoped 2-arg read and the SAME captured owner reaches the catalog
        /// query and preview; the Core-faithful fake admits non-local owners like Core
        /// admits them. Guards against over-routing every read to the flat overload.
        /// </summary>
        [TestMethod]
        public async Task Gen55_claimed_custody_keeps_owner_scoped_store_read()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new CountedOwnerScopeStore();
            var client = new CharacterOverviewPresenterTests.OwnerBoundFakeChummerClient();
            client.SeedWorkspace("ws-owner-bound", "Owner", "CLAIM", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            await using var presenter = new CharacterOverviewPresenter(
            client, gearCatalogSource: service, workspaceStore: store,
            workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client));
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg);
            var status = dlg.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.AreEqual(DesktopDialogFactory.GearCatalogStatusReady, status?.Value);
            Assert.IsGreaterThanOrEqualTo(1, store.ScopedGetCalls,
                $"claimed custody keeps the owner-scoped read (status={status?.Value}, error={presenter.State.Error}, flat={store.FlatGetCalls}, scoped={store.ScopedGetCalls})");
            Assert.AreEqual(0, store.FlatGetCalls,
                $"the flat read must not run for claimed custody (status={status?.Value}, error={presenter.State.Error})");
        }

        /// <summary>
        /// Gen55 item 1 denial control: a structurally valid stamp whose OwnerScope is
        /// an UNTRUSTED constructed scope carrying the reserved local-single-user value
        /// must be refused BEFORE any store read or catalog query. The forged scope
        /// normalizes to the reserved literal (UsesLocalSingleUserValue=true) but lacks
        /// the authority-issued trust flag (IsLocalSingleUser=false), so pre-gen55
        /// value-based routing would have promoted it to the trusted static flat read.
        /// </summary>
        [TestMethod]
        public async Task Gen55_untrusted_local_single_user_value_refused_before_read_or_query()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new CountedOwnerScopeStore();
            var client = new CharacterOverviewPresenterTests.OwnerBoundFakeChummerClient();
            client.TransitionToUntrustedLocalSingleUserOwner();
            client.SeedWorkspace("ws-owner-bound", "Owner", "LSU", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            await using var presenter = new CharacterOverviewPresenter(
                client, gearCatalogSource: service, workspaceStore: store,
                workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client));
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg, "the picker must open even for a refused owner");
            var status = dlg.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusUnavailable, status?.Value,
                "an untrusted reserved value must land the picker on unavailable");
            Assert.IsNotNull(presenter.State.Error);
            StringAssert.Contains(presenter.State.Error!, "current owner");
            Assert.AreEqual(0, store.FlatGetCalls,
                "the untrusted reserved value must never gain the flat read");
            Assert.AreEqual(0, store.ScopedGetCalls,
                "the untrusted reserved value must never reach the owner-scoped read");
            Assert.AreEqual(0, service.QueryCalls,
                "the catalog query must never run for an untrusted reserved value");
            Assert.IsNull(service.LastQueryOwner, "no owner may reach the catalog service");
        }

        /// <summary>
        /// Gen55 item 1 denial control: the spaced, mixed-case spelling of the reserved
        /// value normalizes to the same literal (OwnerScope.NormalizedValue trims and
        /// lowercases), so value-based trust bypasses would accept it. It is not the
        /// trusted static and must be refused before any read or query.
        /// </summary>
        [TestMethod]
        public async Task Gen55_spaced_mixed_case_reserved_value_refused()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new CountedOwnerScopeStore();
            var client = new CharacterOverviewPresenterTests.OwnerBoundFakeChummerClient();
            client.TransitionToSpacedMixedCaseLocalUserOwner();
            client.SeedWorkspace("ws-owner-bound", "Owner", "LSU", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            await using var presenter = new CharacterOverviewPresenter(
                client, gearCatalogSource: service, workspaceStore: store,
                workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client));
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg);
            var status = dlg.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.AreEqual(
                DesktopDialogFactory.GearCatalogStatusUnavailable, status?.Value,
                "normalization must not bypass the trust gate");
            Assert.AreEqual(0, store.FlatGetCalls, "spelling variants must never gain the flat read");
            Assert.AreEqual(0, store.ScopedGetCalls, "spelling variants must never reach the scoped read");
            Assert.AreEqual(0, service.QueryCalls, "spelling variants must never reach the catalog query");
        }

        /// <summary>
        /// Gen55 item 1 denial control: an owner switch while the catalog load is in
        /// flight must never allow the in-flight result to publish under the NEW owner
        /// (or at all). The attach ran under the CAPTURED owner; after the authority
        /// transitions, the late publish is dropped and the picker never shows rows.
        /// </summary>
        [TestMethod]
        public async Task Gen55_owner_switch_while_loading_drops_the_late_result()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new CountedOwnerScopeStore();
            var client = new CharacterOverviewPresenterTests.OwnerBoundFakeChummerClient();
            client.SeedWorkspace("ws-owner-bound", "Owner", "CLAIM", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            await using var presenter = new CharacterOverviewPresenter(
                client, gearCatalogSource: service, workspaceStore: store,
                workspaceOverviewLoader: WorkspaceOverviewLoader.CreateCompositionBound(client));
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-owner-bound"), CancellationToken.None);
            var parked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.HoldQuery = parked;
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await service.QueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // The authority switches while the load is in flight.
            client.TransitionToOwnerB();
            parked.SetResult(true);
            await WaitForCatalogAsync(presenter);
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg);
            var status = dlg.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            Assert.AreNotEqual(
                DesktopDialogFactory.GearCatalogStatusReady, status?.Value,
                "the superseded load must never publish ready rows");
            Assert.IsNull(presenter.State.Error,
                "a dropped in-flight result is not an error path");
            Assert.IsFalse(
                dlg.Fields.Any(f => f.Value is { } v && v.Contains("GCA Row", StringComparison.Ordinal)),
                "rows priced under the superseded owner must never appear");
        }

        [TestMethod]
        public async Task Career_review_cancel_returns_to_picker_without_commit()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-8", "Name", "GCAL8",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-8"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            int previewsBeforeAdd = service.PreviewCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.IsNotNull(presenter.State.ActiveDialog);
            Assert.AreEqual(previewsBeforeAdd + 1, service.PreviewCalls);
            await presenter.ExecuteDialogActionAsync("cancel", CancellationToken.None);
            await Task.Delay(150);
            // Gen40 item 2: cancel returns to the picker (the launcher's native
            // cancel leg asserts the same contract), never commits, and never
            // surfaces an error.
            var returned = presenter.State.ActiveDialog;
            Assert.IsNotNull(returned,
                "cancel must return to the gear picker");
            Assert.AreEqual("dialog.ui.gear_add", returned.Id,
                "cancel must return to the gear picker");
            Assert.AreEqual(0, service.CommitCalls,
                "cancel must never commit");
            Assert.IsNull(presenter.State.Error,
                "cancel is not an error path");
        }
        [TestMethod]
        public async Task Career_confirm_refuses_stale_quote_digest()
        {
            var service = new FakeGearPurchaseService(2, true);
            var store = new FakeWorkspaceStore();
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gcal-9", "Name", "GCAL9",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-9"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            int previewsBeforeAdd = service.PreviewCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.IsNotNull(presenter.State.ActiveDialog);
            // The quote changes between review and confirm: the frozen digest in
            // the review dialog no longer matches a fresh re-preview.
            service.PreviewDigest = "changed-digest";
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            Assert.AreEqual(0, service.CommitCalls,
                "a stale quote must never reach Commit");
            Assert.IsNotNull(presenter.State.Error,
                "the stale quote must surface an error");
            Assert.IsTrue(
                presenter.State.Error!.Contains("quote changed", StringComparison.Ordinal),
                "the error must name the stale quote, got: " + presenter.State.Error);
        }

        [TestMethod]
        public async Task Career_picker_duplicate_names_refuse_without_preview_or_commit()
        {
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace("ws-gcal-dup", "Name", "DUP", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var service = new FakeGearPurchaseService(2, true) { DuplicateNames = true };
            var store = new FakeWorkspaceStore();
            using var presenter = new CharacterOverviewPresenter(client, gearCatalogSource: service, workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(new CharacterWorkspaceId("ws-gcal-dup"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogAsync(presenter);
            int previewsBeforeAdd = service.PreviewCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.AreEqual(previewsBeforeAdd, service.PreviewCalls);
            Assert.AreEqual(0, service.CommitCalls);
            StringAssert.Contains(presenter.State.Error!, "ambiguous");
        }

    private sealed class FakeGearPurchaseService : ICharacterCareerGearPurchaseService
    {
        public TaskCompletionSource<bool>? HoldQuery;
        public readonly TaskCompletionSource<bool> QueryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int QueryCalls;
        public int PreviewCalls;
        // Gen55 item 1: the exact owner each call ran under (same-owner controls).
        public OwnerScope? LastQueryOwner;
        public OwnerScope? LastPreviewOwner;
        public OwnerScope? LastCommitOwner;
        public string RowNamePrefix = "GCA Row";
        public bool DuplicateNames;
        public string PreviewDigest = "digest";
        public int CommitCalls;
        public CharacterCareerGearPurchaseOutcome CommitOutcome = CharacterCareerGearPurchaseOutcome.Applied;
        public CharacterCareerGearPurchaseCommand? LastCommand;
        private readonly Dictionary<Guid, string> _names = new();

        public FakeGearPurchaseService(int rows, bool rowsAvailable)
        {
            _rows = rows;
            _rowsAvailable = rowsAvailable;
        }

        private readonly int _rows;
        private readonly bool _rowsAvailable;

        public CharacterCareerGearPurchaseCatalogResult QueryCatalog(
            OwnerScope owner,
            CharacterCareerGearPurchaseCatalogQuery query)
        {
            Interlocked.Increment(ref QueryCalls);
            LastQueryOwner = owner;
            var hold = HoldQuery;
            QueryStarted.TrySetResult(true);
            if (hold is not null && !hold.Task.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException();
            if (!_rowsAvailable)
            {
                return new CharacterCareerGearPurchaseCatalogResult(
                    CharacterCareerGearPurchaseOutcome.Unavailable,
                    null,
                    null,
                    System.Array.Empty<string>());
            }
            var rows = new List<CharacterCareerGearPurchaseCatalogRow>();
            for (int i = 0; i < _rows; i++)
            {
                Guid sourceId = Guid.NewGuid();
                string rowName = RowNamePrefix + " " + (char)('A' + (DuplicateNames ? 0 : i));
                rows.Add(new CharacterCareerGearPurchaseCatalogRow(
                    sourceId,
                    rowName,
                    "SR5",
                    true,
                    null,
                    null,
                    null,
                    System.Array.Empty<string>(),
                    null));
                _names[sourceId] = rowName;
            }
            var catalog = new CharacterCareerGearPurchaseCatalog(
                new CharacterCareerGearPurchaseBinding(
                    "owner-test",
                    query.WorkspaceId,
                    query.ExpectedWorkspaceRevision,
                    "src-digest",
                    "aux-digest",
                    "rule-digest",
                    "run-digest"),
                rows);
            return new CharacterCareerGearPurchaseCatalogResult(
                CharacterCareerGearPurchaseOutcome.Available,
                catalog,
                query.ExpectedWorkspaceRevision,
                System.Array.Empty<string>());
        }
        public CharacterCareerGearPurchasePreviewResult Preview(
            OwnerScope owner,
            CharacterCareerGearPurchaseRequest request)
        {
            PreviewCalls++;
            LastPreviewOwner = owner;
            if (!_rowsAvailable)
            {
                return new CharacterCareerGearPurchasePreviewResult(
                    CharacterCareerGearPurchaseOutcome.Unavailable);
            }
            string rowName = _names.TryGetValue(request.SourceId, out string? mapped)
                ? mapped
                : "GCA Row X";
            var source = new CharacterCareerGearPurchaseSource(
                request.SourceId,
                rowName,
                "SR5",
                string.Empty,
                "cat-digest",
                "prof-digest",
                "cust-digest");
            var quote = new CharacterCareerGearPurchaseQuote(
                source,
                string.Empty,
                string.Empty,
                1000m,
                10m,
                10m,
                990m,
                6,
                "Restricted",
                Guid.NewGuid(),
                Guid.NewGuid(),
                string.Empty);
            var command = new CharacterCareerGearPurchaseCommand(
                request,
                new CharacterCareerGearPurchaseBinding(
                    "owner-test",
                    request.WorkspaceId,
                    1L,
                    "src-digest",
                    "aux-digest",
                    "rule-digest",
                    "run-digest"));
            var preview = new CharacterCareerGearPurchasePreview(
                command,
                quote,
                PreviewDigest);
            return new CharacterCareerGearPurchasePreviewResult(
                CharacterCareerGearPurchaseOutcome.Available,
                preview,
                null);
        }

        public CharacterCareerGearPurchasePreviewResult Preview(
            OwnerScope owner,
            CharacterCareerGearPurchaseRequest request,
            CharacterCareerGearPurchaseCatalogSelection selection)
        {
            return Preview(owner, request);
        }

        public CharacterCareerGearPurchaseResult Lookup(
            OwnerScope owner,
            CharacterWorkspaceId workspaceId,
            Guid operationId,
            string receiptDigest)
        {
            return new CharacterCareerGearPurchaseResult(
                CharacterCareerGearPurchaseOutcome.NotFound);
        }

        public CharacterCareerGearPurchaseResult Commit(
            OwnerScope owner,
            CharacterCareerGearPurchaseCommand command,
            CancellationToken cancellationToken)
        {
            CommitCalls++;
            LastCommitOwner = owner;
            LastCommand = command;
            if (!command.ExplicitlyConfirmed
                || !string.Equals(command.ExpectedPreviewDigest, PreviewDigest, StringComparison.Ordinal))
            {
                return new CharacterCareerGearPurchaseResult(
                    CharacterCareerGearPurchaseOutcome.Unavailable,
                    null,
                    null,
                    "commit refused: unconfirmed or stale preview");
            }
            string rowName = _names.TryGetValue(command.Request.SourceId, out string? mapped)
                ? mapped
                : "GCA Row X";
            var source = new CharacterCareerGearPurchaseSource(
                command.Request.SourceId,
                rowName,
                "SR5",
                string.Empty,
                "cat-digest",
                "prof-digest",
                "cust-digest");
            var quote = new CharacterCareerGearPurchaseQuote(
                source,
                string.Empty,
                string.Empty,
                1000m,
                10m,
                10m,
                990m,
                6,
                "Restricted",
                Guid.NewGuid(),
                Guid.NewGuid(),
                string.Empty);
            var receipt = new CharacterCareerGearPurchaseReceipt(
                command,
                quote,
                "cmd-digest",
                2L,
                "payload-after",
                null,
                "receipt-" + Guid.NewGuid().ToString("N"));
            return new CharacterCareerGearPurchaseResult(
                CommitOutcome,
                receipt,
                2L);
        }
    }
    private class FakeWorkspaceStore : IWorkspaceStore
    {
        private readonly bool _failRead;

        public FakeWorkspaceStore(bool failRead = false)
        {
            _failRead = failRead;
        }

        public virtual WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
        {
            if (_failRead)
            {
                return new WorkspaceStoreReadResult(
                    WorkspaceOperationOutcome.Unavailable,
                    null,
                    "fake read failure");
            }
            var doc = new WorkspaceDocument(
                "<character><name>T</name></character>",
                "sr5");
            var stored = new WorkspaceStoredDocument(
                id,
                doc,
                1L,
                1L,
                DateTimeOffset.UtcNow);
            return new WorkspaceStoreReadResult(
                WorkspaceOperationOutcome.Success,
                stored);
        }
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(
            OwnerScope owner,
            WorkspaceDocument document)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }

        public IReadOnlyList<WorkspaceStoreEntry> List()
        {
            return System.Array.Empty<WorkspaceStoreEntry>();
        }

        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner)
        {
            return System.Array.Empty<WorkspaceStoreEntry>();
        }
        // T114 repair: Core-faithful owner-scope semantics. FileWorkspaceStore
        // .IsInvalidScopedOwner refuses ANY owner whose value is local-single-user
        // (value-based, not trust-based); the 1-arg flat read always reads
        // (GetCore(LocalSingleUser, ...)).
        public virtual WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
        {
            if (owner.UsesLocalSingleUserValue)
            {
                return new WorkspaceStoreReadResult(
                    WorkspaceOperationOutcome.Unavailable,
                    null,
                    "Owner scope is invalid.");
            }
            return Get(id);
        }

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
            CharacterWorkspaceId id,
            long expectedContentRevision,
            WorkspaceDocument document)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }

        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(
            OwnerScope owner,
            CharacterWorkspaceId id,
            long expectedContentRevision,
            WorkspaceDocument document)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }

        public WorkspaceStoreMutationResult SaveCheckpoint(
            CharacterWorkspaceId id,
            long expectedContentRevision)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }
        public WorkspaceStoreMutationResult SaveCheckpoint(
            OwnerScope owner,
            CharacterWorkspaceId id,
            long expectedContentRevision)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }

        public WorkspaceStoreMutationResult Delete(
            CharacterWorkspaceId id,
            long expectedContentRevision)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }

        public WorkspaceStoreMutationResult Delete(
            OwnerScope owner,
            CharacterWorkspaceId id,
            long expectedContentRevision)
        {
            return new WorkspaceStoreMutationResult(
                WorkspaceOperationOutcome.Unavailable,
                Error: "not supported by the fake");
        }
    }

    /// <summary>
    /// T114 repair: counted store that inherits the Core-faithful owner-scope
    /// semantics so the attach owner-routing legs can prove WHICH overload ran.
    /// </summary>
    private sealed class CountedOwnerScopeStore : FakeWorkspaceStore
    {
        public long FlatGetCalls;
        public long ScopedGetCalls;
        // Suppresses counting of the DELEGATION re-entry: FakeWorkspaceStore's
        // 2-arg Get routes non-local owners through the 1-arg Get, whose virtual
        // dispatch re-enters this class. Only presenter-initiated calls count.
        private bool _insideScoped;

        public override WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
        {
            if (_insideScoped) return base.Get(id);
            System.Threading.Interlocked.Increment(ref FlatGetCalls);
            return base.Get(id);
        }

        public override WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
        {
            System.Threading.Interlocked.Increment(ref ScopedGetCalls);
            _insideScoped = true;
            try { return base.Get(owner, id); }
            finally { _insideScoped = false; }
        }
    }
}
}
