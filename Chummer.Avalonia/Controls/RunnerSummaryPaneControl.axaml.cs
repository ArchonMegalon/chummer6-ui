using System;
using System.Collections.Generic;
using System.Globalization;
using global::Avalonia.Controls;
using global::Avalonia.Markup.Xaml;
using global::Avalonia.Media;

namespace Chummer.Avalonia.Controls;

/// <summary>
/// Chummer5a-equivalent right-hand summary pane (splitMain Panel2) for the classic workspace:
/// shows identity, build, resources, tracks, and defenses of the ACTIVE runner. Unlike the
/// per-section fact strip inside SectionHostControl, this pane is fed on every shell refresh,
/// so it keeps tracking the same runner while the operator navigates sections/tabs.
/// </summary>
public partial class RunnerSummaryPaneControl : UserControl
{
    private const string DefaultCaption = "Tracks the active runner.";

    public RunnerSummaryPaneControl()
    {
        InitializeComponent();
    }

    internal void UpdateSummary(RunnerSummaryPaneState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        SummaryPaneTitle.Text = string.IsNullOrWhiteSpace(state.Title) ? "Runner Summary" : state.Title;
        SummaryPaneRulesetBadge.Text = state.RulesetLabel ?? string.Empty;
        SummaryPaneCaption.Text = string.IsNullOrWhiteSpace(state.Caption) ? DefaultCaption : state.Caption;
        SummaryPaneFooter.Text = state.FooterText ?? string.Empty;

        SummaryPaneGroups.Children.Clear();
        foreach (RunnerSummaryPaneGroup group in state.Groups)
        {
            var header = new TextBlock
            {
                Text = group.Heading,
                Classes = { "shell-caption" },
                Margin = new global::Avalonia.Thickness(0, 0, 0, 4),
            };
            SummaryPaneGroups.Children.Add(header);

            var panel = new StackPanel { Spacing = 4 };
            foreach (RunnerSummaryPaneFact fact in group.Facts)
            {
                panel.Children.Add(CreateFactRow(fact.Label, fact.Value, fact.IsEmphasized));
            }

            if (group.Facts.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = group.EmptyText ?? "Not recorded yet.",
                    Classes = { "shell-caption" },
                    TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                    Opacity = 0.75,
                });
            }

            SummaryPaneGroups.Children.Add(panel);
        }

        SummaryPaneGroups.InvalidateMeasure();
        InvalidateMeasure();
    }

    private static Control CreateFactRow(string label, string value, bool emphasized)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var labelBlock = new TextBlock
        {
            Text = label,
            Classes = { "shell-caption" },
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            Margin = new global::Avalonia.Thickness(0, 0, 8, 0),
        };
        Grid.SetColumn(labelBlock, 0);
        grid.Children.Add(labelBlock);

        if (emphasized)
        {
            var valueBlock = new TextBlock
            {
                Text = value,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                Margin = new global::Avalonia.Thickness(0, 0, 0, 0),
            };
            Grid.SetColumn(valueBlock, 2);
            grid.Children.Add(valueBlock);
            return grid;
        }

        var valueText = new TextBlock
        {
            Text = value,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            Margin = new global::Avalonia.Thickness(0, 0, 0, 0),
        };
        Grid.SetColumn(valueText, 2);
        grid.Children.Add(valueText);
        return grid;
    }
}
