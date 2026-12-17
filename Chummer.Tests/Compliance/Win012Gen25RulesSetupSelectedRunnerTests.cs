#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Avalonia;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Rulesets.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

// The Avalonia window's nested projection record is the type under test; the global
// using of Chummer.Contracts.Content exposes a DIFFERENT record with the same name.
using RuleEnvironmentStudioProjection = Chummer.Avalonia.DesktopRuleEnvironmentStudioWindow.RuleEnvironmentStudioProjection;

namespace Chummer.Tests;
/// <summary>
/// WIN-012 gen25 item 1: Rules Setup opens for the selected runner.
/// Two synthetic runners with different names, rulesets and amendments; A first in the
/// list; open from B -> B's rules appear; B's load completing after the switch stays
/// bound to B (projection reads are keyed to the captured selection, not list order).
/// </summary>
[TestClass]
public sealed class Win012Gen25RulesSetupSelectedRunnerTests
{
    [DataTestMethod]
    [DataRow(false, false, 0, false)]
    [DataRow(true, false, 1, false)]
    [DataRow(true, true, 1, true)]
    public async Task Only_a_display_completed_for_the_original_owner_reports_reviewed(
        bool currentAtOpen, bool currentAtClose, int expectedDisplays, bool expectedReview)
    {
        bool current = currentAtOpen;
        int displays = 0;
        bool reviewed = await DesktopRuleEnvironmentStudioWindow.ShowForCurrentOwnerAsync(
            () => current, async () =>
            {
                displays++;
                await Task.Yield();
                current = currentAtClose;
            });

        Assert.AreEqual(expectedDisplays, displays);
        Assert.AreEqual(expectedReview, reviewed);
    }

    private const string RunnerA = "runner-gen25-a";
    private const string RunnerB = "runner-gen25-b";

    private static CharacterRulesSection RulesFor(string edition)
        => new(
            GameEdition: edition,
            Settings: "core",
            GameplayOption: "standard",
            GameplayOptionQualityLimit: 0,
            MaxNuyen: 0,
            MaxKarma: 0,
            ContactMultiplier: 0,
            BannedWareGrades: []);

    private static CharacterBuildSection BuildFor(string buildMethod)
        => new(
            BuildMethod: buildMethod,
            PriorityMetatype: "",
            PriorityAttributes: "",
            PrioritySpecial: "",
            PrioritySkills: "",
            PriorityResources: "",
            PriorityTalent: "",
            SumToTen: 0,
            Special: 0,
            TotalSpecial: 0,
            TotalAttributes: 0,
            ContactPoints: 0,
            ContactPointsUsed: 0);

    private static WorkspaceListItem ItemFor(string id, string name, string rulesetId, int minutesAgo)
        => new(
            Id: new CharacterWorkspaceId(id),
            Summary: new CharacterFileSummary(
                Name: name,
                Alias: name,
                Metatype: "Human",
                BuildMethod: "Priority",
                CreatedVersion: "5",
                AppVersion: "5",
                Karma: 0m,
                Nuyen: 0m,
                Created: true),
            LastUpdatedUtc: DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
            RulesetId: rulesetId,
            HasSavedWorkspace: true,
            ContentRevision: 1,
            SavedRevision: 1);

    [TestMethod]
    public async Task Rules_setup_reads_bind_to_selected_runner_when_list_order_differs()
    {
        // A first in the list (most recently updated), B second.
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        InProcessChummerClientRulesetPluginTests.NoOpWorkspaceService service = new()
        {
            Workspaces = [itemA, itemB],
            RulesByWorkspace = new Dictionary<string, CharacterRulesSection>
            {
                [RunnerA] = RulesFor("SR5-AMEND-A"),
                [RunnerB] = RulesFor("SR5-AMEND-B"),
            },
            BuildByWorkspace = new Dictionary<string, CharacterBuildSection>
            {
                [RunnerA] = BuildFor("Alpha-Build"),
                [RunnerB] = BuildFor("Beta-Build"),
            },
        };
        InProcessChummerClientRulesetPluginTests.StubOwnerContextAccessor owner = new(new OwnerScope("gen25-owner"));
        InProcessChummerClient client = new(service, InProcessChummerClientRulesetPluginTests.CreateRuntimeShellCatalogResolver(), ownerContextAccessor: owner);

        // Open from B (not list-first): the projection must serve B's payload.
        RuleEnvironmentStudioProjection fromB = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerB).ConfigureAwait(true);
        Assert.AreEqual(RunnerB, fromB.WorkspaceId, "projection must bind to the selected runner, not list order");
        StringAssert.Contains(fromB.LifecycleSummary, "Runner Beta");
        StringAssert.Contains(fromB.LifecycleSummary, "Beta-Build");
        StringAssert.Contains(fromB.RulesetId, "sr5-beta");

