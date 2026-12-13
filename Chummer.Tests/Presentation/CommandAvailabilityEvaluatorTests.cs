using Chummer.Contracts.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public class CommandAvailabilityEvaluatorTests
{
    [DataTestMethod]
    [DataRow(RulesetDefaults.Sr5, CharacterCreationBuildMethods.LifeModules, false)]
    [DataRow(RulesetDefaults.Sr6, Sr6CharacterCreationBuildMethods.LifePath, false)]
    [DataRow(RulesetDefaults.Sr5, Sr6CharacterCreationBuildMethods.LifePath, true)]
    [DataRow(RulesetDefaults.Sr6, CharacterCreationBuildMethods.LifeModules, true)]
    [DataRow(RulesetDefaults.Sr5, CharacterCreationBuildMethods.Priority, true)]
    [DataRow(RulesetDefaults.Sr6, Sr6CharacterCreationBuildMethods.Priority, true)]
    public void Standalone_origin_follows_the_active_runners_creation_method(string ruleset, string method, bool enabled)
    {
        var id = new CharacterWorkspaceId("origin-runner");
        var workspace = new OpenWorkspaceState(id, "Runner", "Runner", DateTimeOffset.UtcNow, ruleset);
        var state = CharacterOverviewState.Empty with
        {
            WorkspaceId = id,
            Session = new WorkspaceSessionState(id, [workspace], []),
            Build = new CharacterBuildSection(method, "A", "B", "C", "D", "E", "Mundane", 10, 0, 0, 0, 12, 3)
        };
        var command = new AppCommandDefinition("new_character_origin", "Origin Dossier", "tools", false, true, ruleset);
        var evaluator = new DefaultCommandAvailabilityEvaluator();

        Assert.AreEqual(enabled, evaluator.IsCommandEnabled(command, state));
        Assert.AreEqual(enabled, OverviewCommandPolicy.GetStandaloneOriginDisabledReason(state) is null);
        Assert.IsTrue(evaluator.IsCommandEnabled(command, state with
        {
            Build = state.Build! with { BuildMethod = CharacterCreationBuildMethods.Priority }
        }));
        Assert.IsTrue(evaluator.IsCommandEnabled(command, CharacterOverviewState.Empty));
    }

    [TestMethod]
    public void IsCommandEnabled_requires_open_workspace_when_flagged()
    {
        DefaultCommandAvailabilityEvaluator evaluator = new();
        AppCommandDefinition command = new("save_character", "Save", "file", true, true, RulesetDefaults.Sr5);

        bool withoutWorkspace = evaluator.IsCommandEnabled(command, CharacterOverviewState.Empty);
        bool withWorkspace = evaluator.IsCommandEnabled(
            command,
            CharacterOverviewState.Empty with { WorkspaceId = new CharacterWorkspaceId("ws-1") });

        Assert.IsFalse(withoutWorkspace);
        Assert.IsTrue(withWorkspace);
    }

    [TestMethod]
    public void IsNavigationTabEnabled_honors_enabled_flag()
    {
        DefaultCommandAvailabilityEvaluator evaluator = new();
        NavigationTabDefinition tab = new("tab-skills", "Skills", "skills", "character", true, false, RulesetDefaults.Sr5);

        bool enabled = evaluator.IsNavigationTabEnabled(
            tab,
            CharacterOverviewState.Empty with { WorkspaceId = new CharacterWorkspaceId("ws-1") });

        Assert.IsFalse(enabled);
    }

    [TestMethod]
    public void IsCommandEnabled_keeps_startup_shell_commands_available_without_workspace()
    {
        DefaultCommandAvailabilityEvaluator evaluator = new();
        CharacterOverviewState state = CharacterOverviewState.Empty;

        AppCommandDefinition newCharacter = new("new_character", "New", "file", false, true, RulesetDefaults.Sr5);
        AppCommandDefinition openCharacter = new("open_character", "Open", "file", false, true, RulesetDefaults.Sr5);
        AppCommandDefinition globalSettings = new("global_settings", "Options", "tools", false, true, RulesetDefaults.Sr5);
        AppCommandDefinition reportBug = new("report_bug", "Report Issue", "tools", false, true, RulesetDefaults.Sr5);
        AppCommandDefinition showLoginVideo = new("show_login_video", "Show Matrix Uplink", "help", false, true, RulesetDefaults.Sr5);
        AppCommandDefinition saveCharacter = new("save_character", "Save", "file", true, true, RulesetDefaults.Sr5);

        Assert.IsTrue(evaluator.IsCommandEnabled(newCharacter, state));
        Assert.IsTrue(evaluator.IsCommandEnabled(openCharacter, state));
        Assert.IsTrue(evaluator.IsCommandEnabled(globalSettings, state));
        Assert.IsTrue(evaluator.IsCommandEnabled(reportBug, state));
        Assert.IsTrue(evaluator.IsCommandEnabled(showLoginVideo, state));
        Assert.IsFalse(evaluator.IsCommandEnabled(saveCharacter, state));
    }

    [DataTestMethod]
    [DataRow("xml_editor", false, true)]
    [DataRow("data_exporter", true, false)]
    public void IsCommandEnabled_honors_shared_utility_workspace_gating(string commandId, bool requiresOpenCharacter, bool expectedWhenNoWorkspace)
    {
        DefaultCommandAvailabilityEvaluator evaluator = new();
        AppCommandDefinition command = new(commandId, commandId, "tools", requiresOpenCharacter, true, RulesetDefaults.Sr5);

        bool enabled = evaluator.IsCommandEnabled(command, CharacterOverviewState.Empty);

        Assert.AreEqual(expectedWhenNoWorkspace, enabled);
    }

    [TestMethod]
    public void IsWorkspaceActionEnabled_requires_open_workspace_when_flagged()
    {
        DefaultCommandAvailabilityEvaluator evaluator = new();
        WorkspaceSurfaceActionDefinition action = new(
            Id: "tab-info.summary",
            Label: "Summary",
            TabId: "tab-info",
            Kind: WorkspaceSurfaceActionKind.Summary,
            TargetId: "summary",
            RequiresOpenCharacter: true,
            EnabledByDefault: true,
            RulesetId: RulesetDefaults.Sr5);

        bool withoutWorkspace = evaluator.IsWorkspaceActionEnabled(action, CharacterOverviewState.Empty);
        bool withWorkspace = evaluator.IsWorkspaceActionEnabled(
            action,
            CharacterOverviewState.Empty with { WorkspaceId = new CharacterWorkspaceId("ws-1") });

        Assert.IsFalse(withoutWorkspace);
        Assert.IsTrue(withWorkspace);
    }
}
