using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Desktop.Runtime;
using Chummer.Infrastructure.Owners;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class Sr5LocalPlayConsumerTests
{
    private const string Missing = "session-initial-condition-counters-missing";
    private const string Guidance = "Saved Physical or Stun damage is missing. In Windows, review and save both damage tracks on the original runner, then export it again and import the new file here. Other Career tools remain available where supported. No action was sent.";

    [TestMethod]
    public async Task Load_exposes_typed_recovery_guidance_without_admitting_actions_or_writing_a_request()
    {
        using var fixture = new Fixture();
        await fixture.Presenter.LoadAsync(CancellationToken.None);
        var screen = fixture.Presenter.Screen;
        Assert.IsNull(screen.Frame);
        Assert.IsNull(screen.Pending);
        Assert.IsNotNull(screen.ProjectionFailure);
        Assert.AreEqual(Guidance, screen.Message);
        Assert.AreEqual("sr5-local-play-projection-failure-validation-" + Missing, screen.ProjectionFailure.AutomationId);
        Assert.AreEqual(1, fixture.Client.ProjectionCalls);
        Assert.AreEqual(0, fixture.Client.GenericCalls);
        Assert.AreEqual(0, fixture.RuntimeReads, "A second runtime read must not mask Core's refused projection.");
        Assert.AreEqual(0, Directory.GetFiles(fixture.Directory, "*.intent.json", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public async Task Load_suppresses_failures_when_owner_runner_revision_selection_appearance_or_save_changes()
    {
        foreach (var change in ContextChanges())
        {
            using var fixture = new Fixture();
            fixture.Client.BeforeReturn = () => fixture.Context = change(fixture.Context);
            await fixture.Presenter.LoadAsync(CancellationToken.None);
            Assert.IsNull(fixture.Presenter.Screen.Frame);
            Assert.IsNull(fixture.Presenter.Screen.ProjectionFailure);
            Assert.AreEqual(0, fixture.Client.GenericCalls);
        }
        using var canceled = new Fixture();
        using var cancel = new CancellationTokenSource();
        canceled.Client.BeforeReturn = cancel.Cancel;
        await canceled.Presenter.LoadAsync(cancel.Token);
        Assert.IsNull(canceled.Presenter.Screen.ProjectionFailure);
    }

    [TestMethod]
    public async Task Displayed_failure_is_withdrawn_after_its_saved_context_changes()
    {
        foreach (var change in ContextChanges())
        {
            using var fixture = new Fixture();
            await fixture.Presenter.LoadAsync(CancellationToken.None);
            Assert.IsNotNull(fixture.Presenter.Screen.ProjectionFailure);
            fixture.Context = change(fixture.Context);
            Assert.IsNull(fixture.Presenter.Screen.ProjectionFailure);
            Assert.IsNull(fixture.Presenter.Screen.Frame);
        }
    }

    [TestMethod]
    public async Task Core_projection_with_zero_damage_is_valid_and_only_Core_bounds_supply_actions()
    {
        using var fixture = new Fixture();
        var dashboard = Dashboard(fixture.Context);
        fixture.Client.Result = SessionApiResult<SessionDashboardProjection>.Implemented(dashboard);
        await fixture.Presenter.LoadAsync(CancellationToken.None);
        var screen = fixture.Presenter.Screen;
        Assert.IsNull(screen.ProjectionFailure);
        Assert.IsNotNull(screen.Frame);
        Assert.IsTrue(fixture.Presenter.IsCurrent(screen.Frame));
        Assert.AreSame(dashboard.Overlay, screen.Frame.Snapshot);
        Assert.IsTrue(screen.Frame.Snapshot.Trackers.All(t => t.CurrentValue == 0));
        Assert.IsTrue(screen.Frame.Actions.Any(a => a.Id == "physical-add"));
        Assert.IsTrue(screen.Frame.Actions.Any(a => a.Id == "stun-add"));
        Assert.IsFalse(screen.Frame.Actions.Any(a => a.Id == "physical-remove" || a.Id == "stun-remove"));
        Assert.AreEqual(0, fixture.Client.GenericCalls);
    }

    [TestMethod]
    public async Task Legacy_client_defaults_fail_closed_for_every_new_local_method()
    {
        var legacy = new LegacyClient();
        ISessionClient client = legacy; // Interface dispatch is essential: these are default implementations.
        var owner = new LocalOwnerContextAccessor().Capture();
        var request = Request();
        Assert.IsFalse(client.SupportsDurableLocalPlay);
        Unavailable(await client.GetLocalCharacterProjectionAsync(owner, "runner", default), "authenticated-local-play-unavailable");
        Unavailable(await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, default), "authenticated-local-play-unavailable");
        Unavailable(await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => true, default), "guarded-local-play-unavailable");
        Unavailable(await client.PreviewCharacterSustainingAsync(owner, "runner", request, default), "sustaining-preview-unavailable");
        Unavailable(await client.PreviewCharacterThreadingAsync(owner, "runner", request, default), "threading-preview-unavailable");
        Unavailable(await client.PreviewCharacterCastingAsync(owner, "runner", request, default), "casting-preview-unavailable");
        Unavailable(await client.PreviewCharacterAmmunition5706Async(owner, "runner", request, default), "ammunition-preview-unavailable");
        Unavailable(await client.ConfirmCharacterAmmunition5706Async(owner, "runner", null!, true, () => true, default), "ammunition-confirmation-unavailable");
        Unavailable(await client.PreviewCharacterElementalFollowupAsync(owner, "runner", request, default), "elemental-preview-unavailable");
        Unavailable(await client.InspectCharacterOperationAsync(owner, "runner", request, default), "read-only-inspection-unavailable");
        Unavailable(await client.RecoverCharacterOperationAsync(owner, "runner", "original-operation", default), "authenticated-recovery-route-unavailable");
        Assert.AreEqual(0, legacy.GenericCalls);
        var unguarded = new UnguardedClient();
        client = unguarded;
        Unavailable(await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => true, default), "guarded-local-play-unavailable");
        Assert.AreEqual(0, unguarded.LocalApplyCalls, "The guarded default must not fall through to an unguarded implementation.");
    }

    [TestMethod]
    public async Task Runtime_bridge_keeps_original_owner_request_and_guard_and_preserves_old_constructor()
    {
        var owners = new LocalOwnerContextAccessor();
        var owner = owners.Capture();
        var service = new LeaseService();
        ISessionClient client = new InProcessSessionClient(service, owners);
        var read = await client.GetLocalCharacterProjectionAsync(owner, "runner", default);
        Assert.AreEqual(Missing, read.Failure?.Code);
        Assert.AreEqual(owner, service.Owner);
        Assert.AreSame(owners, service.Owners);
        Assert.AreEqual("runner", service.Character);
        Assert.AreEqual(1, service.ProjectionCalls);
        var request = Request();
        var refused = await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => false, default);
        Assert.AreEqual("native-view-changed", refused.Failure?.Code);
        Assert.AreEqual(0, service.ApplyCalls);
        await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => true, default);
        Assert.AreSame(request, service.Request);
        Assert.AreEqual(owner, service.Owner);
        Assert.AreEqual(1, service.ApplyCalls);
        try
        {
            await client.GetLocalCharacterProjectionAsync(owner with { TransitionRevision = owner.TransitionRevision + 1 }, "runner", default);
            Assert.Fail("A stale owner must not reach the service.");
        }
        catch (InvalidOperationException) { }
        Assert.AreEqual(1, service.ProjectionCalls);
        Assert.AreEqual(0, service.GenericCalls);
        Assert.IsNotNull(typeof(InProcessSessionClient).GetConstructor([typeof(ISessionService), typeof(IOwnerContextAccessor)]));
        Assert.IsNotNull(typeof(InProcessSessionClient).GetConstructor([typeof(ISessionService), typeof(IOwnerContextAccessor), typeof(DurableSessionPlayService)]));
        Unavailable(await client.PreviewCharacterAmmunition5706Async(owner, "runner", request, default), "ammunition-preview-unavailable");
        Unavailable(await client.ConfirmCharacterAmmunition5706Async(owner, "runner", null!, true, () => true, default), "ammunition-confirmation-unavailable");
    }

    [TestMethod]
    public void Reopened_journal_retains_original_operation_and_exact_request_and_blocks_replacement()
    {
        using var fixture = new Fixture();
        var journal = new Sr5LocalPlayJournal(fixture.Directory);
        var request = Request();
        var original = journal.Prepare("owner", "runner", request);
        var reopened = new Sr5LocalPlayJournal(fixture.Directory).ReadPending("owner", "runner");
        Assert.IsNotNull(reopened);
        Assert.AreEqual(original.RequestJson, reopened.RequestJson);
        Assert.AreEqual(original.RequestSha256, reopened.RequestSha256);
        Assert.AreEqual(request.OperationId, reopened.Request().OperationId);
        Assert.AreEqual(request.Events[0].EventId, reopened.Request().Events[0].EventId);
        Assert.IsNull(journal.ReadPending("other-owner", "runner"));
        try { journal.Prepare("owner", "runner", request with { OperationId = "replacement" }); Assert.Fail("Pending custody must block replacement."); }
        catch (InvalidOperationException) { }
        Assert.AreEqual(original.RequestJson, journal.ReadPending("owner", "runner")!.RequestJson);
    }

    private static void Unavailable<T>(SessionApiResult<T> result, string code)
    {
        Assert.IsNull(result.Payload);
        Assert.AreEqual("unavailable", result.Failure?.Kind);
        Assert.AreEqual(code, result.Failure?.Code);
    }

    private static IEnumerable<Func<Sr5LocalPlayContext, Sr5LocalPlayContext>> ContextChanges()
    {
        yield return c => c with { Owner = c.Owner with { TransitionRevision = c.Owner.TransitionRevision + 1 } };
        yield return c => c with { CharacterId = "another-runner" };
        yield return c => c with { Revision = c.Revision + 1 };
        yield return c => c with { SelectionGeneration = c.SelectionGeneration + 1 };
        yield return c => c with { Appearance = c.Appearance + 1 };
        yield return c => c with { CleanSaved = false };
    }

    private static SessionPatchRequest Request()
    {
        var version = new CharacterVersionReference("runner", "1", "sr5", "runtime");
        return new("overlay", version, [new("original-event", "overlay", version, "device", "owner", 1,
            SessionEventTypes.ResourceSpend, new Dictionary<string, Chummer.Contracts.Rulesets.RulesetCapabilityValue>
            { ["trackerId"] = Sr5LocalPlayActions.Text("edge"), ["amount"] = Sr5LocalPlayActions.Integer(1) }, DateTimeOffset.UnixEpoch)])
            { OperationId = "1234567890abcdef1234567890abcdef" };
    }

    private static SessionDashboardProjection Dashboard(Sr5LocalPlayContext context)
    {
        var version = new CharacterVersionReference(context.CharacterId, context.Revision.ToString(), "sr5", context.RuntimeFingerprint);
        var trackers = new[] { "physical", "stun" }.Select(id => new TrackerSnapshot(new TrackerDefinition(id,
            TrackerCategories.Condition, id, 0, 0, 10, []), 0)).ToArray();
        var overlay = new SessionOverlaySnapshot("overlay", version, trackers, [], [], [], new("local", 0, null))
        { Play = new("", "", new([], [], null, null, null, null, null, null, null), null, [], [],
            [new("initiative-authority-unavailable", "initiative", "Unavailable in this focused fixture")]) };
        var bundle = new SessionRuntimeBundle("local", version, "test", DateTimeOffset.UnixEpoch, "", [], [],
            new Dictionary<string, string>()) { ProjectionOnly = true };
        return new("overlay", version, context.RuntimeFingerprint, overlay, bundle, [], [], [], [], []);
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "sr5-local-play-consumer-" + Guid.NewGuid().ToString("N"));
        public Sr5LocalPlayContext Context { get; set; } = new(new LocalOwnerContextAccessor().Capture(), "runner", 1, "runtime", 1, 1, true);
        public ProjectionClient Client { get; } = new();
        public Sr5LocalPlayPresenter Presenter { get; }
        private readonly SemaphoreSlim mutations = new(1, 1);
        public int RuntimeReads { get; private set; }
        public Fixture()
        {
            System.IO.Directory.CreateDirectory(Directory);
            Presenter = new(Client, new(Directory), () => Context, mutations, () => Task.CompletedTask,
                _ => { RuntimeReads++; return true; });
        }
        public void Dispose() { mutations.Dispose(); System.IO.Directory.Delete(Directory, true); }
    }

    private sealed class ProjectionClient : LegacyClient, ISessionClient
    {
        public bool SupportsDurableLocalPlay => true;
        public int ProjectionCalls { get; private set; }
        public Action? BeforeReturn { get; set; }
        public SessionApiResult<SessionDashboardProjection> Result { get; set; }
            = SessionApiResult<SessionDashboardProjection>.Failed(SessionPlayFailures.Invalid(Missing));
        public Task<SessionApiResult<SessionDashboardProjection>> GetLocalCharacterProjectionAsync(OwnerContextStamp owner, string characterId, CancellationToken ct)
        { ProjectionCalls++; BeforeReturn?.Invoke(); return Task.FromResult(Result); }
    }

    private sealed class UnguardedClient : LegacyClient, ISessionClient
    {
        public int LocalApplyCalls { get; private set; }
        public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyLocalCharacterPatchesAsync(OwnerContextStamp owner, string id, SessionPatchRequest request, CancellationToken ct)
        { LocalApplyCalls++; throw new AssertFailedException("Unguarded dispatch is forbidden."); }
    }

    private sealed class LeaseService : LegacyService, ISessionService
    {
        public OwnerContextStamp Owner { get; private set; }
        public IOwnerContextLeaseAccessor? Owners { get; private set; }
        public string? Character { get; private set; }
        public SessionPatchRequest? Request { get; private set; }
        public int ProjectionCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public SessionApiResult<SessionDashboardProjection> GetCharacterProjectionWithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease, string characterId)
        {
            Assert.IsNotNull(lease); Owner = owner; Owners = owners; Character = characterId; ProjectionCalls++;
            return SessionApiResult<SessionDashboardProjection>.Failed(SessionPlayFailures.Invalid(Missing));
        }
        public SessionApiResult<SessionOverlaySnapshot> ApplyCharacterPatchesWithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease, string characterId, SessionPatchRequest request)
        {
            Assert.IsNotNull(lease); Owner = owner; Request = request; ApplyCalls++;
            return SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Unavailable("fixture-no-apply"));
        }
    }

    private class LegacyClient : ISessionClient
    {
        public int GenericCalls { get; private set; }
        private T Unexpected<T>() { GenericCalls++; throw new AssertFailedException("Legacy dispatch must not be used by local Play."); }
        public Task<SessionApiResult<SessionCharacterCatalog>> ListCharactersAsync(CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionCharacterCatalog>>>();
        public Task<SessionApiResult<SessionDashboardProjection>> GetCharacterProjectionAsync(string characterId, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionDashboardProjection>>>();
        public Task<SessionApiResult<SessionOverlaySnapshot>> ApplyCharacterPatchesAsync(string characterId, SessionPatchRequest request, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionOverlaySnapshot>>>();
        public Task<SessionApiResult<SessionSyncReceipt>> SyncCharacterLedgerAsync(string characterId, SessionSyncBatch batch, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionSyncReceipt>>>();
        public Task<SessionApiResult<SessionProfileCatalog>> ListProfilesAsync(CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionProfileCatalog>>>();
        public Task<SessionApiResult<SessionRuntimeStatusProjection>> GetRuntimeStateAsync(string characterId, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionRuntimeStatusProjection>>>();
        public Task<SessionApiResult<SessionRuntimeBundleIssueReceipt>> GetRuntimeBundleAsync(string characterId, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionRuntimeBundleIssueReceipt>>>();
        public Task<SessionApiResult<SessionRuntimeBundleRefreshReceipt>> RefreshRuntimeBundleAsync(string characterId, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionRuntimeBundleRefreshReceipt>>>();
        public Task<SessionApiResult<SessionProfileSelectionReceipt>> SelectProfileAsync(string characterId, SessionProfileSelectionRequest request, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionProfileSelectionReceipt>>>();
        public Task<SessionApiResult<RulePackCatalog>> ListRulePacksAsync(CancellationToken ct) => Unexpected<Task<SessionApiResult<RulePackCatalog>>>();
        public Task<SessionApiResult<SessionOverlaySnapshot>> UpdatePinsAsync(SessionPinUpdateRequest request, CancellationToken ct) => Unexpected<Task<SessionApiResult<SessionOverlaySnapshot>>>();
    }

    private class LegacyService : ISessionService
    {
        public int GenericCalls { get; private set; }
        private T Unexpected<T>() { GenericCalls++; throw new AssertFailedException("Legacy dispatch must not be used by local Play."); }
        public SessionApiResult<SessionCharacterCatalog> ListCharacters(OwnerScope owner) => Unexpected<SessionApiResult<SessionCharacterCatalog>>();
        public SessionApiResult<SessionDashboardProjection> GetCharacterProjection(OwnerScope owner, string characterId) => Unexpected<SessionApiResult<SessionDashboardProjection>>();
        public SessionApiResult<SessionOverlaySnapshot> ApplyCharacterPatches(OwnerScope owner, string characterId, SessionPatchRequest? request) => Unexpected<SessionApiResult<SessionOverlaySnapshot>>();
        public SessionApiResult<SessionSyncReceipt> SyncCharacterLedger(OwnerScope owner, string characterId, SessionSyncBatch? batch) => Unexpected<SessionApiResult<SessionSyncReceipt>>();
        public SessionApiResult<SessionProfileCatalog> ListProfiles(OwnerScope owner) => Unexpected<SessionApiResult<SessionProfileCatalog>>();
        public SessionApiResult<SessionRuntimeStatusProjection> GetRuntimeState(OwnerScope owner, string characterId) => Unexpected<SessionApiResult<SessionRuntimeStatusProjection>>();
        public SessionApiResult<SessionRuntimeBundleIssueReceipt> GetRuntimeBundle(OwnerScope owner, string characterId) => Unexpected<SessionApiResult<SessionRuntimeBundleIssueReceipt>>();
        public SessionApiResult<SessionRuntimeBundleRefreshReceipt> RefreshRuntimeBundle(OwnerScope owner, string characterId) => Unexpected<SessionApiResult<SessionRuntimeBundleRefreshReceipt>>();
        public SessionApiResult<SessionProfileSelectionReceipt> SelectProfile(OwnerScope owner, string characterId, SessionProfileSelectionRequest? request) => Unexpected<SessionApiResult<SessionProfileSelectionReceipt>>();
        public SessionApiResult<RulePackCatalog> ListRulePacks(OwnerScope owner) => Unexpected<SessionApiResult<RulePackCatalog>>();
        public SessionApiResult<SessionOverlaySnapshot> UpdatePins(OwnerScope owner, SessionPinUpdateRequest? request) => Unexpected<SessionApiResult<SessionOverlaySnapshot>>();
    }
}
