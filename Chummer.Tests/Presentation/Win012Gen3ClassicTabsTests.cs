#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Avalonia.Controls;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

/// <summary>
/// WIN-012 gen3: classic-layout fidelity contract ("copy the layout from chummer5a even more").
/// 1) RunnerSummaryPaneControl hosts the classic tabInfo sub-tabs (CharacterCareer.Designer.cs:
///    tabConditionMonitor 'Condition Monitor', tabOtherInfo 'Other Info', tabDefenses
///    'Spell Defense') with the same captions; groups bucket into them; the first populated
///    tab auto-selects; empty panes hide the strip entirely (flat fallback).
/// 2) SectionHostControl's gear workbench hosts the classic tabStreetGearTabs strip
///    (tabGear 'Gear', tabArmor 'Clothing &amp; Armor', tabWeapons 'Weapons', tabDrugs 'Drugs',
///    tabLifestyle 'Lifestyles'); tabs without a mapped loadout group are disabled; selecting
///    a tab focuses the mapped group in the tree.
/// Hosted in real headless windows (standalone pattern, cf. StreetGearGroupingTests).
/// </summary>
[TestClass]
public class Win012Gen3ClassicTabsTests
{
    [TestMethod]
    [DataRow("Ready.")]
    [DataRow("Different failure")]
    public void Dismissed_notice_returns_for_a_new_occurrence(string intervening)
        => WithStandaloneSectionHost(control =>
        {
            control.SetNotice("Failed to save.");
            control.FindControl<Button>("NoticeDismissButton")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            control.SetNotice("Failed to save.");
            Assert.IsFalse(control.FindControl<Border>("NoticeBorder")!.IsVisible);
            control.SetNotice(intervening);
            control.SetNotice("Failed to save.");
            Assert.IsTrue(control.FindControl<Border>("NoticeBorder")!.IsVisible);
            Assert.AreEqual("Failed to save.", control.FindControl<TextBlock>("NoticeText")!.Text);
        });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Gear_refresh_retains_the_selected_same_name_instance(bool hasInstanceGuid)
        => WithStandaloneSectionHost(control =>
        {
            string first = "{\"name\":\"Medkit\",\"rating\":6,\"location\":\"Backpack\"}";
            string selected = "{\"name\":\"Medkit\",\"rating\":3,\"location\":\"Belt\"}";
            if (hasInstanceGuid)
            {
                first = first.Replace("{", "{\"guid\":\"backpack-kit\",");
                selected = selected.Replace("{", "{\"guid\":\"belt-kit\",");
            }
            void Refresh(string items) => control.SetGearWorkbench("gear", "{\"gear\":[" + items + "]}",
                Array.Empty<SectionRowDisplayItem>(), Array.Empty<SectionQuickActionDisplayItem>());
            Refresh(first + "," + selected);
            var tree = control.FindControl<TreeView>("GearWorkbenchTree")!;
            tree.SelectedItem = tree.Items.OfType<GearWorkbenchGroupNode>().Single().Children[1];
            Dispatcher.UIThread.RunJobs();
            Refresh(hasInstanceGuid ? selected + "," + first : first + "," + selected);
            Dispatcher.UIThread.RunJobs();
            var leaf = (GearWorkbenchItem)tree.SelectedItem!;
            StringAssert.Contains(leaf.Detail, "Belt");
            StringAssert.Contains(control.FindControl<TextBlock>("GearWorkbenchDetailText")!.Text!, "Belt");
        });

    private static RunnerSummaryPaneState SummaryState(params RunnerSummaryPaneGroup[] groups)
        => new RunnerSummaryPaneState(
            Title: "Runner",
            RulesetLabel: "SR6",
            Caption: null,
            Groups: groups,
            FooterText: "Career runner · summary tracks the active workspace",
            HasRunner: true,
            IsCreationDraft: false);

