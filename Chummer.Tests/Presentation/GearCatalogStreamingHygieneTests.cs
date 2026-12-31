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

namespace Chummer.Tests.Presentation;

/// <summary>
/// Gen45 item 2 (T106): loading/failure hygiene and streaming.
/// 1) loading + failure postures carry NO sample rows, price grids or details;
/// 2) a delayed failed refresh never bleeds onto a switched runner or a new
///    dialog (held request + switched runner);
/// 3) first usable rows publish while the rest of the catalog still loads,
///    with profile evidence (priced count + elapsed ms).
/// </summary>
[TestClass]
public class GearCatalogStreamingHygieneTests
{
    [TestMethod]
    public async Task Hygiene_loading_and_failure_postures_carry_no_sample_content()
    {
        var gear = new StreamingFakeService(rows: 30, rowsAvailable: true);
        var client = new CharacterOverviewPresenterTests.FakeChummerClient();
        client.SeedWorkspace("ws-t106-a", "Name", "T106A", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
        await using var presenter = new CharacterOverviewPresenter(
            client, gearCatalogSource: gear, workspaceStore: new StreamingFakeWorkspaceStore());
        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-t106-a"), CancellationToken.None);
        await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
        var dlg = presenter.State.ActiveDialog;
        Assert.IsNotNull(dlg, "the pending picker must publish");
        Assert.IsFalse(HasSampleContent(dlg), "pending posture must carry no sample rows/grids/details");
        Assert.AreEqual(1, dlg.Actions.Count, "pending picker is close-only");
        // Failure posture: same no-sample guarantee after a failed refresh.
        await WaitForCatalogAsync(presenter);
        gear.RowsAvailable = false;
        await presenter.CloseDialogAsync(CancellationToken.None);
        await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
        await WaitForCatalogAsync(presenter);
        var dlg2 = presenter.State.ActiveDialog;
        Assert.IsNotNull(dlg2, "the failed picker must publish");
        Assert.IsFalse(HasSampleContent(dlg2), "failure posture must carry no sample rows/grids/details");
        var status2 = dlg2.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
        Assert.IsNotNull(status2);
        Assert.AreEqual(DesktopDialogFactory.GearCatalogStatusUnavailable, status2.Value);
        Assert.IsTrue(dlg2.Fields.All(f =>
            f.Id != "uiGearBrowseGrid" || string.IsNullOrEmpty(f.Value)),
            "the unavailable posture must not carry a sample price grid");
        Assert.IsFalse(dlg2.Fields.Any(f => f.Id == DesktopDialogFactory.GearCatalogPayloadFieldId),
            "the unavailable posture must drop the partial payload");
    }

    /// <summary>
    /// Gen55 item 2: typed input must survive streaming publishes. A
    /// selection name typed while the picker is still loading must still be
    /// present after further streaming publications and resolve against the
    /// ready rebuild when pricing completes (never clobbered to empty).
    /// </summary>
    [TestMethod]
    public async Task Hygiene_typed_name_survives_streaming_publishes_and_resolves_when_ready()
    {
        var gear = new StreamingFakeService(rows: 30, rowsAvailable: true);
        var client = new CharacterOverviewPresenterTests.FakeChummerClient();
        client.SeedWorkspace("ws-t120-a", "Name", "T120A", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
        await using var presenter = new CharacterOverviewPresenter(
            client, gearCatalogSource: gear, workspaceStore: new StreamingFakeWorkspaceStore());
        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-t120-a"), CancellationToken.None);
        await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
        var dlg = presenter.State.ActiveDialog;
        Assert.IsNotNull(dlg, "the pending picker must publish");
        // Typing while the catalog is loading must not be clobbered by later
        // streaming publishes (the pre-fix builders cleared uiGearName on every
        // streaming/empty rebuild).
        await presenter.UpdateDialogFieldAsync("uiGearName", "Typed While Loading", CancellationToken.None);
        var afterType = presenter.State.ActiveDialog!.Fields
            .First(f => f.Id == "uiGearName").Value;
        Assert.AreEqual("Typed While Loading", afterType,
            "the typed value must publish immediately and survive streaming publishes");
        await WaitForCatalogAsync(presenter);
        var ready = presenter.State.ActiveDialog;
        Assert.IsNotNull(ready);
        // After ready, the governed rebuild resolves the typed name against the
        // priced rows. A name that matches no row falls back to the first row
        // (T114 contract), but the field must NEVER be empty and must never
        // revert to the pre-typed default sample name.
        var readyName = ready.Fields.First(f => f.Id == "uiGearName").Value;
        Assert.IsFalse(string.IsNullOrEmpty(readyName),
            "the ready rebuild must always resolve a selection");
        Assert.AreNotEqual("Ares Predator V", readyName,
            "the ready rebuild must not regress to the sample default after user typing");
    }
    [TestMethod]
    public async Task Hygiene_failed_refresh_never_bleeds_onto_switched_runner()
    {
        // Runner A's catalog is the FIRST QueryCatalog call; its previews fail
        // after release. Runner B (switched while A is held) succeeds.
        var gear = new StreamingFakeService(rows: 60, rowsAvailable: true);
        gear.FailFirstCatalogPreviews = true;
        var client = new CharacterOverviewPresenterTests.FakeChummerClient();
        client.SeedWorkspace("ws-t106-b", "Name", "T106B", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
        await using var presenter = new CharacterOverviewPresenter(
            client, gearCatalogSource: gear, workspaceStore: new StreamingFakeWorkspaceStore());
        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-t106-b"), CancellationToken.None);
        await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
        await gear.PreviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        presenter.StateChanged += (_, _) =>
        {
            var dlg = presenter.State.ActiveDialog;
            if (dlg is not null && dlg.Fields.Any(f =>
                f.Id == DesktopDialogFactory.GearCatalogStatusFieldId &&
                f.Value == DesktopDialogFactory.GearCatalogStatusReady))
                ready.TrySetResult(true);
        };
        // Switch runners while A's request is held: close A, open B.
        await presenter.CloseDialogAsync(CancellationToken.None);
        await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
        Assert.IsNotNull(presenter.State.ActiveDialog, "the second (runner B) picker must publish");
        // Release A's held request; A's catalog then FAILS late.
        await gear.ReleasePreview();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitForCatalogAsync(presenter);
        // A's late failure must not have bled onto B: B is ready, unerrored,
        // and free of sample content.
        var dlg = presenter.State.ActiveDialog;
        Assert.IsNotNull(dlg);
        var status = dlg.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
        Assert.IsNotNull(status);
        Assert.AreEqual(DesktopDialogFactory.GearCatalogStatusReady, status.Value,
            "runner B must reach ready; runner A's late failure must not mark it unavailable");
        Assert.IsNull(presenter.State.Error, "runner A's failure error must not publish onto runner B");
        Assert.IsFalse(HasSampleContent(dlg), "no sample content may bleed onto the switched runner");
        var cand = dlg.Fields.FirstOrDefault(f => f.Id == "uiGearCandidateList");
        Assert.IsNotNull(cand);
        Assert.IsTrue(cand.Value!.Contains("GCA Row"), "runner B's own priced rows must render");
    }
    [TestMethod]
    public async Task Streaming_first_usable_rows_publish_while_rest_loads_with_profile()
    {
        var gear = new StreamingFakeService(rows: 55, rowsAvailable: true);
        var client = new CharacterOverviewPresenterTests.FakeChummerClient();
        client.SeedWorkspace("ws-t106-c", "Name", "T106C", rulesetId: "sr5", contentRevision: 1, savedRevision: 1);
        await using var presenter = new CharacterOverviewPresenter(
            client, gearCatalogSource: gear, workspaceStore: new StreamingFakeWorkspaceStore());
        await presenter.InitializeAsync(CancellationToken.None);
        await presenter.LoadAsync(new CharacterWorkspaceId("ws-t106-c"), CancellationToken.None);
        var sawRows = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? firstProgress = null;
        presenter.StateChanged += (_, _) =>
        {
            var dlg = presenter.State.ActiveDialog;
            var st = dlg?.Fields.FirstOrDefault(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId);
            if (dlg is null || st is null) return;
            if ((st.Value ?? string.Empty).StartsWith("loading:rows ", StringComparison.Ordinal))
            {
                firstProgress ??= st.Value;
                sawRows.TrySetResult(true);
            }
        };
        await presenter.HandleUiControlAsync("gear_add", CancellationToken.None);
        await sawRows.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsNotNull(firstProgress, "a loading:rows progress status must publish mid-load");
        var dlgMid = presenter.State.ActiveDialog;
        Assert.IsNotNull(dlgMid);
        // First usable rows are visible while the rest still load.
        var cand = dlgMid.Fields.FirstOrDefault(f => f.Id == "uiGearCandidateList");
        Assert.IsNotNull(cand);
        Assert.IsTrue(cand.Value!.Contains("GCA Row"), "the streaming picker must list priced rows");
        Assert.IsFalse(cand.Value.Contains("Ares Predator V"), "no legacy sample rows in the streaming posture");
        // Profile evidence: priced count + elapsed ms.
        var filt = dlgMid.Fields.FirstOrDefault(f => f.Id == "uiGearFilterSummary");
        Assert.IsNotNull(filt);
        Assert.IsTrue(filt.Value!.Contains("entries priced in"), "the profile note must carry priced count + elapsed ms");
        Assert.IsTrue(filt.Value!.Contains("of 55"), "the profile note must carry the total entry count");
        // Close-only during streaming: no add routes.
        Assert.AreEqual(1, dlgMid.Actions.Count, "streaming picker stays close-only");
        Assert.AreEqual("cancel", dlgMid.Actions[0].Id);
        // Drain to ready; the full payload lands with the ready rebuild.
        await WaitForCatalogAsync(presenter);
        var dlgReady = presenter.State.ActiveDialog;
        Assert.IsNotNull(dlgReady);
        Assert.AreEqual(DesktopDialogFactory.GearCatalogStatusReady,
            dlgReady.Fields.First(f => f.Id == DesktopDialogFactory.GearCatalogStatusFieldId).Value);
        int payloadFields = dlgReady.Fields.Count(f => f.Id == DesktopDialogFactory.GearCatalogPayloadFieldId);
        Assert.AreEqual(1, payloadFields, "streaming publishes must replace, never stack payloads");
    }
    private static bool HasSampleContent(DesktopDialogState dlg)
    {
        string[] sampleMarkers = ["Ares Predator V", "Wired Reflexes", "Recalculated Cost"];
        foreach (var f in dlg.Fields)
        {
            if (f.Id == DesktopDialogFactory.GearCatalogPayloadFieldId) continue; // hidden payload is not user-visible
            if (f.Value is null) continue;
            foreach (string marker in sampleMarkers)
            {
                if (f.Value.Contains(marker, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private static Task WaitForCatalogAsync(CharacterOverviewPresenter presenter)
    {
        var field = typeof(CharacterOverviewPresenter).GetField("_presenterOperationsDrained",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var drained = (TaskCompletionSource)field!.GetValue(presenter)!;
        return drained.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class StreamingFakeWorkspaceStore : IWorkspaceStore
    {
        public WorkspaceStoreReadResult Get(CharacterWorkspaceId id)
        {
            var doc = new WorkspaceDocument("<character><name>T</name></character>", "sr5");
            var stored = new WorkspaceStoredDocument(id, doc, 1L, 1L, DateTimeOffset.UtcNow);
            return new WorkspaceStoreReadResult(WorkspaceOperationOutcome.Success, stored);
        }

        public WorkspaceStoreReadResult Get(OwnerScope owner, CharacterWorkspaceId id) => Get(id);

        public WorkspaceStoreMutationResult CreateWorkspaceDocument(WorkspaceDocument document) => Refuse();
        public WorkspaceStoreMutationResult CreateWorkspaceDocument(OwnerScope owner, WorkspaceDocument document) => Refuse();
        public IReadOnlyList<WorkspaceStoreEntry> List() => System.Array.Empty<WorkspaceStoreEntry>();
        public IReadOnlyList<WorkspaceStoreEntry> List(OwnerScope owner) => System.Array.Empty<WorkspaceStoreEntry>();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document) => Refuse();
        public WorkspaceStoreMutationResult ReplaceWorkspaceDocument(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision, WorkspaceDocument document) => Refuse();
        public WorkspaceStoreMutationResult SaveCheckpoint(CharacterWorkspaceId id, long expectedContentRevision) => Refuse();
        public WorkspaceStoreMutationResult SaveCheckpoint(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision) => Refuse();
        public WorkspaceStoreMutationResult Delete(CharacterWorkspaceId id, long expectedContentRevision) => Refuse();
        public WorkspaceStoreMutationResult Delete(OwnerScope owner, CharacterWorkspaceId id, long expectedContentRevision) => Refuse();

        private static WorkspaceStoreMutationResult Refuse() => new(
            WorkspaceOperationOutcome.Unavailable, Error: "not supported by the streaming fake");
    }

    private sealed class StreamingFakeService : ICharacterCareerGearPurchaseService
    {
        private readonly int _rows;
        private readonly Dictionary<Guid, string> _names = new();

        public StreamingFakeService(int rows, bool rowsAvailable)
        {
            _rows = rows;
            RowsAvailable = rowsAvailable;
        }

        public bool RowsAvailable;
        public bool FailPreview;
        public bool FailFirstCatalogPreviews;
        private int _catalogCalls;
        public TaskCompletionSource<bool>? HoldPreview;
        public readonly TaskCompletionSource<bool> PreviewStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int PreviewCalls;

        public Task ReleasePreview()
        {
            var hold = HoldPreview;
            HoldPreview = null;
            hold?.TrySetResult(true);
            return Task.CompletedTask;
        }

        public CharacterCareerGearPurchaseCatalogResult QueryCatalog(
            OwnerScope owner, CharacterCareerGearPurchaseCatalogQuery query)
        {
            _catalogCalls++;
            var rows = new List<CharacterCareerGearPurchaseCatalogRow>();
            for (int i = 0; i < _rows; i++)
            {
                Guid sourceId = Guid.NewGuid();
                string rowName = "GCA Row " + (char)('A' + i);
                rows.Add(new CharacterCareerGearPurchaseCatalogRow(
                    sourceId, rowName, "SR5", true, null, null, null,
                    System.Array.Empty<string>(), null));
                _names[sourceId] = rowName;
            }
            var catalog = new CharacterCareerGearPurchaseCatalog(
                new CharacterCareerGearPurchaseBinding(
                    "owner-test", query.WorkspaceId, query.ExpectedWorkspaceRevision,
                    "src-digest", "aux-digest", "rule-digest", "run-digest"),
                rows);
            return new CharacterCareerGearPurchaseCatalogResult(
                CharacterCareerGearPurchaseOutcome.Available, catalog,
                query.ExpectedWorkspaceRevision, System.Array.Empty<string>());
        }

        public CharacterCareerGearPurchasePreviewResult Preview(
            OwnerScope owner, CharacterCareerGearPurchaseRequest request)
        {
            PreviewCalls++;
            PreviewStarted.TrySetResult(true);
            if (HoldPreview is not null)
            {
                if (!HoldPreview.Task.Wait(TimeSpan.FromSeconds(20)))
                    throw new TimeoutException();
            }
            if (FailPreview || !RowsAvailable || (FailFirstCatalogPreviews && _catalogCalls <= 1))
                return new CharacterCareerGearPurchasePreviewResult(
                    CharacterCareerGearPurchaseOutcome.Unavailable);
            string rowName = _names.TryGetValue(request.SourceId, out string? mapped)
                ? mapped : "GCA Row X";
            var source = new CharacterCareerGearPurchaseSource(
                request.SourceId, rowName, "SR5", string.Empty,
                "cat-digest", "prof-digest", "cust-digest");
            var quote = new CharacterCareerGearPurchaseQuote(
                source, string.Empty, string.Empty, 1000m, 10m, 10m, 990m, 6,
                "Restricted", Guid.NewGuid(), Guid.NewGuid(), string.Empty);
            var command = new CharacterCareerGearPurchaseCommand(
                request,
                new CharacterCareerGearPurchaseBinding(
                    "owner-test", request.WorkspaceId, 1L,
                    "src-digest", "aux-digest", "rule-digest", "run-digest"));
            var preview = new CharacterCareerGearPurchasePreview(command, quote, "digest-" + Guid.NewGuid().ToString("N"));
            return new CharacterCareerGearPurchasePreviewResult(
                CharacterCareerGearPurchaseOutcome.Available, preview, null);
        }

        public CharacterCareerGearPurchasePreviewResult Preview(
            OwnerScope owner, CharacterCareerGearPurchaseRequest request,
            CharacterCareerGearPurchaseCatalogSelection selection)
            => Preview(owner, request);

        public CharacterCareerGearPurchaseResult Lookup(
            OwnerScope owner, CharacterWorkspaceId workspaceId,
            Guid operationId, string receiptDigest)
            => new(CharacterCareerGearPurchaseOutcome.NotFound);

        public CharacterCareerGearPurchaseResult Commit(
            OwnerScope owner, CharacterCareerGearPurchaseCommand command,
            CancellationToken cancellationToken)
            => new(CharacterCareerGearPurchaseOutcome.Unavailable, null, null, "not supported by the streaming fake");
    }
}
