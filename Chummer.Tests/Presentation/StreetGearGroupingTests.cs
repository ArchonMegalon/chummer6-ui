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
/// WIN-012 T1128: Street Gear grouping contract (Chummer5a tabStreetGear parity).
/// The gear workbench binds a grouped tree (Weapons/Armor/Cyberware/Gear/Vehicles/
/// Other), exposes per-group details, quick-action commands inside the workbench,
/// and persists the operator's selection across section re-renders.
/// Hosted in a real headless window (standalone pattern) so the visual tree is live.
/// </summary>
[TestClass]
public class StreetGearGroupingTests
{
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

    [TestMethod]
    public void Gear_workbench_builds_chummer5a_style_groups_from_preview_arrays()
    {
        WithStandaloneControl(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, new[] { Row("nuyen", "¥12,500") },
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear", primary: true) });
            Dispatcher.UIThread.RunJobs();

            TreeView tree = FindDescendant<TreeView>(control, "GearWorkbenchTree")!;
            Assert.IsNotNull(tree, "grouped Street Gear tree must exist");
            List<object> roots = (tree.ItemsSource as System.Collections.IEnumerable)!
                .OfType<object>().ToList();
            Assert.IsTrue(roots.Count >= 3, "Weapons/Armor/Gear groups expected, got " + roots.Count);

            var groupLabels = roots.OfType<GearWorkbenchGroupNode>().Select(g => g.Label).ToArray();
            CollectionAssert.Contains(groupLabels, "Weapons (1)");
            CollectionAssert.Contains(groupLabels, "Armor (1)");
            CollectionAssert.Contains(groupLabels, "Gear (2)");

            GearWorkbenchGroupNode gear = roots.OfType<GearWorkbenchGroupNode>().First(g => g.Key == "gear");
            Assert.AreEqual(2, gear.Children.Count);
            StringAssert.Contains(gear.Children[0].Detail, "Medkit");
            StringAssert.Contains(gear.Children[0].Detail, "Backpack");

            // "nuyen" row is not covered by a primary group -> Other group binds it.
            var other = roots.OfType<GearWorkbenchGroupNode>().FirstOrDefault(g => g.Key == "other");
            Assert.IsNotNull(other, "uncovered rows must fall into the Other group");
            StringAssert.Contains(other.Children[0].Label, "nuyen");
        });
    }

    [TestMethod]
    public void Gear_workbench_renders_quick_action_commands_inside_the_workbench()
    {
        WithStandaloneControl(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, Array.Empty<SectionRowDisplayItem>(),
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear", primary: true) });
            Dispatcher.UIThread.RunJobs();

            StackPanel commands = FindDescendant<StackPanel>(control, "GearWorkbenchCommandsHost")!;
            Assert.IsNotNull(commands, "commands host must exist");
            Assert.IsTrue(commands.Children.OfType<Button>().Any(b => (b.Content as string) == "Add Gear"),
                "primary gear command must render inside the workbench");
        });
    }

    [TestMethod]
    public void Gear_workbench_selection_persists_across_re_renders()
    {
        WithStandaloneControl(control =>
        {
            control.SetGearWorkbench("gear", PreviewJson, Array.Empty<SectionRowDisplayItem>(),
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear") });
            Dispatcher.UIThread.RunJobs();
            TreeView tree = FindDescendant<TreeView>(control, "GearWorkbenchTree")!;
            Assert.IsNotNull(tree);

            GearWorkbenchItem ammo = tree.ItemsSource!.OfType<GearWorkbenchGroupNode>()
                .First(g => g.Key == "gear").Children[1];
            tree.SelectedItem = ammo;
            Dispatcher.UIThread.RunJobs();
            TextBlock detail = FindDescendant<TextBlock>(control, "GearWorkbenchDetailText")!;
            StringAssert.Contains(detail.Text ?? string.Empty, "Ammo: APDS");

            control.SetGearWorkbench("gear", PreviewJson, Array.Empty<SectionRowDisplayItem>(),
                new List<SectionQuickActionDisplayItem> { Action("gear_add", "Add Gear") });
            Dispatcher.UIThread.RunJobs();
            Assert.IsTrue(tree.SelectedItem is GearWorkbenchItem leaf && leaf.Label == "Ammo: APDS",
                "selection must persist across section re-renders");
            detail = FindDescendant<TextBlock>(control, "GearWorkbenchDetailText")!;
            StringAssert.Contains(detail.Text ?? string.Empty, "Ammo: APDS");
        });
    }

    [TestMethod]
    public void Non_gear_sections_still_hide_the_workbench()
    {
        WithStandaloneControl(control =>
        {
            control.SetGearWorkbench("info", "{}", Array.Empty<SectionRowDisplayItem>(), Array.Empty<SectionQuickActionDisplayItem>());
            Dispatcher.UIThread.RunJobs();
            Border workbench = FindDescendant<Border>(control, "GearWorkbenchBorder")!;
            Assert.IsNotNull(workbench);
            Assert.IsFalse(workbench.IsVisible, "non-gear sections must not show the gear workbench");
        });
    }

    private static void WithStandaloneControl(Action<SectionHostControl> assertion)
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(StreetGearHeadlessBootstrap));
                session.Dispatch(() =>
                {
                    Window hostWindow = new() { Width = 1440, Height = 960, Content = new SectionHostControl() };
                    hostWindow.Show();
                    Dispatcher.UIThread.RunJobs();
                    try
                    {
                        assertion((SectionHostControl)hostWindow.Content!);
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

    private sealed class StreetGearHeadlessBootstrap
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
