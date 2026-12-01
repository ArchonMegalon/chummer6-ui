#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Avalonia.Controls;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

/// <summary>
/// WIN-012 gen2 T1132: 150% polish contract.
/// 1) Import notice owns its own row (push-down), never overlays the career rewards
///    strip, and is dismissible with the dismissal remembered for the same text.
/// 2) Runner summary fact values wrap inside their row (long Concept values wrap instead
///    of clipping and leaving a tall gap before the next group).
/// Hosted in a real headless window (standalone pattern, cf. StreetGearGroupingTests).
/// </summary>
[TestClass]
public class Win012Gen2PolishTests
{
    private const string LongConcept =
        "Covert ops specialist with a very long concept description that cannot fit on one line at 150 percent";

    [TestMethod]
    public void Notice_border_has_no_overlay_geometry_and_content_is_pushed_down()
    {
        WithStandaloneControl<SectionHostControl>(() => new SectionHostControl(), control =>
        {
            control.SetNotice("Notice: sample import message");
            Dispatcher.UIThread.RunJobs();

            Border notice = FindDescendant<Border>(control, "NoticeBorder")!;
            Assert.IsNotNull(notice, "notice border must exist");
            Assert.IsTrue(notice.IsVisible, "notice must be visible after SetNotice");
            Assert.AreEqual(0, notice.ZIndex, "notice must not float above content");
            Assert.IsTrue(notice.IsHitTestVisible, "notice must be interactive (dismissible)");

            TextBlock text = FindDescendant<TextBlock>(control, "NoticeText")!;
            Assert.IsNotNull(text);
            StringAssert.Contains(text.Text, "sample import message");
            Button dismiss = FindDescendant<Button>(control, "NoticeDismissButton")!;
            Assert.IsNotNull(dismiss);
            Assert.AreSame(text.Parent, dismiss.Parent);
            Assert.AreEqual(0, Grid.GetColumn(text));
            Assert.AreEqual(1, Grid.GetColumn(dismiss), "Dismiss must occupy its own column beside the message.");

            // The notice border lives in the OUTER section grid (own row), not inside the
            // content ScrollViewer where it would overlay SectionContext/CareerRewards.
            Grid outer = notice.GetSelfAndVisualAncestors().OfType<Grid>()
                .FirstOrDefault(g => g.RowDefinitions.Count == 5)!;
            Assert.IsNotNull(outer, "notice must sit in the outer five-row section grid");
            Assert.AreEqual(2, Grid.GetRow(notice), "notice owns outer row 2 (push-down)");

            Border rewards = FindDescendant<Border>(control, "CareerRewardsBorder")!;
            Assert.IsNotNull(rewards, "career rewards strip must exist");
            // Rewards strip lives INSIDE the content ScrollViewer; that ScrollViewer must be
            // attached at outer row 3 so the notice row (2) pushes content down instead of
            // letting the notice cover the strip.
            ScrollViewer rewardsScroll = rewards.GetSelfAndVisualAncestors()
                .OfType<ScrollViewer>().First();
            Assert.AreEqual(3, Grid.GetRow(rewardsScroll),
                "content scrollviewer (with rewards) must be attached at outer row 3");
        });
    }

    [TestMethod]
    public void Notice_dismiss_hides_and_is_remembered_for_same_text()
    {
        WithStandaloneControl<SectionHostControl>(() => new SectionHostControl(), control =>
        {
            control.SetNotice("Notice: another import message");
            Dispatcher.UIThread.RunJobs();
            Border notice = FindDescendant<Border>(control, "NoticeBorder")!;
            Assert.IsTrue(notice.IsVisible, "notice must be visible before dismiss");

            Button dismiss = FindDescendant<Button>(control, "NoticeDismissButton")!;
            Assert.IsNotNull(dismiss, "dismiss button must exist");
            dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.IsFalse(notice.IsVisible, "notice must hide after dismiss");

            // Same text again -> stays dismissed.
            control.SetNotice("Notice: another import message");
            Dispatcher.UIThread.RunJobs();
            Assert.IsFalse(notice.IsVisible, "same-text re-render must stay dismissed");

            // A DIFFERENT text -> shows again.
            control.SetNotice("Notice: fresh import message");
            Dispatcher.UIThread.RunJobs();
            Assert.IsTrue(notice.IsVisible, "a new notice text must show after dismissal of an older one");
        });
    }

    [TestMethod]
    public void Summary_fact_value_wraps_instead_of_clipping()
    {
        WithStandaloneControl<RunnerSummaryPaneControl>(() => new RunnerSummaryPaneControl(), control =>
        {
            var state = new RunnerSummaryPaneState(
                Title: "Runner",
                RulesetLabel: null,
                Caption: null,
                Groups: new List<RunnerSummaryPaneGroup>
                {
                    new RunnerSummaryPaneGroup(
                        "Identity",
                        new List<RunnerSummaryPaneFact>
                        {
                            new RunnerSummaryPaneFact("Concept", LongConcept),
                            new RunnerSummaryPaneFact("Nuyen", "\u00A512,500", IsEmphasized: true),
                        },
                        EmptyText: null),
                },
                FooterText: null,
                HasRunner: true,
                IsCreationDraft: false);
            control.UpdateSummary(state);
            Dispatcher.UIThread.RunJobs();

            var factGrids = control.GetVisualDescendants().OfType<Grid>()
                .Where(g => g.ColumnDefinitions.Count == 3
                            && g.Children.OfType<TextBlock>().Any(t => t.Text == "Concept"))
                .ToList();
            Assert.IsTrue(factGrids.Count > 0, "Concept fact row grid must exist");

            TextBlock value = factGrids[0].Children.OfType<TextBlock>()
                .First(t => !string.Equals(t.Text, "Concept", StringComparison.Ordinal));
            Assert.AreEqual(global::Avalonia.Media.TextWrapping.Wrap, value.TextWrapping,
                "long fact value must wrap, not clip");
            Assert.AreEqual(1, Grid.GetColumn(value), "value must live in the flexible column");
            Assert.AreEqual(0, Grid.GetColumn(
                factGrids[0].Children.OfType<TextBlock>().First(t => t.Text == "Concept")),
                "label must stay in the fixed column");
        });
    }

    private static void WithStandaloneControl<T>(Func<T> factory, Action<T> assertion)
        where T : Control
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(Gen2PolishHeadlessBootstrap));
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

    private sealed class Gen2PolishHeadlessBootstrap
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
