using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Infrastructure.Owners;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;


namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class Sr6LocalPlayAdmissionTests
{
    private static OwnerContextStamp TestOwner() =>
        new(new LocalOwnerContextAccessor().Capture().Owner, "test-authority", 0);

    private static Sr5LocalPlayContext Context(string rulesetId, string fingerprint = "fp-1") => new(
        Owner: TestOwner(),
        CharacterId: "runner",
        Revision: 2,
        RuntimeFingerprint: fingerprint,
        SelectionGeneration: 1,
        Appearance: 2,
        CleanSaved: true,
        RulesetId: rulesetId);

    private static CharacterVersionReference Version(Sr5LocalPlayContext context) =>
        new(context.CharacterId, context.Revision.ToString(CultureInfo.InvariantCulture), context.RulesetId, context.RuntimeFingerprint);

    private static SessionOverlaySnapshot Overlay(Sr5LocalPlayContext context)
    {
        var version = Version(context);
        var trackers = new[] { "physical", "stun" }.Select(id => new TrackerSnapshot(new TrackerDefinition(id,
            TrackerCategories.Condition, id, 0, 0, 10, []), 0)).ToArray();
        var overlay = new SessionOverlaySnapshot("overlay", version, trackers, [], [], [], new("local", 0, null))
        {
            Play = new("", "", new([], [], null, null, null, null, null, null, null), null, [], [],
                [new("initiative-authority-unavailable", "initiative", "Core durable-play authority refuses non-SR5 in this focused fixture")])
        };
        return overlay;
    }


    // Gen45 item 4 (T108): SR5-only operations must not project for SR6 runners.
    [TestMethod]
    public void Project_keeps_sr5_only_operations_off_sr6_snapshots()
    {
        var sr5Base = Overlay(Context("sr5"));
        // Active turn tracking: initiative-end is offered only when the ruleset is SR5.
        var sr5Active = sr5Base with
        {
            Play = sr5Base.Play! with { InitiativeScore = 3, InitiativeMode = CharacterInitiativeMode.Physical }
        };
        var sr5Actions = Sr5LocalPlayActions.Project(sr5Active);
        Assert.IsTrue(sr5Actions.Any(a => a.Id == "initiative-end"),
            "SR5 runners keep the initiative-end operation when turn tracking is active.");

        var sr6Active = sr5Active with
        {
            BaseCharacterVersion = sr5Active.BaseCharacterVersion with { RulesetId = "sr6" }
        };
        var sr6Actions = Sr5LocalPlayActions.Project(sr6Active);
        Assert.IsFalse(sr6Actions.Any(a => a.Id == "initiative-end"),
            "The same active turn tracking must NOT offer initiative-end for an SR6 runner (SR5-only operation).");
        Assert.IsFalse(sr6Actions.Any(a => a.EventType == SessionPlayEventTypes.InitiativeEnd),
            "No SR5-only event type may project for an SR6 runner.");
    }

    [TestMethod]
    public async System.Threading.Tasks.Task Pending_request_cannot_cross_editions_with_matching_owner_revision_and_fingerprint()
    {
        using var f = new Sr5LocalPlayPresenterIsolationTests.Fixture();
        var original = f.Context;
        var pending = f.PrepareNote();
        await f.Presenter.LoadAsync(default);
        Assert.AreEqual(pending.OperationId, f.Presenter.Screen.Pending?.OperationId);

        f.Context = original with { RulesetId = "sr6" };
        Assert.IsNull(f.Presenter.Screen.Pending);
        await f.Presenter.LoadAsync(default);
        await f.Presenter.RecoverAsync(default);
        await f.Presenter.ResumeOriginalAsync(default);
        Assert.IsNull(f.Presenter.Screen.Pending);
        Assert.IsNull(f.Presenter.Screen.Frame);
        Assert.IsFalse(f.Presenter.Screen.MayResumeOriginal);
        Assert.AreEqual(0, f.Client.InspectionCalls);
        Assert.AreEqual(0, f.Client.RecoveryCalls);
        Assert.AreEqual(0, f.Client.ApplyCalls);

        f.Context = original;
        f.Reopen();
        await f.Presenter.LoadAsync(default);
        Assert.AreEqual(pending.OperationId, f.Presenter.Screen.Pending?.OperationId);
        Assert.AreEqual(pending.RequestSha256, f.Presenter.Screen.Pending?.RequestSha256);
    }
}
