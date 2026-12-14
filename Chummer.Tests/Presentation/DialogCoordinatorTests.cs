#nullable enable annotations

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Reflection;
using System.Xml.Linq;
using Chummer.Contracts.Api;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public class DialogCoordinatorTests
{
    [TestMethod]
    public async Task CoordinateAsync_save_global_settings_updates_preferences_and_closes_dialog()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.global_settings",
                Title: "Global Settings",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("globalUiScale", "UI Scale", "125", "100"),
                    new DesktopDialogField("globalTheme", "Theme", "dark-steel", "chummer"),
                    new DesktopDialogField("globalLanguage", "Language", "de-de", "en-us"),
                    new DesktopDialogField("globalSheetLanguage", "Sheet Language", "fr-fr", "en-us"),
                    new DesktopDialogField("globalCompactMode", "Compact", "true", "false"),
                    new DesktopDialogField("globalHideMasterIndex", "Hide Master Index", "true", "false", InputType: "checkbox"),
                    new DesktopDialogField("globalAnalyticsOptOut", "Disable anonymous analytics", "true", "false", InputType: "checkbox"),
                    new DesktopDialogField("globalDisableAiFeatures", "Hide helper buttons", "true", "false", InputType: "checkbox")
                ],
                Actions:
                [
                    new DesktopDialogAction("save", "Save", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("save", context, CancellationToken.None);

        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual(125, published.Preferences.UiScalePercent);
        Assert.AreEqual("dark-steel", published.Preferences.Theme);
        Assert.AreEqual("de-de", published.Preferences.Language);
        Assert.AreEqual("fr-fr", published.Preferences.SheetLanguage);
        Assert.IsTrue(published.Preferences.CompactMode);
        Assert.IsTrue(published.Preferences.HideMasterIndex);
        Assert.IsFalse(published.Preferences.AnalyticsOptIn);
        Assert.IsTrue(published.Preferences.DisableAiFeatures);
        StringAssert.Contains(published.Notice ?? string.Empty, "Chummer");
        Assert.IsFalse(
            (published.Notice ?? string.Empty).Contains("desktop head", StringComparison.OrdinalIgnoreCase),
            "The settings dialog should not expose internal desktop-head vocabulary.");
    }

    [TestMethod]
    public async Task CoordinateAsync_save_global_settings_accepts_legacy_analytics_opt_in_field()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.global_settings",
                Title: "Global Settings",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("globalAnalyticsOptIn", "Share anonymous desktop usage", "false", "false", InputType: "checkbox")
                ],
                Actions:
                [
                    new DesktopDialogAction("save", "Save", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("save", context, CancellationToken.None);

        Assert.IsFalse(published.Preferences.AnalyticsOptIn);
    }

    [TestMethod]
    public async Task CoordinateAsync_save_global_settings_falls_back_to_english_for_unsupported_locale()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.global_settings",
                Title: "Global Settings",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("globalUiScale", "UI Scale", "100", "100"),
                    new DesktopDialogField("globalTheme", "Theme", "classic", "classic"),
                    new DesktopDialogField("globalLanguage", "Language", "es-es", "en-us"),
                    new DesktopDialogField("globalCompactMode", "Compact", "false", "false")
                ],
                Actions:
                [
                    new DesktopDialogAction("save", "Save", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("save", context, CancellationToken.None);

        Assert.AreEqual(DesktopLocalizationCatalog.DefaultLanguage, published.Preferences.Language);
    }

    [TestMethod]
    public async Task DispatchAsync_blocks_ai_feature_commands_when_global_ai_features_are_hidden()
    {
        OverviewCommandDispatcher dispatcher = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default with { DisableAiFeatures = true }
        };

        OverviewCommandExecutionContext context = new(
            State: published,
            CurrentWorkspace: null,
            DialogFactory: new DesktopDialogFactory(),
            Publish: state => published = state,
            GetShellBootstrapAsync: static (_, _) => throw new InvalidOperationException("AI gate should block before shell bootstrap."),
            GetRuntimeInspectorProfileAsync: static (_, _, _) => throw new InvalidOperationException("Optional-tool gate should block before runtime inspection."),
            GetMasterIndexAsync: static _ => throw new InvalidOperationException("Optional-tool gate should block before master index."),
            GetTranslatorLanguagesAsync: static _ => throw new InvalidOperationException("Optional-tool gate should block before translator languages."),
            SaveAsync: static _ => throw new InvalidOperationException("Optional-tool gate should block before save."),
            DownloadAsync: static _ => throw new InvalidOperationException("Optional-tool gate should block before download."),
            PrintAsync: static _ => throw new InvalidOperationException("Optional-tool gate should block before print."),
            ImportAsync: static (_, _) => throw new InvalidOperationException("Optional-tool gate should block before import."),
            LoadAsync: static (_, _) => throw new InvalidOperationException("Optional-tool gate should block before load."),
            CreateResetState: static (_, _) => throw new InvalidOperationException("Optional-tool gate should block before reset."),
            CloseAllAsync: static (_, _) => throw new InvalidOperationException("Optional-tool gate should block before close all."),
            CloseWorkspaceAsync: static (_, _) => throw new InvalidOperationException("Optional-tool gate should block before close workspace."));

        await dispatcher.DispatchAsync(DesktopAliceAssistant.CommandId, context, CancellationToken.None);

        Assert.IsNull(published.ActiveDialog);
        StringAssert.Contains(published.Notice ?? string.Empty, "Helper buttons are hidden");
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_metadata_calls_update_delegate_and_closes_dialog_on_success()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.workspace.metadata",
                Title: "Metadata",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("metadataName", "Name", "  Neo  ", string.Empty),
                    new DesktopDialogField("metadataAlias", "Alias", "  One  ", string.Empty),
                    new DesktopDialogField("metadataNotes", "Notes", "Runner", string.Empty, IsMultiline: true)
                ],
                Actions:
                [
                    new DesktopDialogAction("apply_metadata", "Apply", true)
                ])
        };

        UpdateWorkspaceMetadata? captured = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: (command, _) =>
            {
                captured = command;
                published = published with { Error = null };
                return Task.CompletedTask;
            },
            GetState: () => published);

        await coordinator.CoordinateAsync("apply_metadata", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual("Neo", captured!.Name);
        Assert.AreEqual("One", captured.Alias);
        Assert.AreEqual("Runner", captured.Notes);
        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("Metadata updated.", published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_metadata_keeps_dialog_open_when_update_sets_error()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.workspace.metadata",
                Title: "Metadata",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("metadataName", "Name", "Neo", string.Empty)
                ],
                Actions:
                [
                    new DesktopDialogAction("apply_metadata", "Apply", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: (_, _) =>
            {
                published = published with { Error = "boom" };
                return Task.CompletedTask;
            },
            GetState: () => published);

        await coordinator.CoordinateAsync("apply_metadata", context, CancellationToken.None);

        Assert.AreEqual("boom", published.Error);
        Assert.IsNotNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_roll_adds_result_field_to_dice_dialog()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.dice_roller",
                Title: "Dice Roller",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("diceMethod", "Method", "Standard", "Standard", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("Standard", "Standard"),
                        new DesktopDialogFieldOption("Large", "Large"),
                        new DesktopDialogFieldOption("ReallyLarge", "Really Large")
                    ]),
                    new DesktopDialogField("diceCount", "Dice", "3", "1"),
                    new DesktopDialogField("diceThreshold", "Threshold", "2", "0"),
                    new DesktopDialogField("diceGremlins", "Gremlins", "0", "0"),
                    new DesktopDialogField("diceRuleOf6", "Rule of 6", "false", "false", InputType: "checkbox"),
                    new DesktopDialogField("diceCinematicGameplay", "Cinematic Gameplay", "false", "false", InputType: "checkbox"),
                    new DesktopDialogField("diceRushJob", "Rush Job", "false", "false", InputType: "checkbox"),
                    new DesktopDialogField("diceVariableGlitch", "Variable Glitch", "false", "false", InputType: "checkbox"),
                    new DesktopDialogField("diceBubbleDie", "Bubble Die", "false", "false", InputType: "checkbox"),
                    new DesktopDialogField("diceResultsSummary", "Results", "Roll dice to see hits, glitches, and the summed total.", "Roll dice to see hits, glitches, and the summed total.", IsReadOnly: true),
                    new DesktopDialogField("diceResultsList", "Roll History", "No rolls yet.", "No rolls yet.", IsReadOnly: true),
                    new DesktopDialogField("diceLastRollState", "Last Roll State", string.Empty, string.Empty, IsReadOnly: true)
                ],
                Actions:
                [
                    new DesktopDialogAction("roll", "Roll", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("roll", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreNotEqual(
            "Roll dice to see hits, glitches, and the summed total.",
            DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "diceResultsSummary"));
        StringAssert.Contains(
            DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "diceResultsList"),
            "Die 1:");
        Assert.IsFalse(string.IsNullOrWhiteSpace(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "diceLastRollState")));
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_preview_builds_supported_surface_proposal()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveSectionId = "skills",
            ActiveDialog = factory.CreateCommandDialog(
                DesktopAliceAssistant.CommandId,
                profile: null,
                DesktopPreferenceState.Default,
                activeSectionJson: null,
                currentWorkspace: new CharacterWorkspaceId("runner-1"),
                rulesetId: RulesetDefaults.Sr5,
                activeSectionId: "skills")
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync(DesktopAliceAssistant.PreviewActionId, context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalSummary"), "Alice suggests");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Add |");
        CollectionAssert.Contains(
            published.ActiveDialog!.Actions.Select(action => action.Id).ToArray(),
            DesktopAliceAssistant.ApplyActionId);
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_preview_on_sr4_surfaces_preview_warning_and_summary()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveSectionId = "skills",
            ActiveDialog = factory.CreateCommandDialog(
                DesktopAliceAssistant.CommandId,
                profile: null,
                DesktopPreferenceState.Default,
                activeSectionJson: null,
                currentWorkspace: new CharacterWorkspaceId("runner-1"),
                rulesetId: RulesetDefaults.Sr4,
                activeSectionId: "skills")
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync(DesktopAliceAssistant.PreviewActionId, context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalSummary"), "SR4");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalWarnings"), "SR4 preview");
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_apply_uses_real_quick_add_path()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        WorkspaceQuickAddRequest? capturedRequest = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveSectionId = "skills",
            ActiveDialog = DesktopAliceAssistant.BuildPreviewDialog(
                factory.CreateCommandDialog(
                    DesktopAliceAssistant.CommandId,
                    profile: null,
                    DesktopPreferenceState.Default,
                    activeSectionJson: null,
                    currentWorkspace: new CharacterWorkspaceId("runner-1"),
                    rulesetId: RulesetDefaults.Sr5,
                    activeSectionId: "skills"),
                CharacterOverviewState.Empty with { ActiveSectionId = "skills" })
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                capturedRequest = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync(DesktopAliceAssistant.ApplyActionId, context, CancellationToken.None);

        Assert.IsNotNull(capturedRequest);
        Assert.AreEqual(WorkspaceQuickAddKinds.Skill, capturedRequest!.Kind);
        Assert.AreEqual("Perception", capturedRequest.Name);
        StringAssert.Contains(published.Notice ?? string.Empty, "Alice added");
        Assert.IsNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_handoff_uses_execute_command_path()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string? capturedCommandId = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveSectionId = "create",
            ActiveDialog = DesktopAliceAssistant.BuildPreviewDialog(
                factory.CreateCommandDialog(
                    DesktopAliceAssistant.CommandId,
                    profile: null,
                    DesktopPreferenceState.Default,
                    activeSectionJson: null,
                    currentWorkspace: null,
                    rulesetId: RulesetDefaults.Sr5,
                    activeSectionId: "create",
                    activeDialogId: "dialog.new_character"),
                CharacterOverviewState.Empty with
                {
                    ActiveSectionId = "create",
                    ActiveDialog = new DesktopDialogState("dialog.new_character", "New Character", null, [], [])
                })
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ExecuteCommandAsync: (commandId, _) =>
            {
                capturedCommandId = commandId;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync(DesktopAliceAssistant.OpenHandoffActionId, context, CancellationToken.None);

        Assert.AreEqual("new_character", capturedCommandId);
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_blank_state_build_help_opens_new_character_without_workspace_error()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string? capturedCommandId = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = DesktopAliceAssistant.BuildPreviewDialog(
                factory.CreateCommandDialog(
                    DesktopAliceAssistant.CommandId,
                    profile: null,
                    DesktopPreferenceState.Default,
                    activeSectionJson: null,
                    currentWorkspace: null,
                    rulesetId: RulesetDefaults.Sr4),
                CharacterOverviewState.Empty)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ExecuteCommandAsync: (commandId, _) =>
            {
                capturedCommandId = commandId;
                return Task.CompletedTask;
            });

        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Complete first-pass character from scratch");
        Assert.IsFalse(
            (DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalWarnings") ?? string.Empty).Contains("Open or create a workspace first", StringComparison.Ordinal),
            "Blank-state ALICE build help must not require an existing workspace.");

        await coordinator.CoordinateAsync(DesktopAliceAssistant.OpenHandoffActionId, context, CancellationToken.None);

        Assert.AreEqual("new_character", capturedCommandId);
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_rules_coach_explains_legality_ware_and_quality_settings()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        DesktopDialogState dialog = factory.CreateCommandDialog(
            DesktopAliceAssistant.CommandId,
            profile: null,
            DesktopPreferenceState.Default,
            activeSectionJson: null,
            currentWorkspace: null,
            rulesetId: RulesetDefaults.Sr4);
        dialog = dialog with
        {
            Fields = dialog.Fields
                .Select(field => field.Id switch
                {
                    "autoAliceConversationMode" => field with { Value = "rules_coach" },
                    "autoAliceGmRequirements" => field with { Value = "Must be magically active and Intelligence 2+." },
                    _ => field
                })
                .ToArray()
        };
        CharacterOverviewState published = CharacterOverviewState.Empty with { ActiveDialog = dialog };
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync(DesktopAliceAssistant.PreviewActionId, context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Strict |");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Standard |");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Ware |");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Qualities |");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalWarnings"), "Intelligence 2+");
    }

    [TestMethod]
    [DataRow(false, "magically_active")]
    [DataRow(true, "magically_active,required_gear")]
    public async Task Alice_review_opens_origin_with_the_same_requirements(bool includeGear, string expectedPreset)
    {
        const string custom = "Köln — 保護者 + 2! Keep ‘Leïla’.";
        var factory = new DesktopDialogFactory();
        var interview = factory.CreateCommandDialog(DesktopAliceAssistant.CommandId, null,
            DesktopPreferenceState.Default, null, null, RulesetDefaults.Sr5);
        var published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default with { DisableAiFeatures = false },
            ActiveDialog = interview with
            {
                Fields = interview.Fields.Select(f => f.Id switch
                {
                    "autoAliceConversationMode" => f with { Value = "origin_dossier" },
                    "autoAliceGmConstraintMagicallyActive" => f with { Value = "true" },
                    "autoAliceGmConstraintRequiredGear" => f with { Value = includeGear ? "true" : "false" },
                    "autoAliceGmRequirements" => f with { Value = custom },
                    _ => f
                }).ToArray()
            }
        };

        var coordinator = new DialogCoordinator();
        var dispatcher = new OverviewCommandDispatcher();
        Task Dispatch(string id, CancellationToken token) => dispatcher.DispatchAsync(id, new(
            State: published, CurrentWorkspace: null, DialogFactory: factory, Publish: state => published = state,
            GetShellBootstrapAsync: (_, _) => throw new InvalidOperationException(),
            GetRuntimeInspectorProfileAsync: (_, _, _) => throw new InvalidOperationException(),
            GetMasterIndexAsync: _ => throw new InvalidOperationException(),
            GetTranslatorLanguagesAsync: _ => throw new InvalidOperationException(),
            SaveAsync: _ => throw new InvalidOperationException(),
            DownloadAsync: _ => throw new InvalidOperationException(),
            PrintAsync: _ => throw new InvalidOperationException(),
            ImportAsync: (_, _) => throw new InvalidOperationException(),
            LoadAsync: (_, _) => throw new InvalidOperationException(),
            CreateResetState: (_, _) => throw new InvalidOperationException(),
            CloseAllAsync: (_, _) => throw new InvalidOperationException(),
            CloseWorkspaceAsync: (_, _) => throw new InvalidOperationException()), token);

        Task Act(string action) => coordinator.CoordinateAsync(action, new(
            State: published, Publish: state => published = state,
            ImportAsync: (_, _) => throw new InvalidOperationException(),
            UpdateMetadataAsync: (_, _) => throw new InvalidOperationException(),
            GetState: () => published, ExecuteCommandAsync: Dispatch), CancellationToken.None);

        await Act(DesktopAliceAssistant.PreviewActionId);
        var reviewed = published;
        await Act(DesktopAliceAssistant.OpenHandoffActionId);
        var wizard = published.ActiveDialog!;
        Assert.AreEqual("dialog.new_character.origin_wizard", wizard.Id);
        var preset = wizard.Fields.Single(field => field.Id == "newCharacterOriginGmConstraintPreset");
        Assert.AreEqual(expectedPreset, preset.Value);
        Assert.IsTrue(preset.Options!.Any(option => option.Value == expectedPreset));
        Assert.AreEqual(expectedPreset, DesktopDialogFieldValueParser.GetValue(wizard, "newCharacterOriginGmRequirementPresetId"));
        Assert.AreEqual(custom, DesktopDialogFieldValueParser.GetValue(wizard, "newCharacterOriginGmRequirements"));
        Assert.AreEqual(custom, DesktopDialogFieldValueParser.GetValue(wizard, "newCharacterOriginGmRequirementsVerbatim"));

        var source = reviewed.ActiveDialog!;
        published = reviewed with
        {
            ActiveDialog = source with
            {
                Fields = source.Fields.Select(f => f.Id == "autoAliceGmRequirements"
                    ? f with { Value = "Edited after review" } : f).ToArray()
            }
        };
        await Act(DesktopAliceAssistant.OpenHandoffActionId);
        Assert.AreEqual(DesktopAliceAssistant.DialogId, published.ActiveDialog!.Id);
        Assert.IsFalse(string.IsNullOrEmpty(published.Error));
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_origin_mode_hands_off_to_origin_dossier_for_finished_or_blank_characters()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string? capturedCommandId = null;
        DesktopDialogState dialog = factory.CreateCommandDialog(
            DesktopAliceAssistant.CommandId,
            profile: null,
            DesktopPreferenceState.Default,
            activeSectionJson: null,
            currentWorkspace: null,
            rulesetId: RulesetDefaults.Sr4);
        dialog = dialog with
        {
            Fields = dialog.Fields
                .Select(field => field.Id switch
                {
                    "autoAliceConversationMode" => field with { Value = "origin_dossier" },
                    "autoAliceArchetype" => field with { Value = "decker" },
                    "autoAliceGmRequirements" => field with { Value = "Must be addicted to an illegal drug; must be magically active; must have Intelligence 2+; GM grants +20000 nuyen and one ware availability exception." },
                    _ => field
                })
                .ToArray()
        };
        CharacterOverviewState published = CharacterOverviewState.Empty with { ActiveDialog = dialog };
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ExecuteCommandAsync: (commandId, _) =>
            {
                capturedCommandId = commandId;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync(DesktopAliceAssistant.PreviewActionId, context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalSummary"), "origin dossier");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges"), "Sheet Changes | none");
        string? proposalChanges = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges");
        string? proposalWarnings = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalWarnings");
        StringAssert.Contains(proposalChanges, "Drug addiction constraint");
        StringAssert.Contains(proposalChanges, "Magical activity constraint");
        StringAssert.Contains(proposalChanges, "Attribute floor");
        StringAssert.Contains(proposalWarnings, "+20000 nuyen");
        StringAssert.Contains(proposalWarnings, "Money grant");
        StringAssert.Contains(proposalWarnings, "Ware or availability exception");
        CollectionAssert.Contains(
            published.ActiveDialog!.Actions.Select(action => action.Id).ToArray(),
            DesktopAliceAssistant.OpenHandoffActionId);

        await coordinator.CoordinateAsync(DesktopAliceAssistant.OpenHandoffActionId, context, CancellationToken.None);

        Assert.AreEqual("new_character_origin", capturedCommandId);
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_origin_gm_constraint_checkboxes_feed_multiple_choice_interpretations()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        DesktopDialogState dialog = factory.CreateCommandDialog(
            DesktopAliceAssistant.CommandId,
            profile: null,
            DesktopPreferenceState.Default,
            activeSectionJson: null,
            currentWorkspace: null,
            rulesetId: RulesetDefaults.Sr4);
        dialog = dialog with
        {
            Fields = dialog.Fields
                .Select(field => field.Id switch
                {
                    "autoAliceConversationMode" => field with { Value = "origin_dossier" },
                    "autoAliceGmConstraintMagicallyActive" => field with { Value = "true" },
                    "autoAliceGmConstraintIntelligenceFloor" => field with { Value = "true" },
                    "autoAliceGmConstraintBonusNuyen" => field with { Value = "true" },
                    _ => field
                })
                .ToArray()
        };
        CharacterOverviewState published = CharacterOverviewState.Empty with { ActiveDialog = dialog };
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync(DesktopAliceAssistant.PreviewActionId, context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        string? proposalChanges = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges");
        string? proposalWarnings = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalWarnings");
        StringAssert.Contains(proposalChanges, "GM Requirements | Must be magically active; Must have Intelligence 2+; Grant +20,000 nuyen");
        StringAssert.Contains(proposalChanges, "Magical activity constraint");
        StringAssert.Contains(proposalChanges, "Attribute floor");
        StringAssert.Contains(proposalWarnings, "Money grant");
        CollectionAssert.Contains(
            published.ActiveDialog!.Fields.Select(field => field.Id).ToArray(),
            "autoAliceGmConstraintMagicallyActive");
        CollectionAssert.Contains(
            published.ActiveDialog!.Fields.Select(field => field.Id).ToArray(),
            "autoAliceGmConstraintRequiredGear");
    }

    [TestMethod]
    public async Task CoordinateAsync_auto_alice_origin_gm_constraint_custom_text_combines_with_checked_preset()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        DesktopDialogState dialog = factory.CreateCommandDialog(
            DesktopAliceAssistant.CommandId,
            profile: null,
            DesktopPreferenceState.Default,
            activeSectionJson: null,
            currentWorkspace: null,
            rulesetId: RulesetDefaults.Sr4);
        dialog = dialog with
        {
            Fields = dialog.Fields
                .Select(field => field.Id switch
                {
                    "autoAliceConversationMode" => field with { Value = "origin_dossier" },
                    "autoAliceGmConstraintMagicallyActive" => field with { Value = "true" },
                    "autoAliceGmRequirements" => field with { Value = "Ban synthcoke specifically" },
                    _ => field
                })
                .ToArray()
        };
        CharacterOverviewState published = CharacterOverviewState.Empty with { ActiveDialog = dialog };
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync(DesktopAliceAssistant.PreviewActionId, context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        string? proposalChanges = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalChanges");
        string? proposalWarnings = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "autoAliceProposalWarnings");
        StringAssert.Contains(proposalChanges, "GM Requirements | Must be magically active; Ban synthcoke specifically");
        StringAssert.Contains(proposalChanges, "Magical activity constraint");
        StringAssert.Contains(proposalWarnings, "Magical activity constraint");
    }

    [TestMethod]
    public async Task CoordinateAsync_create_character_fails_closed_when_ruleset_has_no_bootstrap_authority()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "Nova", "New Character"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Cipher", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr6", "sr5", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("sr5", "SR5"),
                        new DesktopDialogFieldOption("sr6", "SR6")
                    ]),
                    new DesktopDialogField("newCharacterBuildMethod", "Build Method", "Karma", "Priority", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("Priority", "Priority"),
                        new DesktopDialogFieldOption("Karma", "Karma")
                    ]),
                    new DesktopDialogField("newCharacterSetting", "Character Setting", "Core Rulebook", "Core Rulebook"),
                    new DesktopDialogField("newCharacterIgnoreRules", "Ignore Character Creation Rules", "false", "false", InputType: "checkbox")
                ],
                Actions:
                [
                    new DesktopDialogAction("create_character", "Create", true)
                ])
        };

        WorkspaceImportDocument? imported = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (document, _) =>
            {
                imported = document;
                published = published with
                {
                    Error = null,
                    WorkspaceId = new CharacterWorkspaceId("ws-created")
                };
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            // Core-boundary double: the real Core seam (CharacterCreationBootstrapAuthority.
            // TryValidateDocumentShape) rejects every non-SR5 ruleset with RulesetSr5Required
            // before any document exists. The dialog must reach that seam and fail closed on it,
            // not on an earlier UI-side settings gate.
            CreateCharacterBootstrapAsync: static (_, _) => Task.FromResult(
                new CharacterCreationBootstrapResult<CharacterCreationBootstrapReceipt>(
                    CharacterCreationBootstrapOutcomes.Invalid,
                    null,
                    [CharacterCreationBootstrapBlockers.RulesetSr5Required])),
            LoadWorkspaceAsync: static (_, _) => Task.CompletedTask);

        await coordinator.CoordinateAsync("create_character", context, CancellationToken.None);

        Assert.IsNull(imported);
        Assert.AreEqual("dialog.new_character", published.ActiveDialog?.Id);
        StringAssert.Contains(
            published.Error ?? string.Empty,
            CharacterCreationBootstrapBlockers.RulesetSr5Required);
    }

    [TestMethod]
    public async Task CoordinateAsync_create_character_refusal_for_dirty_workspace_keeps_dialog_open_and_publishes_notice()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Session = new WorkspaceSessionState(
                ActiveWorkspaceId: new CharacterWorkspaceId("ws-dirty"),
                OpenWorkspaces:
                [
                    new OpenWorkspaceState(
                        Id: new CharacterWorkspaceId("ws-dirty"),
                        Name: "Paused Runner",
                        Alias: "Nova",
                        LastOpenedUtc: DateTimeOffset.UtcNow,
                        RulesetId: "sr6",
                        ContentRevision: 3,
                        SavedRevision: 2)
                ],
                RecentWorkspaceIds: [new CharacterWorkspaceId("ws-dirty")]),
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "Nova", "New Character"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Cipher", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr6", "sr5", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("sr5", "SR5"),
                        new DesktopDialogFieldOption("sr6", "SR6")
                    ]),
                    new DesktopDialogField("newCharacterBuildMethod", "Build Method", "Karma", "Priority", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("Priority", "Priority"),
                        new DesktopDialogFieldOption("Karma", "Karma")
                    ]),
                    new DesktopDialogField("newCharacterSetting", "Character Setting", "Core Rulebook", "Core Rulebook"),
                    new DesktopDialogField("newCharacterIgnoreRules", "Ignore Character Creation Rules", "false", "false", InputType: "checkbox")
                ],
                Actions:
                [
                    new DesktopDialogAction("create_character", "Create", true)
                ])
        };

        bool bootstrapCalled = false;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            CreateCharacterBootstrapAsync: (_, _) =>
            {
                bootstrapCalled = true;
                return Task.FromResult(new CharacterCreationBootstrapResult<CharacterCreationBootstrapReceipt>(
                    CharacterCreationBootstrapOutcomes.Invalid,
                    null,
                    [CharacterCreationBootstrapBlockers.RulesetSr5Required]));
            },
            LoadWorkspaceAsync: static (_, _) => Task.CompletedTask);

        await coordinator.CoordinateAsync("create_character", context, CancellationToken.None);

        Assert.IsFalse(bootstrapCalled, "refusal must fail closed before the bootstrap seam");
        Assert.AreEqual("dialog.new_character", published.ActiveDialog?.Id);
        StringAssert.Contains(published.Notice ?? string.Empty, "Save or discard local changes");
    }

    [TestMethod]
    public async Task CoordinateAsync_create_character_fails_closed_when_settings_profile_is_not_canonical()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "Nova", "New Character"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Cipher", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr5", "sr5", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("sr5", "SR5"),
                        new DesktopDialogFieldOption("sr6", "SR6")
                    ]),
                    new DesktopDialogField("newCharacterBuildMethod", "Build Method", "Karma", "Priority", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("Priority", "Priority"),
                        new DesktopDialogFieldOption("Karma", "Karma")
                    ]),
                    new DesktopDialogField("newCharacterSetting", "Character Setting", "Street Rules", "Core Rulebook"),
                    new DesktopDialogField("newCharacterIgnoreRules", "Ignore Character Creation Rules", "false", "false", InputType: "checkbox")
                ],
                Actions:
                [
                    new DesktopDialogAction("create_character", "Create", true)
                ])
        };

        bool createCalled = false;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            CreateCharacterBootstrapAsync: (_, _) =>
            {
                createCalled = true;
                return Task.FromResult(
                    new CharacterCreationBootstrapResult<CharacterCreationBootstrapReceipt>(
                        CharacterCreationBootstrapOutcomes.Success,
                        null,
                        []));
            },
            LoadWorkspaceAsync: static (_, _) => Task.CompletedTask);

        await coordinator.CoordinateAsync("create_character", context, CancellationToken.None);

        Assert.IsFalse(createCalled);
        Assert.AreEqual("dialog.new_character", published.ActiveDialog?.Id);
        StringAssert.Contains(
            published.Error ?? string.Empty,
            CharacterCreationBootstrapBlockers.SettingsProfileInvalid);
    }

    [TestMethod]
    public async Task CoordinateAsync_create_character_fails_closed_when_ignore_rules_is_set()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "Nova", "New Character"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Cipher", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr5", "sr5", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("sr5", "SR5"),
                        new DesktopDialogFieldOption("sr6", "SR6")
                    ]),
                    new DesktopDialogField("newCharacterBuildMethod", "Build Method", "Karma", "Priority", InputType: "select", Options:
                    [
                        new DesktopDialogFieldOption("Priority", "Priority"),
                        new DesktopDialogFieldOption("Karma", "Karma")
                    ]),
                    new DesktopDialogField("newCharacterSetting", "Character Setting", "Core Rulebook", "Core Rulebook"),
                    new DesktopDialogField("newCharacterIgnoreRules", "Ignore Character Creation Rules", "true", "false", InputType: "checkbox")
                ],
                Actions:
                [
                    new DesktopDialogAction("create_character", "Create", true)
                ])
        };

        bool createCalled = false;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            CreateCharacterBootstrapAsync: (_, _) =>
            {
                createCalled = true;
                return Task.FromResult(
                    new CharacterCreationBootstrapResult<CharacterCreationBootstrapReceipt>(
                        CharacterCreationBootstrapOutcomes.Success,
                        null,
                        []));
            },
            LoadWorkspaceAsync: static (_, _) => Task.CompletedTask);

        await coordinator.CoordinateAsync("create_character", context, CancellationToken.None);

        Assert.IsFalse(createCalled);
        Assert.AreEqual("dialog.new_character", published.ActiveDialog?.Id);
        StringAssert.Contains(
            published.Error ?? string.Empty,
            CharacterCreationBootstrapBlockers.SettingsProfileInvalid);
    }

    [TestMethod]
    public async Task CoordinateAsync_start_from_origin_opens_origin_wizard_dialog()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "Nova", "New Character"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Cipher", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr4", "sr5")
                ],
                Actions:
                [
                    new DesktopDialogAction("start_from_origin", "Start Origin Dossier", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("start_from_origin", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_wizard", published.ActiveDialog?.Id);
        Assert.AreEqual("Nova", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterName"));
        Assert.AreEqual("Cipher", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterAlias"));
    }

    [TestMethod]
    public async Task CoordinateAsync_start_from_origin_normalizes_untouched_runner_defaults_into_dossier_identity()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "New runner", "New runner"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Runner", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr6", "sr5")
                ],
                Actions:
                [
                    new DesktopDialogAction("start_from_origin", "Start Origin Dossier", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("start_from_origin", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_wizard", published.ActiveDialog?.Id);
        Assert.AreEqual("New dossier", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterName"));
        Assert.AreEqual("Dossier", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterAlias"));
        Assert.AreEqual("sr6", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterRulesetId"));
    }

    [TestMethod]
    public async Task CoordinateAsync_start_from_origin_respects_disabled_helper_features()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState newCharacterDialog = new(
            Id: "dialog.new_character",
            Title: "New Character",
            Message: null,
            Fields:
            [
                new DesktopDialogField("newCharacterName", "Name", "Nova", "New Character"),
                new DesktopDialogField("newCharacterAlias", "Alias", "Cipher", "Runner"),
                new DesktopDialogField("newCharacterRulesetId", "Ruleset", "sr4", "sr5")
            ],
            Actions:
            [
                new DesktopDialogAction("start_from_origin", "Start Origin Dossier", true)
            ]);
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = newCharacterDialog,
            Preferences = DesktopPreferenceState.Default with { DisableAiFeatures = true }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("start_from_origin", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character", published.ActiveDialog?.Id);
        Assert.AreEqual("Helper features are disabled.", published.Error);
    }

    [TestMethod]
    public async Task CoordinateAsync_origin_wizard_generates_alice_build_translation_and_handoff()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = DesktopDialogFactory.BuildNewCharacterOriginWizardDialog(RulesetDefaults.Sr5, "Nova", "Cipher")
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("generate_fitting_build", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_build", published.ActiveDialog?.Id);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterOriginBuildLogic"), "Likely Archetype");
        Assert.AreEqual(
            "/app?command=new_character_origin&ruleset=sr5&alias=Cipher",
            DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterOriginDossierLink"));

        context = new DialogCoordinationContext(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("show_origin_dossier_link", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_build", published.ActiveDialog?.Id);
        StringAssert.Contains(published.Notice ?? string.Empty, "/app?command=new_character_origin&ruleset=sr5&alias=Cipher");

        context = new DialogCoordinationContext(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("open_origin_guided_chargen", context, CancellationToken.None);

        Assert.IsTrue(
            string.Equals("dialog.new_character.priority_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal)
            || string.Equals("dialog.new_character.karma_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal));
        Assert.AreEqual("Nova", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowName"));
        StringAssert.Contains(published.Notice ?? string.Empty, "Origin story translated");
    }

    [TestMethod]
    public async Task CoordinateAsync_origin_dialog_actions_close_when_helper_features_are_disabled()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = DesktopDialogFactory.BuildNewCharacterOriginWizardDialog(RulesetDefaults.Sr5, "Nova", "Cipher"),
            Preferences = DesktopPreferenceState.Default with { DisableAiFeatures = true }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("generate_fitting_build", context, CancellationToken.None);

        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("Helper buttons are hidden in Settings.", published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_origin_dossier_mouse_first_path_steers_story_before_alice_build()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.new_character",
                Title: "New Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("newCharacterName", "Name", "Grit", "New Character"),
                    new DesktopDialogField("newCharacterAlias", "Alias", "Vault", "Runner"),
                    new DesktopDialogField("newCharacterRulesetId", "Ruleset", RulesetDefaults.Sr4, RulesetDefaults.Sr5)
                ],
                Actions:
                [
                    new DesktopDialogAction("start_from_origin", "Start Origin Dossier", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("start_from_origin", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_wizard", published.ActiveDialog?.Id);
        CollectionAssert.AreEqual(
            new[]
            {
                "newCharacterOriginMetatypePreference",
                "newCharacterOriginArchetypeIntent",
                "newCharacterOriginSummary"
            },
            published.ActiveDialog!.Fields
                .Where(field => !string.Equals(field.LayoutSlot, DesktopDialogFieldLayoutSlots.Hidden, StringComparison.Ordinal))
                .Select(field => field.Id)
                .ToArray(),
            "The first Origin Dossier step must stay simple enough for mouse-only use.");

        published = published with
        {
            ActiveDialog = published.ActiveDialog with
            {
                Fields = published.ActiveDialog.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterOriginMetatypePreference" => field with { Value = "troll" },
                        "newCharacterOriginArchetypeIntent" => field with { Value = "decker" },
                        "newCharacterOriginBuildPreference" => field with { Value = "BP" },
                        "newCharacterOriginGmConstraintPreset" => field with { Value = "illegal_addiction" },
                        "newCharacterOriginGmRequirements" => field with { Value = "Must be magically active; must have Intelligence 2+; must be addicted to an illegal drug." },
                        _ => field
                    })
                    .ToArray()
            }
        };

        context = context with
        {
            State = published,
            GetState = () => published
        };

        await coordinator.CoordinateAsync("generate_fitting_build", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_build", published.ActiveDialog?.Id);
        string buildLogic = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterOriginBuildLogic") ?? string.Empty;
        string storyNotes = DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterOriginImplications") ?? string.Empty;
        StringAssert.Contains(buildLogic, "Build Method | BP");
        StringAssert.Contains(buildLogic, "Likely Archetype | Mage");
        StringAssert.Contains(buildLogic, "Likely Metatype | Troll");
        StringAssert.Contains(buildLogic, "GM Requirements | Must carry an Addiction quality tied to an illegal drug.");
        StringAssert.Contains(storyNotes, "Alice Seed | approved origin story");
        StringAssert.Contains(storyNotes, "Dossier Link | /app?command=new_character_origin&ruleset=sr4&alias=Vault");
        StringAssert.Contains(storyNotes, "Sheet Changes | none yet");

        context = context with
        {
            State = published,
            GetState = () => published
        };

        await coordinator.CoordinateAsync("open_origin_guided_chargen", context, CancellationToken.None);

        Assert.IsTrue(
            string.Equals("dialog.new_character.priority_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal)
            || string.Equals("dialog.new_character.karma_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal));
        Assert.AreEqual(RulesetDefaults.Sr4, DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowRulesetId"));
        Assert.AreEqual("BP", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowBuildMethod"));
        Assert.AreEqual("Grit", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowName"));
        StringAssert.Contains(published.Notice ?? string.Empty, "Origin story translated into a guided build plan.");
    }

    [TestMethod]
    public async Task CoordinateAsync_open_origin_guided_chargen_restores_origin_marker_when_hidden_seed_is_blank()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState originBuild = DesktopDialogFactory.BuildNewCharacterOriginBuildDialog(
            DesktopDialogFactory.BuildNewCharacterOriginWizardDialog(RulesetDefaults.Sr6, null, null));
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = originBuild with
            {
                Fields = originBuild.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterOriginAliceSeedSource" => field with { Value = "   " },
                        "newCharacterWorkflowName" => field with { Value = string.Empty },
                        "newCharacterWorkflowAlias" => field with { Value = string.Empty },
                        _ => field
                    })
                    .ToArray()
            }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("open_origin_guided_chargen", context, CancellationToken.None);

        Assert.IsTrue(
            string.Equals("dialog.new_character.priority_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal)
            || string.Equals("dialog.new_character.karma_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal));
        Assert.AreEqual("approved_origin_story", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowOriginSource"));
        Assert.AreEqual("New dossier", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowName"));
        Assert.AreEqual("Dossier", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowAlias"));
        Assert.IsFalse(string.Equals("New runner", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowName"), StringComparison.Ordinal));
        Assert.IsFalse(string.Equals("Runner", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowAlias"), StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CoordinateAsync_open_origin_guided_chargen_restores_dossier_defaults_when_hidden_identity_uses_runner_defaults()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState originBuild = DesktopDialogFactory.BuildNewCharacterOriginBuildDialog(
            DesktopDialogFactory.BuildNewCharacterOriginWizardDialog(RulesetDefaults.Sr6, null, null));
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = originBuild with
            {
                Fields = originBuild.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterWorkflowName" => field with { Value = "New runner" },
                        "newCharacterWorkflowAlias" => field with { Value = "Runner" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("open_origin_guided_chargen", context, CancellationToken.None);

        Assert.IsTrue(
            string.Equals("dialog.new_character.priority_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal)
            || string.Equals("dialog.new_character.karma_workflow", published.ActiveDialog?.Id, StringComparison.Ordinal));
        Assert.AreEqual("approved_origin_story", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowOriginSource"));
        Assert.AreEqual("New dossier", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowName"));
        Assert.AreEqual("Dossier", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog!, "newCharacterWorkflowAlias"));
    }

    [TestMethod]
    public async Task CoordinateAsync_show_origin_dossier_link_rebuilds_clean_route_when_hidden_link_is_blank()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState baseBuild = DesktopDialogFactory.BuildNewCharacterOriginBuildDialog(
            DesktopDialogFactory.BuildNewCharacterOriginWizardDialog(RulesetDefaults.Sr4, "Nova", "Cipher"));
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = baseBuild with
            {
                Fields = baseBuild.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterOriginDossierLink" => field with { Value = string.Empty },
                        "newCharacterWorkflowAlias" => field with { Value = "Runner" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("show_origin_dossier_link", context, CancellationToken.None);

        Assert.AreEqual("dialog.new_character.origin_build", published.ActiveDialog?.Id);
        StringAssert.Contains(published.Notice ?? string.Empty, "/app?command=new_character_origin&ruleset=sr4&alias=Dossier");
        Assert.IsFalse((published.Notice ?? string.Empty).Contains("alias=Runner", StringComparison.Ordinal));
        Assert.IsFalse(string.Equals("Origin Dossier link: /app?command=new_character_origin", published.Notice, StringComparison.Ordinal));
    }

    [DataTestMethod]
    [DataRow(
        CharacterCreationBuildMethods.Priority,
        CharacterCreationBuildMethods.Priority)]
    [DataRow(
        CharacterCreationBuildMethods.SumToTen,
        CharacterCreationBuildMethods.SumToTen)]
    [DataRow(
        CharacterCreationBuildMethods.LifeModules,
        CharacterCreationBuildMethods.LifeModules)]
    public async Task CoordinateAsync_initial_supported_sr5_action_uses_atomic_core_bootstrap_without_legacy_continuation(
        string buildMethod,
        string expectedSettingsProfileId)
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = BuildInitialNewCharacterDialog(
                RulesetDefaults.Sr5,
                buildMethod,
                name: "Nova",
                alias: "Cipher")
        };

        CharacterCreationBootstrapRequest? capturedRequest = null;
        CharacterWorkspaceId? loadedWorkspaceId = null;
        bool importCalled = false;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (_, _) =>
            {
                importCalled = true;
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            CreateCharacterBootstrapAsync: (request, _) =>
            {
                capturedRequest = request;
                return Task.FromResult(new CharacterCreationBootstrapResult<CharacterCreationBootstrapReceipt>(
                    CharacterCreationBootstrapOutcomes.Success,
                    CreateBootstrapReceipt(request, new CharacterWorkspaceId("ws-created")),
                    []));
            },
            LoadWorkspaceAsync: (workspaceId, _) =>
            {
                loadedWorkspaceId = workspaceId;
                published = published with
                {
                    Error = null,
                    WorkspaceId = workspaceId
                };
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("create_character", context, CancellationToken.None);

        Assert.IsFalse(importCalled, "New SR5 runners must never pass through generic XML import.");
        Assert.IsNotNull(capturedRequest);
        Assert.AreEqual(CharacterCreationBootstrapSchemas.RequestV1, capturedRequest!.Schema);
        Assert.AreEqual(
            CharacterCreationBootstrapStages.AwaitingFoundationSelection,
            capturedRequest.Stage);
        Assert.AreEqual(RulesetDefaults.Sr5, capturedRequest.RulesetId);
        Assert.AreEqual("Nova", capturedRequest.Name);
        Assert.AreEqual("Cipher", capturedRequest.Alias);
        Assert.AreEqual(buildMethod, capturedRequest.BuildMethod);
        CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(
            RulesetDefaults.Sr5, expectedSettingsProfileId, out string canonicalSettingsProfileId);
        Assert.AreEqual(canonicalSettingsProfileId, capturedRequest.SettingsProfileId);
        Assert.AreEqual("ws-created", loadedWorkspaceId?.Value);
        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual($"Opened Nova · {buildMethod} · SR5", published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_legacy_spirit_priority_setup_fails_closed_instead_of_discarding_choices()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState continuation = BuildNewCharacterContinuationDialog(
            RulesetDefaults.Sr5,
            "Priority",
            houseRulesEnabled: false,
            name: "Zephyr",
            alias: "Airborne");
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = continuation with
            {
                Fields = continuation.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterMetatypeCategory" => field with { Value = "Spirits" },
                        "newCharacterMetatype" => field with { Value = "Spirit of Air" },
                        "newCharacterMetavariant" => field with { Value = "Spirit of Air" },
                        "newCharacterForce" => field with { Value = "6" },
                        "newCharacterPossessionBased" => field with { Value = "true" },
                        "newCharacterPossessionMethod" => field with { Value = "Inhabitation" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        WorkspaceImportDocument? imported = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (document, _) =>
            {
                imported = document;
                published = published with
                {
                    Error = null,
                    WorkspaceId = new CharacterWorkspaceId("ws-spirit")
                };
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("complete_new_character_workflow", context, CancellationToken.None);

        Assert.IsNull(imported);
        Assert.AreEqual("dialog.new_character.priority_workflow", published.ActiveDialog?.Id);
        StringAssert.Contains(published.Error ?? string.Empty, "legacy setup");
        StringAssert.Contains(published.Error ?? string.Empty, "real Creation Wizard");
    }

    [TestMethod]
    public async Task CoordinateAsync_legacy_spirit_karma_setup_fails_closed_instead_of_mutating_xml()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState continuation = BuildNewCharacterContinuationDialog(
            RulesetDefaults.Sr5,
            "Karma",
            houseRulesEnabled: false,
            name: "Karma Zephyr",
            alias: "Manifest");
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = continuation with
            {
                Fields = continuation.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterMetatypeCategory" => field with { Value = "Spirits" },
                        "newCharacterMetatype" => field with { Value = "Spirit of Fire" },
                        "newCharacterMetavariant" => field with { Value = "Spirit of Fire" },
                        "newCharacterForce" => field with { Value = "8" },
                        "newCharacterPossessionBased" => field with { Value = "true" },
                        "newCharacterPossessionMethod" => field with { Value = "Possession" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        WorkspaceImportDocument? imported = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (document, _) =>
            {
                imported = document;
                published = published with
                {
                    Error = null,
                    WorkspaceId = new CharacterWorkspaceId("ws-karma-spirit")
                };
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("complete_new_character_workflow", context, CancellationToken.None);

        Assert.IsNull(imported);
        Assert.AreEqual("dialog.new_character.karma_workflow", published.ActiveDialog?.Id);
        StringAssert.Contains(published.Error ?? string.Empty, "legacy setup");
        StringAssert.Contains(published.Error ?? string.Empty, "real Creation Wizard");
    }

    [TestMethod]
    public async Task CoordinateAsync_origin_continuation_fails_closed_without_generic_xml_creation()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState originContinuation = BuildNewCharacterContinuationDialog(
            RulesetDefaults.Sr6,
            "Priority",
            houseRulesEnabled: false,
            name: "New dossier",
            alias: "Dossier",
            workflowOriginSource: "approved_origin_story");
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = originContinuation with
            {
                Fields = originContinuation.Fields
                    .Select(field => field.Id switch
                    {
                        "newCharacterWorkflowName" => field with { Value = string.Empty },
                        "newCharacterWorkflowAlias" => field with { Value = string.Empty },
                        _ => field
                    })
                    .ToArray()
            }
        };

        WorkspaceImportDocument? imported = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (document, _) =>
            {
                imported = document;
                published = published with
                {
                    Error = null,
                    WorkspaceId = new CharacterWorkspaceId("ws-origin-created")
                };
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("complete_new_character_workflow", context, CancellationToken.None);

        Assert.IsNull(imported);
        Assert.AreEqual("dialog.new_character.priority_workflow", published.ActiveDialog?.Id);
        StringAssert.Contains(published.Error ?? string.Empty, "legacy setup");
        Assert.IsNull(published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_reroll_misses_requires_previous_roll_state()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.dice_roller",
                Title: "Dice Roller",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("diceLastRollState", "Last Roll State", string.Empty, string.Empty, IsReadOnly: true)
                ],
                Actions:
                [
                    new DesktopDialogAction("reroll_misses", "Reroll Misses", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("reroll_misses", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.dice_roller", published.ActiveDialog!.Id);
        Assert.AreEqual("Roll the dice first before rerolling misses.", published.Error);
    }

    [TestMethod]
    public async Task CoordinateAsync_import_imports_workspace_and_closes_dialog_on_success()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.open_character",
                Title: "Open Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("importRulesetId", "Ruleset", " SR6 ", "sr5"),
                    new DesktopDialogField("openCharacterXml", "Character XML", "<character><name>Runner</name></character>", "<character />", true)
                ],
                Actions:
                [
                    new DesktopDialogAction("import", "Import", true)
                ])
        };

        WorkspaceImportDocument? imported = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (document, _) =>
            {
                imported = document;
                published = published with
                {
                    Error = null,
                    WorkspaceId = new CharacterWorkspaceId("ws-imported")
                };
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("import", context, CancellationToken.None);

        Assert.IsNotNull(imported);
        StringAssert.Contains(imported!.Content, "<character>");
        Assert.AreEqual("sr6", imported.RulesetId);
        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("Character imported.", published.Notice);
        Assert.AreEqual("ws-imported", published.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_more_gear_keeps_dialog_open_and_rebuilds_preview()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            ActiveDialog = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default) with
            {
                Fields = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default).Fields
                    .Select(field => field.Id switch
                    {
                        "uiGearMarkup" => field with { Value = "15" },
                        "uiGearBlackMarketDiscount" => field with { Value = "true" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });
        await coordinator.CoordinateAsync("add_more", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.ui.gear_add", published.ActiveDialog!.Id);
        Assert.AreEqual("0", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearMarkup"));
        StringAssert.Contains(published.ActiveDialog.Message ?? string.Empty, "Add & More keeps the classic selector open");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearSelectionDetails"), "Cost | ¥653");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearLiveRecalc"), "Add Again | Stays open");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearLiveRecalc"), "Black Market | Yes");
        Assert.IsNotNull(captured, "add_more must route through the quick-add mutation delegate.");
        StringAssert.Contains(published.Notice ?? string.Empty, "Gear 'Ares Predator V' added.");
    }

    [TestMethod]
    public async Task CoordinateAsync_add_more_gear_uses_sr4_authored_notice_when_state_is_sr4()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            WorkspaceId = new CharacterWorkspaceId("ws-sr4"),
            OpenWorkspaces =
            [
                new OpenWorkspaceState(new CharacterWorkspaceId("ws-sr4"), "Nyx", "NYX", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr4, true)
            ],
            ActiveDialog = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });
        await coordinator.CoordinateAsync("add_more", context, CancellationToken.None);

        StringAssert.Contains(published.Notice ?? string.Empty, "SR4 import tools:");
        Assert.IsNotNull(captured, "add_more must route through the quick-add mutation delegate.");
        StringAssert.Contains(published.Notice ?? string.Empty, "Gear 'Ares Predator V' added.");
    }

    [TestMethod]
    public async Task CoordinateAsync_focus_category_for_gear_add_toggles_to_selected_branch()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            ActiveDialog = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("focus_category", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("Pistols", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearCategory"));
        Assert.AreEqual("Show All Categories", published.ActiveDialog.Actions.Single(action => string.Equals(action.Id, "focus_category", StringComparison.Ordinal)).Label);
        StringAssert.Contains(published.Notice ?? string.Empty, "Pistols");
    }

    [TestMethod]
    public async Task CoordinateAsync_toggle_search_scope_for_gear_add_rebuilds_dialog()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            ActiveDialog = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("toggle_search_scope", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("false", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearSearchInCategoryOnly"));
        Assert.AreEqual("Search Current Category", published.ActiveDialog.Actions.Single(action => string.Equals(action.Id, "toggle_search_scope", StringComparison.Ordinal)).Label);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearSelectionTrail"), "Search Scope | all categories");
        StringAssert.Contains(published.Notice ?? string.Empty, "all categories");
    }

    [TestMethod]
    public async Task CoordinateAsync_focus_category_for_skill_add_filters_the_skill_selector()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            ActiveDialog = factory.CreateUiControlDialog("skill_add", DesktopPreferenceState.Default)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("focus_category", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("Show All", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiSkillCategory"));
        Assert.AreEqual("Focus Active", published.ActiveDialog.Actions.Single(action => string.Equals(action.Id, "focus_category", StringComparison.Ordinal)).Label);
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiSkillCandidateList"), "Perception");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiSkillCandidateList"), "Stealth Group");
        StringAssert.Contains(published.Notice ?? string.Empty, "Show All");
    }

    [TestMethod]
    public async Task CoordinateAsync_add_more_cyberware_keeps_dialog_open_and_rebuilds_preview()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            ActiveDialog = factory.CreateUiControlDialog("cyberware_add", DesktopPreferenceState.Default) with
            {
                Fields = factory.CreateUiControlDialog("cyberware_add", DesktopPreferenceState.Default).Fields
                    .Select(field => field.Id switch
                    {
                        "uiCyberwareGrade" => field with { Value = "Alpha" },
                        "uiCyberwareMarkup" => field with { Value = "10" },
                        "uiCyberwareBlackMarketDiscount" => field with { Value = "true" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });
        await coordinator.CoordinateAsync("add_more", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.ui.cyberware_add", published.ActiveDialog!.Id);
        Assert.AreEqual("0", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiCyberwareMarkup"));
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiCyberwareSelectionDetails"), "Grade | Alpha");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiCyberwareSelectionDetails"), "Cost | ¥160,920");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiCyberwareLiveRecalc"), "Black Market | Yes");
        StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiCyberwareLiveRecalc"), "Recalculated Cost | ¥160,920");
        Assert.IsNotNull(captured, "add_more must route through the quick-add mutation delegate.");
        StringAssert.Contains(published.Notice ?? string.Empty, "Cyberware 'Wired Reflexes 2' added.");
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_ruleset_calls_delegate_and_closes_dialog_on_success()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.switch_ruleset",
                Title: "Switch Ruleset",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("preferredRulesetId", "Ruleset", " SR6 ", RulesetDefaults.Sr5)
                ],
                Actions:
                [
                    new DesktopDialogAction("apply_ruleset", "Apply", true)
                ])
        };

        string? preferredRulesetId = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            SetPreferredRulesetAsync: (rulesetId, _) =>
            {
                preferredRulesetId = rulesetId;
                published = published with { Error = null };
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("apply_ruleset", context, CancellationToken.None);

        Assert.AreEqual("sr6", preferredRulesetId);
        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_ruleset_preserves_delegate_updated_workspace_surface()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveTabId = "tab-gear",
            ActiveSectionId = "gear",
            ActiveActionId = "tab-gear.gear",
            ActiveSectionJson = "{\"sectionId\":\"gear\"}",
            ActiveSectionRows = [new SectionRowState("gear[0]", "Ares Predator")],
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.switch_ruleset",
                Title: "Switch Ruleset",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("preferredRulesetId", "Ruleset", " SR6 ", RulesetDefaults.Sr5)
                ],
                Actions:
                [
                    new DesktopDialogAction("apply_ruleset", "Apply", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            SetPreferredRulesetAsync: (rulesetId, _) =>
            {
                published = published with
                {
                    Error = null,
                    Commands =
                    [
                        new AppCommandDefinition("open_character", "command.open_character", "file", false, true, rulesetId)
                    ],
                    NavigationTabs =
                    [
                        new NavigationTabDefinition("tab-info", "Info", "profile", "character", true, true, rulesetId),
                        new NavigationTabDefinition("tab-rules", "Rules", "rules", "character", true, true, rulesetId)
                    ],
                    ActiveTabId = "tab-info",
                    ActiveSectionId = "profile",
                    ActiveActionId = "tab-info.profile",
                    ActiveSectionJson = "{\"sectionId\":\"profile\"}",
                    ActiveSectionRows = [new SectionRowState("profile.alias", "Cipher")],
                    Notice = $"Preferred ruleset set to '{rulesetId}'."
                };
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("apply_ruleset", context, CancellationToken.None);

        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("tab-info", published.ActiveTabId);
        Assert.AreEqual("profile", published.ActiveSectionId);
        Assert.AreEqual("tab-info.profile", published.ActiveActionId);
        Assert.AreEqual("{\"sectionId\":\"profile\"}", published.ActiveSectionJson);
        Assert.AreEqual("Cipher", published.ActiveSectionRows.Single().Value);
        Assert.AreEqual("open_character", published.Commands.Single().Id);
        CollectionAssert.AreEqual(new[] { "tab-info", "tab-rules" }, published.NavigationTabs.Select(tab => tab.Id).ToArray());
        Assert.AreEqual("Preferred ruleset set to 'sr6'.", published.Notice);
        Assert.IsNull(published.Error);
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_ruleset_keeps_dialog_open_when_delegate_sets_error()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogState dialog = new(
            Id: "dialog.switch_ruleset",
            Title: "Switch Ruleset",
            Message: null,
            Fields:
            [
                new DesktopDialogField("preferredRulesetId", "Ruleset", " SR6 ", RulesetDefaults.Sr5)
            ],
            Actions:
            [
                new DesktopDialogAction("apply_ruleset", "Apply", true)
            ]);
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = dialog
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            SetPreferredRulesetAsync: (_, _) =>
            {
                published = published with
                {
                    Error = "Ruleset switch failed.",
                    Notice = null
                };
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("apply_ruleset", context, CancellationToken.None);

        Assert.AreEqual("Ruleset switch failed.", published.Error);
        Assert.AreSame(dialog, published.ActiveDialog);
        Assert.IsNull(published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_matrix_program_uses_sr6_authored_notice_when_state_is_sr6()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            WorkspaceId = new CharacterWorkspaceId("ws-sr6"),
            OpenWorkspaces =
            [
                new OpenWorkspaceState(new CharacterWorkspaceId("ws-sr6"), "Apex", "APX", DateTimeOffset.Parse("2026-04-21T08:05:00+00:00"), RulesetDefaults.Sr6, true)
            ],
            ActiveDialog = factory.CreateUiControlDialog("matrix_program_add", DesktopPreferenceState.Default)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });
        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        StringAssert.Contains(published.Notice ?? string.Empty, "SR6 editor:");
        Assert.IsNotNull(captured, "add must route through the quick-add mutation delegate.");
        StringAssert.Contains(published.Notice ?? string.Empty, "Program 'Armor' added.");
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_ruleset_rejects_blank_ruleset()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.switch_ruleset",
                Title: "Switch Ruleset",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("preferredRulesetId", "Ruleset", "   ", string.Empty)
                ],
                Actions:
                [
                    new DesktopDialogAction("apply_ruleset", "Apply", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("apply_ruleset", context, CancellationToken.None);

        Assert.AreEqual("Preferred ruleset is required.", published.Error);
        Assert.IsNotNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_import_rejects_blank_ruleset()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.open_character",
                Title: "Open Character",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("importRulesetId", "Ruleset", "   ", string.Empty),
                    new DesktopDialogField("openCharacterXml", "Character XML", "<character><name>Runner</name></character>", "<character />", true)
                ],
                Actions:
                [
                    new DesktopDialogAction("import", "Import", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("import", context, CancellationToken.None);

        Assert.AreEqual("Ruleset is required.", published.Error);
        Assert.IsNotNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_hero_lab_import_imports_workspace_and_sets_compat_notice()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.hero_lab_importer",
                Title: "Hero Lab Importer",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("importRulesetId", "Ruleset", " sr6 ", string.Empty),
                    new DesktopDialogField("heroLabXml", "Hero Lab XML", "<character><name>Hero</name></character>", "<character />", true)
                ],
                Actions:
                [
                    new DesktopDialogAction("import", "Import", true)
                ])
        };

        WorkspaceImportDocument? imported = null;
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: (document, _) =>
            {
                imported = document;
                published = published with
                {
                    Error = null,
                    WorkspaceId = new CharacterWorkspaceId("ws-hero")
                };
                return Task.CompletedTask;
            },
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("import", context, CancellationToken.None);

        Assert.IsNotNull(imported);
        StringAssert.Contains(imported!.Content, "<character>");
        Assert.AreEqual("sr6", imported.RulesetId);
        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("Hero Lab XML imported.", published.Notice);
        Assert.AreEqual("ws-hero", published.WorkspaceId?.Value);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_gear_without_quick_add_delegate_reports_unsupported()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.gear_add",
                Title: "Add Gear",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiGearName", "Gear Name", "Ares Alpha", "Ares Predator")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog, "the dialog must stay open when nothing mutated.");
        StringAssert.Contains(published.Error ?? string.Empty, "action 'add' is not supported by this build yet.");
        Assert.IsTrue(string.IsNullOrEmpty(published.Notice), "no success notice may be published without a mutation.");
    }

    [TestMethod]
    public async Task CoordinateAsync_add_gear_invokes_quick_add_delegate_when_available()
    {
        DialogCoordinator coordinator = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.gear_add",
                Title: "Add Gear",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiGearName", "Gear Name", "Fake SIN", "Ares Predator"),
                    new DesktopDialogField("uiGearCategory", "Category", "Identity", "Gear"),
                    new DesktopDialogField("uiGearSource", "Source", "Run Faster", "Desktop Quick Add"),
                    new DesktopDialogField("uiGearCost", "Cost", "2500", "0"),
                    new DesktopDialogField("uiGearRating", "Rating", "1", "0"),
                    new DesktopDialogField("uiGearQuantity", "Quantity", "2", "1")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                published = published with { ActiveSectionId = "gear" };
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.Gear, captured!.Kind);
        Assert.AreEqual("Fake SIN", captured.Name);
        Assert.AreEqual("Identity", captured.Category);
        Assert.AreEqual("Run Faster", captured.Source);
        Assert.AreEqual("2500", captured.Cost);
        Assert.AreEqual(1, captured.Rating);
        Assert.AreEqual(2, captured.Quantity);
        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual("Gear 'Fake SIN' added.", published.Notice);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_more_gear_invokes_quick_add_delegate_and_keeps_dialog_open()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            Preferences = DesktopPreferenceState.Default,
            ActiveDialog = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default) with
            {
                Fields = factory.CreateUiControlDialog("gear_add", DesktopPreferenceState.Default).Fields
                    .Select(field => field.Id switch
                    {
                        "uiGearName" => field with { Value = "Certified Credstick" },
                        "uiGearQuantity" => field with { Value = "3" },
                        "uiGearMarkup" => field with { Value = "15" },
                        "uiGearBlackMarketDiscount" => field with { Value = "true" },
                        _ => field
                    })
                    .ToArray()
            }
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add_more", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.Gear, captured!.Kind);
        Assert.AreEqual("Certified Credstick", captured.Name);
        Assert.AreEqual(3, captured.Quantity);
        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.ui.gear_add", published.ActiveDialog!.Id);
        Assert.AreEqual("0", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "uiGearMarkup"));
        StringAssert.Contains(published.Notice ?? string.Empty, "Gear 'Certified Credstick' added.");
    }

    [TestMethod]
    public async Task CoordinateAsync_add_cyberware_invokes_quick_add_delegate_when_available()
    {
        DialogCoordinator coordinator = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.cyberware_add",
                Title: "Add Cyberware",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiCyberwareName", "Cyberware", "Wired Reflexes 2", "Wired Reflexes 2"),
                    new DesktopDialogField("uiCyberwareCategory", "Category", "Bodyware", "Show All"),
                    new DesktopDialogField("uiCyberwareSelectedBranch", "Selected Branch", "Bodyware", "Bodyware"),
                    new DesktopDialogField("uiCyberwareSource", "Source", "Core Rulebook p. 461", "Desktop Quick Add"),
                    new DesktopDialogField("uiCyberwareCost", "Cost", "149000", "0"),
                    new DesktopDialogField("uiCyberwareRating", "Rating", "2", "0"),
                    new DesktopDialogField("uiCyberwareGrade", "Grade", "Alpha", "Standard"),
                    new DesktopDialogField("uiCyberwareEssence", "Essence", "2.70", "0.00"),
                    new DesktopDialogField("uiCyberwareCapacity", "Capacity", "n/a", "n/a"),
                    new DesktopDialogField("uiCyberwareSlot", "Location", "Body", "Body")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.Cyberware, captured!.Kind);
        Assert.AreEqual("Wired Reflexes 2", captured.Name);
        Assert.AreEqual("Bodyware", captured.Category);
        Assert.AreEqual("149000", captured.Cost);
        Assert.AreEqual("Alpha", captured.Grade);
        Assert.AreEqual("2.70", captured.Essence);
        Assert.IsNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_spell_invokes_quick_add_delegate_when_available()
    {
        DialogCoordinator coordinator = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.spell_add",
                Title: "Add Spell",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiSpellName", "Spell", "Heal", "Stunbolt"),
                    new DesktopDialogField("uiSpellCategory", "Category", "Health", "Combat"),
                    new DesktopDialogField("uiSpellSource", "Source", "Core Rulebook p. 289", "Desktop Quick Add")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.Spell, captured!.Kind);
        Assert.AreEqual("Heal", captured.Name);
        Assert.AreEqual("Health", captured.Category);
        Assert.AreEqual("Mana", captured.Type);
        Assert.AreEqual("F-3", captured.DrainValue);
        Assert.IsNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_matrix_program_invokes_quick_add_delegate_when_available()
    {
        DialogCoordinator coordinator = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.matrix_program_add",
                Title: "Add Program / Cyberdeck Item",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiMatrixProgramName", "Program", "Baby Monitor", "Armor"),
                    new DesktopDialogField("uiMatrixProgramSlot", "Slot", "Hacking", "Common"),
                    new DesktopDialogField("uiMatrixProgramSource", "Source", "Data Trails p. 61", "Desktop Quick Add")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.MatrixProgram, captured!.Kind);
        Assert.AreEqual("Baby Monitor", captured.Name);
        Assert.AreEqual("Hacking", captured.Slot);
        Assert.AreEqual("Data Trails p. 61", captured.Source);
        Assert.IsNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_add_initiation_invokes_quick_add_delegate_when_available()
    {
        DialogCoordinator coordinator = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.initiation_add",
                Title: "Add Initiation / Submersion",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiInitiationTrack", "Track", "Submersion", "Initiation"),
                    new DesktopDialogField("uiInitiationGrade", "Grade", "2", "1"),
                    new DesktopDialogField("uiInitiationReward", "Reward", "Overclocking", "Masking")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.InitiationGrade, captured!.Kind);
        Assert.AreEqual("Overclocking", captured.Name);
        Assert.AreEqual(2, captured.Rating);
        Assert.IsTrue(captured.Res);
        Assert.IsNull(published.ActiveDialog);
    }

    [TestMethod]
    public async Task CoordinateAsync_apply_contact_edit_without_mutation_delegate_reports_unsupported()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.contact_edit",
                Title: "Edit Contact",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiContactEditName", "Name", "Nines", "Selected Contact")
                ],
                Actions:
                [
                    new DesktopDialogAction("apply", "Apply", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("apply", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog, "the dialog must stay open when nothing mutated.");
        StringAssert.Contains(published.Error ?? string.Empty, "action 'apply' is not supported by this build yet.");
        Assert.IsTrue(string.IsNullOrEmpty(published.Notice), "no success notice may be published without a mutation.");
    }

    [DataTestMethod]
    [DataRow("delete_entry")]
    [DataRow("gear_delete")]
    [DataRow("cyberware_delete")]
    [DataRow("drug_delete")]
    [DataRow("magic_delete")]
    [DataRow("skill_remove")]
    [DataRow("vehicle_delete")]
    [DataRow("contact_remove")]
    [DataRow("quality_delete")]
    public async Task CoordinateAsync_delete_legacy_utility_dialogs_without_mutation_delegate_report_unsupported(string controlId)
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = factory.CreateUiControlDialog(controlId, DesktopPreferenceState.Default)
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("delete", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog, "the dialog must stay open when nothing mutated.");
        StringAssert.Contains(published.Error ?? string.Empty, "action 'delete' is not supported by this build yet.");
        Assert.IsTrue(string.IsNullOrEmpty(published.Notice), "no success notice may be published without a mutation.");
    }

    [TestMethod]
    public async Task CoordinateAsync_refresh_watch_folder_character_roster_creates_missing_folder_and_rebuilds_dialog()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string rosterPath = Path.Combine(Path.GetTempPath(), $"chummer-roster-refresh-{Guid.NewGuid():N}");
        CharacterWorkspaceId workspaceId = new("ghost-runner");
        OpenWorkspaceState[] openWorkspaces =
        [
            new OpenWorkspaceState(workspaceId, "Ghost Runner", "GST", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr5, true)
        ];
        DesktopPreferenceState preferences = DesktopPreferenceState.Default with
        {
            CharacterRosterPath = rosterPath
        };

        try
        {
            CharacterOverviewState published = CharacterOverviewState.Empty with
            {
                Profile = CreateProfile("Ghost Runner", "GST"),
                Preferences = preferences,
                WorkspaceId = workspaceId,
                OpenWorkspaces = openWorkspaces,
                ActiveDialog = factory.CreateCommandDialog(
                    "character_roster",
                    CreateProfile("Ghost Runner", "GST"),
                    preferences,
                    activeSectionJson: null,
                    currentWorkspace: workspaceId,
                    rulesetId: RulesetDefaults.Sr5,
                    openWorkspaces: openWorkspaces)
            };

            DialogCoordinationContext context = new(
                State: published,
                Publish: state => published = state,
                ImportAsync: static (_, _) => Task.CompletedTask,
                UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
                GetState: () => published);

            await coordinator.CoordinateAsync("refresh_watch_folder", context, CancellationToken.None);

            Assert.IsTrue(Directory.Exists(rosterPath));
            Assert.IsNotNull(published.ActiveDialog);
            Assert.AreEqual("dialog.character_roster", published.ActiveDialog!.Id);
            StringAssert.Contains(published.Notice ?? string.Empty, "created and refreshed");
            StringAssert.Contains(DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "rosterWatchFolderStatus"), "Watcher | FileSystemWatcher active");
        }
        finally
        {
            if (Directory.Exists(rosterPath))
            {
                Directory.Delete(rosterPath, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task CoordinateAsync_open_runner_character_roster_switches_workspace_and_closes_dialog()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterWorkspaceId workspaceOne = new("ghost-runner");
        CharacterWorkspaceId workspaceTwo = new("apex-runner");
        OpenWorkspaceState[] openWorkspaces =
        [
            new OpenWorkspaceState(workspaceOne, "Ghost Runner", "GST", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr5, true),
            new OpenWorkspaceState(workspaceTwo, "Apex", "APX", DateTimeOffset.Parse("2026-04-21T09:00:00+00:00"), RulesetDefaults.Sr6, true)
        ];
        DesktopDialogState rosterDialog = factory.CreateCommandDialog(
            "character_roster",
            CreateProfile("Ghost Runner", "GST"),
            DesktopPreferenceState.Default,
            activeSectionJson: null,
            currentWorkspace: workspaceOne,
            rulesetId: RulesetDefaults.Sr5,
            openWorkspaces: openWorkspaces) with
        {
            Fields = factory.CreateCommandDialog(
                    "character_roster",
                    CreateProfile("Ghost Runner", "GST"),
                    DesktopPreferenceState.Default,
                    activeSectionJson: null,
                    currentWorkspace: workspaceOne,
                    rulesetId: RulesetDefaults.Sr5,
                    openWorkspaces: openWorkspaces)
                .Fields
                .Select(field => field.Id switch
                {
                    "rosterSelectedRunnerId" => field with { Value = workspaceTwo.Value },
                    "rosterSelectedRunnerAlias" => field with { Value = "APX" },
                    _ => field
                })
                .ToArray()
        };

        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            WorkspaceId = workspaceOne,
            OpenWorkspaces = openWorkspaces,
            ActiveDialog = rosterDialog
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("open_runner", context, CancellationToken.None);

        Assert.IsNull(published.ActiveDialog);
        Assert.AreEqual(workspaceTwo, published.WorkspaceId);
        StringAssert.Contains(published.Notice ?? string.Empty, "SR6 editor:");
        StringAssert.Contains(published.Notice ?? string.Empty, "Dossier 'APX' opened from roster.");
    }

    [TestMethod]
    public async Task CoordinateAsync_open_watch_file_character_roster_keeps_dialog_open_with_notice()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string rosterPath = Path.Combine(Path.GetTempPath(), $"chummer-roster-watch-{Guid.NewGuid():N}");
        string nestedPath = Path.Combine(rosterPath, "campaign-a");
        Directory.CreateDirectory(nestedPath);
        File.WriteAllText(Path.Combine(nestedPath, "ghost-runner.chum5"), "runner");
        CharacterWorkspaceId workspaceId = new("ghost-runner");
        OpenWorkspaceState[] openWorkspaces =
        [
            new OpenWorkspaceState(workspaceId, "Ghost Runner", "GST", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr5, true)
        ];
        DesktopPreferenceState preferences = DesktopPreferenceState.Default with
        {
            CharacterRosterPath = rosterPath
        };

        try
        {
            CharacterOverviewState published = CharacterOverviewState.Empty with
            {
                Profile = CreateProfile("Ghost Runner", "GST"),
                Preferences = preferences,
                WorkspaceId = workspaceId,
                OpenWorkspaces = openWorkspaces,
                ActiveDialog = factory.CreateCommandDialog(
                    "character_roster",
                    CreateProfile("Ghost Runner", "GST"),
                    preferences,
                    activeSectionJson: null,
                    currentWorkspace: workspaceId,
                    rulesetId: RulesetDefaults.Sr5,
                    openWorkspaces: openWorkspaces)
            };

            DialogCoordinationContext context = new(
                State: published,
                Publish: state => published = state,
                ImportAsync: static (_, _) => Task.CompletedTask,
                UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
                GetState: () => published);

            await coordinator.CoordinateAsync("open_watch_file", context, CancellationToken.None);

            Assert.IsNotNull(published.ActiveDialog);
            Assert.AreEqual("dialog.character_roster", published.ActiveDialog!.Id);
            StringAssert.Contains(published.Notice ?? string.Empty, "already aligned");
            StringAssert.Contains(published.Notice ?? string.Empty, "GST");
        }
        finally
        {
            if (Directory.Exists(rosterPath))
            {
                Directory.Delete(rosterPath, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task CoordinateAsync_open_watch_file_character_roster_switches_workspace_when_watch_file_matches_another_runner()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string rosterPath = Path.Combine(Path.GetTempPath(), $"chummer-roster-watch-switch-{Guid.NewGuid():N}");
        string nestedPath = Path.Combine(rosterPath, "campaign-a");
        Directory.CreateDirectory(nestedPath);
        File.WriteAllText(Path.Combine(nestedPath, "apex-runner.chum5"), "runner");
        CharacterWorkspaceId workspaceOne = new("ghost-runner");
        CharacterWorkspaceId workspaceTwo = new("apex-runner");
        OpenWorkspaceState[] openWorkspaces =
        [
            new OpenWorkspaceState(workspaceOne, "Ghost Runner", "GST", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr5, true),
            new OpenWorkspaceState(workspaceTwo, "Apex", "APX", DateTimeOffset.Parse("2026-04-21T09:00:00+00:00"), RulesetDefaults.Sr6, true)
        ];
        DesktopPreferenceState preferences = DesktopPreferenceState.Default with
        {
            CharacterRosterPath = rosterPath
        };

        try
        {
            DesktopDialogState rosterDialog = WithFieldValues(
                factory.CreateCommandDialog(
                    "character_roster",
                    CreateProfile("Ghost Runner", "GST"),
                    preferences,
                    activeSectionJson: null,
                    currentWorkspace: workspaceOne,
                    rulesetId: RulesetDefaults.Sr5,
                    openWorkspaces: openWorkspaces),
                ("rosterSelectedWatchFile", "campaign-a/apex-runner.chum5"));

            CharacterOverviewState published = CharacterOverviewState.Empty with
            {
                Profile = CreateProfile("Ghost Runner", "GST"),
                Preferences = preferences,
                WorkspaceId = workspaceOne,
                OpenWorkspaces = openWorkspaces,
                ActiveDialog = rosterDialog
            };

            DialogCoordinationContext context = new(
                State: published,
                Publish: state => published = state,
                ImportAsync: static (_, _) => Task.CompletedTask,
                UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
                GetState: () => published);

            await coordinator.CoordinateAsync("open_watch_file", context, CancellationToken.None);

            Assert.IsNull(published.ActiveDialog);
            Assert.AreEqual(workspaceTwo, published.WorkspaceId);
            StringAssert.Contains(published.Notice ?? string.Empty, "SR6 editor:");
            StringAssert.Contains(published.Notice ?? string.Empty, "Watched dossier 'APX' opened from roster watch folder.");
        }
        finally
        {
            if (Directory.Exists(rosterPath))
            {
                Directory.Delete(rosterPath, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task CoordinateAsync_open_roster_folder_character_roster_creates_folder_and_keeps_dialog_open()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string rosterPath = Path.Combine(Path.GetTempPath(), $"chummer-roster-folder-{Guid.NewGuid():N}");
        CharacterWorkspaceId workspaceId = new("ghost-runner");
        OpenWorkspaceState[] openWorkspaces =
        [
            new OpenWorkspaceState(workspaceId, "Ghost Runner", "GST", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr5, true)
        ];
        DesktopPreferenceState preferences = DesktopPreferenceState.Default with
        {
            CharacterRosterPath = rosterPath
        };

        try
        {
            CharacterOverviewState published = CharacterOverviewState.Empty with
            {
                Profile = CreateProfile("Ghost Runner", "GST"),
                Preferences = preferences,
                WorkspaceId = workspaceId,
                OpenWorkspaces = openWorkspaces,
                ActiveDialog = factory.CreateCommandDialog(
                    "character_roster",
                    CreateProfile("Ghost Runner", "GST"),
                    preferences,
                    activeSectionJson: null,
                    currentWorkspace: workspaceId,
                    rulesetId: RulesetDefaults.Sr5,
                    openWorkspaces: openWorkspaces)
            };

            DialogCoordinationContext context = new(
                State: published,
                Publish: state => published = state,
                ImportAsync: static (_, _) => Task.CompletedTask,
                UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
                GetState: () => published);

            await coordinator.CoordinateAsync("open_roster_folder", context, CancellationToken.None);

            Assert.IsTrue(Directory.Exists(rosterPath));
            Assert.IsNotNull(published.ActiveDialog);
            StringAssert.Contains(published.Notice ?? string.Empty, "Roster folder created");
        }
        finally
        {
            if (Directory.Exists(rosterPath))
            {
                Directory.Delete(rosterPath, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task CoordinateAsync_open_portrait_character_roster_keeps_dialog_open_with_notice()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        string rosterPath = Path.Combine(Path.GetTempPath(), $"chummer-roster-portrait-{Guid.NewGuid():N}");
        string nestedPath = Path.Combine(rosterPath, "campaign-a");
        Directory.CreateDirectory(nestedPath);
        File.WriteAllText(Path.Combine(nestedPath, "ghost-runner.chum5"), "runner");
        File.WriteAllText(Path.Combine(nestedPath, "ghost-runner.png"), "portrait");
        CharacterWorkspaceId workspaceId = new("ghost-runner");
        OpenWorkspaceState[] openWorkspaces =
        [
            new OpenWorkspaceState(workspaceId, "Ghost Runner", "GST", DateTimeOffset.Parse("2026-04-21T08:00:00+00:00"), RulesetDefaults.Sr5, true)
        ];
        DesktopPreferenceState preferences = DesktopPreferenceState.Default with
        {
            CharacterRosterPath = rosterPath
        };

        try
        {
            CharacterOverviewState published = CharacterOverviewState.Empty with
            {
                Profile = CreateProfile("Ghost Runner", "GST"),
                Preferences = preferences,
                WorkspaceId = workspaceId,
                OpenWorkspaces = openWorkspaces,
                ActiveDialog = factory.CreateCommandDialog(
                    "character_roster",
                    CreateProfile("Ghost Runner", "GST"),
                    preferences,
                    activeSectionJson: null,
                    currentWorkspace: workspaceId,
                    rulesetId: RulesetDefaults.Sr5,
                    openWorkspaces: openWorkspaces)
            };

            DialogCoordinationContext context = new(
                State: published,
                Publish: state => published = state,
                ImportAsync: static (_, _) => Task.CompletedTask,
                UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
                GetState: () => published);

            await coordinator.CoordinateAsync("open_portrait", context, CancellationToken.None);

            Assert.IsNotNull(published.ActiveDialog);
            Assert.AreEqual("dialog.character_roster", published.ActiveDialog!.Id);
            StringAssert.Contains(published.Notice ?? string.Empty, "ghost-runner.png");
        }
        finally
        {
            if (Directory.Exists(rosterPath))
            {
                Directory.Delete(rosterPath, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task CoordinateAsync_open_source_master_index_keeps_dialog_open_with_notice()
    {
        DialogCoordinator coordinator = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.master_index",
                Title: "Master Index",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("masterIndexCurrentSourcebook", "Selected Book", "SR5 Core", "SR5 Core"),
                    new DesktopDialogField("masterIndexSelectedSource", "Source", "/tmp/core.pdf", "/tmp/core.pdf")
                ],
                Actions:
                [
                    new DesktopDialogAction("open_source", "Open Linked PDF", true)
                ])
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("open_source", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.master_index", published.ActiveDialog!.Id);
        StringAssert.Contains(published.Notice ?? string.Empty, "SR5 Core");
    }

    [TestMethod]
    public async Task CoordinateAsync_switch_sourcebook_master_index_keeps_dialog_open_with_notice()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = WithFieldValues(
                factory.CreateCommandDialog(
                    "master_index",
                    CreateProfile("Ghost Runner", "GST"),
                    DesktopPreferenceState.Default,
                    activeSectionJson: null,
                    currentWorkspace: null,
                    rulesetId: RulesetDefaults.Sr5,
                    masterIndex: CreateMasterIndexResponse()),
                ("masterIndexActiveFile", "weapons.xml"),
                ("masterIndexCurrentFile", "weapons.xml · 27 indexed entries"),
                ("masterIndexActiveResultKey", string.Empty))
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("switch_sourcebook", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.master_index", published.ActiveDialog!.Id);
        Assert.AreEqual("street-wyrd", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "masterIndexActiveSourcebookId"));
        Assert.AreEqual("armor.xml", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "masterIndexActiveFile"));
        Assert.AreEqual("SW · Street Wyrd", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "masterIndexCurrentSourcebook"));
        StringAssert.Contains(published.Notice ?? string.Empty, "Street Wyrd");
        StringAssert.Contains(published.Notice ?? string.Empty, "armor.xml");
    }

    [TestMethod]
    public async Task CoordinateAsync_switch_file_master_index_cycles_active_file_and_rebuilds_dialog()
    {
        DialogCoordinator coordinator = new();
        DesktopDialogFactory factory = new();
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveDialog = factory.CreateCommandDialog(
                "master_index",
                CreateProfile("Ghost Runner", "GST"),
                DesktopPreferenceState.Default,
                activeSectionJson: null,
                currentWorkspace: null,
                rulesetId: RulesetDefaults.Sr5,
                masterIndex: CreateMasterIndexResponse())
        };

        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published);

        await coordinator.CoordinateAsync("switch_file", context, CancellationToken.None);

        Assert.IsNotNull(published.ActiveDialog);
        Assert.AreEqual("dialog.master_index", published.ActiveDialog!.Id);
        Assert.AreEqual("weapons.xml", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "masterIndexActiveFile"));
        Assert.AreEqual("weapons.xml", DesktopDialogFieldValueParser.GetValue(published.ActiveDialog, "masterIndexFileSelection"));
        StringAssert.Contains(published.Notice ?? string.Empty, "weapons.xml");
    }

    private static CharacterProfileSection CreateProfile(string name, string alias)
    {
        return new CharacterProfileSection(
            Name: name,
            Alias: alias,
            PlayerName: string.Empty,
            Metatype: "Human",
            Metavariant: string.Empty,
            Sex: string.Empty,
            Age: string.Empty,
            Height: string.Empty,
            Weight: string.Empty,
            Hair: string.Empty,
            Eyes: string.Empty,
            Skin: string.Empty,
            Concept: string.Empty,
            Description: string.Empty,
            Background: string.Empty,
            CreatedVersion: string.Empty,
            AppVersion: string.Empty,
            BuildMethod: string.Empty,
            GameplayOption: string.Empty,
            Created: true,
            Adept: false,
            Magician: false,
            Technomancer: false,
            AI: false,
            MainMugshotIndex: 0,
            MugshotCount: 1);
    }

    private static DesktopDialogState WithFieldValues(DesktopDialogState dialog, params (string FieldId, string Value)[] replacements)
    {
        return dialog with
        {
            Fields = dialog.Fields
                .Select(field =>
                {
                    foreach ((string fieldId, string value) in replacements)
                    {
                        if (string.Equals(field.Id, fieldId, StringComparison.Ordinal))
                        {
                            return field with
                            {
                                Value = value,
                                Placeholder = value
                            };
                        }
                    }

                    return field;
                })
                .ToArray()
        };
    }

    private static MasterIndexResponse CreateMasterIndexResponse()
    {
        return new MasterIndexResponse(
            Count: 4,
            GeneratedUtc: DateTimeOffset.UtcNow,
            Files:
            [
                new MasterIndexFileEntry("books.xml", "chummer", 42),
                new MasterIndexFileEntry("weapons.xml", "chummer", 27),
                new MasterIndexFileEntry("armor.xml", "chummer", 18)
            ],
            ReferenceLanePosture: "governed",
            SourcebookCount: 12,
            Sourcebooks:
            [
                new MasterIndexSourcebookEntry(
                    Id: "core-rulebook",
                    Code: "CRB",
                    Name: "Core Rulebook",
                    Permanent: true,
                    ReferencePosture: "governed",
                    RuleSnippetCount: 16,
                    RuleSnippets:
                    [
                        new MasterIndexRuleSnippetEntry(
                            Language: "en-us",
                            Page: 20,
                            Snippet: "Reference notes stay in this pane while the selected entry remains visible.",
                            Provenance: "books.xml"),
                        new MasterIndexRuleSnippetEntry(
                            Language: "en-us",
                            Page: 21,
                            Snippet: "Indexed source detail remains on the right, matching the legacy utility posture.",
                            Provenance: "books.xml")
                    ],
                    ReferenceSourcePosture: "governed",
                    LocalPdfPath: "/books/core-rulebook.pdf",
                    ReferenceUrl: "https://example.test/core-rulebook"),
                new MasterIndexSourcebookEntry(
                    Id: "street-wyrd",
                    Code: "SW",
                    Name: "Street Wyrd",
                    Permanent: false,
                    ReferencePosture: "stale",
                    RuleSnippetCount: 6,
                    RuleSnippets:
                    [
                        new MasterIndexRuleSnippetEntry(
                            Language: "en-us",
                            Page: 122,
                            Snippet: "Street Wyrd armor-side note keeps the preview populated after switching books.",
                            Provenance: "armor.xml")
                    ],
                    ReferenceSourcePosture: "stale",
                    ReferenceSnapshot: "https://example.test/snapshots/street-wyrd")
            ],
            ReferenceCoveragePercent: 67,
            SourcebooksWithSnippets: 8,
            ReferenceSourceLanePosture: "governed",
            SourcebooksWithGovernedReferenceSources: 9,
            SourcebooksWithStaleReferenceSources: 2,
            SourcebooksMissingReferenceSources: 1,
            ReferenceSourceLaneReceipt: "all sourcebooks expose governed PDF/URL/site-snapshot references.",
            SettingsLanePosture: "governed",
            SettingsProfileCount: 6,
            SettingsProfilesWithSourceToggles: 5,
            DistinctSourcebookToggles: 24,
            SourceToggleLanePosture: "governed",
            SourceSelectionLaneReceipt: "sourcebook selection is governed by 24 toggles across 12 sourcebooks (67% coverage).",
            SourcebookToggleCoveragePercent: 67,
            CustomDataLanePosture: "partial",
            CustomDataLaneReceipt: "custom-data lane is partial: 2 configured custom-data directories stay governed but not yet fully automated.",
            CustomDataAuthoringLaneReceipt: "custom-data authoring is partial: 2 configured custom-data directories with stale overlay bridge posture.",
            SettingsProfilesWithCustomDataDirectories: 2,
            DistinctCustomDataDirectoryCount: 2,
            XmlBridgePosture: "governed",
            XmlBridgeLaneReceipt: "xml bridge is governed: 2 enabled data overlays expose XML payloads.",
            EnabledDataOverlayCount: 2,
            TranslatorLanePosture: "governed",
            TranslatorLaneReceipt: "translator lane is governed: 6 translator corpus files and 3 enabled language overlays.",
            TranslatorBridgePosture: "governed",
            TranslatorLanguageCount: 6,
            EnabledLanguageOverlayCount: 3,
            OnlineStorageLanePosture: "partial",
            OnlineStorageReceiptPosture: "stale",
            OnlineStorageLaneReceipt: "online storage lane is partial: 1/2 continuity receipts are current with stale release proof on one required host lane.",
            OnlineStorageReceiptsCovered: 1,
            OnlineStorageReceiptsExpected: 2,
            OnlineStorageCoveragePercent: 50,
            ImportOracleLanePosture: "partial",
            ImportOracleReceiptPosture: "stale",
            LegacyChummer4FixtureCount: 18,
            LegacyChummer5FixtureCount: 31,
            HeroLabFixtureCount: 0,
            AdjacentSr6OracleReceiptPosture: "partial",
            AdjacentSr6OracleSourcesCovered: 1,
            AdjacentSr6OracleSourcesExpected: 2,
            ImportOracleSourcesCovered: 3,
            ImportOracleSourcesExpected: 4,
            ImportOracleCoveragePercent: 75,
            ImportOracleMissingSources: ["Hero Lab"],
            ImportOracleLaneReceipt: "import oracle is partial: 3/4 fixture families covered (missing: Hero Lab), adjacent SR6 oracle coverage 1/2.",
            AdjacentSr6OracleLaneReceipt: "adjacent SR6 oracle lane is partial: 1/2 covered with stale receipts for Genesis/CommLink.",
            Sr6SupplementLanePosture: "partial",
            Sr6DesignerToolsPosture: "partial",
            Sr6DesignerFamiliesAvailable: 4,
            Sr6DesignerFamiliesExpected: 5,
            HouseRuleLanePosture: "governed",
            HouseRuleOverlayCount: 3,
            Sr6SuccessorLaneReceipt: "sr6 successor lane is partial: supplement/governed designers/house-rule posture remains mixed.");
    }

    [TestMethod]
    public async Task CoordinateAsync_contact_add_from_pets_emits_pet_quick_add()
    {
        DialogCoordinator coordinator = new();
        WorkspaceQuickAddRequest? captured = null;
        CharacterOverviewState published = CharacterOverviewState.Empty with
        {
            ActiveSectionId = "pets",
            ActiveDialog = new DesktopDialogState(
                Id: "dialog.ui.contact_add",
                Title: "Add Pet",
                Message: null,
                Fields:
                [
                    new DesktopDialogField("uiContactName", "Name", "Rex", "Pet Name"),
                    new DesktopDialogField("uiContactRole", "Role", "Companion", "Contact"),
                    new DesktopDialogField("uiContactConnection", "Connection", "1", "0"),
                    new DesktopDialogField("uiContactLoyalty", "Loyalty", "1", "0")
                ],
                Actions:
                [
                    new DesktopDialogAction("add", "Add", true)
                ])
        };
        DialogCoordinationContext context = new(
            State: published,
            Publish: state => published = state,
            ImportAsync: static (_, _) => Task.CompletedTask,
            UpdateMetadataAsync: static (_, _) => Task.CompletedTask,
            GetState: () => published,
            ApplyQuickAddAsync: (request, _) =>
            {
                captured = request;
                return Task.CompletedTask;
            });

        await coordinator.CoordinateAsync("add", context, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(WorkspaceQuickAddKinds.Pet, captured.Kind);
        Assert.AreEqual("Rex", captured.Name);
        Assert.IsNull(published.ActiveDialog);
        StringAssert.Contains(published.Notice, "Pet 'Rex' added.");
    }

    private static DesktopDialogState BuildNewCharacterContinuationDialog(
        string? rulesetId,
        string? buildMethod,
        bool houseRulesEnabled,
        string name,
        string alias)
    {
        MethodInfo method = typeof(DesktopDialogFactory)
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(candidate =>
                string.Equals(candidate.Name, "BuildNewCharacterContinuationDialog", StringComparison.Ordinal)
                && candidate.GetParameters().Length == 5)
            ?? throw new InvalidOperationException("BuildNewCharacterContinuationDialog was not found.");

        return (DesktopDialogState)(method.Invoke(null, [rulesetId, buildMethod, houseRulesEnabled, name, alias])
            ?? throw new InvalidOperationException("BuildNewCharacterContinuationDialog returned null."));
    }

    private static DesktopDialogState BuildNewCharacterContinuationDialog(
        string? rulesetId,
        string? buildMethod,
        bool houseRulesEnabled,
        string name,
        string alias,
        string workflowOriginSource)
        => BuildNewCharacterContinuationDialog(
            rulesetId,
            buildMethod,
            houseRulesEnabled,
            name,
            alias,
            DesktopPreferenceState.Default,
            workflowOriginSource,
            characterSetting: null,
            ignoreRules: false);

    private static DesktopDialogState BuildNewCharacterContinuationDialog(
        string? rulesetId,
        string? buildMethod,
        bool houseRulesEnabled,
        string name,
        string alias,
        DesktopPreferenceState preferences,
        string? workflowOriginSource,
        string? characterSetting,
        bool ignoreRules)
    {
        MethodInfo method = typeof(DesktopDialogFactory)
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(candidate =>
                string.Equals(candidate.Name, "BuildNewCharacterContinuationDialog", StringComparison.Ordinal)
                && candidate.GetParameters().Length == 9)
            ?? throw new InvalidOperationException("BuildNewCharacterContinuationDialog was not found.");

        return (DesktopDialogState)(method.Invoke(
                null,
                [rulesetId, buildMethod, houseRulesEnabled, name, alias, preferences, workflowOriginSource, characterSetting, ignoreRules])
            ?? throw new InvalidOperationException("BuildNewCharacterContinuationDialog returned null."));
    }

    private static DesktopDialogState BuildInitialNewCharacterDialog(
        string rulesetId,
        string buildMethod,
        string name,
        string alias)
        => new(
            "dialog.new_character",
            "Select Build Method",
            null,
            [
                new DesktopDialogField("newCharacterRulesetId", "Ruleset", rulesetId, rulesetId),
                new DesktopDialogField("newCharacterName", "Character Name", name, name),
                new DesktopDialogField("newCharacterAlias", "Alias", alias, alias),
                new DesktopDialogField("newCharacterBuildMethod", "Build Method", buildMethod, buildMethod),
                new DesktopDialogField("newCharacterSetting", "Character Setting", "Core Rulebook", "Core Rulebook"),
                new DesktopDialogField("newCharacterHouseRulesEnabled", "House Rules", "false", "false"),
                new DesktopDialogField("newCharacterIgnoreRules", "Ignore Rules", "false", "false")
            ],
            [new DesktopDialogAction("create_character", "Create", true)]);

    private static CharacterCreationBootstrapReceipt CreateBootstrapReceipt(
        CharacterCreationBootstrapRequest request,
        CharacterWorkspaceId workspaceId)
    {
        string canonicalDigest = "sha256:" + new string('a', 64);
        string[] sourceAnchorIds = CharacterCreationBootstrapProfiles.ExpectedSourceAnchorIds(
            request.BuildMethod,
            request.SettingsProfileId);
        var unsignedBinding = new CharacterCreationBootstrapBinding(
            CharacterCreationBootstrapSchemas.BindingV1,
            CharacterCreationBootstrapStages.AwaitingFoundationSelection,
            workspaceId,
            request.RulesetId,
            request.BuildMethod,
            request.SettingsProfileId,
            CharacterCreationBootstrapRevisions.InitialContentRevision,
            CharacterCreationBootstrapRevisions.InitialSavedRevision,
            canonicalDigest,
            canonicalDigest,
            canonicalDigest,
            request.BuildMethod is CharacterCreationBuildMethods.Priority
                or CharacterCreationBuildMethods.SumToTen
                ? canonicalDigest
                : string.Empty,
            CharacterCreationBootstrapProfiles.SettingsSourceAnchor(request.RulesetId, request.SettingsProfileId),
            sourceAnchorIds,
            string.Empty);
        CharacterCreationBootstrapBinding binding = unsignedBinding with
        {
            BindingDigest = CharacterCreationBootstrapBindingDigest.Compute(unsignedBinding)
        };
        var unsignedReceipt = new CharacterCreationBootstrapReceipt(
            CharacterCreationBootstrapSchemas.ReceiptV1,
            workspaceId,
            CharacterCreationBootstrapRevisions.InitialContentRevision,
            CharacterCreationBootstrapRevisions.InitialSavedRevision,
            new CharacterFileSummary(
                request.Name.Trim(),
                request.Alias.Trim(),
                string.Empty,
                request.BuildMethod,
                "5.225.0",
                "5.225.0",
                0,
                0,
                false),
            binding,
            sourceAnchorIds,
            string.Empty);
        return unsignedReceipt with
        {
            ReceiptDigest = CharacterCreationBootstrapReceiptDigest.Compute(unsignedReceipt)
        };
    }

    private sealed class SuccessfulDiceEvaluator : IEngineEvaluator
    {
        public ValueTask<RulesetCapabilityInvocationResult> InvokeAsync(
            RulesetCapabilityInvocationRequest request,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string expression = request.Arguments
                .FirstOrDefault(argument => string.Equals(argument.Name, "expression", StringComparison.Ordinal))
                ?.Value.StringValue
                ?? "1d6";

            return ValueTask.FromResult(new RulesetCapabilityInvocationResult(
                Success: true,
                Output: new RulesetCapabilityValue(
                    Kind: RulesetCapabilityValueKinds.String,
                    StringValue: $"{expression} => 13"),
                Diagnostics: []));
        }
    }
}
