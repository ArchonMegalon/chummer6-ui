using Chummer.Contracts.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using System.Linq;
using System.Text;

namespace Chummer.Presentation.Overview;

public static class OverviewCommandPolicy
{
    public const string RuntimeInspectorCommandId = AppCommandIds.RuntimeInspector;

    private static readonly HashSet<string> MenuCommandIds = new(StringComparer.Ordinal)
    {
        "file", "edit", "special", "tools", "windows", "help"
    };

    private static readonly HashSet<string> ImportHintCommandIds = new(StringComparer.Ordinal)
    {
        "open_character", "open_for_printing", "open_for_export"
    };

    private static readonly HashSet<string> DialogCommandIds = new(StringComparer.Ordinal)
    {
        RuntimeInspectorCommandId,
        "new_character",
        "new_character_origin",
        "new_window",
        "wiki",
        "discord",
        "show_login_video",
        "revision_history",
        "dumpshock",
        "print_setup",
        "print_multiple",
        "dice_roller",
        "global_settings",
        "switch_ruleset",
        "character_settings",
        "translator",
        "xml_editor",
        "open_sourcebooks",
        "open_errata",
        "open_custom_data",
        "update_data_packs",
        "validate_data_scope",
        "open_data_folder",
        "master_index",
        "character_roster",
        "data_exporter",
        "export_character",
        DesktopAliceAssistant.CommandId,
        "report_bug",
        "about",
        "hero_lab_importer",
        "update"
    };

    private static readonly HashSet<string> EditorRelayCommandIds = new(StringComparer.Ordinal)
    {
        "copy", "paste"
    };

    private static readonly HashSet<string> AiFeatureCommandIds = new(StringComparer.Ordinal)
    {
        DesktopAliceAssistant.CommandId,
        "new_character_origin"
    };