    [TestMethod]
    public void Summary_pane_renders_classic_tabInfo_subtabs_with_classic_captions()
    {
        WithStandaloneSummaryPane(control =>
        {
            control.UpdateSummary(SummaryState(
                new RunnerSummaryPaneGroup("Identity", Facts(("Name", "Ghost"), ("Metatype", "Elf")), null),
                new RunnerSummaryPaneGroup("Tracks", Facts(("Physical CM", "2 / 12")), null),
                new RunnerSummaryPaneGroup("Defenses", Facts(("Armor", "12")), null)));

            TabControl tabs = FindDescendant<TabControl>(control, "SummaryPaneInfoTabs")!;
            Assert.IsNotNull(tabs, "classic tabInfo strip must exist");
            Assert.IsTrue(tabs.IsVisible);

            string[] headers = tabs.Items.OfType<TabItem>().Select(t => t.Header as string).ToArray()!;
            CollectionAssert.AreEquivalent(
                new[] { "Condition Monitor", "Other Info", "Spell Defense" },
                headers,
                "classic captions must match CharacterCareer tabInfo exactly");

            // Tracks -> Condition Monitor, Identity -> Other Info, Defenses -> Spell Defense.
            TabItem cm = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Condition Monitor");
            TabItem oi = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Other Info");
            TabItem sd = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Spell Defense");
            Assert.IsTrue(cm.IsEnabled, "Condition Monitor tab has the Tracks group");
            Assert.IsTrue(oi.IsEnabled, "Other Info tab has the Identity group");
            Assert.IsTrue(sd.IsEnabled, "Spell Defense tab has the Defenses group");
            Assert.IsTrue(ReferenceEquals(tabs.SelectedItem, cm), "first populated tab (Condition Monitor) auto-selects");

            // The body shows the selected page's groups (Tracks), not all groups.
            StackPanel body = FindDescendant<StackPanel>(control, "SummaryPaneGroups")!;
            var rendered = body.Children.OfType<TextBlock>().Select(t => t.Text).ToArray()!;
            CollectionAssert.Contains(rendered, "Tracks");
            CollectionAssert.DoesNotContain(rendered, "Identity");
            CollectionAssert.DoesNotContain(rendered, "Defenses");
        });
    }

    [TestMethod]
    public void Summary_pane_empty_groups_hides_classic_strip()
    {
        WithStandaloneSummaryPane(control =>
        {
            control.UpdateSummary(SummaryState());
            TabControl tabs = FindDescendant<TabControl>(control, "SummaryPaneInfoTabs")!;
            Assert.IsNotNull(tabs);
            Assert.IsFalse(tabs.IsVisible, "empty pane must fall back to the flat list (strip hidden)");

            StackPanel body = FindDescendant<StackPanel>(control, "SummaryPaneGroups")!;
            Assert.AreEqual(0, body.Children.Count);
        });
    }

    [TestMethod]
    public void Summary_pane_tab_switch_swaps_page_groups()
    {
        WithStandaloneSummaryPane(control =>
        {
            control.UpdateSummary(SummaryState(
                new RunnerSummaryPaneGroup("Identity", Facts(("Name", "Ghost")), null),
                new RunnerSummaryPaneGroup("Defenses", Facts(("Armor", "12")), null)));

            TabControl tabs = FindDescendant<TabControl>(control, "SummaryPaneInfoTabs")!;
            TabItem oi = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Other Info");
            TabItem sd = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Spell Defense");
            Assert.IsTrue(oi.IsEnabled);
            Assert.IsTrue(sd.IsEnabled);
            Assert.IsTrue(ReferenceEquals(tabs.SelectedItem, oi), "Other Info (first populated) auto-selects");

            StackPanel body = FindDescendant<StackPanel>(control, "SummaryPaneGroups")!;
            CollectionAssert.Contains(body.Children.OfType<TextBlock>().Select(t => t.Text).ToArray()!, "Identity");

            tabs.SelectedItem = sd;
            Dispatcher.UIThread.RunJobs();
            CollectionAssert.Contains(body.Children.OfType<TextBlock>().Select(t => t.Text).ToArray()!, "Defenses");
            CollectionAssert.DoesNotContain(body.Children.OfType<TextBlock>().Select(t => t.Text).ToArray()!, "Identity");
        });
    }

