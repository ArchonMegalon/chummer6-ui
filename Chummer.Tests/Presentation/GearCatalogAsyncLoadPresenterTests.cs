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
            await Task.Delay(300);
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
            await Task.Delay(50);
            Assert.IsNotNull(presenter.State.ActiveDialog, "pending picker open");
            // Switch workspaces while the load is parked inside the fake.
            await presenter.LoadAsync(
                new CharacterWorkspaceId("ws-gcal-3"), CancellationToken.None);
            int afterSwitch = publishedStates;
            service.RowNamePrefix = "STALE";
            service.HoldQuery.TrySetResult(true);
            await Task.Delay(300);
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
            await Task.Delay(300);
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
            await Task.Delay(400);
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
    private sealed class FakeGearPurchaseService : ICharacterCareerGearPurchaseService
    {
        public TaskCompletionSource<bool>? HoldQuery;
        public int QueryCalls;
        public int PreviewCalls;
        public string RowNamePrefix = "GCA Row";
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
            QueryCalls++;
            if (HoldQuery is not null)
            {
                HoldQuery.Task.Wait();
            }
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
                string rowName = RowNamePrefix + " " + (char)('A' + i);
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
                "digest");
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
            throw new NotSupportedException();
        }
    }
    private sealed class FakeWorkspaceStore : IWorkspaceStore
    {
        private readonly bool _failRead;

        public FakeWorkspaceStore(bool failRead = false)
        {
            _failRead = failRead;
        }

        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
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
        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id)
        {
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
}
}