        // Open with no selection: installation-wide behavior keeps list-first A.
        RuleEnvironmentStudioProjection fromNull = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], null).ConfigureAwait(true);
        Assert.AreEqual(RunnerA, fromNull.WorkspaceId, "no selection must keep installation-wide list-first binding");
        StringAssert.Contains(fromNull.LifecycleSummary, "Runner Alpha");
        Assert.IsFalse(fromNull.ReadNeedsRecovery, "healthy list-first read must not request recovery");
    }

    [TestMethod]
    public async Task Rules_setup_keeps_selected_runner_binding_when_selection_is_unknown()
    {
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        InProcessChummerClientRulesetPluginTests.NoOpWorkspaceService service = new() { Workspaces = [itemA, itemB] };
        InProcessChummerClientRulesetPluginTests.StubOwnerContextAccessor owner = new(new OwnerScope("gen25-owner"));
        InProcessChummerClient client = new(service, InProcessChummerClientRulesetPluginTests.CreateRuntimeShellCatalogResolver(), ownerContextAccessor: owner);

        // Unknown selected id -> fail closed to the no-selection presentation instead of
        // silently showing another runner's rules.
        RuleEnvironmentStudioProjection fromUnknown = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], "runner-gen25-ghost").ConfigureAwait(true);
        Assert.IsNull(fromUnknown.WorkspaceId);
        StringAssert.Contains(fromUnknown.LifecycleSummary, "waiting for a workspace");
    }

    [TestMethod]
    public async Task Rules_setup_binds_bootstrap_and_preview_to_selected_runner_ruleset()
    {
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        InProcessChummerClientRulesetPluginTests.NoOpWorkspaceService service = new()
        {
            Workspaces = [itemA, itemB],
            RulesByWorkspace = new Dictionary<string, CharacterRulesSection>
            {
                [RunnerB] = RulesFor("SR5-AMEND-B"),
            },
            BuildByWorkspace = new Dictionary<string, CharacterBuildSection>
            {
                [RunnerB] = BuildFor("Beta-Build"),
            },
        };
        InProcessChummerClientRulesetPluginTests.StubOwnerContextAccessor owner = new(new OwnerScope("gen25-owner"));
        InProcessChummerClient client = new(service, InProcessChummerClientRulesetPluginTests.CreateRuntimeShellCatalogResolver(), ownerContextAccessor: owner);

        RuleEnvironmentStudioProjection fromB = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerB).ConfigureAwait(true);
        // Bootstrap is queried with B's own ruleset id first.
        StringAssert.Contains(fromB.RulesetId, "beta");
        Assert.AreEqual(RunnerB, fromB.WorkspaceId);
    }

    [TestMethod]
    public async Task Rules_setup_rebinds_when_selection_switches_back_to_first_runner()
    {
        // A first in the list, B second; open from B, then switch back to A.
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        InProcessChummerClientRulesetPluginTests.NoOpWorkspaceService service = new()
        {
            Workspaces = [itemA, itemB],
            RulesByWorkspace = new Dictionary<string, CharacterRulesSection>
            {
                [RunnerA] = RulesFor("SR5-AMEND-A"),
                [RunnerB] = RulesFor("SR5-AMEND-B"),
            },
            BuildByWorkspace = new Dictionary<string, CharacterBuildSection>
            {
                [RunnerA] = BuildFor("Alpha-Build"),
                [RunnerB] = BuildFor("Beta-Build"),
            },
        };
        InProcessChummerClientRulesetPluginTests.StubOwnerContextAccessor owner = new(new OwnerScope("gen25-owner"));
        InProcessChummerClient client = new(service, InProcessChummerClientRulesetPluginTests.CreateRuntimeShellCatalogResolver(), ownerContextAccessor: owner);

        RuleEnvironmentStudioProjection fromB = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerB).ConfigureAwait(true);
        Assert.AreEqual(RunnerB, fromB.WorkspaceId);
        StringAssert.Contains(fromB.LifecycleSummary, "Beta-Build");

        // The A-switch leg: re-open from A after B; A's own rules must reappear.
        RuleEnvironmentStudioProjection fromA = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerA).ConfigureAwait(true);
        Assert.AreEqual(RunnerA, fromA.WorkspaceId, "switching back to A must rebind to A's own payload");
        StringAssert.Contains(fromA.LifecycleSummary, "Runner Alpha");
        StringAssert.Contains(fromA.LifecycleSummary, "Alpha-Build");
        StringAssert.Contains(fromA.RulesetId, "alpha");
    }

    [TestMethod]
    public async Task Rules_setup_stays_bound_to_captured_selection_when_session_focus_switches_mid_load()
    {
        // Race leg: the runner list can change while a projection read is in flight.
        // The window captures the selection before its first await, so a switch during
        // load must NOT re-point the reads; they stay on the captured runner.
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        InProcessChummerClientRulesetPluginTests.NoOpWorkspaceService service = new()
        {
            Workspaces = [itemA, itemB],
            RulesByWorkspace = new Dictionary<string, CharacterRulesSection>
            {
                [RunnerA] = RulesFor("SR5-AMEND-A"),
                [RunnerB] = RulesFor("SR5-AMEND-B"),
            },
            BuildByWorkspace = new Dictionary<string, CharacterBuildSection>
            {
                [RunnerA] = BuildFor("Alpha-Build"),
                [RunnerB] = BuildFor("Beta-Build"),
            },
        };
        InProcessChummerClientRulesetPluginTests.StubOwnerContextAccessor owner = new(new OwnerScope("gen25-owner"));
        InProcessChummerClient client = new(service, InProcessChummerClientRulesetPluginTests.CreateRuntimeShellCatalogResolver(), ownerContextAccessor: owner);

        // Start the projection read bound to B.
        Task<RuleEnvironmentStudioProjection> inFlight = DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerB);
        // While it is in flight, "switch" focus to A by re-invoking with A's id.
        Task<RuleEnvironmentStudioProjection> switched = DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerA);
        RuleEnvironmentStudioProjection[] both = await Task.WhenAll(inFlight, switched).ConfigureAwait(true);
        // Each invocation keeps its own captured selection: no cross-runner bleed-through.
        Assert.AreEqual(RunnerB, both[0].WorkspaceId);
        Assert.AreEqual(RunnerA, both[1].WorkspaceId);
        StringAssert.Contains(both[0].LifecycleSummary, "Beta-Build");
        StringAssert.Contains(both[1].LifecycleSummary, "Alpha-Build");
    }

    [TestMethod]
    public void Lead_workspace_resolution_prefers_selected_id_then_list_order()
    {
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        WorkspaceListItem[] workspaces = [itemA, itemB];

        Assert.AreSame(itemB, DesktopRuleEnvironmentStudioWindow.ResolveLeadWorkspace(workspaces, RunnerB));
        Assert.AreSame(itemA, DesktopRuleEnvironmentStudioWindow.ResolveLeadWorkspace(workspaces, RunnerA));
        Assert.AreSame(itemA, DesktopRuleEnvironmentStudioWindow.ResolveLeadWorkspace(workspaces, null));
        Assert.IsNull(DesktopRuleEnvironmentStudioWindow.ResolveLeadWorkspace(workspaces, "ghost"));
        Assert.IsNull(DesktopRuleEnvironmentStudioWindow.ResolveLeadWorkspace([], null));
    }

    [TestMethod]
    public async Task Rules_setup_flags_actionable_recovery_when_selected_runner_payload_read_fails()
    {
        // B is selected but its package payload is missing: the service double only
        // carries A's rules/build sections, so B's reads throw and the projection
        // must flag actionable recovery while staying bound to B.
        WorkspaceListItem itemA = ItemFor(RunnerA, "Runner Alpha", "sr5-alpha", 5);
        WorkspaceListItem itemB = ItemFor(RunnerB, "Runner Beta", "sr5-beta", 40);
        InProcessChummerClientRulesetPluginTests.NoOpWorkspaceService service = new()
        {
            Workspaces = [itemA, itemB],
            RulesByWorkspace = new Dictionary<string, CharacterRulesSection>
            {
                [RunnerA] = RulesFor("SR5-AMEND-A"),
            },
            BuildByWorkspace = new Dictionary<string, CharacterBuildSection>
            {
                [RunnerA] = BuildFor("Alpha-Build"),
            },
        };
        InProcessChummerClientRulesetPluginTests.StubOwnerContextAccessor owner = new(new OwnerScope("gen25-owner"));
        InProcessChummerClient client = new(service, InProcessChummerClientRulesetPluginTests.CreateRuntimeShellCatalogResolver(), ownerContextAccessor: owner);

        RuleEnvironmentStudioProjection fromB = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], RunnerB).ConfigureAwait(true);
        Assert.AreEqual(RunnerB, fromB.WorkspaceId, "failed payload read must stay bound to the selected runner");
        Assert.IsTrue(fromB.ReadNeedsRecovery, "missing package payload must flag actionable recovery");
        StringAssert.Contains(fromB.LifecycleSummary, "Runner Beta");
        StringAssert.Contains(fromB.LifecycleSummary, "build and rules sections need a refresh");

        // Installation-wide fallback (no selection) stays healthy and recovery-free.
        RuleEnvironmentStudioProjection fromNull = await DesktopRuleEnvironmentStudioWindow
            .ReadBuildExplainProjectionAsync(client, [itemA, itemB], null).ConfigureAwait(true);
        Assert.AreEqual(RunnerA, fromNull.WorkspaceId);
        Assert.IsFalse(fromNull.ReadNeedsRecovery, "healthy payload read must not request recovery");
    }
}