    [TestMethod]
    public void Summary_pane_partially_populated_tabs_are_disabled()
    {
        WithStandaloneSummaryPane(control =>
        {
            // Only Identity is populated: Other Info enabled, Condition Monitor/Spell Defense disabled.
            control.UpdateSummary(SummaryState(
                new RunnerSummaryPaneGroup("Identity", Facts(("Name", "Ghost")), null)));

            TabControl tabs = FindDescendant<TabControl>(control, "SummaryPaneInfoTabs")!;
            var byHeader = tabs.Items.OfType<TabItem>().ToDictionary(t => t.Header as string ?? string.Empty);
            Assert.IsTrue(byHeader["Other Info"].IsEnabled);
            Assert.IsFalse(byHeader["Condition Monitor"].IsEnabled);
            Assert.IsFalse(byHeader["Spell Defense"].IsEnabled);
        });
    }

    [TestMethod]
    public void Gear_workbench_renders_classic_tabStreetGearTabs_strip()
    {
        WithStandaloneSectionHost(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, new[] { Row("nuyen", "¥12,500") },
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear", primary: true) });
            Dispatcher.UIThread.RunJobs();

            TabControl strip = FindDescendant<TabControl>(control, "GearWorkbenchClassicTabs")!;
            Assert.IsNotNull(strip, "classic tabStreetGearTabs strip must exist");

            string[] headers = strip.Items.OfType<TabItem>().Select(t => t.Header as string).ToArray()!;
            CollectionAssert.AreEqual(
                new[] { "Gear", "Clothing & Armor", "Weapons", "Drugs", "Lifestyles" },
                headers,
                "classic Street Gear sub-tab captions must match CharacterCareer exactly");
        });
    }

    [TestMethod]
    public void Gear_workbench_tabs_map_to_loadout_groups_and_disable_unmapped()
    {
        WithStandaloneSectionHost(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, new[] { Row("nuyen", "¥12,500") },
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear") });
            Dispatcher.UIThread.RunJobs();

            // PreviewJson has gear/weapons/armors arrays -> Gear, Weapons, Clothing & Armor
            // enabled; Drugs and Lifestyles have no mapped groups -> disabled.
            TabControl strip = FindDescendant<TabControl>(control, "GearWorkbenchClassicTabs")!;
            var byHeader = strip.Items.OfType<TabItem>().ToDictionary(t => t.Header as string ?? string.Empty);
            Assert.IsTrue(byHeader["Gear"].IsEnabled);
            Assert.IsTrue(byHeader["Weapons"].IsEnabled);
            Assert.IsTrue(byHeader["Clothing & Armor"].IsEnabled);
            Assert.IsFalse(byHeader["Drugs"].IsEnabled);
            Assert.IsFalse(byHeader["Lifestyles"].IsEnabled);
            Assert.IsTrue(ReferenceEquals(strip.SelectedItem, byHeader["Gear"]),
                "the group-backed default selection must be the classic Gear tab");

            TreeView tree = FindDescendant<TreeView>(control, "GearWorkbenchTree")!;
            var roots = (tree.ItemsSource as System.Collections.IEnumerable)!.OfType<GearWorkbenchGroupNode>().ToList();
            var gearNode = roots.First(g => g.Key == "gear");
            Assert.IsTrue(tree.SelectedItem == (object)gearNode || tree.SelectedItem is GearWorkbenchItem leaf && gearNode.Children.Contains(leaf),
                "tree must start focused on the classic Gear group");
        });
    }

    [TestMethod]
    public void Gear_workbench_tab_selection_focuses_mapped_group()
    {
        WithStandaloneSectionHost(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, Array.Empty<SectionRowDisplayItem>(),
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear") });
            Dispatcher.UIThread.RunJobs();

            TabControl strip = FindDescendant<TabControl>(control, "GearWorkbenchClassicTabs")!;
            var byHeader = strip.Items.OfType<TabItem>().ToDictionary(t => t.Header as string ?? string.Empty);
            TreeView tree = FindDescendant<TreeView>(control, "GearWorkbenchTree")!;

            strip.SelectedItem = byHeader["Weapons"];
            Dispatcher.UIThread.RunJobs();
            Assert.IsTrue(tree.SelectedItem is GearWorkbenchGroupNode g1 && g1.Key == "weapon",
                "selecting the Weapons classic tab must focus the weapons loadout group");

            strip.SelectedItem = byHeader["Clothing & Armor"];
            Dispatcher.UIThread.RunJobs();
            Assert.IsTrue(tree.SelectedItem is GearWorkbenchGroupNode g2 && g2.Key == "armor",
                "selecting the Clothing & Armor classic tab must focus the armor loadout group");
        });
    }

    [TestMethod]
    public void Summary_pane_selection_survives_refresh_when_page_remains()
    {
        WithStandaloneSummaryPane(control =>
        {
            control.UpdateSummary(SummaryState(
                new RunnerSummaryPaneGroup("Identity", Facts(("Name", "Ghost")), null),
                new RunnerSummaryPaneGroup("Defenses", Facts(("Armor", "12")), null),
                new RunnerSummaryPaneGroup("Contacts", Facts(("Fixer", "The Finn")), null)));

            TabControl tabs = FindDescendant<TabControl>(control, "SummaryPaneInfoTabs")!;
            TabItem oi = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Other Info");
            Assert.IsTrue(ReferenceEquals(tabs.SelectedItem, oi), "Other Info (first populated) auto-selects");

            // Operator moves to Spell Defense, then the SAME runner refreshes with
            // changed facts: selection must stay on Spell Defense and the displayed
            // facts must update in place (identity equality on Tag is not enough).
            TabItem sd = tabs.Items.OfType<TabItem>().First(t => (t.Header as string) == "Spell Defense");
            tabs.SelectedItem = sd;
            Dispatcher.UIThread.RunJobs();

            control.UpdateSummary(SummaryState(
                new RunnerSummaryPaneGroup("Identity", Facts(("Name", "Ghost")), null),
                new RunnerSummaryPaneGroup("Defenses", Facts(("Armor", "14")), null),
                new RunnerSummaryPaneGroup("Contacts", Facts(("Fixer", "The Finn")), null)));
            Dispatcher.UIThread.RunJobs();

            Assert.IsTrue(ReferenceEquals(tabs.SelectedItem, sd),
                "refresh must retain the operator-selected tab when its page is still populated");
            StackPanel body = FindDescendant<StackPanel>(control, "SummaryPaneGroups")!;
            CollectionAssert.Contains(body.Children.OfType<TextBlock>().Select(t => t.Text).ToArray()!, "Defenses");
            // Fact values render inside nested Grid rows (CreateFactRow), so scan
            // the full visual subtree rather than direct children.
            CollectionAssert.Contains(
                body.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray()!, "14",
                "refreshed facts must replace the previously displayed values");

            // Falling back: the selected page disappears (its bucket empties), so the
            // first populated tab takes over again.
            control.UpdateSummary(SummaryState(
                new RunnerSummaryPaneGroup("Identity", Facts(("Name", "Ghost")), null),
                new RunnerSummaryPaneGroup("Contacts", Facts(("Fixer", "The Finn")), null)));
            Dispatcher.UIThread.RunJobs();

            Assert.IsTrue(ReferenceEquals(tabs.SelectedItem, oi),
                "refresh must fall back to the first populated tab once the selected page disappears");
            CollectionAssert.Contains(body.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray()!, "Ghost");
        });
    }

    [TestMethod]
    public void Gear_workbench_tree_click_syncs_classic_strip()
    {
        WithStandaloneSectionHost(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, Array.Empty<SectionRowDisplayItem>(),
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear") });
            Dispatcher.UIThread.RunJobs();

            TabControl strip = FindDescendant<TabControl>(control, "GearWorkbenchClassicTabs")!;
            var byHeader = strip.Items.OfType<TabItem>().ToDictionary(t => t.Header as string ?? string.Empty);
            TreeView tree = FindDescendant<TreeView>(control, "GearWorkbenchTree")!;
            Assert.IsTrue(ReferenceEquals(strip.SelectedItem, byHeader["Gear"]),
                "workbench opens on the Gear tab");

            // Direct tree selection: the Armor leaf click must move the classic strip
            // to Clothing & Armor in the same tick, WITHOUT discarding the leaf detail
            // text, and without a re-entrant selection loop.
            GearWorkbenchGroupNode armorGroup = tree.Items.OfType<GearWorkbenchGroupNode>()
                .First(g => g.Key == "armor");
            GearWorkbenchItem armorLeaf = armorGroup.Children.First();
            tree.SelectedItem = armorLeaf;
            Dispatcher.UIThread.RunJobs();

            Assert.IsTrue(tree.SelectedItem is GearWorkbenchItem leaf && leaf.Label == armorLeaf.Label,
                "the selected leaf must be preserved through the strip sync");
            Assert.IsTrue(ReferenceEquals(strip.SelectedItem, byHeader["Clothing & Armor"]),
                "a direct tree selection must move the classic strip to the owning group");
            TextBlock detail = FindDescendant<TextBlock>(control, "GearWorkbenchDetailText")!;
            Assert.IsFalse(string.IsNullOrEmpty(detail.Text),
                "the leaf's detail text must survive the strip synchronization");

            // Later refresh of the same section: both controls must agree afterwards.
            control.SetGearWorkbench("gear", PreviewJson, Array.Empty<SectionRowDisplayItem>(),
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear") });
            Dispatcher.UIThread.RunJobs();

            Assert.IsTrue(tree.SelectedItem is GearWorkbenchItem leaf2 && leaf2.Label == armorLeaf.Label,
                "the rebind must restore the persisted leaf selection");
            Assert.IsTrue(ReferenceEquals(strip.SelectedItem, byHeader["Clothing & Armor"]),
                "the classic strip must keep pointing at the armor group after the rebind");
        });
    }

    [TestMethod]
    public void Gear_workbench_non_gear_sections_keep_workbench_hidden()
    {
        WithStandaloneSectionHost(control =>
        {
            control.SetGearWorkbench("info", "{}", Array.Empty<SectionRowDisplayItem>(), Array.Empty<SectionQuickActionDisplayItem>());
            Dispatcher.UIThread.RunJobs();
            Border workbench = FindDescendant<Border>(control, "GearWorkbenchBorder")!;
            Assert.IsNotNull(workbench);
            Assert.IsFalse(workbench.IsVisible, "non-gear sections must not show the gear workbench");
        });
    }

    private static SectionRowDisplayItem Row(string path, string value)
        => new(path, value);

    private static SectionQuickActionDisplayItem Action(string id, string label, bool primary = false)
        => new(id, label, primary);

    private const string PreviewJson = """
{
  "section": "gear",
  "nuyen": 12500,
  "weapons": [
    { "name": "Ares Predator V", "quantity": 1, "location": "Holster" }
  ],
  "armors": [
    { "name": "Armor Clothing", "rating": 9, "quantity": 1, "location": "Worn" }
  ],
  "gear": [
    { "name": "Medkit", "rating": 6, "quantity": 1, "location": "Backpack" },
    { "name": "Ammo: APDS", "quantity": 40, "location": "Duffel" }
  ]
}
""";

    private static List<RunnerSummaryPaneFact> Facts(params (string Label, string Value)[] facts)
        => facts.Select(f => new RunnerSummaryPaneFact(f.Label, f.Value)).ToList();

    private static void WithStandaloneSummaryPane(Action<RunnerSummaryPaneControl> assertion)
        => WithStandaloneControl(() => new RunnerSummaryPaneControl(), assertion);

    private static void WithStandaloneSectionHost(Action<SectionHostControl> assertion)
        => WithStandaloneControl(() => new SectionHostControl(), assertion);

    private static void WithStandaloneControl<T>(Func<T> factory, Action<T> assertion)
        where T : Control
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(Gen3HeadlessBootstrap));
                session.Dispatch(() =>
                {
                    Window hostWindow = new() { Width = 1440, Height = 960, Content = factory() };
                    hostWindow.Show();
                    Dispatcher.UIThread.RunJobs();
                    try
                    {
                        assertion((T)hostWindow.Content!);
                    }
                    finally
                    {
                        hostWindow.Close();
                        Dispatcher.UIThread.RunJobs();
                    }
                    return true;
                },
                CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            }
            finally
            {
                if (session is not null)
                {
                    session.Dispose();
                }
            }
        }
    }

    private sealed class Gen3HeadlessBootstrap
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<Chummer.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont();
        }
    }

    private static T? FindDescendant<T>(Control root, string name) where T : Control
        => root.GetVisualDescendants()
            .OfType<T>()
            .FirstOrDefault(control => string.Equals(control.Name, name, StringComparison.Ordinal));
}
