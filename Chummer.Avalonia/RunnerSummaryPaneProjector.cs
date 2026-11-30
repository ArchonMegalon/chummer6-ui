using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Chummer.Avalonia.Controls;
using Chummer.Contracts.Characters;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

/// <summary>
/// WIN-012 T1127: projects the Chummer5a-equivalent right-hand summary pane (splitMain Panel2)
/// that tracks the ACTIVE runner across section/tab navigation. Identity and balances are taken
/// from the runner-level overview sections (Profile/Progress) so the pane keeps tracking the same
/// runner while the operator navigates sections; per-section preview JSON only supplements
/// per-section details (attributes, tracks, defenses, spell defense) when present.
/// </summary>
public static class RunnerSummaryPaneProjector
{
    private const string DefaultCaption = "Tracks the active runner.";

    internal static RunnerSummaryPaneState Project(
        CharacterOverviewState state,
        string? activeRulesetId)
    {
        ArgumentNullException.ThrowIfNull(state);

        CharacterProfileSection? profile = state.Profile;
        CharacterProgressSection? progress = state.Progress;
        bool hasRunner = profile is not null
            || progress is not null
            || state.ActiveWorkspace is not null;

        if (!hasRunner)
        {
            return RunnerSummaryPaneState.Empty;
        }

        string title = BuildTitle(profile, state);
        string? rulesetLabel = BuildRulesetLabel(activeRulesetId, profile?.GameplayOption);
        JsonObject? sectionRoot = TryParseRootObject(state.ActiveSectionJson);
        bool profileCreated = profile?.Created ?? false;

        // ---- Identity group ----
        List<RunnerSummaryPaneFact> identity = [];
        AppendFact(identity, "Name", FirstNonBlank(profile?.Name, profile?.Alias) ?? "(unnamed)");
        AppendFact(identity, "Alias", profile?.Alias);
        AppendFact(identity, "Player", profile?.PlayerName);
        AppendFact(identity, "Metatype", profile?.Metatype);
        AppendFact(identity, "Sex / Age", CombineNonBlank(" / ", profile?.Sex, profile?.Age));
        AppendFact(identity, "Height / Weight", CombineNonBlank(" / ", profile?.Height, profile?.Weight));
        AppendFact(identity, "Hair / Eyes / Skin", CombineNonBlank(" / ", profile?.Hair, profile?.Eyes, profile?.Skin));
        AppendFact(identity, "Concept", profile?.Concept);
        AppendFact(identity, "Description", profile?.Description);
        AppendFact(identity, "Background", profile?.Background);

        // ---- Build group ----
        List<RunnerSummaryPaneFact> build = [];
        AppendFact(build, "Build", FirstNonBlank(profile?.BuildMethod, state.ActiveWorkspace?.RulesetId));
        AppendFact(build, "Ruleset", rulesetLabel);
        AppendFact(build, "Attributes", FirstNonBlank(
            ReadScalar(sectionRoot, "totalAttributes"),
            progress?.TotalAttributes.ToString(CultureInfo.InvariantCulture)));
        AppendFact(build, "Special", progress is null ? null : progress.TotalSpecial.ToString(CultureInfo.InvariantCulture));
        AppendFact(build, "Essence", progress is null ? null : progress.TotalEssence.ToString("0.###", CultureInfo.InvariantCulture));

        // ---- Resources group (runner-level balances) ----
        List<RunnerSummaryPaneFact> resources = [];
        AppendFact(resources, "Karma", FormatKarma(progress?.Karma));
        AppendFact(resources, "Nuyen", FormatNuyen(progress?.Nuyen));
        AppendFact(resources, "Starting Nuyen", progress is null ? null : FormatNuyen(progress.StartingNuyen));
        AppendFact(resources, "Street Cred", progress is null ? null : progress.StreetCred.ToString(CultureInfo.InvariantCulture));
        AppendFact(resources, "Notoriety", progress is null ? null : progress.Notoriety.ToString(CultureInfo.InvariantCulture));
        AppendFact(resources, "Public Awareness", progress is null ? null : progress.PublicAwareness.ToString(CultureInfo.InvariantCulture));

        // ---- Tracks group (condition monitor) ----
        List<RunnerSummaryPaneFact> tracks = [];
        string? physicalSummary = BuildTrackSummary(
            ReadScalar(sectionRoot, "physicalTrack"),
            ReadScalar(sectionRoot, "physicalFilled"));
        string? stunSummary = BuildTrackSummary(
            ReadScalar(sectionRoot, "stunTrack"),
            ReadScalar(sectionRoot, "stunFilled"));
        if (physicalSummary is not null)
        {
            AppendFact(tracks, "Physical CM", physicalSummary);
        }

        if (stunSummary is not null)
        {
            AppendFact(tracks, "Stun CM", stunSummary);
        }

        if (tracks.Count == 0 && progress is not null)
        {
            AppendFact(tracks, "Physical CM", progress.PhysicalCmFilled.ToString(CultureInfo.InvariantCulture) + " filled");
            AppendFact(tracks, "Stun CM", progress.StunCmFilled.ToString(CultureInfo.InvariantCulture) + " filled");
        }

        // ---- Defenses group ----
        List<RunnerSummaryPaneFact> defenses = [];
        AppendFact(defenses, "Armor", ReadScalar(sectionRoot, "armor"));
        AppendFact(defenses, "Physical (Body+Armor)", ReadScalar(sectionRoot, "physicalDefense"));
        AppendFact(defenses, "Mental (Will+INT/LOG)", ReadScalar(sectionRoot, "mentalDefense"));
        AppendFact(defenses, "Spell Defense", FirstNonBlank(
            ReadScalar(sectionRoot, "spellDefense"),
            ReadScalar(sectionRoot, "currentCounterspellingDice")));

        // ---- Combat group ----
        List<RunnerSummaryPaneFact> combat = [];
        JsonObject? combatObj = ReadObject(sectionRoot, "combat");
        AppendFact(combat, "Initiative", combatObj is null ? null : ReadString(combatObj, "initiative"));
        AppendFact(combat, "Essence", FirstNonBlank(
            combatObj is null ? null : ReadScalar(combatObj, "essence"),
            progress is null ? null : progress.TotalEssence.ToString("0.###", CultureInfo.InvariantCulture)));

        List<RunnerSummaryPaneGroup> groups =
        [
            new RunnerSummaryPaneGroup("Identity", identity, "No identity facts recorded yet."),
            new RunnerSummaryPaneGroup("Build", build, "No build facts recorded yet."),
            new RunnerSummaryPaneGroup("Resources", resources, "No balances recorded yet."),
            new RunnerSummaryPaneGroup("Tracks", tracks, "Condition-monitor tracks appear once a track-bearing section is open."),
            new RunnerSummaryPaneGroup("Defenses", defenses, "Defenses appear once a defense-bearing section is open."),
            new RunnerSummaryPaneGroup("Combat", combat, "Initiative appears once a combat-bearing section is open."),
        ];

        string footer = profileCreated
            ? "Career runner · summary tracks the active workspace"
            : "Creation draft · summary tracks the active draft";

        return new RunnerSummaryPaneState(
            Title: title,
            RulesetLabel: rulesetLabel,
            Caption: DefaultCaption,
            Groups: groups,
            FooterText: footer,
            HasRunner: true,
            IsCreationDraft: !profileCreated);
    }

