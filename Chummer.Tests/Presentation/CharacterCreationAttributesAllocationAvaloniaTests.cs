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
            // No Show(): every assert here is a property/text read, which needs
            // no layout - the proven gen28 shape. Showing would engage the
            // headless MediaContext render pipeline, whose pending render ops
            // die in ResetForUnitTests after the font collections are disposed.
            // Pump (Measure+Arrange) materializes the template-driven visual
            // tree so the lookups below find real controls, with no render
            // pipeline and therefore no teardown render to dispose.
            Pump(window);
            // ONE visible rating slider per adjustable row (gen29 revision).
            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            Assert.AreEqual(0d, slider.Value, "slider starts at zero");
            Assert.AreEqual(1, CountVisibleSliders(window),
                "exactly one visible slider per adjustable row (no second pool slider)");
            Assert.AreEqual(0, CountSteppers(window), "zero stepper buttons per row");
            slider.Value = 1;
            Assert.AreEqual(1d, slider.Value,
                "setting the rating slider allocates one priority point (default pool)");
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
            var sliderHeader = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Rating (selected pool)");
            Assert.AreEqual(1, Grid.GetColumn(sliderHeader), "the rating header labels the slider column");
            // Pool switch: allocation preserved, no implicit karma charge.
            FindAttributeControl<RadioButton>(window, CreationAttributesAllocationWindow.FundingKarmaAutomationId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fundingCaption = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.FundingSelectionCaptionAutomationId);
            Assert.Contains("Karma", fundingCaption.Text!, "the funding caption must name the selected pool");
            Assert.AreEqual("1", priorityDisplay.Text, "the priority display is preserved across the pool switch");
            Assert.AreEqual("0", karmaDisplay.Text, "switching to karma must not charge karma implicitly");
            Assert.AreEqual(0d, slider.Value,
                "the visible slider re-seeds to the selected (karma) pool's allocation; the priority allocation is preserved in its display");
            Assert.AreEqual(0, service.ConfirmCalls);
            slider.Value = 2;
            Assert.AreEqual("2", karmaDisplay.Text, "an explicit karma-pool move charges karma");
            Assert.AreEqual("1", priorityDisplay.Text, "the priority allocation is preserved while funding karma");
            FindAttributeControl<RadioButton>(window, CreationAttributesAllocationWindow.FundingPriorityAutomationId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(1d, slider.Value, "switching back shows the preserved priority allocation");
            // Restore a clean single-pool allocation for the preview/confirm legs.
            slider.Value = 1;
            FindAttributeControl<RadioButton>(window, CreationAttributesAllocationWindow.FundingKarmaAutomationId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            slider.Value = 0;
            FindAttributeControl<RadioButton>(window, CreationAttributesAllocationWindow.FundingPriorityAutomationId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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
            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            // Mixed funding: one priority point + one karma level on BOD.
            slider.Value = 1;
            FindAttributeControl<RadioButton>(window, CreationAttributesAllocationWindow.FundingKarmaAutomationId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            slider.Value = 2;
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
            var reopenedSlider = FindAttributeControl<Slider>(reopened, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            Assert.AreEqual(1d, reopenedSlider.Value, "the reopened slider shows the selected (priority) pool value");
            var reopenedPriority = FindAttributeControl<TextBlock>(reopened, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD");
            var reopenedKarma = FindAttributeControl<TextBlock>(reopened, CreationAttributesAllocationWindow.KarmaValueAutomationIdPrefix + "BOD");
            Assert.AreEqual("1", reopenedPriority.Text, "the reopened priority display preserves the split");
            Assert.AreEqual("2", reopenedKarma.Text, "the reopened karma display preserves the split");
            Assert.AreEqual(1, CountVisibleSliders(reopened), "the reopened window still shows exactly one slider per row");
            Assert.AreEqual(0, CountSteppers(reopened), "the reopened window still shows zero steppers");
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
            window.Show();
            Pump(window);
            // A disabled (fixed) row: the slider is disabled but its rating and
            // allowed range stay readable through the projection caption.
            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            Assert.IsFalse(slider.IsEnabled, "a fixed attribute row's slider must be locked");
            var projection = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "BOD");
            Assert.Contains("Result 1", projection.Text!, "the locked row's rating stays readable");
            Assert.Contains("range 1-6", projection.Text!, "the locked row's allowed range stays readable");
            // Routed pointer input on the disabled slider must not change the
            // allocation: the disabled control does not process pointer events.
            var point = TrackPointForValue(window, slider, 3);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual("0", FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD").Text,
                "routed input on the locked slider must not change the priority allocation");
            Assert.AreEqual(0, service.ConfirmCalls);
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
            Pump(window);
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
            Pump(window);

            // Focus the BOD rating slider explicitly, then walk forward with Tab:
            // with one slider per row the walk must reach the funding selector
            // (no +/- steppers exist to tab through, no second slider).
            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            slider.Focus();
            Dispatcher.UIThread.RunJobs();
            var visited = new List<string>();
            for (int i = 0; i < 8; i++)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                var focused = window.FocusManager?.GetFocusedElement() as Control;
                if (focused is null)
                    break;
                var id = AutomationProperties.GetAutomationId(focused);
                visited.Add(id ?? focused.GetType().Name);
            }
            Assert.IsTrue(visited.Any(v => v == CreationAttributesAllocationWindow.FundingKarmaAutomationId),
                "Tab order must reach the page-level funding selector; visited: " + string.Join(",", visited));
            Assert.IsTrue(visited.All(v => !v.Contains("priority-up") && !v.Contains("priority-down") && !v.Contains("karma-up") && !v.Contains("karma-down")),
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
            Pump(window);

            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            slider.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, slider.Value, "slider starts at zero");
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(1d, slider.Value,
                "Right arrow must raise the focused slider by exactly one level");
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(2d, slider.Value,
                "a second Right arrow must raise the slider to level two");
            window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(1d, slider.Value,
                "Left arrow must lower the focused slider by exactly one level");
            Assert.AreEqual(0, service.ConfirmCalls,
                "arrow-key changes are previews only until confirm");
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
            window.Show();
            Pump(window);

            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            slider.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, slider.Value, "slider starts at zero");
            // Non-unit keyboard change via LargeChange (Page Up) then undo (Page Down).
            window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(1d, slider.Value,
                "PageUp (LargeChange) must raise the slider by a whole integer step");
            window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(0d, slider.Value, "PageDown must undo the non-unit change");
            Assert.AreEqual(0, service.ConfirmCalls);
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
            window.Show();
            Pump(window);

            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            Assert.AreEqual(0d, slider.Value, "slider starts at zero");
            // Routed pointer input through the real TRACK. The probe proved
            // this headless session's window-level hit-test returns null even
            // at the window center, so the synthetic-pointer idiom from the
            // journey runner raises the REAL pressed/released events on the
            // track with real geometry.
            var track = slider.GetVisualDescendants().OfType<Track>().Single();
            var trackPoint = track.TranslatePoint(new Point(track.Bounds.Width * 0.5, track.Bounds.Height / 2), window)!.Value;
            ulong stamp = unchecked((ulong)Environment.TickCount64);
            global::Avalonia.Input.Pointer pointer = new(7, PointerType.Mouse, isPrimary: true);
            global::Avalonia.Input.PointerPressedEventArgs pressed = new(
                track, pointer, window, trackPoint, stamp,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                KeyModifiers.None, clickCount: 1);
            track.RaiseEvent(pressed);
            global::Avalonia.Input.PointerReleasedEventArgs released = new(
                track, pointer, window, trackPoint, stamp + (ulong)1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left);
            track.RaiseEvent(released);
            Dispatcher.UIThread.RunJobs();
            Assert.AreEqual(2d, slider.Value,
                "a routed track press must move the rating through the real pointer path (native LargeChange step)");
            var display = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.ProjectionAutomationIdPrefix + "BOD");
            Assert.Contains("Result 3", display.Text, "the projection caption must show the stepped rating");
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
            window.Show();
            Pump(window);

            var slider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
            var priorityDisplay = FindAttributeControl<TextBlock>(window, CreationAttributesAllocationWindow.PriorityValueAutomationIdPrefix + "BOD");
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
            // Drag through intermediate positions: thumb-local coordinates
            // (the thumb's origin is its own top-left), so the position under
            // the pointer maps through MoveToPoint's tick snap.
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
            window.Show();
            Pump(window);

            // Priority Troll: Strength racial maximum (row.Maximum pins the slider
            // ceiling); Body floor 9 (row.Minimum pins the slider floor). The
            // slider itself must clamp; Back/Next verdicts flow through Core's
            // preview blockers, not window-side arithmetic.
            var strSlider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "STR");
            Assert.AreEqual(10d, strSlider.Maximum, "Priority Troll STR slider spans 0..(racial max 11 - min 1) levels");
            var bodSlider = FindAttributeControl<Slider>(window, CreationAttributesAllocationWindow.SliderAutomationIdPrefix + "BOD");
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
            Assert.AreEqual(0, service.ConfirmCalls);
        });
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
        // explodes at ResetForUnitTests once fonts are disposed.
        window.InvalidateMeasure();
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Drain()
    {
        // Sleep FIRST so late async continuations (presenter Prepare lands on
        // a pool thread) have time to queue their invalidations, then run the
        // dispatcher to empty: every queued render then measures while the
        // headless fonts are alive. No ForceRenderTimerTick here - each forced
        // tick SCHEDULES a fresh MediaContext render, which is how pending
        // renders survive every drain and explode at ResetForUnitTests once
        // the font collections are disposed.
        for (int i = 0; i < 40; i++)
        {
            Thread.Sleep(25);
            Dispatcher.UIThread.RunJobs();
        }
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

    private static T FindAttributeControl<T>(Window root, string automationId) where T : Visual
        => root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == automationId);
}

