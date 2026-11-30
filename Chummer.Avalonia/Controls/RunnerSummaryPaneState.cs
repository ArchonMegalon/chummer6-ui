using System;
using System.Collections.Generic;

namespace Chummer.Avalonia.Controls;

/// <summary>Immutable snapshot pushed to RunnerSummaryPaneControl on every shell refresh.</summary>
public sealed record RunnerSummaryPaneState(
    string Title,
    string? RulesetLabel,
    string? Caption,
    IReadOnlyList<RunnerSummaryPaneGroup> Groups,
    string? FooterText,
    bool HasRunner = false,
    bool IsCreationDraft = false)
{
    public static RunnerSummaryPaneState Empty { get; } = new(
        Title: string.Empty,
        RulesetLabel: null,
        Caption: null,
        Groups: [],
        FooterText: null,
        HasRunner: false,
        IsCreationDraft: false);
}

public sealed record RunnerSummaryPaneGroup(
    string Heading,
    IReadOnlyList<RunnerSummaryPaneFact> Facts,
    string? EmptyText);

public sealed record RunnerSummaryPaneFact(
    string Label,
    string Value,
    bool IsEmphasized = false);