    internal static RunnerSummaryPaneState Empty => RunnerSummaryPaneState.Empty;

    private static string BuildTitle(CharacterProfileSection? profile, CharacterOverviewState state)
    {
        string? name = FirstNonBlank(profile?.Name, profile?.Alias);
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        string? workspaceTitle = state.ActiveWorkspace?.Name;
        return string.IsNullOrWhiteSpace(workspaceTitle) ? "Runner Summary" : workspaceTitle;
    }

    private static string? BuildRulesetLabel(string? activeRulesetId, string? gameplayOption)
    {
        string? label = FirstNonBlank(activeRulesetId, gameplayOption);
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        return label.ToUpperInvariant();
    }

    private static void AppendFact(List<RunnerSummaryPaneFact> facts, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        facts.Add(new RunnerSummaryPaneFact(label, value));
    }

    private static string? CombineNonBlank(string separator, params string?[] parts)
    {
        string[] nonBlank = parts
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim())
            .ToArray();
        if (nonBlank.Length == 0)
        {
            return null;
        }

        return string.Join(separator, nonBlank);
    }

    private static string? FirstNonBlank(params string?[] candidates)
    {
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? FormatKarma(decimal? karma)
    {
        if (karma is null)
        {
            return null;
        }

        return karma.Value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string? FormatNuyen(decimal? nuyen)
    {
        if (nuyen is null)
        {
            return null;
        }

        return "¥" + nuyen.Value.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static string? BuildTrackSummary(string? total, string? filled)
    {
        if (string.IsNullOrWhiteSpace(total) && string.IsNullOrWhiteSpace(filled))
        {
            return null;
        }

        return $"{filled ?? "0"} / {total ?? "0"}";
    }

    private static JsonObject? TryParseRootObject(string? previewJson)
    {
        if (string.IsNullOrWhiteSpace(previewJson))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(previewJson) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadScalar(JsonObject? root, string propertyName)
    {
        if (root is null || root.TryGetPropertyValue(propertyName, out JsonNode? node) is false || node is null)
        {
            return null;
        }

        return node is JsonValue value && value.TryGetValue<string>(out string? text)
            ? text
            : node.ToJsonString();
    }


    private static string? ReadString(JsonObject? root, string propertyName)
    {
        if (root is null)
        {
            return null;
        }

        return root.TryGetPropertyValue(propertyName, out JsonNode? node) && node is JsonValue value && value.TryGetValue<string>(out string? text)
            ? text
            : null;
    }

    private static JsonObject? ReadObject(JsonObject? root, string propertyName)
    {
        if (root is null)
        {
            return null;
        }

        return root.TryGetPropertyValue(propertyName, out JsonNode? node) && node is JsonObject obj
            ? obj
            : null;
    }
}
