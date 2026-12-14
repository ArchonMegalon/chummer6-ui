using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Content;
using Chummer.Contracts.Api;

namespace Chummer.Presentation.Overview;

public sealed class OverviewCommandDispatcher : IOverviewCommandDispatcher
{
    public async Task DispatchAsync(string commandId, OverviewCommandExecutionContext context, CancellationToken ct)
    {
        if (OverviewCommandPolicy.IsBlockedByAiFeaturePreference(commandId, context.State.Preferences))
        {
            context.Publish(context.State with
            {
                ActiveDialog = null,
                Error = null,
                Notice = "Helper buttons are hidden in Settings."
            });
            return;
        }

        if (commandId == "new_character_origin" && OverviewCommandPolicy.GetStandaloneOriginDisabledReason(context.State) is { } reason)
        {
            context.Publish(context.State with { Notice = reason });
            return;
        }

        if (OverviewCommandPolicy.IsRuntimeInspectorCommand(commandId))
        {
            await OpenRuntimeInspectorDialogAsync(context, ct);
            return;
        }

        if (OverviewCommandPolicy.IsMenuCommand(commandId))
        {
            // Menu roots are handled by the shell surface (open/close behavior is not a shared dialogue command).
            return;
        }

        if (OverviewCommandPolicy.IsImportHintCommand(commandId))
        {
            DesktopDialogState dialog = await BuildCommandDialogAsync(commandId, context, ct);
            context.Publish(context.State with
            {
                Error = null,
                ActiveDialog = dialog,
                Notice = $"Import flow ready for '{commandId}'."
            });
            return;
        }

        if (OverviewCommandPolicy.IsDialogCommand(commandId))
        {
            DesktopAliceAssistant.OriginReview? review = commandId == "new_character_origin"
                ? context.State.ActiveDialog?.ReviewedOrigin
                : null;
            if (review is not null && !review.IsCurrent(context.State.ActiveDialog!, context.State, context.CurrentWorkspace))
            {
                context.Publish(context.State with { Error = "Review the current runner and GM requirements again before opening Origin." });
                return;
            }

            DesktopDialogState dialog = await BuildCommandDialogAsync(commandId, context, ct);
            if (review is not null)
            {
                dialog = DesktopDialogFactory.ApplyReviewedOriginRequirements(dialog, review.Requirements, context.State.Preferences);
            }

            context.Publish(context.State with
            {
                Error = null,
                ActiveDialog = dialog
            });
            return;
        }

        if (OverviewCommandPolicy.IsEditorRelayCommand(commandId))
        {
            context.Publish(context.State with
            {
                Error = null,
                Notice = $"Command '{commandId}' dispatched to the active section editor."
            });
            return;
        }

        switch (commandId)
        {
            case "save_character":
                await context.SaveAsync(ct);
                return;
            case "save_character_as":
                await context.DownloadAsync(ct);
                return;
            case "print_character":
            case "print_preview":
                await context.PrintAsync(ct);
                return;
            case "open_sourcebooks":
            case "open_errata":
            case "open_custom_data":
            case "update_data_packs":
            case "validate_data_scope":
            case "open_data_folder":
                context.Publish(context.State with
                {
                    ActiveDialog = null,
                    Error = null,
                    Notice = $"Rules data posture ready for '{commandId}'."
                });
                return;
            case "refresh_character":
                if (context.CurrentWorkspace is null)
                {
                    context.Publish(context.State with { Error = "No dossier loaded." });
                    return;
                }

                await context.LoadAsync(context.CurrentWorkspace.Value, ct);
                return;
            case "new_critter":
                await context.ImportAsync(
                    new WorkspaceImportDocument(
                        StarterWorkspaceXmlFactory.CreateCharacterXml(
                            ResolveDialogRulesetId(context) ?? RulesetDefaults.Sr5,
                            "New Critter",
                            "Critter",
                            "Priority",
                            isCritter: true),
                        ResolveDialogRulesetId(context) ?? RulesetDefaults.Sr5,
                        WorkspaceDocumentFormat.NativeXml),
                    ct);
                return;
            case "exit":
                context.Publish(context.State with
                {
                    Error = null,
                    Notice = "Exit is handled by the desktop shell."
                });
                return;
            case "show_login_video":
                context.Publish(context.State with
                {
                    Error = null,
                    Notice = "Matrix uplink dialog is handled by the desktop shell."
                });
                return;
            case "close_all":
            case "restart":
                await context.CloseAllAsync(ct, "Dossier reset complete.");
                return;
            case "close_window":
                if (context.CurrentWorkspace is null)
                {
                    context.Publish(context.State with
                    {
                        Error = null,
                        Notice = "No open runner to close."
                    });
                    return;
                }

                await context.CloseWorkspaceAsync(context.CurrentWorkspace.Value, ct);
                return;
            default:
                context.Publish(context.State with
                {
                    Error = $"Command '{commandId}' is not implemented in shared presenter yet."
                });
                return;
        }
    }

