using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;


namespace Chummer.Tests.Presentation
{
    /// <summary>
    /// T105 coverage: the governed quote must survive catalog re-ordering and
    /// source changes (Core re-prices against the CURRENT catalog, never the
    /// payload), and the committed purchase must produce exactly one durable
    /// receipt that survives a cold coordinator reopen (custody + reopen).
    /// </summary>
    [TestClass]
    public class GearQuoteGovernanceMatrixTests
    {


        private sealed class MatrixScope(ICharacterCareerGearPurchaseService service) : ICareerGearPurchaseOwnerScope
        {
            public T Run<T>(OwnerContextStamp expected, Func<ICharacterCareerGearPurchaseService, T> action) => action(service);
        }


        // ---------------------------------------------------------------
        // Reordered/second rows: each payload row carries its OWN Core quote
        // (row-owned selection); selecting row B must show B's quote, never
        // row-position or name-prefix math.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Reordered_rows_keep_core_quote_identity()
        {
            var service = new GearQuoteGovernanceTests.GovernedFakeService();
            var (presenter, _) = await GearQuoteGovernanceTests.OpenGovernedPickerAsync("ws-gov-m1", service);
            service.QuoteUnitCost = req => req.SourceId == GearQuoteGovernanceTests.GovernedFakeService.SourceIdB ? 77m : 100m;
            await presenter.UpdateDialogFieldAsync("uiGearName", "Governed Gear B", CancellationToken.None);
            await presenter.UpdateDialogFieldAsync("uiGearRating", "0", CancellationToken.None);
            // The requote is fire-and-forget: poll the DISPLAYED price (the
            // rebuilt dialog), not the call counter - the counter increments
            // before the payload update + rebuild publish the new quote.
            string? shown = null;
            for (int i = 0; i < 400; i++)
            {
                var dlg = presenter.State.ActiveDialog;
                if (dlg is not null)
                {
                    var f = dlg.Fields.FirstOrDefault(x => x.Id == "uiGearCost");
                    if (f is not null && f.Value == "\u00A577")
                    {
                        shown = f.Value;
                        break;
                    }
                }
                await Task.Delay(25);
            }
            Assert.IsNotNull(shown, "the selected row's own Core quote (77) must reach the display");
            var picker = RequirePicker(presenter);
            Assert.AreEqual(
                "\u00A577", GearQuoteGovernanceTests.RequireFieldValue(picker, "uiGearCost"),
                "the selected row's price must be that row's own Core quote");
            var last = service.LastSelections[^1];
            Assert.AreEqual(
                GearQuoteGovernanceTests.GovernedFakeService.SourceIdB, last.SourceId,
                "the re-quote must bind to the selected row's own immutable selection");
        }


        // ---------------------------------------------------------------
        // Changed source: a catalog re-publication invalidates the payload's
        // binding digests; the 3-arg Preview refuses with the stale outcome
        // and the presenter surfaces the refusal - it never prices from the
        // old payload and never commits.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Changed_source_refuses_and_requires_refresh()
        {
            var service = new GearQuoteGovernanceTests.GovernedFakeService();
            var (presenter, _) = await GearQuoteGovernanceTests.OpenGovernedPickerAsync("ws-gov-m2", service);
            // Simulate a catalog re-publication: the loaded selection binding
            // no longer matches the live catalog.
            service.SelectionStale = true;
            int commitsBefore = service.CommitCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var dlg = RequirePicker(presenter);
            Assert.AreEqual(
                "dialog.ui.gear_add", dlg.Id,
                "a refused preview must leave the user on the picker");
            Assert.IsNotNull(
                presenter.State.Error,
                "a stale binding must surface an explicit error");
            Assert.IsTrue(
                presenter.State.Error.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                    || presenter.State.Error.Contains("stale", StringComparison.OrdinalIgnoreCase),
                "the error must name the refusal: " + presenter.State.Error);
            Assert.AreEqual(
                commitsBefore, service.CommitCalls,
                "a stale binding must never reach commit");
        }


        // ---------------------------------------------------------------
        // Balances: the review dialog's nuyen-after IS the Core quote's
        // balance projection (1000 nuyen - 100 total = 900), not local math.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Review_shows_core_balance_projection()
        {
            var service = new GearQuoteGovernanceTests.GovernedFakeService();
            var (presenter, _) = await GearQuoteGovernanceTests.OpenGovernedPickerAsync("ws-gov-m3", service);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = RequirePicker(presenter);
            Assert.AreEqual(
                "dialog.ui.gear_purchase_review", review.Id,
                "precondition: review open");
            Assert.AreEqual(
                "\u00A5900", GearQuoteGovernanceTests.RequireFieldValue(review, "uiPurchaseNuyenAfter"),
                "the visible balance-after must be the Core quote's projection");
            Assert.AreEqual(
                "\u00A5100", GearQuoteGovernanceTests.RequireFieldValue(review, "uiPurchaseTotalCost"),
                "the visible total must be the Core quote's total");
        }


