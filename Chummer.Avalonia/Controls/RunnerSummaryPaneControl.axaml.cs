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

        IReadOnlyList<RunnerSummaryPaneGroup> visibleGroups = ApplyClassicInfoTabs(state.Groups);
        RenderGroups(visibleGroups);
    }

    // ---- WIN-012 gen3: classic tabInfo sub-tabs ----
    // CharacterCareer.Designer.cs tabInfo hosts three sub-tabs: tabConditionMonitor
    // ("Condition Monitor"), tabOtherInfo ("Other Info") and tabDefenses ("Spell Defense").
    // We bucket the projected groups the same way and auto-select the first populated tab;
    // with no groups at all the strip hides (classic flat fallback, gen2 contract intact).

    /// <summary>Buckets projected groups into the three classic tabInfo tabs.</summary>
    internal IReadOnlyList<(TabItem Tab, IReadOnlyList<RunnerSummaryPaneGroup> Groups)> BuildClassicInfoTabBuckets(
        IReadOnlyList<RunnerSummaryPaneGroup> groups)
    {
        var conditionMonitor = new List<RunnerSummaryPaneGroup>();
        var otherInfo = new List<RunnerSummaryPaneGroup>();
        var spellDefense = new List<RunnerSummaryPaneGroup>();

        foreach (RunnerSummaryPaneGroup group in groups)
        {
            string heading = group.Heading ?? string.Empty;
            if (string.Equals(heading, "Tracks", StringComparison.OrdinalIgnoreCase)
                || heading.Contains("condition", StringComparison.OrdinalIgnoreCase))
            {
                conditionMonitor.Add(group);
            }
            else if (string.Equals(heading, "Defenses", StringComparison.OrdinalIgnoreCase)
                     || heading.Contains("defense", StringComparison.OrdinalIgnoreCase))
            {
                spellDefense.Add(group);
            }
            else
            {
                otherInfo.Add(group);
            }
        }

        return new (TabItem, IReadOnlyList<RunnerSummaryPaneGroup>)[]
        {
            (SummaryPaneInfoTabConditionMonitor, conditionMonitor),
            (SummaryPaneInfoTabOtherInfo, otherInfo),
            (SummaryPaneInfoTabSpellDefense, spellDefense),
        };
    }

    /// <summary>
    /// Wires the classic sub-tab strip: hides it when there are no groups, tags each tab with
    /// its bucketed groups, disables empty tabs (classic tabs are always enabled; here an
    /// empty bucket would render a blank page), and auto-selects the first populated tab.
    /// Returns the groups of the SELECTED tab so the body renders only that page.
    /// </summary>
    private IReadOnlyList<RunnerSummaryPaneGroup> ApplyClassicInfoTabs(IReadOnlyList<RunnerSummaryPaneGroup> groups)
    {
        var buckets = BuildClassicInfoTabBuckets(groups);
        bool anyGroups = groups.Count > 0;
        SummaryPaneInfoTabs.IsVisible = anyGroups;

        if (!anyGroups)
        {
            return groups;
        }

        TabItem? firstPopulated = null;
        foreach ((TabItem tab, IReadOnlyList<RunnerSummaryPaneGroup> bucket) in buckets)
        {
            bool populated = bucket.Count > 0;
            tab.Tag = bucket;
            tab.IsEnabled = populated;
            tab.IsVisible = populated;
            if (populated && firstPopulated is null)
            {
                firstPopulated = tab;
            }
        }

        // WIN-012 gen3 review: keep the operator's tab across refresh. The bucket
        // lists are rebuilt on every UpdateSummary (Tag re-created), but the TabItem
        // fields are stable control instances, so identity comparison on the tab is
        // the right test. Facts update in place via the Tag swap above. Fall back to
        // the first populated tab only when the selected page has disappeared (its
        // bucket emptied).
        TabItem? retained = SummaryPaneInfoTabs.SelectedItem as TabItem;
        bool retainedStillPopulated = retained is not null
            && buckets.Any(pair => ReferenceEquals(pair.Tab, retained) && pair.Groups.Count > 0);
        if (retained is null || !retainedStillPopulated)
        {
            if (firstPopulated is not null && !ReferenceEquals(SummaryPaneInfoTabs.SelectedItem, firstPopulated))
            {
                SummaryPaneInfoTabs.SelectedItem = firstPopulated;
            }
        }

        return SummaryPaneInfoTabs.SelectedItem is TabItem selected && selected.Tag is IReadOnlyList<RunnerSummaryPaneGroup> page
            ? page
            : groups;
    }

    private void SummaryPaneInfoTabs_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged fires during XAML population (selection-model init commits
        // index 0 at EndInit, before the generated name fields are assigned) -- read
        // from `sender` and bail while population is in flight (SummaryPaneGroups is a
        // later sibling, still null at that point), or this NREs in the control
        // constructor (15-test lane failure, R217).
        if (sender is not TabControl)
        {
            return;
        }

        if (SummaryPaneInfoTabs is null || SummaryPaneGroups is null)
        {
            return;
        }

        // The pane has no DataContext binding; the selected tab carries its own
        // bucketed page in Tag (set by ApplyClassicInfoTabs).
        if (SummaryPaneInfoTabs.SelectedItem is TabItem selected && selected.Tag is IReadOnlyList<RunnerSummaryPaneGroup> page)
        {
            RenderGroups(page);
        }
    }

    private void RenderGroups(IReadOnlyList<RunnerSummaryPaneGroup> visibleGroups)
    {
        SummaryPaneGroups.Children.Clear();
        foreach (RunnerSummaryPaneGroup group in visibleGroups)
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
        // WIN-012 gen2 (150% polish): the value sits in the flexible '*' column so long
        // values (e.g. Concept) wrap inside the row instead of clipping horizontally;
        // rows grow vertically and groups no longer inherit a tall gap before them.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var labelBlock = new TextBlock
        {
            Text = label,
            Classes = { "shell-caption" },
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
            Margin = new global::Avalonia.Thickness(0, 0, 8, 0),
        };
        Grid.SetColumn(labelBlock, 0);
        grid.Children.Add(labelBlock);

        var valueBlock = new TextBlock
        {
            Text = value,
            FontWeight = emphasized ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap,
            Margin = new global::Avalonia.Thickness(0, 0, 0, 0),
        };
        Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);
        return grid;
    }
}
