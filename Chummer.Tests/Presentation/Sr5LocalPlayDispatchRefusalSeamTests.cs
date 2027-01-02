using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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

// Gen56 item 2: CHUMMER_DESKTOP_SR5_PLAY_DISPATCH_REFUSAL must force a conflict
// ONLY in explicit test composition. Ordinary composition ignores the variable
// even when it is exported with value 1, and every owner / current-view /
// pending-operation check survives the restriction.
[TestClass]
public sealed class Sr5LocalPlayDispatchRefusalSeamTests
{
    private const string SeamVariable = "CHUMMER_DESKTOP_SR5_PLAY_DISPATCH_REFUSAL";

    [TestMethod]
    public async Task Ordinary_composition_ignores_dispatch_refusal_variable_even_when_set_to_1()
    {
        var ambient = Environment.GetEnvironmentVariable(SeamVariable);
        Environment.SetEnvironmentVariable(SeamVariable, "1");
        try
        {
            var owners = new LocalOwnerContextAccessor();
            var owner = owners.Capture();
            var service = new CountingService();
            ISessionClient client = new InProcessSessionClient(service, owners);
            var request = Request();

            var dispatched = await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => true, default);
            Assert.AreNotEqual("qa-dispatch-refused", dispatched.Failure?.Code,
                "Ordinary composition must not refuse the dispatch when the variable is set.");
            Assert.AreEqual(1, service.ApplyCalls,
                "Ordinary composition must reach the service despite the environment variable.");
            Assert.AreSame(request, service.AppliedRequest);
            Assert.AreEqual(owner, service.Owner);

            var stale = await client.ApplyLocalCharacterPatchesAsync(owner, "runner", Request(), () => false, default);
            Assert.AreEqual("native-view-changed", stale.Failure?.Code,
                "The stale-selection guard must survive the seam restriction in ordinary composition.");
            Assert.AreEqual(1, service.ApplyCalls);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SeamVariable, ambient);
        }
    }

    [TestMethod]
    public async Task Explicit_test_composition_fires_the_seam_before_owner_and_current_view_checks()
    {
        var ambient = Environment.GetEnvironmentVariable(SeamVariable);
        Environment.SetEnvironmentVariable(SeamVariable, "1");
        try
        {
            var owners = new LocalOwnerContextAccessor();
            var owner = owners.Capture();
            var service = new CountingService();
            ISessionClient client = new InProcessSessionClient(service, owners, null, allowTestDispatchRefusalSeam: true);
            var request = Request();

            var refused = await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => false, default);
            Assert.AreEqual("qa-dispatch-refused", refused.Failure?.Code,
                "Explicit test composition must refuse the dispatch when the variable is set.");
            Assert.AreEqual(0, service.ApplyCalls,
                "The seam fires before the owner lease and current-view checks.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(SeamVariable, ambient);
        }
    }

    [TestMethod]
    public async Task Explicit_test_composition_without_the_variable_dispatches_normally_and_preserves_guards()
    {
        var ambient = Environment.GetEnvironmentVariable(SeamVariable);
        Environment.SetEnvironmentVariable(SeamVariable, null);
        try
        {
            var owners = new LocalOwnerContextAccessor();
            var owner = owners.Capture();
            var service = new CountingService();
            ISessionClient client = new InProcessSessionClient(service, owners, null, allowTestDispatchRefusalSeam: true);
            var request = Request();

            var stale = await client.ApplyLocalCharacterPatchesAsync(owner, "runner", Request(), () => false, default);
            Assert.AreEqual("native-view-changed", stale.Failure?.Code,
                "The stale-selection guard must survive the seam change in explicit test composition.");
            Assert.AreEqual(0, service.ApplyCalls);

            var dispatched = await client.ApplyLocalCharacterPatchesAsync(owner, "runner", request, () => true, default);
            Assert.AreNotEqual("qa-dispatch-refused", dispatched.Failure?.Code,
                "Explicit test composition without the variable must dispatch normally.");
            Assert.AreEqual(1, service.ApplyCalls);
            Assert.AreSame(request, service.AppliedRequest);
            Assert.AreEqual(owner, service.Owner);

            try
            {
                await client.ApplyLocalCharacterPatchesAsync(
                    owner with { TransitionRevision = owner.TransitionRevision + 1 },
                    "runner", Request(), () => true, default);
                Assert.Fail("A stale owner must not reach the service.");
            }
            catch (InvalidOperationException)
            {
            }
            Assert.AreEqual(1, service.ApplyCalls,
                "The owner check must remain ahead of the service boundary.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(SeamVariable, ambient);
        }
    }

    [TestMethod]
    public void Count_pinned_constructor_shapes_still_resolve()
    {
        Assert.IsNotNull(typeof(InProcessSessionClient).GetConstructor(
            [typeof(ISessionService), typeof(IOwnerContextAccessor)]));
        Assert.IsNotNull(typeof(InProcessSessionClient).GetConstructor(
            [typeof(ISessionService), typeof(IOwnerContextAccessor), typeof(DurableSessionPlayService)]));
    }

    private static SessionPatchRequest Request()
    {
        var version = new CharacterVersionReference("runner", "1", "sr5", "runtime");
        return new("overlay", version, [new("original-event", "overlay", version, "device", "owner", 1,
            SessionEventTypes.ResourceSpend, new Dictionary<string, Chummer.Contracts.Rulesets.RulesetCapabilityValue>
            { ["trackerId"] = Sr5LocalPlayActions.Text("edge"), ["amount"] = Sr5LocalPlayActions.Integer(1) }, DateTimeOffset.UnixEpoch)])
            { OperationId = "1234567890abcdef1234567890abcdef" };
    }

    private class SeamLegacyService : ISessionService
    {
        public int GenericCalls { get; private set; }
        private T Unexpected<T>() { GenericCalls++; throw new AssertFailedException("Legacy dispatch must not be used by the seam tests."); }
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

    private sealed class CountingService : SeamLegacyService, ISessionService
    {
        public OwnerContextStamp Owner { get; private set; }
        public IOwnerContextLeaseAccessor? Owners { get; private set; }
        public SessionPatchRequest? AppliedRequest { get; private set; }
        public int ApplyCalls { get; private set; }
        public SessionApiResult<SessionDashboardProjection> GetCharacterProjectionWithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease, string characterId)
        {
            Assert.IsNotNull(lease);
            return SessionApiResult<SessionDashboardProjection>.Failed(SessionPlayFailures.Invalid("seam-fixture-no-projection"));
        }
        public SessionApiResult<SessionOverlaySnapshot> ApplyCharacterPatchesWithOwnerLease(IOwnerContextLeaseAccessor owners, OwnerContextStamp owner, IOwnerContextLease lease, string characterId, SessionPatchRequest request)
        {
            Assert.IsNotNull(lease);
            Owner = owner;
            Owners = owners;
            AppliedRequest = request;
            ApplyCalls++;
            return SessionApiResult<SessionOverlaySnapshot>.Failed(SessionPlayFailures.Unavailable("seam-fixture-no-apply"));
        }
    }
}