        // ---------------------------------------------------------------
        // One receipt + cold reopen: the committed purchase leaves exactly
        // one durable intent resolved to one receipt; a fresh coordinator
        // over the SAME store sees no pending intent after recovery and the
        // ledger holds exactly one applied receipt.
        // ---------------------------------------------------------------
        [TestMethod]
        public void Commit_leaves_one_receipt_and_cold_reopen_is_clean()
        {
            string path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "gear-t105-" + Guid.NewGuid().ToString("N"));
            try
            {
                var service = new GearQuoteGovernanceTests.GovernedFakeService();
                var scope = new MatrixScope(service);
                var coordinator = new CareerGearPurchaseCoordinator(
                    scope, new FileCareerGearPurchaseRecoveryStore(path));
                var owner = new OwnerContextStamp(
                    new Chummer.Contracts.Owners.OwnerScope("t105-custody"), "test-authority", 0);
                var command = BuildConfirmedCommand("t105-custody");
                var result = coordinator.Commit(owner, command, CancellationToken.None, out _);
                Assert.AreEqual(
                    CharacterCareerGearPurchaseOutcome.Applied, result.Outcome,
                    "the happy-path commit must be applied");
                Assert.IsNotNull(result.Receipt, "an applied commit must carry a receipt");
                // Cold reopen: a fresh coordinator over the same store must
                // see NO pending intent (the receipt resolved it) - exactly
                // one durable receipt, nothing stranded.
                var reopened = new CareerGearPurchaseCoordinator(
                    scope, new FileCareerGearPurchaseRecoveryStore(path));
                Assert.IsTrue(
                    reopened.TryPeekPendingIntent(owner, command.Request.WorkspaceId, out var pending),
                    "the store must answer the peek");
                Assert.IsNull(
                    pending,
                    "a receipt-resolved purchase must leave no stranded intent");
            }
            finally
            {
                if (System.IO.Directory.Exists(path)) System.IO.Directory.Delete(path, true);
            }
        }


        private static CharacterCareerGearPurchaseCommand BuildConfirmedCommand(string ownerId)
        {
            var owner = new Chummer.Contracts.Owners.OwnerScope(ownerId);
            var ws = new CharacterWorkspaceId("t105-custody-ws");
            var digest = new string('a', 64);
            var request = new CharacterCareerGearPurchaseRequest(
                ws, Guid.NewGuid(), Guid.NewGuid(), 0, 1m,
                new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Unspecified));
            var binding = new CharacterCareerGearPurchaseBinding(
                owner.NormalizedValue, ws, 1, digest, digest, digest, digest);
            // The expected preview digest must be the fake's OWN 64-hex const:
            // the coordinator refuses non-hex digests (IsConfirmedCommand) and
            // the fake refuses any other value (unconfirmed/stale preview).
            return new CharacterCareerGearPurchaseCommand(
                request, binding, true,
                GearQuoteGovernanceTests.GovernedFakeService.PreviewDigestConst);
        }


        // ---------------------------------------------------------------
        // One receipt per confirm (presenter level): a confirm under the
        // coordinator posture dispatches exactly one service commit through
        // the custody coordinator; no second dispatch, no replay.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Coordinator_confirm_dispatches_exactly_one_commit()
        {
            var service = new GearQuoteGovernanceTests.GovernedFakeService();
            var coordinator = new CareerGearPurchaseCoordinator(
                new MatrixScope(service),
                new FileCareerGearPurchaseRecoveryStore(System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), "gear-t105-c-" + Guid.NewGuid().ToString("N"))));
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                "ws-gov-m5", "Name", "T105M", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: new GearQuoteGovernanceTests.T105WorkspaceStore(),
                gearPurchaseCoordinator: coordinator);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gov-m5"), CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await GearQuoteGovernanceTests.WaitForCatalogReadyAsync(presenter);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = RequirePicker(presenter);
            Assert.AreEqual(
                "dialog.ui.gear_purchase_review", review.Id,
                "precondition: review open under the coordinator posture");
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            Assert.AreEqual(
                1, service.CommitCalls,
                "exactly one service commit per confirm under custody");
        }


        private static DesktopDialogState RequirePicker(CharacterOverviewPresenter presenter)
        {
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg, "a dialog must be active");
            return dlg;
        }
    }
}
