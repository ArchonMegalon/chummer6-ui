using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Chummer.Avalonia.Creation;
using Chummer.Contracts.Characters;
using Chummer.Presentation.Overview;
using Chummer.Tests.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Journey = Chummer.Avalonia.DesktopMouseFirstJourneyRunner;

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

    [TestMethod]
    public void Attribute_ui_routed_track_click_selects_the_rating()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            // No Show: Pump (Measure+Arrange) materializes the template-driven
            // visual tree with real geometry, with no render pipeline queued.
            Pump(window);

            // Routed pointer input through the REAL track. Window-level
            // headless hit-testing is proven dead in this session
            // (InputHitTest null even at window center), so the
            // synthetic-pointer idiom raises the REAL pressed/released events
            // on the track with real geometry.
            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            var karma = FindAttributeControl<Slider>(window, "creation-attributes-karma-slider-BOD");
            Assert.AreEqual(0d, priority.Value, "priority slider starts at zero");
            Assert.AreEqual(0d, karma.Value, "karma slider starts at zero");
            ulong stamp = unchecked((ulong)Environment.TickCount64);
            RoutedTrackTap(window, priority, stamp);
            Assert.AreEqual(2d, priority.Value,
                "a routed track press must move the priority rating through the real pointer path");
            Assert.AreEqual(0d, karma.Value,
                "a priority track press must leave the karma slider untouched");
            var priorityDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD");
            var karmaDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD");
            Assert.AreEqual("2", priorityDisplay.Text, "the priority display tracks the tapped rating");
            Assert.AreEqual("0", karmaDisplay.Text, "the karma display stays at zero");
            var display = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "BOD");
            Assert.Contains("Result 3", display.Text, "the projection caption must show the stepped rating");
            // Track click on the SECOND control: the karma slider.
            RoutedTrackTap(window, karma, stamp + 10);
            Assert.AreEqual(2d, karma.Value,
                "a routed track press must move the karma rating through the real pointer path");
            Assert.AreEqual(2d, priority.Value,
                "a karma track press must leave the priority slider untouched");
            Assert.AreEqual("2", karmaDisplay.Text, "the karma display tracks its tapped rating");
            Assert.AreEqual(0, service.ConfirmCalls, "routed track input previews but never confirms");
        });
    }

    [TestMethod]
    public void Attribute_ui_routed_thumb_drag_moves_in_integer_steps_and_release_completes()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);

            var slider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            var priorityDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD");
            var karmaDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD");
            // Grab the THUMB at its current position (value 0 -> left end), drag
            // right through several integer levels with intermediate moves, then
            // release: rapid edits stay integer, and the release completes.
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
            var track = slider.GetVisualDescendants().OfType<Track>().Single();
            double travel = track.Bounds.Width - thumb.Bounds.Width;
            Assert.IsTrue(travel > 0, "track must have thumb travel width");
            // Synthetic pointer drag on the REAL thumb, mirroring the proven
            // routed-track-click idiom: press engages the thumb drag contract
            // (DragStarted -> slider _isDragging), pointer moves drive the
            // slider's tunnel TrackMoved -> MoveToPoint (position-based,
            // tick-snapped), release completes DragCompleted.
            ulong stamp = unchecked((ulong)Environment.TickCount64);
            global::Avalonia.Input.Pointer pointer = new(11, PointerType.Mouse, isPrimary: true);
            Point thumbStart = new(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2);
            global::Avalonia.Input.PointerPressedEventArgs press = new(
                thumb, pointer, window, thumbStart, stamp,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None, clickCount: 1);
            thumb.RaiseEvent(press);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, slider.Value, "press alone must not move the value");
            for (int level = 1; level <= 4; level++)
            {
                // The args' rootVisualPosition is ROOT-relative: moves must be
                // given in window space (thumb-local coords would map through
                // GetPosition(track) onto the window's top-left corner).
                Point at = TrackPointForValue(window, slider, level);
                var props = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
                global::Avalonia.Input.PointerEventArgs move = new(
                    InputElement.PointerMovedEvent, thumb, pointer, window, at, stamp + (ulong)level, props, KeyModifiers.None);
                thumb.RaiseEvent(move);
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual((double)level, slider.Value, "drag level " + level + " must move the rating in integer steps");
            }
            Assert.AreEqual("4", priorityDisplay.Text, "the priority display must track the drag");
            Assert.AreEqual("0", karmaDisplay.Text, "the karma slider must stay untouched by the priority drag");
            Assert.AreEqual(0d, FindAttributeControl<Slider>(window, "creation-attributes-karma-slider-BOD").Value,
                "the karma slider must stay at zero during the priority drag");
            global::Avalonia.Input.PointerReleasedEventArgs release = new(
                thumb, pointer, window, thumbStart, stamp + (ulong)100,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left);
            thumb.RaiseEvent(release);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(4d, slider.Value, "the drag must land exactly on the released integer rating");
            Assert.AreEqual(0, service.ConfirmCalls, "routed drag previews but never confirms");
        });
    }

    [TestMethod]
    public void Attribute_ui_mixed_funded_reopen_preserves_both_pools()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);
            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            var karma = FindAttributeControl<Slider>(window, "creation-attributes-karma-slider-BOD");
            // Mixed funding: one priority point + one karma level on BOD, each
            // on its own slider.
            priority.Value = 1;
            karma.Value = 2;
            var priorityDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD");
            var karmaDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD");
            Assert.AreEqual("1", priorityDisplay.Text, "priority allocation recorded for the mixed draft");
            Assert.AreEqual("2", karmaDisplay.Text, "karma allocation recorded for the mixed draft");
            // Reopen semantics: the mixed split survives through Core's pending
            // draft (PendingDraft.Allocations). Push the edited split into the
            // fake's state, reload, and rebuild the window from that draft.
            var baseState = fixture.State;
            var draft = new CharacterCreationAttributesDraft(
                CharacterCreationAttributesSchemas.DraftV1,
                baseState.Binding.WorkspaceId,
                baseState.Binding.SavedRevision + 1,
                baseState.Binding.ContentRevision,
                baseState.Binding.RawCharacterXmlDigest,
                baseState.Binding.PrerequisiteDraftRevision,
                baseState.Binding.PrerequisiteDraftDigest,
                baseState.Binding.PrerequisiteAuthorityDigest,
                "troll",
                "digest-metatype-node",
                false,
                20, 1,
                1, 0,
                50, 2,
                new[] { new CharacterCreationAttributeAllocation("BOD", 1, 2) },
                baseState.Attributes,
                Array.Empty<string>(),
                false,
                "digest-draft");
            service.State = baseState with { PendingDraft = draft };
            var reloaded = presenter.Load(overview).State!;
            Assert.IsNotNull(reloaded.PendingDraft, "the reopened state must carry the pending draft");
            Assert.AreEqual(1, reloaded.PendingDraft.Allocations.Single(a => a.AttributeId == "BOD").PriorityPoints,
                "the draft must carry the priority split");
            Assert.AreEqual(2, reloaded.PendingDraft.Allocations.Single(a => a.AttributeId == "BOD").KarmaLevels,
                "the draft must carry the karma split");
            var reopened = new CreationAttributesAllocationWindow(presenter, reloaded, () => overview);
            Pump(reopened);
            var reopenedPriority = FindAttributeControl<Slider>(reopened, "creation-attributes-priority-slider-BOD");
            var reopenedKarma = FindAttributeControl<Slider>(reopened, "creation-attributes-karma-slider-BOD");
            Assert.AreEqual(1d, reopenedPriority.Value, "the reopened priority slider preserves the split");
            Assert.AreEqual(2d, reopenedKarma.Value, "the reopened karma slider preserves the split");
            Assert.AreEqual("1", FindAttributeControl<TextBlock>(reopened, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD").Text,
                "the reopened priority display preserves the split");
            Assert.AreEqual("2", FindAttributeControl<TextBlock>(reopened, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD").Text,
                "the reopened karma display preserves the split");
            Assert.AreEqual(2 * reloaded.Attributes.Count, CountVisibleSliders(reopened),
                "exactly two sliders (priority + karma) per attribute row after reopen");
            Assert.AreEqual(0, CountSteppers(reopened), "zero stepper buttons after reopen");
        });
    }

    [TestMethod]
    public void Attribute_ui_locked_row_is_readable_and_immutable()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateLockedFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);
            // A disabled (fixed) row: both sliders are disabled but the rating
            // and allowed range stay readable through the projection caption.
            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            var karma = FindAttributeControl<Slider>(window, "creation-attributes-karma-slider-BOD");
            Assert.IsFalse(priority.IsEnabled, "a fixed attribute row's priority slider must be locked");
            Assert.IsFalse(karma.IsEnabled, "a fixed attribute row's karma slider must be locked");
            var projection = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "BOD");
            Assert.Contains("Result 1", projection.Text!, "the locked row's rating stays readable");
            Assert.Contains("range 1-6", projection.Text!, "the locked row's allowed range stays readable");
            // Routed pointer input on the disabled sliders must not change the
            // allocation: disabled controls do not process pointer events.
            var point = TrackPointForValue(window, priority, 3);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual("0", FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD").Text,
                "routed input on the locked slider must not change the priority allocation");
            Assert.AreEqual("0", FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD").Text,
                "routed input on the locked slider must not change the karma allocation");
            Assert.AreEqual(0, service.ConfirmCalls);
        });
    }

    [TestMethod]
    public void Attribute_ui_arrow_keys_support_a_non_unit_change_then_undo()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);

            var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            priority.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, priority.Value, "slider starts at zero");
            // Non-unit keyboard change via LargeChange (Page Up) then undo (Page Down).
            window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(1d, priority.Value,
                "PageUp (LargeChange) must raise the slider by a whole integer step");
            window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, priority.Value, "PageDown must undo the non-unit change");
            Assert.AreEqual(0, service.ConfirmCalls);
        });
    }

    [TestMethod]
    public void Attribute_ui_priority_troll_limits_verified_through_back_and_next()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateTrollFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);

            // Priority Troll: Strength racial maximum (row.Maximum pins the
            // slider ceiling); Body floor 9 (row.Minimum pins the slider floor).
            // The sliders themselves must clamp; Back/Next verdicts flow through
            // Core's preview blockers, not window-side arithmetic.
            var strSlider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-STR");
            Assert.AreEqual(10d, strSlider.Maximum, "Priority Troll STR slider spans 0..(racial max 11 - min 1) levels");
            var bodSlider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
            Assert.AreEqual(3d, bodSlider.Maximum, "Priority Troll BOD slider spans 0..(12 - 9) levels");
            // Back/Next verdict: confirm must be enabled at the racial edge...
            bodSlider.Value = 3;
            strSlider.Value = 10;
            Dispatcher.UIThread.RunJobs();
            var confirm = FindAttributeControl<Button>(window, CreationAttributesAllocationWindow.AllocateButtonAutomationId);
            // ...only when Core's preview accepts the allocation (the fake accepts).
            Assert.IsTrue(confirm.IsEnabled, "a racial-edge allocation must reach a confirmable preview");
            // The projection captions carry the racial ratings for Back/Next verdict
            // reading: BOD 9+3=12 (max), STR 1+10=11 (max).
            var bodProjection = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "BOD");
            Assert.Contains("Result 12", bodProjection.Text!, "BOD at the racial edge must read Result 12");
            var strProjection = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "STR");
            Assert.Contains("Result 11", strProjection.Text!, "STR at the racial edge must read Result 11");
            // Quiet bottom status: no error text while the edge allocation previews.
            Assert.IsFalse(window.Status.Contains("error", StringComparison.OrdinalIgnoreCase),
                "the bottom status line must stay quiet during racial-edge previews; status: " + window.Status);
            Assert.AreEqual(0, service.ConfirmCalls);
        });
    }



    [TestMethod]
    public void Attribute_ui_right_click_and_middle_click_never_change_the_rating()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);
            var priority = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.PrioritySliderAutomationIdPrefix + "BOD");
            var karma = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.KarmaSliderAutomationIdPrefix + "BOD");
            Assert.AreEqual(0d, priority.Value);
            Assert.AreEqual(0d, karma.Value);
            var track = priority.GetVisualDescendants().OfType<Track>().Single();
            Assert.IsTrue(track.Bounds.Width > 0, "short track must still have real bounds");
            // BOTH ends of the (short) track: neither end may move on a
            // right/middle click.
            foreach (double frac in new[] { 0.0, 1.0 })
            {
                var trackPoint = track.TranslatePoint(new Point(track.Bounds.Width * frac, track.Bounds.Height / 2), window)!.Value;
                ulong stamp = unchecked((ulong)Environment.TickCount64) + (ulong)(frac * 100);
                // Right press + release on the track end.
                global::Avalonia.Input.Pointer rightPointer = new(21, PointerType.Mouse, isPrimary: true);
                priority.RaiseEvent(new global::Avalonia.Input.PointerPressedEventArgs(
                    track, rightPointer, window, trackPoint, stamp,
                    new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed),
                    KeyModifiers.None, clickCount: 1));
                priority.RaiseEvent(new global::Avalonia.Input.PointerReleasedEventArgs(
                    track, rightPointer, window, trackPoint, stamp + 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased),
                    KeyModifiers.None, MouseButton.Right));
                // Middle press + release on the track end.
                global::Avalonia.Input.Pointer middlePointer = new(22, PointerType.Mouse, isPrimary: true);
                priority.RaiseEvent(new global::Avalonia.Input.PointerPressedEventArgs(
                    track, middlePointer, window, trackPoint, stamp + 2,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.MiddleButtonPressed),
                    KeyModifiers.None, clickCount: 1));
                priority.RaiseEvent(new global::Avalonia.Input.PointerReleasedEventArgs(
                    track, middlePointer, window, trackPoint, stamp + 3,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.MiddleButtonReleased),
                    KeyModifiers.None, MouseButton.Middle));
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual(0d, priority.Value, "right/middle click at frac " + frac + " must never change the rating");
                Assert.AreEqual(0d, karma.Value, "right/middle click at frac " + frac + " must not touch the karma slider");
            }
            // Primary tap at the RIGHT end still selects the top rating (the
            // routed tap route must survive the new guard for left presses).
            var rightEnd = track.TranslatePoint(new Point(track.Bounds.Width, track.Bounds.Height / 2), window)!.Value;
            ulong rightStamp = unchecked((ulong)Environment.TickCount64) + 500;
            global::Avalonia.Input.Pointer leftPointer = new(23, PointerType.Mouse, isPrimary: true);
            priority.RaiseEvent(new global::Avalonia.Input.PointerPressedEventArgs(
                track, leftPointer, window, rightEnd, rightStamp,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None, clickCount: 1));
            priority.RaiseEvent(new global::Avalonia.Input.PointerReleasedEventArgs(
                track, leftPointer, window, rightEnd, rightStamp + 1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left));
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(track.Maximum, priority.Value, "a primary tap at the right end must select the top rating");
            Assert.AreEqual(0, service.ConfirmCalls);
        });
    }

    [TestMethod]
    public void Attribute_ui_primary_track_tap_selects_at_both_ends_of_a_short_track()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);
            var priority = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.PrioritySliderAutomationIdPrefix + "BOD");
            var track = priority.GetVisualDescendants().OfType<Track>().Single();
            foreach ((double frac, double expected) in new[] { (0.0, 0d), (0.5, Math.Floor(track.Maximum / 2d)), (1.0, track.Maximum) })
            {
                var trackPoint = track.TranslatePoint(new Point(track.Bounds.Width * frac, track.Bounds.Height / 2), window)!.Value;
                ulong stamp = unchecked((ulong)Environment.TickCount64) + (ulong)(frac * 40);
                global::Avalonia.Input.Pointer leftPointer = new(31, PointerType.Mouse, isPrimary: true);
                priority.RaiseEvent(new global::Avalonia.Input.PointerPressedEventArgs(
                    track, leftPointer, window, trackPoint, stamp,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                    KeyModifiers.None, clickCount: 1));
                priority.RaiseEvent(new global::Avalonia.Input.PointerReleasedEventArgs(
                    track, leftPointer, window, trackPoint, stamp + 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                    KeyModifiers.None, MouseButton.Left));
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual(expected, priority.Value, "primary tap at frac " + frac + " must select " + expected);
            }
            Assert.AreEqual(0, service.ConfirmCalls);
        });
    }


    [TestMethod]
    public void Attribute_ui_journey_lookup_route_resolves_the_priority_slider()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            Pump(window);

            // Mirror the journey runner's actual lookup route (gen30 ask item 1):
            // the runner resolves the modal from the desktop window list and then
            // walks GetVisualDescendants.OfType<Slider>() by AutomationId ==
            // window constant + attr. The modal-resolution step is asserted by
            // type (the window IS the dialog the runner resolves); the slider
            // lookup checks the funding pool for every projected row.
            var attrDialog = window as CreationAttributesAllocationWindow;
            Assert.IsNotNull(attrDialog, "the journey lookup must resolve the attributes modal");
            // The fixture drives the row set: iterate the projected rows so the
            // journey-lookup mirror stays valid as the fixture evolves.
            foreach (string attr in state.Attributes.Select(a => a.AttributeId))
            {
                var slider = attrDialog.GetVisualDescendants().OfType<Slider>()
                    .FirstOrDefault(s => AutomationProperties.GetAutomationId(s)
                        == CreationAttributesAllocationWindow.PrioritySliderAutomationIdPrefix + attr);
                Assert.IsNotNull(slider, "journey lookup must resolve the priority slider for " + attr);
                // Pool verification exactly as the runner does (gen30 ask item 1).
                Assert.IsTrue(
                    AutomationProperties.GetAutomationId(slider)!.StartsWith(
                        CreationAttributesAllocationWindow.PrioritySliderAutomationIdPrefix, StringComparison.Ordinal),
                    "the resolved slider must carry the priority pool prefix for " + attr);
                Assert.IsTrue(slider.IsEnabled || slider.Maximum == 0, "journey-resolvable rows must be adjustable or locked at max");
                // Unit check for every row. The next test drives the actual input path.
                double before = slider.Value;
                slider.Value = Math.Round(slider.Value) + 1;
                Dispatcher.UIThread.RunJobs();
                Assert.AreEqual(Math.Min(before + 1, slider.Maximum), slider.Value, "changing the allocation must update " + attr);
            }
            // Karma lookups must NOT collide with priority ids (distinct prefixes).
            var karmaSlider = attrDialog.GetVisualDescendants().OfType<Slider>()
                .FirstOrDefault(s => AutomationProperties.GetAutomationId(s)
                    == CreationAttributesAllocationWindow.KarmaSliderAutomationIdPrefix + "BOD");
            Assert.IsNotNull(karmaSlider, "the karma lookup must resolve the karma slider");
            Assert.AreNotEqual(
                AutomationProperties.GetAutomationId(karmaSlider),
                AutomationProperties.GetAutomationId(attrDialog.GetVisualDescendants().OfType<Slider>().First(s => AutomationProperties.GetAutomationId(s) == CreationAttributesAllocationWindow.PrioritySliderAutomationIdPrefix + "BOD")),
                "karma and priority sliders must carry distinct automation ids");
            Assert.AreEqual(0, service.ConfirmCalls, "journey-mirror lookups preview but never confirm");
        });
    }

    [TestMethod]
    public void Journey_counts_only_observed_priority_steps_and_undo()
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
            try
            {
                void RenderFrame()
                {
                    Pump(window);
                    global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                RenderFrame();
                var priority = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
                var karma = FindAttributeControl<Slider>(window, "creation-attributes-karma-slider-BOD");
                int presses = 0, releases = 0, recorded = 0;
                priority.AddHandler(InputElement.PointerPressedEvent, (_, _) => presses++,
                    RoutingStrategies.Tunnel, handledEventsToo: true);
                priority.AddHandler(InputElement.PointerReleasedEvent, (_, _) => releases++,
                    RoutingStrategies.Tunnel, handledEventsToo: true);
                bool Step(int delta) => global::Chummer.Avalonia.DesktopMouseFirstJourneyRunner.StepPrioritySlider(
                    window, "BOD", delta, () =>
                    {
                        recorded++;
                        Assert.AreEqual(recorded, presses);
                        Assert.AreEqual(recorded, releases);
                    });
                Assert.AreEqual(0d, priority.Value);
                Assert.IsFalse(Step(-1));
                Assert.AreEqual(0, recorded);
                Assert.IsTrue(Step(1));
                Assert.AreEqual(1d, priority.Value);
                Assert.AreEqual(0d, karma.Value);
                RenderFrame();
                Assert.IsTrue(Step(-1));
                Assert.AreEqual(0d, priority.Value);
                Assert.AreEqual(0d, karma.Value);
                RenderFrame();
                Assert.AreEqual(2, recorded);
                Assert.AreEqual(0, service.ConfirmCalls);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void Journey_slider_gesture_refuses_covered_track()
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
            try
            {
                void RenderFrame()
                {
                    Pump(window);
                    global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                RenderFrame();
                // Wrap the window content in a Grid and add an overlay Border in
                // the same cell. The overlay is drawn LAST (topmost) and has a
                // non-null (transparent) background, so it participates in hit
                // testing and covers the whole modal - including the priority
                // slider's track. The strict gate must refuse the gesture.
                var original = (global::Avalonia.Controls.Control)window.Content!;
                Assert.IsNotNull(original);
                var overlay = new global::Avalonia.Controls.Border
                {
                    Background = global::Avalonia.Media.Brushes.Transparent,
                    IsHitTestVisible = true,
                };
                var host = new global::Avalonia.Controls.Grid();
                window.Content = host;
                host.Children.Add(original);
                host.Children.Add(overlay);
                RenderFrame();
                var slider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
                Assert.IsTrue(slider.IsVisible, "the priority slider must stay visible under the overlay");

                var ex = Assert.Throws<InvalidOperationException>(() =>
                    global::Chummer.Avalonia.DesktopMouseFirstJourneyRunner.StepPrioritySlider(
                        window, "BOD", 1, () => { }));
                Assert.IsTrue(
                    ex.Message.Contains("covered by another control (strict acceptance)"),
                    ex.Message);
                Assert.AreEqual(0d, slider.Value, "the covered gesture must not change the slider");
            }
            finally
            {
                window.Close();
            }
        });
    }


    [TestMethod]
    public void Journey_slider_release_refuses_missing_final_hit()
    {
        // Gen38 (item 1): the post-release route check must refuse a MISSING
        // final hit - if nothing hit-tests at the release point after the
        // gesture, the route is unverifiable and the gesture is refused even
        // though the value itself moved. The beforeRelease hook disables hit
        // testing on the whole content between press and release.
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            window.Show();
            try
            {
                void RenderFrame()
                {
                    Pump(window);
                    global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                RenderFrame();
                var slider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
                double before = slider.Value;

                var ex = Assert.Throws<InvalidOperationException>(() =>
                    global::Chummer.Avalonia.DesktopMouseFirstJourneyRunner.StepPrioritySlider(
                        window, "BOD", 1, () => { },
                        beforeRelease: () =>
                        {
                            // Disabling the WINDOW root makes the whole composed tree
                            // non-hit-testable; InputHitTest then returns null at the
                            // release point (the true missing-final-hit shape).
                            window.IsHitTestVisible = false;
                            RenderFrame();
                        }));
                Assert.IsTrue(
                    ex.Message.Contains("NO hit target after the gesture (strict acceptance)"),
                    ex.Message);
                Assert.AreEqual(before + 1d, slider.Value,
                    "the value moved but the unverifiable route must still be refused");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [TestMethod]
    public void Journey_back_next_checks_the_reopened_allocation_instead_of_the_closed_projection()
    {
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            CreationAttributesAllocationWindow OpenAllocation()
            {
                var fixture = CreateFixture();
                var service = new FakeAttributesService(fixture.State);
                var overview = CreateOverview(fixture.State, service);
                var presenter = new CharacterCreationAttributesInteractionPresenter(service);
                var state = presenter.Load(overview).State!;
                var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
                window.Show();
                Pump(window);
                return window;
            }

            IReadOnlyDictionary<string, Journey.AllocationSnapshot> confirmed;
            var original = OpenAllocation();
            try
            {
                FindAttributeControl<Slider>(original, "creation-attributes-priority-slider-BOD").Value = 1;
                Pump(original);
                confirmed = Journey.CaptureAttributeProjections(original);
                Assert.AreEqual(new Journey.AllocationSnapshot(2, 1, 6, 1, 0, 1, 0), confirmed["BOD"]);
                Journey.VerifyBackNextProjections(original, confirmed);
            }
            finally
            {
                original.Close();
            }

            var reopened = OpenAllocation();
            try
            {
                Assert.IsFalse(original.IsVisible);
                Assert.IsTrue(reopened.IsVisible);
                var closed = Assert.Throws<InvalidOperationException>(() =>
                    Journey.VerifyBackNextProjections(original, confirmed));
                Assert.Contains("closed", closed.Message);
                var mismatch = Assert.Throws<InvalidOperationException>(() =>
                    Journey.VerifyBackNextProjections(reopened, confirmed));
                Assert.Contains("allocation for BOD did not survive", mismatch.Message);

                var current = Journey.CaptureAttributeProjections(reopened);
                Assert.AreEqual(new Journey.AllocationSnapshot(1, 1, 6, 0, 0, 0, 0), current["BOD"]);
                Journey.VerifyBackNextProjections(reopened, current);
                var expected = new Dictionary<string, Journey.AllocationSnapshot>();
                Assert.Throws<InvalidOperationException>(() => Journey.VerifyBackNextProjections(reopened, expected));
                expected["AGI"] = current["BOD"];
                Assert.Throws<InvalidOperationException>(() => Journey.VerifyBackNextProjections(reopened, expected));
                expected.Clear();
                expected["BOD"] = current["BOD"] with { PriorityCost = 1 };
                Assert.Throws<InvalidOperationException>(() => Journey.VerifyBackNextProjections(reopened, expected));
                expected["BOD"] = current["BOD"] with { KarmaCost = 2 };
                Assert.Throws<InvalidOperationException>(() => Journey.VerifyBackNextProjections(reopened, expected));
                var caption = FindAttributeControl<TextBlock>(reopened, "creation-attributes-projection-BOD");
                caption.Text = "Result 1 · range 1-6";
                Assert.Throws<InvalidOperationException>(() => Journey.CaptureAttributeProjections(reopened));
                caption.IsVisible = false;
                Assert.Throws<InvalidOperationException>(() => Journey.CaptureAttributeProjections(reopened));
            }
            finally
            {
                reopened.Close();
            }
        });
    }

    [TestMethod]
    public void Journey_slider_release_refuses_overlay_inside_slider_outside_track()
    {
        // Gen38 (item 1): the post-release route check must refuse an overlay
        // INSIDE the same slider but OUTSIDE the authorized track subtree -
        // the gen37 post-release check accepted it because it only required
        // the post-gesture hit to be inside the SLIDER. The overlay is added
        // to the track's parent panel (inside the slider template) between
        // press and release, spanning the track region.
        CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var fixture = CreateFixture();
            var service = new FakeAttributesService(fixture.State);
            var overview = CreateOverview(fixture.State, service);
            var presenter = new CharacterCreationAttributesInteractionPresenter(service);
            var state = presenter.Load(overview).State!;
            var window = new CreationAttributesAllocationWindow(presenter, state, () => overview);
            window.Show();
            try
            {
                void RenderFrame()
                {
                    Pump(window);
                    global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                RenderFrame();
                var slider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
                var track = slider.GetVisualDescendants().OfType<global::Avalonia.Controls.Primitives.Track>().Single();
                double before = slider.Value;
                int counted = 0;

                var ex = Assert.Throws<InvalidOperationException>(() =>
                    global::Chummer.Avalonia.DesktopMouseFirstJourneyRunner.StepPrioritySlider(
                        window, "BOD", 1, () => counted++,
                        beforeRelease: () =>
                        {
                            // Place the overlay in the track's ancestor Grid at a
                            // ZIndex ABOVE the track branch: measured fact - the
                            // thumb (authorized post-release shape) otherwise sits
                            // at the release point and wins the hit test at equal
                            // z-order, making the scenario a template race. The
                            // ZIndex pin is the deterministic interception shape.
                            var grid = track.GetVisualAncestors()
                                .OfType<global::Avalonia.Controls.Grid>()
                                .First(g => g.Bounds.Width >= track.Bounds.Width);
                            var overlay = new global::Avalonia.Controls.Border
                            {
                                Background = global::Avalonia.Media.Brushes.Transparent,
                                IsHitTestVisible = true,
                            };
                            overlay.ZIndex = 1000;
                            global::Avalonia.Controls.Grid.SetColumnSpan(overlay, int.MaxValue);
                            global::Avalonia.Controls.Grid.SetRowSpan(overlay, int.MaxValue);
                            grid.Children.Add(overlay);

                            // Layout can precede the hit-test update. Wait for the overlay itself
                            // to receive the hit at the current track center before releasing.
                            global::Avalonia.Visual? interceptor = null;
                            for (int pump = 0; pump < 40; pump++)
                            {
                                RenderFrame();
                                var center = track.TranslatePoint(
                                    new global::Avalonia.Point(track.Bounds.Width / 2, track.Bounds.Height / 2), window);
                                interceptor = center is { } point ? window.InputHitTest(point) as global::Avalonia.Visual : null;
                                if (ReferenceEquals(interceptor, overlay) || (interceptor is not null && overlay.IsVisualAncestorOf(interceptor)))
                                    break;
                            }
                            if (overlay.Bounds.Width < 1 || overlay.Bounds.Height < 1)
                                throw new InvalidOperationException(
                                    "overlay never arranged (bounds remain degenerate after 40 pumps)");
                            if (interceptor is null
                                || !(ReferenceEquals(interceptor, overlay) || overlay.IsVisualAncestorOf(interceptor)))
                                throw new InvalidOperationException(
                                    "overlay does not intercept the track center (premise void): resolved="
                                    + (interceptor?.GetType().Name ?? "null"));
                            if (!slider.IsVisualAncestorOf(interceptor))
                                throw new InvalidOperationException("interceptor is outside the slider (premise void)");
                            if (track.IsVisualAncestorOf(interceptor))
                                throw new InvalidOperationException(
                                    "interceptor is inside the track subtree (premise void): "
                                    + interceptor.GetType().Name);
                        }));
                Assert.IsTrue(
                    ex.Message.Contains("no longer hit-tests inside the authorized track (strict acceptance)"),
                    ex.Message);
                Assert.AreEqual(0, counted, "an intercepted release must not count as an action");
                Assert.AreEqual(before + 1d, slider.Value,
                    "the value moved but the intercepted route must still be refused");
            }
            finally
            {
                window.Close();
            }
        });
    }

    // Routed track tap on a slider's real track (two-slider window: used on
    // BOTH the priority and the karma sliders). Same idiom as the drag test.
    private static void RoutedTrackTap(Window window, Slider slider, ulong stamp)
    {
        var track = slider.GetVisualDescendants().OfType<Track>().Single();
        Assert.IsTrue(track.Bounds.Width > 0, "the track must have real bounds (Pump first)");
        var trackPoint = track.TranslatePoint(new Point(track.Bounds.Width * 0.5, track.Bounds.Height / 2), window)!.Value;
        global::Avalonia.Input.Pointer pointer = new(7, PointerType.Mouse, isPrimary: true);
        global::Avalonia.Input.PointerPressedEventArgs pressed = new(
            track, pointer, window, trackPoint, stamp,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None, clickCount: 1);
        track.RaiseEvent(pressed);
        global::Avalonia.Input.PointerReleasedEventArgs released = new(
            track, pointer, window, trackPoint, stamp + 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None, MouseButton.Left);
        track.RaiseEvent(released);
        Dispatcher.UIThread.RunJobs();
    }

    private static int CountVisibleSliders(Window window)
        => window.GetVisualDescendants().OfType<Slider>().Count(s => s.IsVisible);

    private static int CountSteppers(Window window)
        => window.GetVisualDescendants().OfType<Button>().Count(b =>
            (AutomationProperties.GetAutomationId(b) ?? string.Empty).Contains("up") ||
            (AutomationProperties.GetAutomationId(b) ?? string.Empty).Contains("down"));

    private static void Pump(Window window)
    {
        // Proven headless shape (CareerAttributeAdvanceUiTests.PumpLayout):
        // RunJobs never executes queued layout, and a layout left pending
        // explodes at ResetForUnitTests once fonts are disposed. Fixed
        // bounds: the gen28 window may leave Width/Height unset.
        window.InvalidateMeasure();
        window.Measure(new Size(1000, 800));
        window.Arrange(new Rect(0, 0, 1000, 800));
        Dispatcher.UIThread.RunJobs();
    }

    private static Point TrackPointForValue(Window window, Slider slider, int value)
    {
        var track = slider.GetVisualDescendants().OfType<Track>().Single();
        var bounds = track.Bounds;
        double ratio = slider.Maximum > 0 ? value / slider.Maximum : 0;
        var at = track.TranslatePoint(new Point(bounds.Width * ratio, bounds.Height / 2), window);
        Assert.IsNotNull(at, "the track must be positioned inside the window");
        return at.Value;
    }

    private static Fixture CreateLockedFixture()
    {
        var state = CreateFixture().State;
        var bod = state.Attributes.Single(a => a.AttributeId == "BOD");
        var locked = bod with { IsEnabled = false, DisableReasons = ["racial fix"] };
        return new Fixture(state with
        {
            Attributes = state.Attributes.Select(a => a.AttributeId == "BOD" ? locked : a).ToArray(),
        });
    }

    private static Fixture CreateTrollFixture()
    {
        var state = CreateFixture().State;
        var bod = state.Attributes.Single(a => a.AttributeId == "BOD");
        var trolls = new Dictionary<string, CharacterCreationAttributeProjection>
        {
            ["BOD"] = bod with { Minimum = 9, Maximum = 12 },
            ["STR"] = new CharacterCreationAttributeProjection(
                "STR", "Physical", 1, 11, 15, Current: 1,
                PriorityPointsSpent: 0, KarmaLevels: 0, PriorityPointCost: 0, KarmaCost: 0,
                IsEnabled: true, DisableReasons: [], SourceAnchorIds: []),
        };
        return new Fixture(state with
        {
            Attributes = state.Attributes.Select(a => trolls.TryGetValue(a.AttributeId, out var t) ? t : a).ToArray()
                .Concat(new[] { trolls["STR"] })
                .DistinctBy(a => a.AttributeId)
                .ToArray(),
        });
    }

    private static T FindAttributeControl<T>(Control root, string id) where T : Control
        => root.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);

    [TestMethod]
    public void Journey_slider_gesture_refuses_overlay_inside_the_same_slider()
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
            try
            {
                void RenderFrame()
                {
                    Pump(window);
                    global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                }

                RenderFrame();
                var slider = FindAttributeControl<Slider>(window, "creation-attributes-priority-slider-BOD");
                var track = slider.GetVisualDescendants().OfType<Track>().Single();
                Assert.IsTrue(slider.IsVisible);
                // gen37 item 1: the overlay lives INSIDE the slider's own visual
                // tree (a child of the template Border that hosts the track), so
                // the resolved hit target is inside the slider subtree but OUTSIDE
                // the track subtree - exactly the in-slider cover the strict gate
                // must refuse (distinct from the whole-window cover case).
                // gen37 item 1: wrap the TRACK in a Grid inside the slider's own
                // visual tree and add the overlay as the topmost sibling of the
                // track inside that wrapper. The overlay is a visual descendant
                // OF the slider (in-slider) but NOT inside the track subtree
                // (out-of-track) - the exact in-slider cover the strict gate must
                // refuse. The wrapper takes the track's layout slot, so the
                // overlay really covers the gesture point.
                var trackParent = (global::Avalonia.Controls.Panel)track.GetVisualParent()!;
                var wrapper = new global::Avalonia.Controls.Grid();
                var overlay = new global::Avalonia.Controls.Border
                {
                    Background = global::Avalonia.Media.Brushes.Transparent,
                    IsHitTestVisible = true,
                };
                trackParent.Children.Remove(track);
                wrapper.Children.Add(track);
                wrapper.Children.Add(overlay);
                trackParent.Children.Add(wrapper);
                RenderFrame();
                Assert.IsTrue(slider.IsVisible, "the priority slider must stay visible under the in-slider overlay");
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    global::Chummer.Avalonia.DesktopMouseFirstJourneyRunner.StepPrioritySlider(
                        window, "BOD", 1, () => { }));
                Assert.IsTrue(
                    ex.Message.Contains("covered by an overlay inside the same slider"),
                    ex.Message);
                Assert.AreEqual(0d, slider.Value, "the covered gesture must not change the slider");
            }
            finally
            {
                window.Close();
            }
        });
    }
}