    private static readonly HashSet<string> AiFeatureCharacterOrCompanionOptionIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "AI",
        "A.I",
        "A.I.",
        "Artificial Intelligence",
        "Digital Companion",
        "Digital Entity",
        "E-Ghost",
        "Machine Mind",
        "Synthetic Intelligence",
        "Xenosapient",
        "Explain Companion",
        "Open Explain Companion"
    };

    private static readonly HashSet<string> NormalizedAiFeatureCharacterOrCompanionOptionIds = new(StringComparer.Ordinal)
    {
        "ai",
        "ais",
        "a i",
        "a i s",
        "artificial intelligence",
        "digital companion",
        "digital entity",
        "digital intelligence",
        "machine mind",
        "synthetic intelligence",
        "e ghost",
        "xenosapient",
        "xenosapients",
        "explain companion",
        "open explain companion",
        "ai companion"
    };

    private static readonly HashSet<string> AiFeatureHorizonIds = new(StringComparer.Ordinal)
    {
        "alice",
        "local_co_processor"
    };

    private static readonly string[] AiFeatureRoutePrefixes =
    [
        "/alice",
        "/account/alice",
        "/local-co-processor",
        "/account/local-co-processor"
    ];

    private static readonly HashSet<string> OnlineCampaignRunHorizonIds = new(StringComparer.Ordinal)
    {
        "black_ledger",
        "runsite",
        "run_control",
        "table_pulse",
        "ghostwire",
        "anarchy"
    };

    private static readonly string[] OnlineCampaignRunRoutePrefixes =
    [
        "/ledger",
        "/account/ledger",
        "/account/runsites",
        "/account/run-control"
    ];

    private static readonly HashSet<string> CoreCommandIds = new(StringComparer.Ordinal)
    {
        "save_character",
        "save_character_as",
        "print_character",
        "print_preview",
        "refresh_character",
        "new_critter",
        "exit",
        "close_all",
        "restart",
        "close_window"
    };

    public static bool IsMenuCommand(string commandId) => MenuCommandIds.Contains(commandId);

    public static bool IsImportHintCommand(string commandId) => ImportHintCommandIds.Contains(commandId);

    public static bool IsDialogCommand(string commandId) => DialogCommandIds.Contains(commandId);

    public static bool IsRuntimeInspectorCommand(string commandId)
        => string.Equals(commandId, RuntimeInspectorCommandId, StringComparison.Ordinal);

    public static bool IsEditorRelayCommand(string commandId) => EditorRelayCommandIds.Contains(commandId);

    public static string? GetStandaloneOriginDisabledReason(CharacterOverviewState state)
    {
        var activeId = state.Session.ActiveWorkspaceId ?? state.WorkspaceId;
        if (activeId is null || state.WorkspaceId != activeId)
            return null;

        var workspace = state.ActiveWorkspace ?? state.OpenWorkspaces.FirstOrDefault(item => item.Id == activeId);
        string? method = string.IsNullOrWhiteSpace(state.Build?.BuildMethod)
            ? state.Profile?.BuildMethod
            : state.Build.BuildMethod;
        bool usesIntegratedBook = workspace?.RulesetId switch
        {
            RulesetDefaults.Sr5 => string.Equals(method, CharacterCreationBuildMethods.LifeModules, StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "LifeModules", StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "Life Modules", StringComparison.OrdinalIgnoreCase),
            RulesetDefaults.Sr6 => string.Equals(method, Sr6CharacterCreationBuildMethods.LifePath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(method, "Life Path", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
        return usesIntegratedBook
            ? DesktopLocalizationCatalog.GetRequiredString("desktop.origin.creation_method_book", state.Preferences.Language)
            : null;
    }

    public static bool IsAiFeatureCommand(string commandId) => AiFeatureCommandIds.Contains(commandId);

    public static bool IsBlockedByAiFeaturePreference(string commandId, DesktopPreferenceState preferences)
        => preferences.DisableAiFeatures && IsAiFeatureCommand(commandId);

    public static bool IsAiFeatureCharacterOrCompanionOption(string optionId)
    {
        string token = (optionId ?? string.Empty).Trim();
        return AiFeatureCharacterOrCompanionOptionIds.Contains(token)
            || token.StartsWith("A.I. -", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("AI -", StringComparison.OrdinalIgnoreCase)
            || IsNormalizedAiFeatureCharacterOrCompanionOption(token);
    }

    private static bool IsNormalizedAiFeatureCharacterOrCompanionOption(string token)
    {
        string normalized = NormalizeAiOptionToken(token);
        if (NormalizedAiFeatureCharacterOrCompanionOptionIds.Contains(normalized))
        {
            return true;
        }

        string padded = $" {normalized} ";
        return padded.Contains(" ai ", StringComparison.Ordinal)
            || padded.Contains(" ais ", StringComparison.Ordinal)
            || padded.Contains(" a i ", StringComparison.Ordinal)
            || normalized.Contains("artificial intelligence", StringComparison.Ordinal)
            || normalized.Contains("digital companion", StringComparison.Ordinal)
            || normalized.Contains("digital entity", StringComparison.Ordinal)
            || normalized.Contains("digital intelligence", StringComparison.Ordinal)
            || normalized.Contains("e ghost", StringComparison.Ordinal)
            || normalized.Contains("machine mind", StringComparison.Ordinal)
            || normalized.Contains("synthetic intelligence", StringComparison.Ordinal)
            || normalized.Contains("xenosapient", StringComparison.Ordinal)
            || normalized.Contains("explain companion", StringComparison.Ordinal);
    }

    private static string NormalizeAiOptionToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        bool lastWasSpace = true;
        foreach (char character in value)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                lastWasSpace = false;
                continue;
            }

            if (!lastWasSpace)
            {
                builder.Append(' ');
                lastWasSpace = true;
            }
        }

        return builder.ToString().Trim();
    }

    public static bool IsBlockedByAiFeaturePreferenceForCharacterOrCompanionOption(
        string optionId,
        DesktopPreferenceState preferences)
        => preferences.DisableAiFeatures && IsAiFeatureCharacterOrCompanionOption(optionId);

    public static bool IsAiFeatureHorizon(string horizonId) => AiFeatureHorizonIds.Contains(horizonId);

    public static bool IsBlockedByAiFeaturePreferenceForHorizon(string horizonId, DesktopPreferenceState preferences)
        => preferences.DisableAiFeatures && IsAiFeatureHorizon(horizonId);

    public static bool IsAiFeatureRoute(string relativeHref)
        => AiFeatureRoutePrefixes.Any(prefix =>
            relativeHref.Equals(prefix, StringComparison.Ordinal)
            || relativeHref.StartsWith(prefix + "/", StringComparison.Ordinal)
            || relativeHref.StartsWith(prefix + "#", StringComparison.Ordinal)
            || relativeHref.StartsWith(prefix + "?", StringComparison.Ordinal));

    public static bool IsBlockedByAiFeaturePreferenceForRoute(string relativeHref, DesktopPreferenceState preferences)
        => preferences.DisableAiFeatures && IsAiFeatureRoute(relativeHref);

    public static bool IsOnlineCampaignRunHorizon(string horizonId)
        => OnlineCampaignRunHorizonIds.Contains(horizonId);

    public static bool IsHiddenByOnlineCampaignRunPreferenceForHorizon(string horizonId, DesktopPreferenceState preferences)
        => !preferences.ShowOnlineCampaignRunSurfaces && IsOnlineCampaignRunHorizon(horizonId);

    public static bool IsOnlineCampaignRunRoute(string relativeHref)
        => OnlineCampaignRunRoutePrefixes.Any(prefix =>
            relativeHref.Equals(prefix, StringComparison.Ordinal)
            || relativeHref.StartsWith(prefix + "/", StringComparison.Ordinal)
            || relativeHref.StartsWith(prefix + "#", StringComparison.Ordinal)
            || relativeHref.StartsWith(prefix + "?", StringComparison.Ordinal));

    public static bool IsHiddenByOnlineCampaignRunPreferenceForRoute(string relativeHref, DesktopPreferenceState preferences)
        => !preferences.ShowOnlineCampaignRunSurfaces && IsOnlineCampaignRunRoute(relativeHref);

    public static bool IsKnownSharedCommand(string commandId)
    {
        return CoreCommandIds.Contains(commandId)
            || IsMenuCommand(commandId)
            || IsImportHintCommand(commandId)
            || IsDialogCommand(commandId)
            || IsEditorRelayCommand(commandId);
    }
}
