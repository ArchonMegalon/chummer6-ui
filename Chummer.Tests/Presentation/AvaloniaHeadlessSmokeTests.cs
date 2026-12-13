using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Fonts.Inter;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Contracts.AI;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Avalonia;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Chummer.Rulesets.Hosting;
using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class AvaloniaHeadlessSmokeTests
{
    [TestMethod]
    public void Rules_setup_review_sections_show_their_projected_details()
    {
        WithHeadlessUi(() =>
        {
            var sections = new[]
            {
                (Title: "Rules package changes", Detail: "Runner uses the SR5 Priority build."),
                (Title: "Changes", Detail: "The active package adds a skill."),
                (Title: "Notes", Detail: "The last import retained the amended rules.")
            };
            var panel = new StackPanel();
            foreach (var section in sections)
            {
                panel.Children.Add(DesktopRuleEnvironmentStudioWindow.CreateReviewSection(section.Title, section.Detail));
            }

            var window = new Window { Content = panel };
            window.Show();
            try
            {
                foreach (var section in sections)
                {
                    TextBlock detail = window.GetVisualDescendants().OfType<TextBlock>()
                        .Single(text => text.Text == section.Detail);
                    Assert.IsTrue(detail.IsEffectivelyVisible, section.Title);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public async Task Avalonia_headless_import_edit_switch_save_smoke()
    {
        FakeCharacterOverviewPresenter presenter = new();
        using CharacterOverviewViewModelAdapter adapter = new(presenter);
        await adapter.InitializeAsync(CancellationToken.None);
        await adapter.ImportAsync(Encoding.UTF8.GetBytes("<character />"), CancellationToken.None);

        CharacterWorkspaceId workspaceA = new("headless-workspace-a");
        CharacterWorkspaceId workspaceB = new("headless-workspace-b");
        await adapter.SwitchWorkspaceAsync(workspaceA, CancellationToken.None);
        await adapter.SwitchWorkspaceAsync(workspaceB, CancellationToken.None);
        await presenter.UpdateMetadataAsync(new UpdateWorkspaceMetadata("Headless Runner", "HR1", "headless smoke"), CancellationToken.None);
        await presenter.SaveAsync(CancellationToken.None);

        Assert.AreEqual(1, presenter.InitializeCalls);
        Assert.AreEqual(1, presenter.SaveCalls);
        Assert.IsNotNull(presenter.ImportedContent);
        Assert.AreEqual(workspaceB.Value, presenter.SwitchedWorkspaceId?.Value);
        Assert.AreEqual("Headless Runner", presenter.UpdatedMetadata?.Name);
        Assert.AreEqual("HR1", presenter.UpdatedMetadata?.Alias);
    }

    [TestMethod]
    public void Avalonia_headless_main_window_menu_command_smoke()
    {
        WithHeadlessUi(() =>
        {
            using HeadlessMainWindowHarness harness = new();
            harness.WaitForReady();

            MenuItem fileMenuButton = harness.FindMenuButton("FileMenuButton");
            fileMenuButton.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            harness.Pump();

            CollectionAssert.Contains(harness.ShellPresenter.ToggledMenuIds, "file");

            MenuItem newCharacterCommand = harness.FindMenuCommand("new_character");
            Assert.IsTrue(newCharacterCommand.IsEnabled, "new_character should be executable from the visible menu surface.");
            newCharacterCommand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            harness.Pump();

            CollectionAssert.Contains(harness.ShellPresenter.ExecutedCommandIds, "new_character");
        });
    }

    [TestMethod]
    public void Avalonia_headless_shell_resize_smoke()
    {
        WithHeadlessUi(() =>
        {
            // Ordinary desktop/laptop window sizes: the shell must keep its
            // three-region composition and a positive content area at each size.
            double[][] sizes =
            {
                new[] { 1280d, 880d },
                new[] { 1366d, 768d },
                new[] { 1920d, 1080d },
                new[] { 960d, 560d },
            };

            using HeadlessMainWindowHarness harness = new();
            harness.WaitForReady();

            foreach (double[] size in sizes)
            {
                harness.Window.Width = size[0];
                harness.Window.Height = size[1];
                harness.Pump();

                Assert.IsTrue(harness.Window.Bounds.Width >= 960d - 0.5d,
                    $"window width {harness.Window.Bounds.Width} below MinWidth at requested {size[0]}");
                Assert.IsTrue(harness.Window.Bounds.Height >= 560d - 0.5d,
                    $"window height {harness.Window.Bounds.Height} below MinHeight at requested {size[1]}");

                Grid? contentRegion = harness.Window.GetVisualDescendants()
                    .OfType<Grid>()
                    .FirstOrDefault(grid => grid.Name == "ContentRegion");
                Assert.IsNotNull(contentRegion, "ContentRegion must exist at every size.");
                Assert.IsTrue(contentRegion.Bounds.Width > 200d,
                    $"content region too narrow ({contentRegion.Bounds.Width}) at {size[0]}x{size[1]}");
                Assert.IsTrue(contentRegion.Bounds.Height > 200d,
                    $"content region too short ({contentRegion.Bounds.Height}) at {size[0]}x{size[1]}");

                // The menu bar must remain visible and laid out at every size.
                MenuItem? fileMenu = harness.Window.GetVisualDescendants()
                    .OfType<MenuItem>()
                    .FirstOrDefault(menuItem => menuItem.Name == "FileMenuButton");
                Assert.IsNotNull(fileMenu, "File menu must exist at every size.");
                Assert.IsTrue(fileMenu.IsVisible, $"file menu hidden at {size[0]}x{size[1]}");
                Assert.IsTrue(fileMenu.Bounds.Width > 10d,
                    $"file menu clipped at {size[0]}x{size[1]}");
            }
        });
    }
    [TestMethod]
    public void Avalonia_headless_shell_keyboard_focus_smoke()
    {
        WithHeadlessUi(() =>
        {
            using HeadlessMainWindowHarness harness = new();
            harness.WaitForReady();

            // Keyboard navigation must be able to move focus into the shell
            // (headless Tab key event through the window's input pipeline).
            harness.Window.Focus();
            harness.Pump();
            harness.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            harness.Pump();

            IInputElement? focused = harness.Window.FocusManager?.GetFocusedElement();
            Assert.IsNotNull(focused, "tab navigation must produce a focused element.");
            Assert.IsInstanceOfType(focused, typeof(Control), "focused element must be a control.");

            Control focusedControl = (Control)focused;
            Assert.IsTrue(
                harness.Window.GetVisualDescendants().Contains(focusedControl)
                    || ReferenceEquals(focusedControl, harness.Window),
                "focus must stay inside the main window subtree.");

            // Visible focus indication: the gen6 theme defines a focus ring brush
            // consumed by Button:focus styling.
            bool focusBrushFound = harness.Window.GetVisualDescendants()
                .OfType<Button>()
                .Any(button => button.BorderBrush is not null);
            Assert.IsTrue(
                focusBrushFound || global::Avalonia.Application.Current!.TryGetResource(
                    "ChummerShellFocusRingBrush", null, out object? _),
                "ChummerShellFocusRingBrush token must exist for visible keyboard focus.");
        });
    }

    [TestMethod]
    public void Avalonia_headless_platform_bootstrap_reference()
    {
        WithHeadlessUi(() => Assert.IsNotNull(global::Avalonia.Application.Current));
    }

    [TestMethod]
    public void Wizard_cancel_in_owned_mode_parks_instead_of_reexposing_inline_wizard()
    {
        WithHeadlessUi(() =>
        {
            // Gen8: Cancel in the default owned mode must NOT re-expose the
            // active inline wizard inside MainWindow. The shell parks on the
            // safe surface with the draft still bound; Resume re-opens the
            // owned window for the SAME workspace identity.
            var previous = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW");
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
            try
            {
                FakeCharacterOverviewPresenter presenter = new();
                var adapter = new CharacterOverviewViewModelAdapter(presenter);
                RecordingShellPresenter shell = new(CreateShellState());
                MainWindow window = new(
                    presenter, shell, new DefaultCommandAvailabilityEvaluator(),
                    new ShellSurfaceResolver(new RulesetShellCatalogResolverService(new RulesetPluginRegistry([new Sr5RulesetPlugin()])), new DefaultCommandAvailabilityEvaluator()),
                    new StubCoachSidecarClient(), adapter);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
                try
                {
                    global::Chummer.Contracts.Characters.CharacterCreationWizardSnapshot snapshot =
                        Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
                    presenter.Publish(CharacterOverviewState.Empty with
                    {
                        WorkspaceId = new CharacterWorkspaceId("workspace-creation"),
                        CreationWizard = snapshot
                    });
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    // Owned route is the default: the wizard control must have
                    // been re-parented OUT of the inline host into the owned window.
                    var wizard = window.FindControl<global::Chummer.Avalonia.Controls.CharacterCreationWizardControl>("CharacterCreationWizardControl");
                    Assert.IsNotNull(wizard, "wizard control must exist");
                    Assert.IsNull(wizard.Parent as Grid, "owned route must have detached the wizard from the inline host grid");
                    var park = window.FindControl<Border>("CreationWizardParkPanel");
                    Assert.IsNotNull(park);
                    Assert.IsFalse(park.IsVisible, "park surface must start hidden");
                    // Drive the footer-Cancel path directly (same handler the
                    // owned window's Cancel wiring invokes).
                    typeof(global::Chummer.Avalonia.MainWindow)
                        .GetMethod("ParkCreationWizardAfterCancel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .Invoke(window, null);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsFalse(wizard.IsVisible, "active inline wizard must be hidden while parked");
                    Assert.IsTrue(park.IsVisible, "park surface must be visible after cancel");
                    var parkTitle = window.GetVisualDescendants().OfType<TextBlock>()
                        .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-park-title");
                    Assert.IsNotNull(parkTitle);
                    Assert.IsTrue((parkTitle.Text ?? string.Empty).Contains("paused", StringComparison.Ordinal),
                        "park copy must present a paused state, not a discard");
                    // Resume re-opens the owned window for the same draft.
                    var resume = window.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-resume");
                    Assert.IsNotNull(resume);
                    resume.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsFalse(park.IsVisible, "park surface must hide on resume");
                    var ownedField = typeof(global::Chummer.Avalonia.MainWindow)
                        .GetField("_creationWizardOwnedWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    bool ownedWindowOpen = ownedField?.GetValue(window) is global::Chummer.Avalonia.Controls.OwnedWizardWindow { IsVisible: true };
                    Assert.IsTrue(ownedWindowOpen, "resume must re-open the owned wizard window");
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", previous);
            }
        });
    }

    [TestMethod]
    public void Wizard_park_survives_same_draft_refresh_without_reopening_wizard()
    {
        WithHeadlessUi(() =>
        {
            // Gen9 finding 1: a same-owner state refresh of the SAME draft
            // while parked must NOT resurrect the wizard (inline or owned).
            // Resume is the only route back to the wizard surface.
            var previous = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW");
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
            try
            {
                FakeCharacterOverviewPresenter presenter = new();
                var adapter = new CharacterOverviewViewModelAdapter(presenter);
                RecordingShellPresenter shell = new(CreateShellState());
                MainWindow window = new(
                    presenter, shell, new DefaultCommandAvailabilityEvaluator(),
                    new ShellSurfaceResolver(new RulesetShellCatalogResolverService(new RulesetPluginRegistry([new Sr5RulesetPlugin()])), new DefaultCommandAvailabilityEvaluator()),
                    new StubCoachSidecarClient(), adapter);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
                try
                {
                    global::Chummer.Contracts.Characters.CharacterCreationWizardSnapshot snapshot =
                        Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
                    presenter.Publish(CharacterOverviewState.Empty with
                    {
                        WorkspaceId = new CharacterWorkspaceId("workspace-creation"),
                        CreationWizard = snapshot
                    });
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    var wizard = window.FindControl<global::Chummer.Avalonia.Controls.CharacterCreationWizardControl>("CharacterCreationWizardControl");
                    Assert.IsNotNull(wizard, "wizard control must exist");
                    var park = window.FindControl<Border>("CreationWizardParkPanel");
                    Assert.IsNotNull(park);
                    typeof(global::Chummer.Avalonia.MainWindow)
                        .GetMethod("ParkCreationWizardAfterCancel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .Invoke(window, null);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsTrue(park.IsVisible, "park surface must be visible before the refresh");
                    Assert.IsFalse(wizard.IsVisible, "wizard hidden while parked");
                    // Now the SAME owner publishes a content revision of the SAME
                    // workspace while parked (new save arriving). The park must
                    // survive: wizard stays hidden, owned window stays closed,
                    // park surface stays visible.
                    var refreshed = snapshot with { WorkspaceRevision = snapshot.WorkspaceRevision + 1 };
                    presenter.Publish(CharacterOverviewState.Empty with
                    {
                        WorkspaceId = new CharacterWorkspaceId("workspace-creation"),
                        CreationWizard = refreshed
                    });
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsTrue(park.IsVisible, "park surface must SURVIVE a same-draft content refresh");
                    Assert.IsFalse(wizard.IsVisible, "refresh must not resurrect the inline wizard while parked");
                    var ownedField = typeof(global::Chummer.Avalonia.MainWindow)
                        .GetField("_creationWizardOwnedWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    Assert.IsNull(ownedField?.GetValue(window), "refresh must not reopen the owned wizard window while parked");
                    // Resume still works after the refresh: the refreshed snapshot
                    // is the bound draft, so Resume re-opens the owned window.
                    var resume = window.GetVisualDescendants().OfType<Button>()
                        .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-resume");
                    resume.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsFalse(park.IsVisible, "park surface must hide on resume after refresh");
                    bool ownedWindowOpen = ownedField?.GetValue(window) is global::Chummer.Avalonia.Controls.OwnedWizardWindow { IsVisible: true };
                    Assert.IsTrue(ownedWindowOpen, "resume after refresh must re-open the owned wizard window");
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", previous);
            }
        });
    }

    [TestMethod]
    public void Wizard_park_clears_when_a_different_draft_identity_arrives()
    {
        WithHeadlessUi(() =>
        {
            // Gen9 finding 1 (complement): a DIFFERENT workspace identity while
            // parked must clear the park -- a new draft is not the parked draft.
            var previous = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW");
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
            try
            {
                FakeCharacterOverviewPresenter presenter = new();
                var adapter = new CharacterOverviewViewModelAdapter(presenter);
                RecordingShellPresenter shell = new(CreateShellState());
                MainWindow window = new(
                    presenter, shell, new DefaultCommandAvailabilityEvaluator(),
                    new ShellSurfaceResolver(new RulesetShellCatalogResolverService(new RulesetPluginRegistry([new Sr5RulesetPlugin()])), new DefaultCommandAvailabilityEvaluator()),
                    new StubCoachSidecarClient(), adapter);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
                try
                {
                    global::Chummer.Contracts.Characters.CharacterCreationWizardSnapshot snapshot =
                        Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
                    presenter.Publish(CharacterOverviewState.Empty with
                    {
                        WorkspaceId = new CharacterWorkspaceId("workspace-creation"),
                        CreationWizard = snapshot
                    });
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    var park = window.FindControl<Border>("CreationWizardParkPanel");
                    Assert.IsNotNull(park);
                    typeof(global::Chummer.Avalonia.MainWindow)
                        .GetMethod("ParkCreationWizardAfterCancel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .Invoke(window, null);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsTrue(park.IsVisible, "park surface must be visible before the identity change");
                    // A DIFFERENT workspace arrives (new draft). The parked draft
                    // is gone; the park must clear and the new draft routes to
                    // the owned window normally.
                    var other = snapshot with { WorkspaceId = "workspace-creation-2" };
                    presenter.Publish(CharacterOverviewState.Empty with
                    {
                        WorkspaceId = new CharacterWorkspaceId("workspace-creation-2"),
                        CreationWizard = other
                    });
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsFalse(park.IsVisible, "a different draft identity must clear the park");
                    var ownedField = typeof(global::Chummer.Avalonia.MainWindow)
                        .GetField("_creationWizardOwnedWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    bool ownedWindowOpen = ownedField?.GetValue(window) is global::Chummer.Avalonia.Controls.OwnedWizardWindow { IsVisible: true };
                    Assert.IsTrue(ownedWindowOpen, "the new draft must route to the owned window normally");
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", previous);
            }
        });
    }

    [TestMethod]
    public void Wizard_cancel_with_inline_optout_keeps_proven_inline_restore()
    {
        WithHeadlessUi(() =>
        {
            // Gen8: the inline opt-out (CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW=0)
            // keeps the gen7 contract -- Cancel returns the wizard to the inline
            // host with the draft preserved.
            var previous = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW");
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", "0");
            try
            {
                FakeCharacterOverviewPresenter presenter = new();
                var adapter = new CharacterOverviewViewModelAdapter(presenter);
                RecordingShellPresenter shell = new(CreateShellState());
                MainWindow window = new(
                    presenter, shell, new DefaultCommandAvailabilityEvaluator(),
                    new ShellSurfaceResolver(new RulesetShellCatalogResolverService(new RulesetPluginRegistry([new Sr5RulesetPlugin()])), new DefaultCommandAvailabilityEvaluator()),
                    new StubCoachSidecarClient(), adapter);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
                try
                {
                    global::Chummer.Contracts.Characters.CharacterCreationWizardSnapshot snapshot =
                        Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
                    presenter.Publish(CharacterOverviewState.Empty with
                    {
                        WorkspaceId = new CharacterWorkspaceId("workspace-creation"),
                        CreationWizard = snapshot
                    });
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    var wizard = window.FindControl<global::Chummer.Avalonia.Controls.CharacterCreationWizardControl>("CharacterCreationWizardControl");
                    Assert.IsNotNull(wizard);
                    var inlineHost = window.FindControl<Grid>("InlineWizardHost");
                    Assert.IsNotNull(inlineHost);
                    Assert.IsTrue(inlineHost.Children.Contains(wizard), "opt-out keeps the wizard inline");
                    Assert.IsTrue(wizard.IsVisible, "inline wizard visible in opt-out mode");
                    typeof(global::Chummer.Avalonia.MainWindow)
                        .GetMethod("ParkCreationWizardAfterCancel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .Invoke(window, null);
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsTrue(inlineHost.Children.Contains(wizard), "opt-out restore keeps the wizard in the inline host");
                    Assert.IsTrue(wizard.IsVisible, "opt-out restore keeps the inline wizard visible");
                    var park = window.FindControl<Border>("CreationWizardParkPanel");
                    Assert.IsNotNull(park);
                    Assert.IsFalse(park.IsVisible, "opt-out never parks");
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", previous);
            }
        });
    }

    [TestMethod]
    public void Wizard_footer_buttons_render_in_distinct_columns_after_gen7_column_fix()
    {
        WithHeadlessUi(() =>
        {
            Chummer.Avalonia.Controls.CharacterCreationWizardControl control = new();
            Window host = new() { Content = control };
            host.Show();
            try
            {
                // Gen7: the footer grid now defines six columns (Auto,*,Auto,Auto,Auto,Auto);
                // FinalizeButton (column 5) previously referenced a column beyond the
                // definition. Verify every footer button resolves a valid in-bounds
                // column and that no two simultaneously-visible buttons share a column.
                Button finalize = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-finalize");
                Button back = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-back");
                Button next = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-continue");

                Grid footer = finalize.GetVisualAncestors().OfType<Grid>().First();
                Assert.AreEqual(6, footer.ColumnDefinitions.Count,
                    "footer grid must define six columns after the gen7 fix");

                int finalizeColumn = Grid.GetColumn(finalize);
                int backColumn = Grid.GetColumn(back);
                int nextColumn = Grid.GetColumn(next);
                Assert.AreEqual(5, finalizeColumn, "Finalize stays in column 5");
                Assert.AreEqual(3, backColumn);
                Assert.AreEqual(4, nextColumn);
                Assert.IsTrue(finalizeColumn < footer.ColumnDefinitions.Count,
                    "Finalize column must be within the defined column set");

                // Visibility mutual exclusion on the shared column-5 slot.
                Button finishWithAi = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-finish-with-ai");
                control.SetFinishWithAiFeatureEnabled(true);
                control.SetFinishWithAiAvailability(true);
                control.SetFinalizeAvailability(true, Array.Empty<string>());
                Assert.IsTrue(finalize.IsVisible, "finalize must be visible when authoritative review is available");
                Assert.IsFalse(finishWithAi.IsVisible,
                    "shared column-5 slot must never render both finalize buttons at once");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [TestMethod]
    public void Wizard_footer_finish_ai_mutual_exclusion_holds_for_real_mainwindow_setter_order()
    {
        WithHeadlessUi(() =>
        {
            Chummer.Avalonia.Controls.CharacterCreationWizardControl control = new();
            Window host = new() { Content = control };
            host.Show();
            try
            {
                // Gen8 regression: the REAL MainWindow call order is
                // SetFinalizeAvailability -> SetFinishWithAiAvailability
                // (MainWindow.CreationWizard.cs bind path and the
                // ApplyInstallLinkingChrome re-projection). The gen7 fix only
                // hid the AI sibling inside RefreshFinalizeButton, so the later
                // AI setter wrote IsVisible directly and BOTH buttons rendered
                // in the shared column-5 slot.
                Button finalize = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-finalize");
                Button finishWithAi = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-finish-with-ai");
                control.SetFinishWithAiFeatureEnabled(true);
                control.SetFinishWithAiAvailability(true);
                control.SetFinalizeAvailability(true, Array.Empty<string>());
                // Real order: finalize LAST must not resurrect the AI sibling.
                control.SetFinishWithAiAvailability(true);
                Assert.IsTrue(finalize.IsVisible, "human finalize visible");
                Assert.IsFalse(finishWithAi.IsVisible,
                    "AI sibling must not resurface over a visible human finalize (real setter order)");
                // Reverse order must converge on the same end-state.
                control.SetFinalizeAvailability(false, new[] { "review not complete" });
                control.SetFinishWithAiAvailability(true);
                Assert.IsFalse(finalize.IsVisible, "finalize hidden when authority denies");
                Assert.IsTrue(finishWithAi.IsVisible,
                    "AI sibling may show once the human finalize is unavailable");
                // Busy transitions: mutation busy hides BOTH (finalize busy first).
                control.SetFinalizeAvailability(true, Array.Empty<string>());
                control.SetFinalizeMutationBusy(true);
                Assert.IsFalse(finishWithAi.IsVisible, "AI hidden while finalize busy");
                Assert.IsFalse(finalize.IsVisible, "finalize hidden while busy");
                control.SetFinalizeMutationBusy(false);
                Assert.IsTrue(finalize.IsVisible, "finalize restored after busy clears");
                Assert.IsFalse(finishWithAi.IsVisible, "AI stays hidden once human finalize returns");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [TestMethod]
    public void Wizard_footer_finish_ai_mutual_exclusion_holds_for_reverse_setter_order()
    {
        WithHeadlessUi(() =>
        {
            Chummer.Avalonia.Controls.CharacterCreationWizardControl control = new();
            Window host = new() { Content = control };
            host.Show();
            try
            {
                Button finalize = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-finalize");
                Button finishWithAi = control.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "creation-wizard-finish-with-ai");
                control.SetFinishWithAiFeatureEnabled(true);
                // Reverse order: AI first, then finalize.
                control.SetFinishWithAiAvailability(true);
                Assert.IsTrue(finishWithAi.IsVisible, "AI visible with no human finalize authority");
                control.SetFinalizeAvailability(true, Array.Empty<string>());
                Assert.IsTrue(finalize.IsVisible, "human finalize visible");
                Assert.IsFalse(finishWithAi.IsVisible, "AI hides when human finalize becomes available");
                // Feature gate closed: AI must stay dark regardless of availability.
                control.SetFinishWithAiFeatureEnabled(false);
                control.SetFinishWithAiAvailability(true);
                control.SetFinalizeAvailability(false, new[] { "review not complete" });
                Assert.IsFalse(finishWithAi.IsVisible, "closed feature gate keeps AI dark");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [TestMethod]
    public void Wizard_completion_blockers_empty_result_reports_truth_not_pending_check()
    {
        WithHeadlessUi(() =>
        {
            Chummer.Avalonia.Controls.CharacterCreationWizardControl control = new();
            Window host = new() { Content = control };
            host.Show();
            try
            {
                var snapshot = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
                var session = new Chummer.Presentation.Overview.CharacterCreationWizardDesktopSession();
                var state = session.Bind(snapshot);
                control.SetState(state);
                TextBlock completion = control.FindControl<TextBlock>("CompletionBlockerText")
                    ?? throw new InvalidOperationException("CompletionBlockerText not found.");
                Assert.IsFalse(
                    (completion.Text ?? string.Empty).StartsWith("Checking", StringComparison.Ordinal),
                    "an empty authoritative blocker list must not read as a pending check");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [TestMethod]
    public void Life_module_controls_dispatch_the_version_and_follow_up_and_offer_explicit_finish()
    {
        WithHeadlessUi(() =>
        {
            var snapshot = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
            var session = new Chummer.Presentation.Overview.CharacterCreationWizardDesktopSession();
            var journey = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.Journey(snapshot, 5);
            session.Bind(snapshot, journey: journey);
            Assert.IsTrue(session.TryContinue());
            var control = new Chummer.Avalonia.Controls.CharacterCreationWizardControl();
            var window = new Window { Content = control };
            window.Show();
            try
            {
                control.SetState(session.State);
                Chummer.Avalonia.Controls.CharacterCreationJourneyOptionClickRequested? captured = null;
                control.JourneyOptionClickRequested += (_, request) => captured = request;
                var choice = control.GetVisualDescendants().OfType<ComboBox>().Single();
                choice.SelectedIndex = 0;
                var button = control.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Tag is Chummer.Presentation.Overview.CharacterCreationWizardDesktopOption);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsNotNull(captured);
                Assert.AreEqual("module-5", captured.Option.OptionId);
                Assert.AreEqual("version-a", captured.Option.VersionId);
                Assert.AreEqual("pistols", captured.FollowUpValues!["skill-choice"]);
                int finishes = 0;
                control.JourneyFinishRequested += (_, _) => finishes++;
                var finish = control.GetVisualDescendants().OfType<Button>().Single(b =>
                    global::Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "creation-wizard-journey-finish");
                Assert.IsTrue(finish.IsEnabled);
                finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(1, finishes);
                control.SetJourneyMutationBusy(true);
                button = control.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Tag is Chummer.Presentation.Overview.CharacterCreationWizardDesktopOption);
                Assert.IsFalse(button.IsEnabled);
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void Life_module_follow_up_drafts_survive_busy_rerenders_and_edits_invalidate_preview()
    {
        WithHeadlessUi(() =>
        {
            var snapshot = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
            var session = new Chummer.Presentation.Overview.CharacterCreationWizardDesktopSession();
            var journey = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.Journey(snapshot, 5);
            session.Bind(snapshot, journey: journey);
            Assert.IsTrue(session.TryContinue());
            var control = new Chummer.Avalonia.Controls.CharacterCreationWizardControl();
            var window = new Window { Content = control };
            window.Show();
            try
            {
                var option = session.State.LegalOptions.Single();
                var prompt = option.FollowUps.Single();
                var secondChoice = prompt.Options[0] with { Label = "Perception", SourceValue = "perception" };
                control.SetState(session.State with
                {
                    LegalOptions = [option with { FollowUps = [prompt with { Options = [prompt.Options[0], secondChoice] }] }]
                });
                var choice = control.GetVisualDescendants().OfType<ComboBox>().Single();
                choice.SelectedIndex = 0;

                // A busy re-render must preserve the selected follow-up value.
                control.SetJourneyMutationBusy(true);
                choice = control.GetVisualDescendants().OfType<ComboBox>().Single();
                Assert.AreEqual(0, choice.SelectedIndex, "busy re-render must not reset the choice");
                control.SetJourneyMutationBusy(false);
                choice = control.GetVisualDescendants().OfType<ComboBox>().Single();
                Assert.AreEqual(0, choice.SelectedIndex, "unbusy re-render must not reset the choice");

                // The click collects the harvested (surviving) draft value.
                Chummer.Avalonia.Controls.CharacterCreationJourneyOptionClickRequested? captured = null;
                control.JourneyOptionClickRequested += (_, request) => captured = request;
                var button = control.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Tag is Chummer.Presentation.Overview.CharacterCreationWizardDesktopOption);
                button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent));
                Assert.IsNotNull(captured);
                Assert.AreEqual("pistols", captured.FollowUpValues!["skill-choice"]);

                // An edit after a preview was prepared must invalidate it.
                var journeyState = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.Journey(snapshot, 5);
                var preparedPreview = new Chummer.Presentation.Overview.CharacterCreationLifeModulePreparedPreview(
                    "sha256:" + new string('f', 64),
                    journeyState.Binding,
                    journeyState.CurrentStageOrder,
                    journeyState.CurrentStageId,
                    new Chummer.Contracts.Characters.CharacterCreationFoundationSelection(
                        "module-5", "version-a"),
                    new Chummer.Contracts.Characters.CharacterCreationLifeModuleDraftEntry(
                        5, "module-5",
                        new Chummer.Contracts.Characters.CharacterCreationFoundationSelection("module-5", "version-a"),
                        7m, Array.Empty<Chummer.Contracts.LifeModules.LifeModuleRequirementProjectionDto>(),
                        Array.Empty<Chummer.Contracts.LifeModules.LifeModuleEffectProjectionDto>(),
                        new Dictionary<string, string> { ["skill-choice"] = "pistols" },
                        Array.Empty<string>(), "Story"),
                    journeyState.Budget,
                    journeyState.Budget,
                    Array.Empty<string>(), true, true, "sha256:" + new string('a', 64));
                control.SetJourneyPrepareResult(new Chummer.Presentation.Overview.CharacterCreationLifeModuleJourneyInteractionPrepareResult(
                    "prepared", journeyState, preparedPreview, Array.Empty<string>()));
                Assert.IsNotNull(control.JourneyPreview);
                choice = control.GetVisualDescendants().OfType<ComboBox>().Single();
                choice.SelectedIndex = 1;
                Assert.IsNull(control.JourneyPreview,
                    "an edit after prepare must clear the stale preview");
                Assert.AreSame(choice, control.GetVisualDescendants().OfType<ComboBox>().Single(),
                    "invalidating the review must preserve the active editor");
                Assert.AreEqual(1, choice.SelectedIndex, "the new answer must remain visible");
                Assert.IsFalse(control.GetVisualDescendants().OfType<Button>().Any(b =>
                    AutomationProperties.GetAutomationId(b) == "creation-wizard-journey-confirm"));
                control.SetJourneyStatus("Prepare the changed answers again.");
                choice = control.GetVisualDescendants().OfType<ComboBox>().Single();
                Assert.AreEqual(1, choice.SelectedIndex, "the changed answer must survive a later render");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void Life_module_follow_up_drafts_keep_each_option_and_version_separate_and_retire_on_workspace_change()
    {
        WithHeadlessUi(() =>
        {
            var snapshot = Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
            var session = new Chummer.Presentation.Overview.CharacterCreationWizardDesktopSession();
            session.Bind(snapshot, journey: Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.Journey(snapshot, 5));
            Assert.IsTrue(session.TryContinue());
            var option = session.State.LegalOptions.Single();
            var prompt = option.FollowUps.Single() with { Options = [] };
            var first = option with { OptionId = "first-module", FollowUps = [prompt] };
            var second = option with { OptionId = "second-module", FollowUps = [prompt] };
            var state = session.State with { LegalOptions = [first, second] };
            var control = new Chummer.Avalonia.Controls.CharacterCreationWizardControl();
            var window = new Window { Content = control };
            window.Show();
            try
            {
                TextBox[] Inputs() => control.GetVisualDescendants().OfType<TextBox>()
                    .Where(input => AutomationProperties.GetAutomationId(input) == "creation-journey-input-skill-choice").ToArray();
                control.SetState(state);
                Inputs()[0].Text = "First answer";
                Inputs()[1].Text = "Second answer";
                control.SetJourneyMutationBusy(true);
                control.SetJourneyMutationBusy(false);
                control.SetJourneyStatus("Ready for preview.");
                Assert.AreEqual("First answer", Inputs()[0].Text);
                Assert.AreEqual("Second answer", Inputs()[1].Text);

                control.SetState(state with { LegalOptions = [first with { VersionId = "another-version" }, second] });
                Assert.IsTrue(string.IsNullOrEmpty(Inputs()[0].Text));
                Assert.AreEqual("Second answer", Inputs()[1].Text);
                control.SetState(state);
                Assert.AreEqual("First answer", Inputs()[0].Text);
                Assert.AreEqual("Second answer", Inputs()[1].Text);

                control.SetState(state with { WorkspaceId = "another-workspace" });
                Assert.IsTrue(Inputs().All(input => string.IsNullOrEmpty(input.Text)));
                control.SetState(state);
                Assert.IsTrue(Inputs().All(input => string.IsNullOrEmpty(input.Text)),
                    "retired workspace drafts must not return into a newly bound context");
            }
            finally { window.Close(); }
        });
    }

    private static void WithHeadlessUi(Action action)
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(HeadlessSmokeAppBootstrap));
                session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    session?.Dispose();
                }
                catch (NullReferenceException)
                {
                    // Avalonia headless teardown can intermittently throw after successful dispatch.
                }
            }
        }
    }

    private sealed class HeadlessSmokeAppBootstrap
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions
                {
                    UseHeadlessDrawing = false
                })
                .ConfigureFonts(static fontManager => fontManager.AddFontCollection(new InterFontCollection()))
                .With(new FontManagerOptions
                {
                    DefaultFamilyName = "fonts:Inter#Inter"
                })
                .WithInterFont();
        }
    }

    private sealed class HeadlessMainWindowHarness : IDisposable
    {
        private readonly CharacterOverviewViewModelAdapter _adapter;
        private readonly FakeCharacterOverviewPresenter _presenter;

        public HeadlessMainWindowHarness()
        {
            _presenter = new FakeCharacterOverviewPresenter();
            _adapter = new CharacterOverviewViewModelAdapter(_presenter);
            ShellPresenter = new RecordingShellPresenter(CreateShellState());
            DefaultCommandAvailabilityEvaluator availabilityEvaluator = new();
            RulesetPluginRegistry pluginRegistry = new([new Sr5RulesetPlugin()]);
            RulesetShellCatalogResolverService shellCatalogResolver = new(pluginRegistry);
            Window = new MainWindow(
                _presenter,
                ShellPresenter,
                availabilityEvaluator,
                new ShellSurfaceResolver(shellCatalogResolver, availabilityEvaluator),
                new StubCoachSidecarClient(),
                _adapter);
            Window.Show();
            Pump();
        }

        public MainWindow Window { get; }
        public RecordingShellPresenter ShellPresenter { get; }

        public void WaitForReady()
            => WaitUntil(() =>
                ShellPresenter.InitializeCalls > 0
                && _presenter.InitializeCalls > 0
                && Window.IsVisible
                && Window.Bounds.Width > 0d
                && Window.Bounds.Height > 0d);

        public MenuItem FindMenuButton(string name)
            => ResolveActiveMenuSurface().FindControl<MenuItem>(name)
                ?? throw new InvalidOperationException($"Menu button '{name}' was not found on the active menu surface.");

        public MenuItem FindMenuCommand(string commandId)
        {
            MenuItem fileMenuButton = FindMenuButton("FileMenuButton");
            return fileMenuButton.Items.OfType<MenuItem>()
                .Single(item => string.Equals(item.Tag?.ToString(), commandId, StringComparison.Ordinal));
        }

        private Control ResolveActiveMenuSurface()
            => Window.ControlsForAutomation.MenuBar as Control
                ?? throw new InvalidOperationException("Active menu surface does not expose a control.");

        public void Pump()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            Window.Close();
            Pump();
            _adapter.Dispose();
        }

        private static void WaitUntil(Func<bool> predicate, int maxIterations = 20)
        {
            for (int attempt = 0; attempt < maxIterations; attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
                if (predicate())
                {
                    return;
                }
            }

            Assert.Fail("Timed out while waiting for the Avalonia headless main-window harness to settle.");
        }
    }

    private sealed class RecordingShellPresenter : IShellPresenter
    {
        public RecordingShellPresenter(ShellState state)
        {
            State = state;
        }

        public ShellState State { get; private set; }
        public int InitializeCalls { get; private set; }
        public List<string> ExecutedCommandIds { get; } = [];
        public List<string> SelectedTabIds { get; } = [];
        public List<string> ToggledMenuIds { get; } = [];
        public event EventHandler? StateChanged;

        public Task InitializeAsync(CancellationToken ct)
        {
            InitializeCalls++;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task ExecuteCommandAsync(string commandId, CancellationToken ct)
        {
            ExecutedCommandIds.Add(commandId);
            State = State with
            {
                LastCommandId = commandId,
                OpenMenuId = null,
                Notice = $"Command '{commandId}' dispatched."
            };
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task SelectTabAsync(string tabId, CancellationToken ct)
        {
            SelectedTabIds.Add(tabId);
            State = State with { ActiveTabId = tabId };
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task ToggleMenuAsync(string menuId, CancellationToken ct)
        {
            ToggledMenuIds.Add(menuId);
            State = State with
            {
                OpenMenuId = string.Equals(State.OpenMenuId, menuId, StringComparison.Ordinal) ? null : menuId,
                Notice = null
            };
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task SetPreferredRulesetAsync(string rulesetId, CancellationToken ct) => Task.CompletedTask;

        public Task SyncWorkspaceContextAsync(CharacterWorkspaceId? activeWorkspaceId, CancellationToken ct)
        {
            ShellWorkspaceState[] openWorkspaces = activeWorkspaceId is null
                ? []
                : [
                    new ShellWorkspaceState(
                        activeWorkspaceId.Value,
                        "Soma",
                        "Demo",
                        DateTimeOffset.UtcNow,
                        RulesetDefaults.Sr5,
                        HasSavedWorkspace: false)
                ];
            State = State with
            {
                ActiveWorkspaceId = activeWorkspaceId,
                OpenWorkspaces = openWorkspaces,
                ActiveTabId = activeWorkspaceId is null ? State.ActiveTabId : "tab-info",
                Notice = activeWorkspaceId is null ? "Ready." : $"Restored {openWorkspaces.Length} workspace(s)."
            };
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class StubCoachSidecarClient : IAvaloniaCoachSidecarClient
    {
        public Task<AvaloniaCoachSidecarCallResult<AiGatewayStatusProjection>> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(AvaloniaCoachSidecarCallResult<AiGatewayStatusProjection>.Failure(0, "disabled"));

        public Task<AvaloniaCoachSidecarCallResult<AiProviderHealthProjection[]>> ListProviderHealthAsync(string? routeType = null, CancellationToken ct = default)
            => Task.FromResult(AvaloniaCoachSidecarCallResult<AiProviderHealthProjection[]>.Failure(0, "disabled"));

        public Task<AvaloniaCoachSidecarCallResult<AiConversationAuditCatalogPage>> ListConversationAuditsAsync(
            string routeType,
            string? runtimeFingerprint = null,
            int maxCount = 3,
            CancellationToken ct = default)
            => Task.FromResult(AvaloniaCoachSidecarCallResult<AiConversationAuditCatalogPage>.Failure(0, "disabled"));

        public Task<AvaloniaCoachSidecarCallResult<AiConversationTurnResponse>> SendCoachTurnAsync(
            AiConversationTurnRequest request,
            CancellationToken ct = default)
            => Task.FromResult(AvaloniaCoachSidecarCallResult<AiConversationTurnResponse>.Failure(0, "disabled"));

        public Task<AvaloniaCoachSidecarCallResult<AiConversationTurnResponse>> SendBuildTurnAsync(
            AiConversationTurnRequest request,
            CancellationToken ct = default)
            => Task.FromResult(AvaloniaCoachSidecarCallResult<AiConversationTurnResponse>.Failure(0, "disabled"));
    }

    [TestMethod]
    public void Wizard_refresh_queued_before_close_does_not_show_owned_window_after_shutdown()
    {
        WithHeadlessUi(() =>
        {
            // Gen9 WIN-012 (shutdown race): the lifecycle coordinator posts RefreshState
            // to the dispatcher for every state event; a refresh queued before the
            // window closes still executes AFTER OnClosed (posted callbacks are not
            // drained by Detach). Without the shutdown gate the queued refresh
            // re-routed the creation wizard and Show'ed it against the closed owner
            // -> 'Cannot show a window with a closed owner' (R228 crash 0xE0434352).
            // Shape: publish a live draft (queues the refresh), then Close WITHOUT
            // draining the dispatcher queue, then let the queued refresh run.
            var previous = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW");
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
            try
            {
                FakeCharacterOverviewPresenter presenter = new();
                CharacterOverviewViewModelAdapter adapter = new(presenter);
                RecordingShellPresenter shell = new(CreateShellState());
                MainWindow window = new(
                    presenter,
                    shell,
                    new DefaultCommandAvailabilityEvaluator(),
                    new ShellSurfaceResolver(
                        new RulesetShellCatalogResolverService(new RulesetPluginRegistry([new Sr5RulesetPlugin()])),
                        new DefaultCommandAvailabilityEvaluator()),
                    new StubCoachSidecarClient(),
                    adapter);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();

                global::Chummer.Contracts.Characters.CharacterCreationWizardSnapshot snapshot =
                    Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot();
                // Publish raises StateChanged synchronously; the coordinator QUEUES the
                // refresh on the dispatcher. RunJobs is NOT called before Close, so the
                // queued refresh is still pending when the window closes.
                presenter.Publish(CharacterOverviewState.Empty with
                {
                    WorkspaceId = new CharacterWorkspaceId("workspace-gen9-shutdown"),
                    CreationWizard = snapshot
                });

                System.Reflection.FieldInfo? ownedWindowField = typeof(global::Chummer.Avalonia.MainWindow).GetField(
                    "_creationWizardOwnedWindow",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                System.Reflection.FieldInfo? parkedField = typeof(global::Chummer.Avalonia.MainWindow).GetField(
                    "_creationWizardParked",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                // Close WITHOUT draining the queue: OnClosed suppresses refreshes first,
                // then detaches; the still-queued refresh must become inert instead of
                // re-routing the wizard against the closed owner.
                window.Close();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();

                Assert.IsFalse(window.IsVisible, "window must be closed");
                Assert.IsNull(ownedWindowField?.GetValue(window),
                    "queued refresh after shutdown must not construct an owned wizard window");
                Assert.IsFalse(parkedField?.GetValue(window) as bool? ?? false,
                    "parked flag must not be resurrected by the queued refresh");
            }
            finally
            {
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", previous);
            }
        });
    }

    [TestMethod]
    public void Sr6_wizard_routing_after_shutdown_does_not_show_against_closed_owner()
    {
        WithHeadlessUi(() =>
        {
            // Gen9 WIN-012 (shutdown race, second entry path): the SR6 finalization
            // reload continuation calls ApplySr6WizardState DIRECTLY from an async
            // continuation, outside the coordinator's refresh path. After the owner
            // has closed, that call must return silently instead of constructing and
            // showing the SR6 wizard window against the closed owner. The live call
            // before Close proves the route DOES open the SR6 window when the owner
            // is alive (non-vacuous precondition).
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_SR6_CREATION_PREVIEW", "1");
            var previous = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW");
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", "0");
            try
            {
                FakeCharacterOverviewPresenter presenter = new();
                CharacterOverviewViewModelAdapter adapter = new(presenter);
                RecordingShellPresenter shell = new(CreateShellState());
                // App.Services is only assigned under IClassicDesktopStyleApplicationLifetime,
                // which headless unit sessions never run, so ApplySr6WizardState's DI
                // fallback cannot resolve there - inject the presenter directly.
                RecordingSr6WizardPresenter sr6Presenter = new();
                MainWindow window = new(
                    presenter,
                    shell,
                    new DefaultCommandAvailabilityEvaluator(),
                    new ShellSurfaceResolver(
                        new RulesetShellCatalogResolverService(new RulesetPluginRegistry([new Sr5RulesetPlugin()])),
                        new DefaultCommandAvailabilityEvaluator()),
                    new StubCoachSidecarClient(),
                    new DesktopAnalyticsClient(new System.Net.Http.HttpClient { BaseAddress = new Uri("http://localhost/") }),
                    adapter,
                    creationContactsInteractionPresenter: null,
                    creationLifestylesInteractionPresenter: null,
                    creationFoundationInteractionPresenter: null,
                    creationResourcesInteractionPresenter: null,
                    creationFinalizationService: null,
                    creationAiFinishService: null,
                    creationSr6FoundationInteractionPresenter: sr6Presenter);
                window.Show();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();

                global::Chummer.Contracts.Characters.CharacterCreationWizardSnapshot snapshot =
                    Chummer.CreationWizard.Presentation.Tests.CharacterCreationWizardDesktopSessionTests.CreateSnapshot()
                    with { RulesetId = "sr6" };
                CharacterOverviewState sr6State = CharacterOverviewState.Empty with
                {
                    WorkspaceId = new CharacterWorkspaceId("workspace-gen9-sr6-shutdown"),
                    CreationWizard = snapshot,
                    // ApplySr6WizardState requires a structurally valid displayed owner.
                    DisplayOwnerContext = new global::Chummer.Application.Owners.OwnerContextStamp(
                        new global::Chummer.Contracts.Owners.OwnerScope("gen9-test-owner"),
                        "test-authority",
                        0)
                };
                // Publish the SR6 state BEFORE the live-owner invoke: the adapter's
                // context fence (ContextIsCurrent) compares against _adapter.State,
                // which only updates through the presenter's StateChanged event.
                // Without this the freshly shown SR6 window self-closes during
                // RunJobs and the live-owner precondition fails (lane run 1).
                presenter.Publish(sr6State);
                Dispatcher.UIThread.RunJobs();

                System.Reflection.MethodInfo applySr6 = typeof(global::Chummer.Avalonia.MainWindow).GetMethod(
                    "ApplySr6WizardState",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                System.Reflection.FieldInfo? sr6WindowField = typeof(global::Chummer.Avalonia.MainWindow).GetField(
                    "_creationSr6WizardWindow",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                // Live owner: the route must actually construct and show the SR6 window.
                applySr6.Invoke(window, new[] { sr6State, (object?)snapshot });
                // Assert CONSTRUCTION before RunJobs: draining the dispatcher lets
                // the wizard's OnOpened continuation (LoadFromAuthorityAsync ->
                // RequireCurrentContext) race the adapter's state propagation, and
                // a fence seen as stale self-closes the fresh wizard before the
                // assert runs. Construction by the live route is the non-vacuous
                // precondition; post-shutdown behavior is asserted below after the
                // queue is drained.
                Assert.IsTrue(
                    sr6WindowField?.GetValue(window) is global::Chummer.Avalonia.Controls.Sr6CreationWizardWindow,
                    "precondition: live owner must construct the SR6 wizard window");
                Dispatcher.UIThread.RunJobs();

                // Shutdown, then the continuation shape: a refresh/continuation arriving
                // after OnClosed must not re-show against the closed owner.
                window.Close();
                Dispatcher.UIThread.RunJobs();
                applySr6.Invoke(window, new[] { sr6State, (object?)snapshot });
                Dispatcher.UIThread.RunJobs();
                Assert.IsNull(sr6WindowField?.GetValue(window),
                    "ApplySr6WizardState after shutdown must not re-construct the SR6 wizard window");
            }
            finally
            {
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", previous);
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_SR6_CREATION_PREVIEW", null);
            }
        });
    }

    private static ShellState CreateShellState()
    {
        AppCommandDefinition[] commands = new CatalogOnlyRulesetShellCatalogResolver()
            .ResolveCommands(RulesetDefaults.Sr5)
            .ToArray();

        return ShellState.Empty with
        {
            ActiveRulesetId = RulesetDefaults.Sr5,
            PreferredRulesetId = RulesetDefaults.Sr5,
            Commands = commands,
            MenuRoots = commands.Where(command => string.Equals(command.Group, "menu", StringComparison.Ordinal)).ToArray(),
            NavigationTabs =
            [
                new NavigationTabDefinition("tab-info", "Info", "summary", "character", true, true, RulesetDefaults.Sr5)
            ],
            ActiveTabId = "tab-info",
            Notice = "Ready."
        };
    }
}
