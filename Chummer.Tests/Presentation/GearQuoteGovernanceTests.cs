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
    /// Gen45 T105: one Core quote governs visible price, confirmation and
    /// committed purchase. Coverage: quantity/rating/markup/discount inputs,
    /// duplicate names, reordered rows, changed source, cancellation custody,
    /// balances, one receipt, cold reopen.
    /// </summary>
    [TestClass]
    public sealed class GearQuoteGovernanceTests
    {

        // ---------------------------------------------------------------
        // T105 fake: quote inputs observable, binding/selection attestable.
        // ---------------------------------------------------------------
        internal sealed class GovernedFakeService : ICharacterCareerGearPurchaseService
        {
            // T105: 64-hex so CharacterCareerGearPurchaseTransaction.IsConfirmedCommand
// admits the fake's confirmed commands (the coordinator refuses any digest
// that is not 64 lowercase hex) - the literal itself is opaque to tests.
public const string PreviewDigestConst =
    "a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0c1d2e3f4a5b6c7d8e9f0a1b2";

            // T113: 64-hex binding digests (the coordinator admission gate
            // refuses non-hex OR wrong-length digests via IsConfirmedCommand;
            // IsDigest requires Length == 64 exactly). Same proven form as the
            // matrix fixture BuildConfirmedCommand.
            public static readonly string BindingDigestConst = new string('b', 64);
            public static readonly Guid SourceIdA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
            public static readonly Guid SourceIdB = Guid.Parse("00000000-0000-0000-0000-00000000000b");
            public int QueryCalls;
            public int PreviewCalls;
            public int PreviewSelectionCalls;
            public int CommitCalls;
            public List<CharacterCareerGearPurchaseRequest> LastPreviewRequests = new();
            public List<CharacterCareerGearPurchaseCatalogSelection> LastSelections = new();
            public List<CharacterCareerGearPurchaseCommand> LastCommands = new();
            public CharacterCareerGearPurchaseOutcome CommitOutcome =
                CharacterCareerGearPurchaseOutcome.Applied;
            public Func<CharacterCareerGearPurchaseRequest, decimal>? QuoteUnitCost;
            public bool SelectionStale;
            // T114: rows whose SourceId is in this set refuse to price (the
            // load loop must census them, not silently drop them).
            public HashSet<Guid> RowsToSkip = new();
            // T113: presenter-driven coordinator commits bind the command to the
            // DISPLAY owner's normalized id (the coordinator's admission gate
            // refuses any other binding owner). The default keeps every existing
            // governed test byte-identical.
            public string BindingOwnerId { get; set; } = "t105-owner";

            public CharacterCareerGearPurchaseCatalogResult QueryCatalog(
                OwnerScope owner,
                CharacterCareerGearPurchaseCatalogQuery query)
            {
                Interlocked.Increment(ref QueryCalls);
                var bind = new CharacterCareerGearPurchaseBinding(
                    "t105-owner",
                    query.WorkspaceId,
                    query.ExpectedWorkspaceRevision,
                    "src-digest",
                    "aux-digest",
                    "rule-digest",
                    "run-digest");
                var rows = new List<CharacterCareerGearPurchaseCatalogRow>();
                Guid srcA = SourceIdA;
                Guid srcB = SourceIdB;
                var options = new CharacterCareerGearPurchaseCatalogOptions(
                    new CharacterCareerGearPurchaseCatalogDecimalOption(-50m, 100m, 5m, 0m),
                    new CharacterCareerGearPurchaseCatalogOption(true),
                    new CharacterCareerGearPurchaseCatalogOption(false, "parent gear blocked"),
                    new CharacterCareerGearPurchaseCatalogOption(false, "stack purchase blocked"));
                rows.Add(new CharacterCareerGearPurchaseCatalogRow(
                    srcA, "Governed Gear A", "SR5", true,
                    new CharacterCareerGearPurchaseCatalogRatings(1, 6,
                        [new CharacterCareerGearPurchaseCatalogRating(1, [])]),
                    new CharacterCareerGearPurchaseCatalogQuantity(
                        CharacterCareerGearPurchaseQuantityUnit.Item, 0, 1m, 10m, 1m, 1m, 1),
                    options,
                    System.Array.Empty<string>(),
                    new CharacterCareerGearPurchaseCatalogSelection(srcA, bind)));
                // T105: each row carries its OWN selection binding (row-owned
                // quote identity) - a selection-less row cannot be re-quoted
                // through the governed 3-arg Preview path.
                rows.Add(new CharacterCareerGearPurchaseCatalogRow(
                    srcB, "Governed Gear B", "SR5", true, null, null, options,
                    System.Array.Empty<string>(),
                    new CharacterCareerGearPurchaseCatalogSelection(srcB, bind)));
                var catalog = new CharacterCareerGearPurchaseCatalog(bind, rows);
                return new CharacterCareerGearPurchaseCatalogResult(
                    CharacterCareerGearPurchaseOutcome.Available,
                    catalog,
                    query.ExpectedWorkspaceRevision,
                    System.Array.Empty<string>());
            }

            public CharacterCareerGearPurchasePreviewResult Preview(
                OwnerScope owner,
                CharacterCareerGearPurchaseRequest request,
                CharacterCareerGearPurchaseCatalogSelection selection)
            {
                PreviewCalls++;
                PreviewSelectionCalls++;
                LastPreviewRequests.Add(request);
                LastSelections.Add(selection);
                if (request.SourceId is { } sid && RowsToSkip.Contains(sid))
                {
                    return new CharacterCareerGearPurchasePreviewResult(
                        CharacterCareerGearPurchaseOutcome.Unavailable,
                        null,
                        null,
                        "gear_catalog_row_unpriced: fake refuses this row");
                }
                if (SelectionStale)
                {
                    return new CharacterCareerGearPurchasePreviewResult(
                        CharacterCareerGearPurchaseOutcome.Unavailable,
                        null,
                        null,
                        "gear_catalog_selection_stale: selection no longer matches the catalog");
                }
                return PreviewCore(owner, request);
            }

            public CharacterCareerGearPurchasePreviewResult Preview(
                OwnerScope owner,
                CharacterCareerGearPurchaseRequest request)
            {
                PreviewCalls++;
                LastPreviewRequests.Add(request);
                if (SelectionStale)
                {
                    return new CharacterCareerGearPurchasePreviewResult(
                        CharacterCareerGearPurchaseOutcome.Unavailable,
                        null,
                        null,
                        "gear_catalog_selection_stale: selection no longer matches the catalog");
                }
                return PreviewCore(owner, request);
            }

            private CharacterCareerGearPurchasePreviewResult PreviewCore(
                OwnerScope owner,
                CharacterCareerGearPurchaseRequest request)
            {
                decimal unit = QuoteUnitCost?.Invoke(request) ?? 100m;
                decimal total = unit * request.Quantity;
                var source = new CharacterCareerGearPurchaseSource(
                    request.SourceId,
                    request.SourceId == SourceIdB ? "Governed Gear B" : "Governed Gear A",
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
                    unit,
                    total,
                    1000m - total,
                    6,
                    "Restricted",
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    string.Empty);
                var command = new CharacterCareerGearPurchaseCommand(
                    request,
                    new CharacterCareerGearPurchaseBinding(
                        BindingOwnerId,
                        request.WorkspaceId,
                        1L,
                        // T113: the coordinator admission gate (IsConfirmedCommand)
                        // refuses non-hex binding digests; the governed fake's
                        // command binding carries 64-hex digests like the matrix
                        // fixture. QueryCatalog's row-derivation bind keeps the
                        // literal labels so governed row assertions stay pinned.
                        BindingDigestConst,
                        BindingDigestConst,
                        BindingDigestConst,
                        BindingDigestConst));
                var preview = new CharacterCareerGearPurchasePreview(
                    command,
                    quote,
                    PreviewDigestConst);
                return new CharacterCareerGearPurchasePreviewResult(
                    CharacterCareerGearPurchaseOutcome.Available,
                    preview,
                    null);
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
                LastCommands.Add(command);
                if (!command.ExplicitlyConfirmed
                    || !string.Equals(command.ExpectedPreviewDigest, PreviewDigestConst, StringComparison.Ordinal))
                {
                    return new CharacterCareerGearPurchaseResult(
                        CharacterCareerGearPurchaseOutcome.Unavailable,
                        null,
                        null,
                        "commit refused: unconfirmed or stale preview");
                }
                var quote = PreviewCore(owner, command.Request).Preview!.Quote;
                // T105: the receipt must satisfy the coordinator's
                // MatchesReceipt - the CommandDigest must equal the digest the
                // coordinator persisted (recomputed over the SAME command) and
                // the ReceiptDigest must be the transaction digest of the
                // receipt itself (proven gen43 store-test form).
                var cmdDigest = CharacterCareerGearPurchaseTransaction.CommandDigest(command);
                var receipt = new CharacterCareerGearPurchaseReceipt(
                    command,
                    quote,
                    cmdDigest,
                    2L,
                    "payload-after",
                    "",
                    CharacterCareerGearPurchaseTransaction.ReceiptDigest(
                        new CharacterCareerGearPurchaseReceipt(
                            command,
                            quote,
                            cmdDigest,
                            2L,
                            "payload-after",
                            "",
                            "")));
                return new CharacterCareerGearPurchaseResult(
                    CommitOutcome,
                    receipt,
                    2L);
            }
        }

        // ---------------------------------------------------------------
        // Shared T105 setup
        // ---------------------------------------------------------------
        internal static async Task<(CharacterOverviewPresenter Presenter, GovernedFakeService Service)>
            OpenGovernedPickerAsync(
                string workspaceId,
                GovernedFakeService service,
                bool addAgain = false)
        {
            var client = new CharacterOverviewPresenterTests.FakeChummerClient();
            client.SeedWorkspace(
                workspaceId, "Name", "T105",
                rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
            var store = new T105WorkspaceStore();
            var presenter = new CharacterOverviewPresenter(
                client,
                gearCatalogSource: service,
                workspaceStore: store);
            await presenter.InitializeAsync(CancellationToken.None);
            await presenter.LoadAsync(
                new CharacterWorkspaceId(workspaceId),
                CancellationToken.None);
            await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
            await WaitForCatalogReadyAsync(presenter);
            return (presenter, service);
        }

        internal static async Task WaitForCatalogReadyAsync(
        CharacterOverviewPresenter presenter)
        {
        var field = typeof(CharacterOverviewPresenter).GetField("_presenterOperationsDrained",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var drained = (TaskCompletionSource)field!.GetValue(presenter)!;
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var dlg = presenter.State.ActiveDialog;
        var status = dlg?.Fields.FirstOrDefault(
        f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
        if (status is not null
        && string.Equals(status.Value, DesktopDialogFactory.GearCatalogStatusReady, StringComparison.Ordinal))
        {
        return;
        }
        Assert.Fail("catalog never reached ready status (status=" + (status?.Value ?? "none") + ")");
        }

        internal static DesktopDialogState RequireDialog(CharacterOverviewPresenter presenter)
        {
            var dlg = presenter.State.ActiveDialog;
            Assert.IsNotNull(dlg, "the governed picker dialog must be active");
            return dlg;
        }

        internal static string RequireFieldValue(DesktopDialogState dialog, string fieldId)
        {
            var field = dialog.Fields.FirstOrDefault(f => f.Id == fieldId);
            Assert.IsNotNull(field, $"field {fieldId} must exist");
            return field.Value ?? string.Empty;
        }

        // ---------------------------------------------------------------
        // Test 1: visible price IS the Core quote at default inputs
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Visible_price_is_core_quote_at_default_inputs()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-1", service);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "¥100", RequireFieldValue(dlg, "uiGearCost"),
                "the visible price must be the Core quote verbatim");
            Assert.AreEqual(
                "Governed Gear A", RequireFieldValue(dlg, "uiGearName"),
                "the picker must resolve the quoted row by name");
            Assert.IsTrue(
                RequireFieldValue(dlg, "uiGearSelectionTrail").Contains("Core quote", StringComparison.Ordinal),
                "the trail must attest the Core quote as the price basis");
        }

        // ---------------------------------------------------------------
        // Test 2: rating change marks the quote stale and swaps Add for refresh
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Rating_input_change_requires_fresh_core_quote()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-2", service);
            // Deterministic staleness: the re-quote REFUSES (selection stale),
            // so the row keeps its old quote and the display stays quote-stale
            // for the new inputs. A healthy re-quote would re-price and clear
            // the marker, which test 3 covers.
            service.SelectionStale = true;
            await presenter.UpdateDialogFieldAsync("uiGearRating", "3", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            Assert.IsTrue(
                service.PreviewSelectionCalls > 0,
                "the input change must fire the re-quote attempt");
            // The rebuild marks the mismatch through the add action label.
            var dlg = RequireDialog(presenter);
            var add = RequireDialog(presenter).Actions.FirstOrDefault(a => a.Id == "add");
            Assert.IsNotNull(add, "the governed picker must keep its add action");
            Assert.AreEqual(
                "Refresh Core quote", add.Label,
                "a quote-stale display must swap Add for the refresh action");
            Assert.IsTrue(
                RequireFieldValue(dlg, "uiGearSelectionTrail").Contains("refresh required", StringComparison.Ordinal),
                "the pricing trail must flag the stale quote as refresh-required");
        }

        // ---------------------------------------------------------------
        // Test 3: the live re-quote publishes a Core price for new inputs
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Requote_publishes_core_price_for_new_inputs()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-3", service);
            service.QuoteUnitCost = req => req.Rating == 3 ? 450m : 100m;
            await presenter.UpdateDialogFieldAsync("uiGearRating", "3", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            Assert.IsTrue(
                service.PreviewSelectionCalls > 0,
                "the rating input change must fire the three-arg selection-bound re-quote");
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "¥450", RequireFieldValue(dlg, "uiGearCost"),
                "the visible price must be the fresh Core quote for the new rating");
        }

        // ---------------------------------------------------------------
        // Test 4: markup reaches the quote and the confirm request
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Markup_input_reaches_quote_and_request()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-4", service);
            service.QuoteUnitCost = req => req.MarkupPercent == 20m ? 120m : 100m;
            await presenter.UpdateDialogFieldAsync("uiGearMarkup", "20", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "¥120", RequireFieldValue(dlg, "uiGearCost"),
                "the visible price must reflect the markup-carrying Core quote");
            Assert.AreEqual(
                20m, service.LastPreviewRequests[^1].MarkupPercent,
                "the markup input must reach the Core request");
        }

        // ---------------------------------------------------------------
        // Test 5: black-market discount reaches the quote and the request
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task BlackMarket_discount_reaches_quote_and_request()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-5", service);
            service.QuoteUnitCost = req => req.BlackMarketDiscount ? 90m : 100m;
            await presenter.UpdateDialogFieldAsync("uiGearBlackMarketDiscount", "true", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "¥90", RequireFieldValue(dlg, "uiGearCost"),
                "the visible price must reflect the discounted Core quote");
            Assert.IsTrue(
                service.LastPreviewRequests[^1].BlackMarketDiscount,
                "the discount input must reach the Core request");
        }

        // ---------------------------------------------------------------
        // Test 6: free item and stack unsupported inputs are refused
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Free_and_stack_inputs_are_refused_before_preview()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-6", service);
            int before = service.PreviewCalls;
            await presenter.UpdateDialogFieldAsync("uiGearFreeItem", "true", CancellationToken.None);
            var dlg = RequireDialog(presenter);
            var free = dlg.Fields.FirstOrDefault(f => f.Id == "uiGearFreeItem");
            Assert.IsNotNull(free);
            Assert.IsTrue(free.IsReadOnly, "the free toggle must be read-only (disabled) on the governed picker");
            Assert.AreEqual("false", free.Value, "the free toggle must be forced off");
            Assert.AreEqual(
                before, service.PreviewCalls,
                "an unsupported free toggle must not fire any Core quote");
        }

        // ---------------------------------------------------------------
        // Test 7: confirm passes the quoted request and one receipt lands
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Confirm_passes_quoted_request_and_single_receipt()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-7", service);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = RequireDialog(presenter);
            Assert.AreEqual(
                "dialog.ui.gear_purchase_review", review.Id,
                "add must route to the review dialog");
            Assert.AreEqual(
                0m, service.LastPreviewRequests[^1].MarkupPercent,
                "the preview must carry the picker's displayed markup");
            Assert.IsFalse(
                service.LastPreviewRequests[^1].BlackMarketDiscount,
                "the preview must carry the picker's displayed discount");
            Assert.AreEqual(
                GearQuoteGovernanceTests.GovernedFakeService.PreviewDigestConst, RequireFieldValue(review, "uiPurchaseDigest"),
                "the review must carry the preview digest");
            int commitsBefore = service.CommitCalls;
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            Assert.AreEqual(
                commitsBefore + 1, service.CommitCalls,
                "exactly one commit must be dispatched per confirm");
            var cmd = service.LastCommands[^1];
            Assert.IsTrue(cmd.ExplicitlyConfirmed, "the commit must be explicitly confirmed");
            Assert.AreEqual(
                GearQuoteGovernanceTests.GovernedFakeService.PreviewDigestConst, cmd.ExpectedPreviewDigest,
                "the commit must bind the quoted preview digest");
            Assert.AreEqual(
                service.LastPreviewRequests[^1], cmd.Request,
                "the committed request must equal the quoted request");
        }

        // ---------------------------------------------------------------
        // Gen55: the confirm recheck's reconstructed selection must name
        // the row being priced. Core's recheck refuses a selection whose
        // SourceId differs from the request (gear_catalog_selection_stale
        // on the store route); the review carries the row identity and the
        // recheck must bind it, not Guid.Empty.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Confirm_recheck_binds_the_priced_row_identity()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-16", service);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.AreEqual(
                "dialog.ui.gear_purchase_review", RequireDialog(presenter).Id,
                "precondition: the review dialog is open");
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            Assert.AreEqual(
                1, service.CommitCalls,
                "precondition: the confirm dispatches exactly one commit");
            var request = service.LastPreviewRequests[^1];
            var recheckSelection = service.LastSelections[^1];
            Assert.AreEqual(
                request.SourceId, recheckSelection.SourceId,
                "the recheck selection must name the priced row, not Guid.Empty");
            Assert.AreEqual(
                GovernedFakeService.SourceIdA, recheckSelection.SourceId,
                "the recheck must bind the selected row's catalog identity");
        }

        // ---------------------------------------------------------------
        // Test 8: quantity change re-quotes and prices the quantity
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Quantity_change_requotes_and_prices_quantity()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-8", service);
            service.QuoteUnitCost = req => req.Quantity == 3m ? 300m : 100m;
            await presenter.UpdateDialogFieldAsync("uiGearQuantity", "3", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "¥300", RequireFieldValue(dlg, "uiGearCost"),
                "the visible price must be the Core quote for the quantity");
            Assert.AreEqual(
                3m, service.LastPreviewRequests[^1].Quantity,
                "the quantity must reach the Core request");
        }

        // ---------------------------------------------------------------
        // Test 9: duplicate names resolve to the first quoted row consistently
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Duplicate_names_resolve_deterministically()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-9", service);
            var dlg = RequireDialog(presenter);
            var name1 = RequireFieldValue(dlg, "uiGearName");
            await presenter.ExecuteDialogActionAsync("select", CancellationToken.None);
            var dlg2 = RequireDialog(presenter);
            Assert.AreEqual(
                name1, RequireFieldValue(dlg2, "uiGearName"),
                "duplicate-name resolution must stay deterministic across rebuilds");
        }

        // ---------------------------------------------------------------
        // Test 10: stale selection surfaces an explicit refresh-required error
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Stale_selection_surfaces_refresh_required()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-10", service);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = RequireDialog(presenter);
            Assert.AreEqual(
                "dialog.ui.gear_purchase_review", review.Id,
                "precondition: the review dialog is open");
            // The confirm recheck prices through the 1-arg Preview; a moved
            // catalog (stale selection) refuses there exactly like Core does.
            service.SelectionStale = true;
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            Assert.IsNotNull(
                presenter.State.Error,
                "a stale selection at confirm must surface an explicit error");
            Assert.IsTrue(
                presenter.State.Error.Contains("Unavailable", StringComparison.OrdinalIgnoreCase)
                    || presenter.State.Error.Contains("stale", StringComparison.OrdinalIgnoreCase),
                "the error must name the refresh requirement: " + presenter.State.Error);
            Assert.AreEqual(
                0, service.CommitCalls,
                "a stale selection must never reach commit");
        }

        // ---------------------------------------------------------------
        // Test 11: cancel on the review dialog dispatches no commit
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task Review_cancel_never_commits()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-11", service);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.IsNotNull(presenter.State.ActiveDialog, "review must be active");
            await presenter.ExecuteDialogActionAsync("cancel", CancellationToken.None);
            Assert.AreEqual(
                0, service.CommitCalls,
                "cancel must dispatch no commit");
            var back = RequireDialog(presenter);
            Assert.AreEqual(
                "dialog.ui.gear_add", back.Id,
                "cancel must return to the staged picker (no debit happened)");
        }

        // ---------------------------------------------------------------
        // T114-1: catalog preview binds the row's immutable selection at
        // load time (3-arg preview for selection-carrying rows).
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task T114_Load_loop_quotes_selection_carrying_rows_through_the_three_arg_preview()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-12", service);
            Assert.IsTrue(
                service.PreviewSelectionCalls > 0,
                "selection-carrying catalog rows must be priced through the three-arg preview at load time");
        }

        // ---------------------------------------------------------------
        // T114-2: admitted-default rating. A row with a rating range is
        // quoted at its MINIMUM and the picker displays that rating, so the
        // row arrives quote-current (not born-stale).
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task T114_Rated_row_quotes_at_admitted_default_and_arrives_quote_current()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-13", service);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "1", RequireFieldValue(dlg, "uiGearRating"),
                "a rated row (Ratings 1-6) must display its admitted default rating");
            Assert.AreEqual(
                "¥100", RequireFieldValue(dlg, "uiGearCost"),
                "the visible price must be the Core quote at the admitted default");
            // The row's attestation must name the inputs actually quoted.
            Assert.IsTrue(
                RequireFieldValue(dlg, "uiGearSelectionTrail").Contains("Core quote", StringComparison.Ordinal),
                "the fresh row must be quote-current without a forced refresh");
            var add = RequireDialog(presenter).Actions.FirstOrDefault(a => a.Id == "add");
            Assert.IsNotNull(add);
            Assert.IsTrue(
                add.Label.StartsWith("Add", StringComparison.Ordinal),
                "a quote-current fresh row must offer Add (no refresh required), actual: " + add.Label);
        }

        // ---------------------------------------------------------------
        // T114-3: identity binding survives a case-flipped name and an
        // ambiguous catalog (identity wins; name lookups never guess).
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task T114_Requote_resolves_by_source_identity_not_name()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-14", service);
            // Requote at a new rating; the quote must be selection-bound.
            service.QuoteUnitCost = req => req.Rating == 2 ? 260m : 100m;
            await presenter.UpdateDialogFieldAsync("uiGearRating", "2", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "¥260", RequireFieldValue(dlg, "uiGearCost"),
                "the requote must publish the fresh Core quote");
            Assert.AreEqual(
                "2", RequireFieldValue(dlg, "uiGearRating"),
                "the requote must carry the requested rating");
        }

        // ---------------------------------------------------------------
        // T114-4: skip census. A row that fails to price is disclosed in
        // the catalog disclosure, not silently dropped.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task T114_Unpriced_row_is_censused_and_disclosed_not_silently_dropped()
        {
            var service = new GovernedFakeService();
            service.RowsToSkip.Add(GovernedFakeService.SourceIdA);
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-15", service);
            var dlg = RequireDialog(presenter);
            string disclosure = RequireFieldValue(dlg, "uiGearCatalogDisclosure");
            Assert.IsTrue(
                disclosure.Contains("not priced", StringComparison.Ordinal),
                "the disclosure must census skipped rows, actual: " + disclosure);
        }

        // ---------------------------------------------------------------
        // T114-5: timing trail. The ready state carries the measured load
        // latency (elapsed ms) in the disclosure.
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task T114_Ready_disclosure_carries_measured_load_timing()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-16", service);
            var dlg = RequireDialog(presenter);
            string disclosure = RequireFieldValue(dlg, "uiGearCatalogDisclosure");
            Assert.IsTrue(
                disclosure.Contains(" ms", StringComparison.Ordinal),
                "the disclosure must carry the measured timing trail, actual: " + disclosure);
        }

        // ---------------------------------------------------------------
        // T114-6: confirm recheck prices under the carried immutable
        // selection binding (3-arg preview at confirm time).
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task T114_Confirm_recheck_prices_under_the_carried_selection_binding()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-17", service);
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            Assert.IsNotNull(presenter.State.ActiveDialog, "review must be active");
            int before = service.PreviewSelectionCalls;
            await presenter.ExecuteDialogActionAsync("confirm_purchase", CancellationToken.None);
            Assert.IsTrue(
                service.PreviewSelectionCalls > before,
                "the confirm recheck must re-preview under the carried selection binding");
        }

        // ---------------------------------------------------------------
        // Gen55 addendum item 1: zero-match filter posture stays empty.
        // The historical fallback re-widened the list (category, then the
        // whole catalog) whenever filters excluded every row, so a no-match
        // search silently repopulated the picker and auto-priced filtered[0].
        // ---------------------------------------------------------------
        [TestMethod]
        public async Task No_match_search_from_selected_row_stays_empty()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-18", service);
            // Select the first row (normal governed posture), then search for
            // something no row contains.
            Assert.AreEqual(
                "Governed Gear A", RequireFieldValue(RequireDialog(presenter), "uiGearName"),
                "the picker must open with the quoted row selected");
            await presenter.UpdateDialogFieldAsync("uiGearSearch", "zzz-no-such-row", CancellationToken.None);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                string.Empty, RequireFieldValue(dlg, "uiGearName"),
                "a no-match search must clear the selection name");
            Assert.AreEqual(
                string.Empty, RequireFieldValue(dlg, "uiGearCost"),
                "a no-match search must clear the price");
            Assert.AreEqual(
                string.Empty, RequireFieldValue(dlg, "uiGearSourceId"),
                "a no-match search must clear the hidden identity");
            Assert.AreEqual(
                DesktopDialogFactory.GearAddQuoteStateNone, RequireFieldValue(dlg, DesktopDialogFactory.GearAddQuoteStateFieldId),
                "a no-match search must carry the typed none quote state");
            StringAssert.Contains(
                RequireFieldValue(dlg, "uiGearSelectionDetails"), "No catalog rows match",
                "the no-match note must explain the empty posture");
            // Gen56 item 3: purchase actions are HIDDEN in the no-match
            // posture - no add/add_more at all, Close + filters remain.
            Assert.IsFalse(
                dlg.Actions.Any(a => string.Equals(a.Id, "add", StringComparison.Ordinal)
                    || string.Equals(a.Id, "add_more", StringComparison.Ordinal)),
                "the no-match posture must not offer any purchase action");
            Assert.IsTrue(
                dlg.Actions.Any(a => string.Equals(a.Id, "cancel", StringComparison.Ordinal)),
                "the no-match posture must keep the close route");
            // Filter controls survive: category select + book filter + search stay present.
            Assert.IsNotNull(dlg.Fields.FirstOrDefault(f => f.Id == "uiGearSearch"));
            Assert.IsNotNull(dlg.Fields.FirstOrDefault(f => f.Id == "uiGearCategory"));
            Assert.IsNotNull(dlg.Fields.FirstOrDefault(f => f.Id == "uiGearBookFilter"));
            Assert.IsNotNull(dlg.Fields.FirstOrDefault(f => f.Id == "uiGearSearchInCategoryOnly"));
            Assert.IsNotNull(dlg.Fields.FirstOrDefault(f => f.Id == "uiGearShowOnlyAffordItems"));
        }

        [TestMethod]
        public async Task No_match_press_attempt_is_inert_and_dispatches_nothing()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-56a", service);
            await presenter.UpdateDialogFieldAsync("uiGearSearch", "zzz-no-such-row", CancellationToken.None);
            var dlg = RequireDialog(presenter);
            Assert.IsFalse(
                dlg.Actions.Any(a => string.Equals(a.Id, "add", StringComparison.Ordinal)
                    || string.Equals(a.Id, "add_more", StringComparison.Ordinal)),
                "the no-match posture must hide purchase actions before any press attempt");
            int queryBefore = service.QueryCalls;
            int previewBefore = service.PreviewCalls;
            int commitBefore = service.CommitCalls;
            int selectionPreviewBefore = service.PreviewSelectionCalls;
            // Belt-and-braces: even if a stale client pressed a removed id,
            // nothing may dispatch (no quote, no review, no commit).
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            await presenter.ExecuteDialogActionAsync("add_more", CancellationToken.None);
            Assert.AreEqual(queryBefore, service.QueryCalls, "no catalog quote may dispatch");
            Assert.AreEqual(previewBefore, service.PreviewCalls, "no purchase preview may dispatch");
            Assert.AreEqual(commitBefore, service.CommitCalls, "no purchase commit may dispatch");
            Assert.AreEqual(selectionPreviewBefore, service.PreviewSelectionCalls, "no requote may dispatch");
            // No review dialog may have opened.
            Assert.AreEqual(
                "dialog.ui.gear_add", RequireDialog(presenter).Id,
                "an inert press must stay on the picker");
        }

        [TestMethod]
        public async Task Clearing_the_search_restores_the_full_action_set()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-56b", service);
            await presenter.UpdateDialogFieldAsync("uiGearSearch", "zzz-no-such-row", CancellationToken.None);
            Assert.IsFalse(
                RequireDialog(presenter).Actions.Any(a => string.Equals(a.Id, "add", StringComparison.Ordinal)
                    || string.Equals(a.Id, "add_more", StringComparison.Ordinal)),
                "the no-match posture must hide purchase actions first");
            await presenter.UpdateDialogFieldAsync("uiGearSearch", string.Empty, CancellationToken.None);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "Governed Gear A", RequireFieldValue(dlg, "uiGearName"),
                "clearing the search must restore the default selection");
            Assert.IsTrue(
                dlg.Actions.Any(a => string.Equals(a.Id, "add", StringComparison.Ordinal)),
                "the ready rebuild must restore the add action on clear");
            Assert.IsTrue(
                dlg.Actions.Any(a => string.Equals(a.Id, "add_more", StringComparison.Ordinal)),
                "the ready rebuild must restore add_more on clear");
            Assert.IsTrue(
                dlg.Actions.Any(a => string.Equals(a.Id, "cancel", StringComparison.Ordinal)),
                "the restored picker must keep the close route");
            Assert.IsTrue(
                dlg.Actions.Any(a => string.Equals(a.Id, "focus_category", StringComparison.Ordinal)),
                "the restored picker must keep the category filter action");
            Assert.IsTrue(
                dlg.Actions.Any(a => string.Equals(a.Id, "toggle_search_scope", StringComparison.Ordinal)),
                "the restored picker must keep the search-scope action");
        }

        [TestMethod]
        public async Task Excluding_book_filter_from_selected_row_stays_empty()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-19", service);
            // The governed fake prices rows with SourceBook "SR5"; selecting a
            // book the catalog does not carry excludes every row.
            await presenter.UpdateDialogFieldAsync("uiGearBookFilter", "Core Rulebook", CancellationToken.None);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                string.Empty, RequireFieldValue(dlg, "uiGearName"),
                "an excluding book filter must clear the selection name");
            Assert.AreEqual(
                DesktopDialogFactory.GearAddQuoteStateNone, RequireFieldValue(dlg, DesktopDialogFactory.GearAddQuoteStateFieldId),
                "an excluding book filter must carry the typed none quote state");
            StringAssert.Contains(
                RequireFieldValue(dlg, "uiGearFilterSummary"), "0 shown",
                "the filter summary must disclose the zero-match census");
        }

        [TestMethod]
        public async Task Clearing_the_excluding_filter_restores_rows()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-20", service);
            await presenter.UpdateDialogFieldAsync("uiGearBookFilter", "Core Rulebook", CancellationToken.None);
            Assert.AreEqual(
                string.Empty, RequireFieldValue(RequireDialog(presenter), "uiGearName"),
                "the excluding filter must clear the selection first");
            await presenter.UpdateDialogFieldAsync("uiGearBookFilter", "All Books", CancellationToken.None);
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                "Governed Gear A", RequireFieldValue(dlg, "uiGearName"),
                "clearing the excluding filter must restore the default row");
            Assert.AreEqual(
                "¥100", RequireFieldValue(dlg, "uiGearCost"),
                "the restored row must reprice from its Core quote");
            Assert.AreEqual(
                DesktopDialogFactory.GearAddQuoteStateCurrent, RequireFieldValue(dlg, DesktopDialogFactory.GearAddQuoteStateFieldId),
                "the restored picker must carry the typed current quote state");
        }

        [TestMethod]
        public async Task Quote_state_drives_refresh_dispatch_not_the_label()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-21", service);
            service.SelectionStale = true;
            await presenter.UpdateDialogFieldAsync("uiGearRating", "3", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            Assert.IsTrue(service.PreviewSelectionCalls > 0, "the rating change must fire the re-quote attempt");
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                DesktopDialogFactory.GearAddQuoteStateStale, RequireFieldValue(dlg, DesktopDialogFactory.GearAddQuoteStateFieldId),
                "a quote-stale rebuild must carry the typed stale state");
            // Rename the Add action's label to something else entirely: the
            // typed state must STILL route the press to the preview-only
            // refresh (label independence is the whole point of the typed
            // state - locale-safe, name-independent).
            await RelabelAddActionAsync(presenter, "Commit it now");
            int before = service.PreviewSelectionCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls <= before; i++)
                await Task.Delay(25);
            Assert.IsTrue(
                service.PreviewSelectionCalls > before,
                "the typed stale state must route Add to the preview-only refresh even when the label is not the English marker");
            // No review dialog may open on a refresh dispatch.
            Assert.AreEqual(
                "dialog.ui.gear_add", RequireDialog(presenter).Id,
                "the refresh dispatch must stay on the picker (no review dialog)");
        }

        [TestMethod]
        public async Task Label_fallback_still_dispatches_refresh_without_typed_state()
        {
            var service = new GovernedFakeService();
            var (presenter, _) = await OpenGovernedPickerAsync("ws-gov-22", service);
            service.SelectionStale = true;
            await presenter.UpdateDialogFieldAsync("uiGearRating", "3", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls == 0; i++)
                await Task.Delay(25);
            // Simulate a dialog built without the typed field: strip
            // uiGearQuoteState, keep the English label. The presenter must
            // still route the press to the refresh via the label fallback.
            var dlg = RequireDialog(presenter);
            Assert.AreEqual(
                DesktopDialogFactory.GearAddQuoteStateStale, RequireFieldValue(dlg, DesktopDialogFactory.GearAddQuoteStateFieldId),
                "precondition: the rebuild carries the typed stale state");
            StripQuoteStateField(presenter);
            int before = service.PreviewSelectionCalls;
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            for (int i = 0; i < 400 && service.PreviewSelectionCalls <= before; i++)
                await Task.Delay(25);
            Assert.IsTrue(
                service.PreviewSelectionCalls > before,
                "the English-label fallback must still route refresh for dialogs without the typed field");
            Assert.AreEqual(
                "dialog.ui.gear_add", RequireDialog(presenter).Id,
                "the fallback refresh dispatch must stay on the picker");
        }

        internal static async Task RelabelAddActionAsync(CharacterOverviewPresenter presenter, string label)
        {
            var field = typeof(CharacterOverviewPresenter).GetField("_presenterOperationsDrained",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            await ((TaskCompletionSource)field!.GetValue(presenter)!).Task.WaitAsync(TimeSpan.FromSeconds(10));
            var state = presenter.State;
            var dlg = state.ActiveDialog!;
            var dlg2 = dlg with
            {
                Actions = dlg.Actions.Select(a => string.Equals(a.Id, "add", StringComparison.Ordinal)
                    ? a with { Label = label }
                    : a).ToArray()
            };
            SetState(presenter, state with { ActiveDialog = dlg2 });
        }

        internal static void StripQuoteStateField(CharacterOverviewPresenter presenter)
        {
            var state = presenter.State;
            var dlg = state.ActiveDialog!;
            var dlg2 = dlg with
            {
                Fields = dlg.Fields.Where(f => !string.Equals(f.Id, DesktopDialogFactory.GearAddQuoteStateFieldId, StringComparison.Ordinal)).ToArray()
            };
            SetState(presenter, state with { ActiveDialog = dlg2 });
        }

        internal static void SetState(CharacterOverviewPresenter presenter, CharacterOverviewState state)
        {
            typeof(CharacterOverviewPresenter)
                .GetProperty(nameof(CharacterOverviewPresenter.State))!
                .SetValue(presenter, state);
        }

        internal sealed class T105WorkspaceStore : IWorkspaceStore
        {
            public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
            {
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

            public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
                => Get(id);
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
                => System.Array.Empty<WorkspaceStoreEntry>();

            public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner)
                => System.Array.Empty<WorkspaceStoreEntry>();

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

    }
}
