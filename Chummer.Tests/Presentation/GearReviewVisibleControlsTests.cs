#nullable enable annotations

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Fonts.Inter;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Application.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Avalonia;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation
{
    /// <summary>
    /// Gen55 addendum (31 December purchase review), item 1: the gear
    /// purchase review must DISCLOSE the priced inputs on real Avalonia
    /// controls - model fields alone cannot verify the display. Renders
    /// the actual DesktopDialogWindow and asserts visible read-only
    /// controls for item/quantity/unit/total/after plus the newly visible
    /// markup/black-market rows, and proves 3 x 300 = 900 arithmetic
    /// (balance 1000 - 900 = 100).
    /// </summary>
    [TestClass]
    public sealed class GearReviewVisibleControlsTests
    {
        private static int _headlessInitializedFlag;

        private sealed class GearReviewHeadlessAppBootstrap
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

        private static void EnsureHeadlessPlatform()
        {
            Interlocked.Exchange(ref _headlessInitializedFlag, 1);
        }

        private static void PumpUi()
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
            Dispatcher.UIThread.RunJobs();
        }

        private static void WithDialogWindow(Func<DesktopDialogWindow, Task> assertion)
        {
            EnsureHeadlessPlatform();
            lock (AvaloniaHeadlessSessionGate.SyncRoot)
            {
                HeadlessUnitTestSession? session = null;
                try
                {
                    session = HeadlessUnitTestSession.StartNew(typeof(GearReviewHeadlessAppBootstrap));
                    session.Dispatch(async () =>
                    {
                        DesktopDialogWindow window = new()
                        {
                            Width = 1080,
                            Height = 900
                        };
                        window.Show();
                        PumpUi();
                        try
                        {
                            await assertion(window).ConfigureAwait(true);
                        }
                        finally
                        {
                            window.Close();
                            PumpUi();
                        }
                    }, CancellationToken.None).GetAwaiter().GetResult();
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

        private static T? FindDescendantOrDefault<T>(Control root, string name)
            where T : Control
        {
            if (root is T typedRoot && string.Equals(root.Name, name, StringComparison.Ordinal))
            {
                return typedRoot;
            }

            return root.GetVisualDescendants()
                .OfType<T>()
                .FirstOrDefault(control => string.Equals(control.Name, name, StringComparison.Ordinal));
        }

        private static void AssertVisibleControl<T>(Control root, string fieldName)
            where T : Control
        {
            T? control = FindDescendantOrDefault<T>(root, DesktopDialogAccessibility.BuildFieldInputName(fieldName));
            Assert.IsNotNull(control, $"review must render a '{fieldName}' control");
            Assert.IsTrue(control.IsVisible, $"review '{fieldName}' control must be visible");
        }

        // ---------------------------------------------------------------
        // Drive the REAL presenter path: governed picker (Core-priced row)
        // -> set quantity -> add -> review dialog state. Returns the
        // review dialog the presenter published so the assertions cover
        // production construction, not a hand-built dialog.
        // ---------------------------------------------------------------
        private static async Task<(CharacterOverviewPresenter Presenter, DesktopDialogState Review)>
            BuildReviewAsync(decimal unitCost, decimal? quantity, string workspaceId)
        {
            GearQuoteGovernanceTests.GovernedFakeService service = new()
            {
                QuoteUnitCost = _ => unitCost,
            };
            (CharacterOverviewPresenter presenter, GearQuoteGovernanceTests.GovernedFakeService _) =
                await GearQuoteGovernanceTests.OpenGovernedPickerAsync(workspaceId, service);
            if (quantity is { } qty)
            {
                await presenter.UpdateDialogFieldAsync("uiGearQuantity", qty.ToString(System.Globalization.CultureInfo.InvariantCulture), CancellationToken.None);
            }
            await presenter.ExecuteDialogActionAsync("add", CancellationToken.None);
            var review = presenter.State.ActiveDialog;
            Assert.IsNotNull(review, "the governed add must publish the review dialog");
            Assert.AreEqual("dialog.ui.gear_purchase_review", review.Id);
            return (presenter, review);
        }

        [TestMethod]
        public void Review_discloses_item_quantity_unit_total_after_as_visible_controls()
        {
            WithDialogWindow(async window =>
            {
                (CharacterOverviewPresenter presenter, DesktopDialogState review) =
                    await BuildReviewAsync(10m, null, "ws-g55-vis-1").ConfigureAwait(true);
                try
                {
                    window.BindDialog(review);
                    PumpUi();

                    foreach (string fieldName in new[]
                             {
                                 "uiPurchaseGearName", "uiPurchaseGearRating", "uiPurchaseGearQuantity",
                                 "uiPurchaseUnitCost", "uiPurchaseTotalCost", "uiPurchaseNuyenAfter",
                                 "uiPurchaseMarkupPercent", "uiPurchaseBlackMarketDiscount",
                             })
                    {
                        AssertVisibleControl<TextBox>(window, fieldName);
                    }

                    Button? confirm = window.GetVisualDescendants()
                        .OfType<Button>()
                        .FirstOrDefault(b => string.Equals(
                            b.Content?.ToString(), "Confirm purchase", StringComparison.Ordinal));
                    Assert.IsNotNull(confirm, "review must render a 'Confirm purchase' action button");
                    Assert.IsTrue(confirm.IsVisible, "the confirm action must be visible");
                }
                finally
                {
                    presenter.Dispose();
                }
            });
        }

        [TestMethod]
        public void Review_3x300_totals_900_with_balance_after()
        {
            WithDialogWindow(async window =>
            {
                (CharacterOverviewPresenter presenter, DesktopDialogState review) =
                    await BuildReviewAsync(300m, 3m, "ws-g55-vis-2").ConfigureAwait(true);
                try
                {
                    window.BindDialog(review);
                    PumpUi();

                    TextBox? quantity = FindDescendantOrDefault<TextBox>(
                        window, DesktopDialogAccessibility.BuildFieldInputName("uiPurchaseGearQuantity"));
                    Assert.IsNotNull(quantity);
                    Assert.AreEqual("3", quantity.Text, "quantity 3 must be disclosed");

                    TextBox? unit = FindDescendantOrDefault<TextBox>(
                        window, DesktopDialogAccessibility.BuildFieldInputName("uiPurchaseUnitCost"));
                    Assert.IsNotNull(unit);
                    Assert.AreEqual("\u00a5300", unit.Text, "unit cost 300 must be disclosed");

                    TextBox? total = FindDescendantOrDefault<TextBox>(
                        window, DesktopDialogAccessibility.BuildFieldInputName("uiPurchaseTotalCost"));
                    Assert.IsNotNull(total);
                    Assert.AreEqual("\u00a5900", total.Text, "3 x 300 must total 900");

                    TextBox? after = FindDescendantOrDefault<TextBox>(
                        window, DesktopDialogAccessibility.BuildFieldInputName("uiPurchaseNuyenAfter"));
                    Assert.IsNotNull(after);
                    Assert.AreEqual("\u00a5100", after.Text, "balance after must be 1000 - 900 = 100");
                }
                finally
                {
                    presenter.Dispose();
                }
            });
        }
    }
}
