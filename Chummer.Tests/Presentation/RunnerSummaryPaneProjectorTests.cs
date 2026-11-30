#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using Chummer.Avalonia;
using Chummer.Avalonia.Controls;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

/// <summary>
/// WIN-012 T1127: the runner summary pane must track the ACTIVE runner
/// (creation draft vs career runner) regardless of which section or document
/// tab the operator is viewing, and must deactivate when no runner is active.
/// Pure projection tests — no Avalonia headless session required.
/// </summary>
[TestClass]
public sealed class RunnerSummaryPaneProjectorTests
{
    private static CharacterOverviewState BuildState(
        CharacterProfileSection? profile,
        CharacterProgressSection? progress,
        OpenWorkspaceState? activeWorkspace,
        string? activeSectionJson)
    {
        WorkspaceSessionState session = activeWorkspace is null
            ? WorkspaceSessionState.Empty
            : new WorkspaceSessionState(
                ActiveWorkspaceId: activeWorkspace.Id,
                OpenWorkspaces: [activeWorkspace],
                RecentWorkspaceIds: []);

        return CharacterOverviewState.Empty with
        {
            Session = session,
            WorkspaceId = activeWorkspace?.Id,
            OpenWorkspaces = session.OpenWorkspaces,
            Profile = profile,
            Progress = progress,
            ActiveSectionJson = activeSectionJson,
        };
    }

    private static OpenWorkspaceState Workspace(string id, string name, string rulesetId) => new(
        Id: new CharacterWorkspaceId(id),
        Name: name,
        Alias: "sledge-workspace",
        LastOpenedUtc: DateTimeOffset.UtcNow,
        RulesetId: rulesetId,
        HasSavedWorkspace: true);

    private static CharacterProfileSection Profile(string name, string buildMethod) => new(
        Name: name,
        Alias: "Sledge",
        PlayerName: "tester",
        Metatype: "Human",
        Metavariant: string.Empty,
        Sex: "M",
        Age: "28",
        Height: "180cm",
        Weight: "80kg",
        Hair: "Black",
        Eyes: "Brown",
        Skin: "Tan",
        Concept: "Street Samurai",
        Description: "Made man",
        Background: "Back-alley surgeon",
        CreatedVersion: "5",
        AppVersion: "1.0",
        BuildMethod: buildMethod,
        GameplayOption: "Standard",
        Created: true,
        Adept: false,
        Magician: false,
        Technomancer: false,
        AI: false,
        MainMugshotIndex: 0,
        MugshotCount: 0);

    private static CharacterProgressSection Progress() => new(
        Karma: 50m,
        Nuyen: 12500m,
        StartingNuyen: 6000m,
        StreetCred: 2,
        Notoriety: 0,
        PublicAwareness: 1,
        BurntStreetCred: 0,
        BuildKarma: 755,
        TotalAttributes: 0,
        TotalSpecial: 0,
        PhysicalCmFilled: 0,
        StunCmFilled: 0,
        TotalEssence: 6.0m,
        InitiateGrade: 0,
        SubmersionGrade: 0,
        MagEnabled: false,
        ResEnabled: false,
        DepEnabled: false);

    private const string CareerFooter = "Career runner · summary tracks the active workspace";
    private const string DraftFooter = "Creation draft · summary tracks the active draft";

    [TestMethod]
    public void EmptyStateHasNoRunner()
    {
        RunnerSummaryPaneState summary = RunnerSummaryPaneProjector.Project(
            CharacterOverviewState.Empty, activeRulesetId: null);

        Assert.IsFalse(summary.HasRunner);
        Assert.AreEqual(RunnerSummaryPaneState.Empty, summary);
    }