    private static async Task<DesktopDialogState> BuildCommandDialogAsync(
        string commandId,
        OverviewCommandExecutionContext context,
        CancellationToken ct)
    {
        MasterIndexResponse? masterIndex = null;
        TranslatorLanguagesResponse? translatorLanguages = null;
        if (RequiresMasterIndex(commandId))
        {
            masterIndex = await context.GetMasterIndexAsync(ct);
            if (string.Equals(commandId, "translator", StringComparison.Ordinal))
            {
                translatorLanguages = await context.GetTranslatorLanguagesAsync(ct);
            }
        }

        DesktopDialogState dialog = context.DialogFactory.CreateCommandDialog(
            commandId,
            context.State.Profile,
            context.State.Preferences,
            context.State.ActiveSectionJson,
            context.CurrentWorkspace,
            ResolveDialogRulesetId(context),
            activeSectionId: context.State.ActiveSectionId,
            activeDialogId: context.State.ActiveDialog?.Id,
            runtimeInspector: null,
            masterIndex: masterIndex,
            translatorLanguages: translatorLanguages,
            openWorkspaces: context.State.OpenWorkspaces);
        if (!string.Equals(commandId, DesktopAliceAssistant.CommandId, StringComparison.Ordinal))
        {
            return dialog;
        }

        string locale = DesktopLocalizationCatalog.NormalizeOrDefault(context.State.Preferences.Language);
        return await BuildGhostAlicePacketLoader.BindCurrentWorkspacePacketAsync(
            dialog,
            context.CurrentWorkspace?.Value,
            locale,
            context.GetBuildGhostAnalysisPacketAsync,
            ct).ConfigureAwait(false);
    }

    private static bool RequiresMasterIndex(string commandId)
        => string.Equals(commandId, "master_index", StringComparison.Ordinal)
            || string.Equals(commandId, "translator", StringComparison.Ordinal)
            || string.Equals(commandId, "xml_editor", StringComparison.Ordinal)
            || string.Equals(commandId, "hero_lab_importer", StringComparison.Ordinal);

    private static async Task OpenRuntimeInspectorDialogAsync(OverviewCommandExecutionContext context, CancellationToken ct)
    {
        string? rulesetId = ResolveDialogRulesetId(context);
        ShellBootstrapSnapshot bootstrap = await context.GetShellBootstrapAsync(rulesetId, ct);
        ActiveRuntimeStatusProjection? activeRuntime = bootstrap.ActiveRuntime;
        if (activeRuntime is null)
        {
            context.Publish(context.State with
            {
                ActiveDialog = null,
                Error = "No active runtime profile is available for inspection.",
                Notice = null
            });
            return;
        }

        RuntimeInspectorProjection? runtimeInspector = await context.GetRuntimeInspectorProfileAsync(
            activeRuntime.ProfileId,
            activeRuntime.RulesetId,
            ct);
        if (runtimeInspector is null)
        {
            context.Publish(context.State with
            {
                ActiveDialog = null,
                Error = $"Runtime profile '{activeRuntime.ProfileId}' could not be resolved.",
                Notice = null
            });
            return;
        }

        DesktopDialogState dialog = context.DialogFactory.CreateCommandDialog(
            OverviewCommandPolicy.RuntimeInspectorCommandId,
            context.State.Profile,
            context.State.Preferences,
            context.State.ActiveSectionJson,
            context.CurrentWorkspace,
            activeRuntime.RulesetId,
            activeSectionId: context.State.ActiveSectionId,
            activeDialogId: context.State.ActiveDialog?.Id,
            runtimeInspector,
            openWorkspaces: context.State.OpenWorkspaces);
        context.Publish(context.State with
        {
            ActiveDialog = dialog,
            Error = null,
            Notice = $"Runtime inspector opened for '{activeRuntime.ProfileId}'."
        });
    }

    private static string? ResolveDialogRulesetId(OverviewCommandExecutionContext context)
    {
        CharacterWorkspaceId? activeWorkspace = context.CurrentWorkspace;
        if (activeWorkspace is not null)
        {
            OpenWorkspaceState? workspace = context.State.OpenWorkspaces.FirstOrDefault(
                candidate => string.Equals(candidate.Id.Value, activeWorkspace.Value.Value, StringComparison.Ordinal));
            if (workspace is not null)
                return RulesetDefaults.NormalizeOptional(workspace.RulesetId);
        }

        string? commandRulesetId = context.State.Commands.FirstOrDefault()?.RulesetId;
        if (!string.IsNullOrWhiteSpace(commandRulesetId))
            return RulesetDefaults.NormalizeRequired(commandRulesetId);

        string? tabRulesetId = context.State.NavigationTabs.FirstOrDefault()?.RulesetId;
        return string.IsNullOrWhiteSpace(tabRulesetId)
            ? null
            : RulesetDefaults.NormalizeRequired(tabRulesetId);
    }

}
