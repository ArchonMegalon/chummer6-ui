using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Chummer.Avalonia.Creation;
using Chummer.Presentation.Overview;
using Chummer.Tests.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.CreationWizard.Presentation.Tests;

public sealed partial class CharacterCreationAttributesInteractionPresenterTests
{
    [TestMethod]
    public void Attribute_ui_refreshes_result_and_cost_from_the_Core_preview()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            window.Show();
            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            var karma = FindAttributeControl<Slider>(window, "creation-attributes-karma-slider-BOD");
            Assert.AreEqual(0d, priority.Value, "slider starts at zero");
            priority.Value = 1;
            Assert.AreEqual(1d, priority.Value,
                "setting the priority slider allocates one priority point");
            Assert.IsFalse(window.GetVisualDescendants().OfType<Button>().Any(b =>
                (AutomationProperties.GetAutomationId(b) ?? string.Empty).Contains("priority-up") ||
                (AutomationProperties.GetAutomationId(b) ?? string.Empty).Contains("priority-down") ||
                (AutomationProperties.GetAutomationId(b) ?? string.Empty).Contains("karma-up") ||
                (AutomationProperties.GetAutomationId(b) ?? string.Empty).Contains("karma-down")),
                "attribute rows must not contain plus or minus buttons");
            var priorityDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD");
            Assert.AreEqual("1", priorityDisplay.Text, "the priority value display tracks the slider");
            var karmaDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD");
            Assert.AreEqual("0", karmaDisplay.Text, "the karma value display starts at zero");
            var priorityHeader = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Priority points");
            Assert.AreEqual(1, Grid.GetColumn(priorityHeader), "the priority header labels the priority slider column");
            var karmaHeader = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Karma levels");
            Assert.AreEqual(3, Grid.GetColumn(karmaHeader), "the karma header labels the karma slider column");
            karma.Value = 1;
            Assert.AreEqual(1d, priority.Value,
                "a Karma-level change must not move the priority slider");
            Assert.AreEqual(0, service.ConfirmCalls);
            karma.Value = 0;
            priority.Value = 0;
            priority.Value = 1;
            var display = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "BOD");
            Assert.Contains("Result 2", display.Text!);
            Assert.Contains("priority cost 1", display.Text!);
            Assert.AreEqual(0, service.ConfirmCalls);
            FindAttributeControl<Button>(window, CreationAttributesAllocationWindow.AllocateButtonAutomationId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(window.Confirmed);
            Assert.AreEqual(1, service.ConfirmCalls);
        });
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("workspace")]
    [DataRow("revision")]
    public void Attribute_ui_discards_an_open_editor_after_context_changes(string transition)
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            window.Show();
            var confirm = FindAttributeControl<Button>(window, CreationAttributesAllocationWindow.AllocateButtonAutomationId);
            int previews = service.PreviewCalls;
            overview = ChangeContext(overview, fixture.State, service, transition);
            window.InvalidateIfContextChanged();
            Assert.IsFalse(window.IsVisible);
            Assert.IsInstanceOfType<TextBlock>(window.Content);
            Assert.IsFalse(confirm.IsEnabled);
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(0, service.ConfirmCalls);
            Assert.AreEqual(previews, service.PreviewCalls);
        });
    }

    [TestMethod]
    [DataRow("owner")]
    [DataRow("workspace")]
    [DataRow("revision")]
    public void Attribute_ui_rejects_a_load_that_finishes_after_context_changes(string transition)
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            using var started = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var original = overview;
            service.BeforeLoad = () => { started.Set(); Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(5))); };
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var loading = Task.Run(() => presenter.Load(original));
            try
            {
                Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
                overview = ChangeContext(overview, fixture.State, service, transition);
            }
            finally { resume.Set(); }
            var state = loading.GetAwaiter().GetResult().State!;
            Assert.IsNotNull(state);
            Assert.IsFalse(presenter.IsCurrentContext(overview));
            Assert.Throws<InvalidOperationException>(() =>
                new CreationAttributesAllocationWindow(presenter, state, () => overview));
            Assert.AreEqual(0, service.PreviewCalls);
            Assert.AreEqual(0, service.ConfirmCalls);
        });
    }

    [TestMethod]
    public void Attribute_ui_tab_order_reaches_the_allocation_controls()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            window.Show();

            // Focus the BOD priority slider explicitly, then walk forward with
            // Tab: the next focusable control must be the same row's Karma
            // slider (no +/- steppers exist to tab through), i.e. Tab cannot
            // jump past the row.
            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            priority.Focus();
            Dispatcher.UIThread.RunJobs();
            var visited = new List<string>();
            for (int i = 0; i < 6; i++)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                var focused = window.FocusManager?.GetFocusedElement() as Control;
                if (focused is null)
                    break;
                var id = AutomationProperties.GetAutomationId(focused);
                visited.Add(id ?? focused.GetType().Name);
            }
            Assert.IsTrue(visited.Any(v => v == "creation-attributes-karma-slider-BOD"),
                "Tab order must reach the same row's Karma slider; visited: " + string.Join(",", visited));
            Assert.IsTrue(visited.All(v => v.Contains("creation-attributes-karma-slider-") || v.Contains("creation-attributes-karma-value-") || !v.Contains("karma-")),
                "Tab order must not reach any plus/minus stepper; visited: " + string.Join(",", visited));
        });
    }

    [TestMethod]
    public void Attribute_ui_arrow_keys_step_the_focused_slider_by_one()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            window.Show();

            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            priority.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, priority.Value, "slider starts at zero");
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(1d, priority.Value,
                "Right arrow must raise the focused slider by exactly one level");
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(2d, priority.Value,
                "a second Right arrow must raise the slider to level two");
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(1d, priority.Value,
                "Left arrow must lower the focused slider by exactly one level");
            Assert.AreEqual(0, service.ConfirmCalls,
                "arrow-key changes are previews only until confirm");
        });
    }

    private static T FindAttributeControl<T>(Control root, string id) where T : Control
        => root.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);
}