    [TestMethod]
    public void CareerRunnerTracksIdentityAndBalances()
    {
        CharacterOverviewState state = BuildState(
            Profile("Jane Doe", "Standard Priority"),
            Progress(),
            Workspace("ws-1", "Jane Doe", "sr6"),
            activeSectionJson: null);

        RunnerSummaryPaneState summary = RunnerSummaryPaneProjector.Project(state, "sr6");

        Assert.IsTrue(summary.HasRunner);
        Assert.IsFalse(summary.IsCreationDraft);
        Assert.AreEqual("Jane Doe", summary.Title);

        RunnerSummaryPaneGroup identity = summary.Groups.Single(g => g.Heading == "Identity");
        Assert.AreEqual("Jane Doe", identity.Facts.Single(f => f.Label == "Name").Value);

        RunnerSummaryPaneGroup resources = summary.Groups.Single(g => g.Heading == "Resources");
        Assert.AreEqual("¥12,500", resources.Facts.Single(f => f.Label == "Nuyen").Value);
        Assert.AreEqual("50", resources.Facts.Single(f => f.Label == "Karma").Value);
        Assert.AreEqual("2", resources.Facts.Single(f => f.Label == "Street Cred").Value);

        Assert.AreEqual(CareerFooter, summary.FooterText);
    }

    [TestMethod]
    public void SummaryTracksActiveRunnerAcrossSectionNavigation()
    {
        CharacterProfileSection profile = Profile("Jane Doe", "Standard Priority");
        CharacterProgressSection progress = Progress();

        CharacterOverviewState attributesSection = BuildState(
            profile, progress, Workspace("ws-1", "Jane Doe", "sr6"),
            activeSectionJson: "{\"section\":\"attributes\",\"totalAttributes\":33}");

        CharacterOverviewState gearSection = BuildState(
            profile, progress, Workspace("ws-1", "Jane Doe", "sr6"),
            activeSectionJson: null);

        RunnerSummaryPaneState atAttributes = RunnerSummaryPaneProjector.Project(attributesSection, "sr6");
        RunnerSummaryPaneState atGear = RunnerSummaryPaneProjector.Project(gearSection, "sr6");

        Assert.IsTrue(atAttributes.HasRunner);
        Assert.IsTrue(atGear.HasRunner);
        Assert.AreEqual(atAttributes.Title, atGear.Title, "title must not depend on the open section");

        string nuyenAtAttributes = atAttributes.Groups.Single(g => g.Heading == "Resources").Facts
            .Single(f => f.Label == "Nuyen").Value;
        string nuyenAtGear = atGear.Groups.Single(g => g.Heading == "Resources").Facts
            .Single(f => f.Label == "Nuyen").Value;
        Assert.AreEqual(nuyenAtAttributes, nuyenAtGear,
            "balances must track the active runner across section navigation");

        Assert.IsTrue(atAttributes.Groups.Single(g => g.Heading == "Build").Facts
            .Any(f => f.Label == "Attributes" && f.Value == "33"),
            "section JSON should supplement build facts when present");
        Assert.IsTrue(atGear.Groups.Single(g => g.Heading == "Build").Facts
            .Any(f => f.Label == "Attributes" && f.Value == "0"),
            "runner-level fallback (progress.TotalAttributes) applies without section JSON");
    }

    [TestMethod]
    public void CreationDraftDetectedByCreatedFlag()
    {
        CharacterProfileSection draft = Profile("Draft Runner", "Standard Priority") with { Created = false };

        CharacterOverviewState state = BuildState(
            draft, Progress(), Workspace("ws-2", "Draft Runner", "sr6"),
            activeSectionJson: null);

        RunnerSummaryPaneState summary = RunnerSummaryPaneProjector.Project(state, "sr6");

        Assert.IsTrue(summary.HasRunner);
        Assert.IsTrue(summary.IsCreationDraft);
        Assert.AreEqual(DraftFooter, summary.FooterText);
    }

    [TestMethod]
    public void WorkspaceWithoutProfileStillShowsRunner()
    {
        CharacterOverviewState state = BuildState(
            profile: null, progress: null, Workspace("ws-3", "Unloaded", "sr6"),
            activeSectionJson: null);

        RunnerSummaryPaneState summary = RunnerSummaryPaneProjector.Project(state, "sr6");

        Assert.IsTrue(summary.HasRunner, "an open workspace is a runner for pane purposes");
        RunnerSummaryPaneGroup identity = summary.Groups.Single(g => g.Heading == "Identity");
        Assert.AreEqual("(unnamed)", identity.Facts.Single(f => f.Label == "Name").Value);
    }
}
