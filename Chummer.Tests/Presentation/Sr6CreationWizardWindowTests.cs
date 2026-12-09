using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Avalonia.Controls;
using Chummer.Avalonia.Creation;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class Sr6CreationWizardWindowTests
{
    [TestMethod]
    public void Development_wizard_requires_explicit_session_opt_in()
    {
        string? before = Environment.GetEnvironmentVariable(Sr6CreationWizardGatePolicy.SessionEnvVariable);
        try
        {
            foreach (string? value in new string?[] { null, "", "0", "true" })
            {
                Environment.SetEnvironmentVariable(Sr6CreationWizardGatePolicy.SessionEnvVariable, value);
                Assert.IsFalse(Sr6CreationWizardGatePolicy.IsSessionEnabled());
            }
            Environment.SetEnvironmentVariable(Sr6CreationWizardGatePolicy.SessionEnvVariable, "1");
            Assert.IsTrue(Sr6CreationWizardGatePolicy.IsSessionEnabled());
        }
        finally { Environment.SetEnvironmentVariable(Sr6CreationWizardGatePolicy.SessionEnvVariable, before); }
    }

    [TestMethod]
    public void Fresh_priority_route_collects_foundation_before_preview_and_preserves_back_navigation()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            Assert.HasCount(5, ranks);
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            Assert.AreEqual(0, presenter.Prepares, "Do not request an incomplete full preview before inputs are reachable.");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            Assert.HasCount(2, lists);
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            var points = window.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            // Gen7: SR6 attributes default to slider tracks (controller restored
            // slider access); drive the draft through the sliders, which bind the
            // same NumericUpDown inputs the pickers wrap. The picker path is
            // covered by Gen7_attribute_sliders_are_default_and_picker_toggle.
            var sliders = window.GetVisualDescendants().OfType<Slider>().ToDictionary(
                s => global::Avalonia.Automation.AutomationProperties.GetAutomationId(s)!);
            sliders["sr6-attribute-Body-points-slider"].Value = 2;
            sliders["sr6-attribute-Body-adjustment-slider"].Value = 1;
            Assert.AreEqual(2m, points[0].Value);
            Assert.AreEqual(1m, points[1].Value);
            Click(window, "NextButton");
            Assert.AreEqual(1, presenter.Prepares);
            Assert.AreEqual("Human", presenter.LastSelection!.MetatypeId);
            Assert.AreEqual(2, presenter.LastSelection.Attributes!.Allocations[0].AttributePoints);
            Assert.AreEqual(1, presenter.LastSelection.Attributes.Allocations[0].AdjustmentPoints);
            Click(window, "BackButton");
            Assert.IsTrue(window.FindControl<Button>("NextButton")!.IsEnabled);
            Assert.AreEqual(2m, window.GetVisualDescendants().OfType<NumericUpDown>().First().Value);
            Click(window, "BackButton");
            Click(window, "BackButton");
            CollectionAssert.AreEqual(choices, window.GetVisualDescendants().OfType<ComboBox>().Select(x => x.SelectedItem).ToArray());
        });

    [TestMethod]
    public void Reopened_foundation_retains_saved_attributes_and_domains_outside_this_editor()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var skills = new Sr6CreationSkillSelection([new("Athletics", 3, [])]);
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Attributes = new([new("Body", 2, 0)]), Skills = skills
            };
            presenter.SavedState = foundation with
            {
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview")
            };
            using var scope = new WizardScope(presenter);
            Click(scope.Window, "NextButton");
            CollectionAssert.AreEqual(new[] { "Human", "mundane" }, scope.Window.GetVisualDescendants().OfType<ListBox>()
                .Select(x => x.SelectedItem).ToArray());
            Click(scope.Window, "NextButton");
            Assert.AreEqual(2m, scope.Window.GetVisualDescendants().OfType<NumericUpDown>().First().Value);
            Click(scope.Window, "NextButton");
            Assert.AreSame(skills, presenter.LastSelection!.Skills, "Editing foundation must not erase a saved domain the editor does not offer.");
        });

    [TestMethod]
    public void Point_buy_values_survive_return_to_method_page()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter { PointBuy = true };
            using var scope = new WizardScope(presenter);
            scope.Window.GetVisualDescendants().OfType<NumericUpDown>().First().Value = 3;
            Click(scope.Window, "NextButton");
            Click(scope.Window, "BackButton");
            Assert.AreEqual(3m, scope.Window.GetVisualDescendants().OfType<NumericUpDown>().First().Value);
        });

    [TestMethod]
    public void Changed_context_closes_the_old_window_before_another_authority_call()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            bool current = true;
            var presenter = new RecordingSr6WizardPresenter();
            using var scope = new WizardScope(presenter, () => current);
            current = false;
            Click(scope.Window, "NextButton");
            Assert.IsFalse(scope.Window.IsVisible);
            Assert.AreEqual(0, presenter.Prepares);
            Assert.AreEqual(0, presenter.Confirms);
        });

    [TestMethod]
    public void Interrupted_confirmation_cannot_dispatch_again()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter { ThrowOnConfirm = true };
            using var scope = new WizardScope(presenter);
            Click(scope.Window, "NextButton");
            Click(scope.Window, "NextButton");
            Click(scope.Window, "NextButton");
            scope.Window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            Click(scope.Window, "FinishButton");
            Click(scope.Window, "FinishButton"); // Programmatic click also cannot replay.
            Assert.AreEqual(1, presenter.Confirms);
            Assert.IsFalse(scope.Window.FindControl<Button>("FinishButton")!.IsEnabled);
            StringAssert.Contains(scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text!, "could not be verified");
        });

    [TestMethod]
    public void Confirmation_is_voided_when_the_selection_changes_before_finish()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            // Reach the confirm step with an acknowledged preview.
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            Click(window, "FinishButton");
            Assert.AreEqual(1, presenter.Confirms);
            // Back out, change a rank, come forward again: the new preview has a
            // new digest, so the earlier acknowledgement must NOT dispatch.
            Click(window, "BackButton");
            Click(window, "BackButton");
            Click(window, "BackButton");
            window.GetVisualDescendants().OfType<ComboBox>().First().SelectedItem = "B";
            Click(window, "NextButton");
            Click(window, "NextButton");
            Click(window, "NextButton");
            var confirmCheck = window.GetVisualDescendants().OfType<CheckBox>().Single();
            Assert.IsFalse(confirmCheck.IsChecked == true, "New digest voids the earlier acknowledgement.");
            Click(window, "FinishButton");
            Assert.AreEqual(1, presenter.Confirms, "A stale acknowledgement must not dispatch the new preview.");
        });

    [TestMethod]
    public void Talent_domain_editor_renders_published_catalog_on_confirm_step()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "magician", [])
            {
                Spells = new(["sr6-spell-test-a"]),
            };
            presenter.SavedState = foundation with
            {
                SpellOptions = [new("sr6-spell-test-a", "Test Spell A", "spell", "combat", "anchor-a"),
                    new("sr6-spell-test-b", "Test Spell B", "spell", "detection", "anchor-b")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "magician";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // The confirm step now surfaces the talent-domain catalog as checkboxes,
            // seeded from the saved selection (sr6-spell-test-a checked).
            var domainChecks = window.GetVisualDescendants().OfType<CheckBox>()
                .Where(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c)?
                    .StartsWith("sr6-talent-domain-", StringComparison.Ordinal) == true).ToArray();
            Assert.AreEqual(2, domainChecks.Length, "both published catalog options must render");
            Assert.IsTrue(domainChecks.First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-spell-test-a").IsChecked == true,
                "the saved selection seeds the checkbox state");
            Assert.IsTrue(domainChecks.First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-spell-test-b").IsChecked != true,
                "unpicked catalog options start unchecked");
        });

    [TestMethod]
    public void Toggling_a_talent_domain_pick_updates_selection_and_voids_the_acknowledgement()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "magician", [])
            {
                Spells = new(["sr6-spell-test-a"]),
            };
            presenter.SavedState = foundation with
            {
                SpellOptions = [new("sr6-spell-test-a", "Test Spell A", "spell", "combat", "anchor-a"),
                    new("sr6-spell-test-b", "Test Spell B", "spell", "detection", "anchor-b")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "magician";
            Click(window, "NextButton");
            Click(window, "NextButton");
            var confirmCheck = window.GetVisualDescendants().OfType<CheckBox>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-confirm-checkbox");
            confirmCheck.IsChecked = true;
            Click(window, "FinishButton");
            Assert.AreEqual(1, presenter.Confirms);
            // Back out to attributes, come forward: the domain editor is re-rendered;
            // toggling the unpicked spell must update the saved selection and VOID
            // the earlier acknowledgement (new preview digest).
            var domainB = window.GetVisualDescendants().OfType<CheckBox>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-spell-test-b");
            domainB.IsChecked = true;
            Assert.IsFalse(window.FindControl<Button>("FinishButton")!.IsEnabled,
                "a domain change voids the earlier acknowledgement (finish needs a fresh ack)");
            // The window is the draft authority for this bounded editor, and the
            // Blocked stub leaves Back/Next disabled, so the draft is read from the
            // window state (same reflection pattern as the digest-gate test).
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            var draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            Assert.IsTrue(draft.Spells!.CatalogIds.Contains("sr6-spell-test-b"),
                "the toggle must land in the in-window draft selection");
            var heldDigest = (string?)typeof(Sr6CreationWizardWindow)
                .GetField("_confirmedPreviewDigest", Priv)!.GetValue(window);
            Assert.IsNull(heldDigest, "a domain change must void the held acknowledgement digest");
            // A stale or fresh press cannot dispatch again: the Blocked outcome keeps
            // the confirmation latched and all footer buttons disabled.
            Click(window, "FinishButton");
            Assert.AreEqual(1, presenter.Confirms, "the stale acknowledgement must not dispatch the new preview");
        });

    [TestMethod]
    public void Mystic_adept_renders_both_spell_and_power_domains()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mystic-adept", [])
            {
                Spells = new(["sr6-spell-test-a"]),
                AdeptPowers = new([new("sr6-power-test-a", 2)]),
            };
            presenter.SavedState = foundation with
            {
                TalentOptions = new(1, 0, false, 0, 0, false),
                SpellOptions = [new("sr6-spell-test-a", "Test Spell A", "spell", "combat", "anchor-a"),
                    new("sr6-spell-test-b", "Test Spell B", "spell", "detection", "anchor-b")],
                AdeptPowerOptions = [new("sr6-power-test-a", "Test Power A", null, null, "use-a", 4, 6, "anchor-pa"),
                    new("sr6-power-test-b", "Test Power B", null, null, "use-b", 4, 6, "anchor-pb")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            bool ownerCurrent = true;
            using var scope = new WizardScope(presenter, () => ownerCurrent);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mystic-adept";
            Click(window, "NextButton");
            Click(window, "NextButton");
            var checks = window.GetVisualDescendants().OfType<CheckBox>()
                .Where(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c)?
                    .StartsWith("sr6-talent-domain-", StringComparison.Ordinal) == true).ToArray();
            Assert.HasCount(4, checks, "both domains must render: two spells + two powers");
            var reserve = window.GetVisualDescendants().OfType<Button>().Single(b =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "sr6-power-points-increase");
            reserve.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(reserve.IsEnabled, "the Core maximum bounds the allocation");
            Assert.IsFalse(window.FindControl<Button>("FinishButton")!.IsEnabled, "changing allocation voids confirmation");
            Assert.AreEqual(2, checks.Count(c => Equals(c.Tag, "spells")), "spell rows must identify their actual domain");
            Assert.AreEqual(2, checks.Count(c => Equals(c.Tag, "adept-powers")), "power rows must not be confused with a second spell");
            Assert.IsTrue(checks.First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-spell-test-a").IsChecked == true,
                "the saved spell seeds checked");
            Assert.IsTrue(checks.First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-power-test-a").IsChecked == true,
                "the saved power seeds checked (both domains seeded from the same selection)");

            Button RatingButton(string verb) => window.GetVisualDescendants().OfType<Button>().Single(b =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"sr6-power-rating-{verb}-sr6-power-test-a");
            var raiseRating = RatingButton("increase");
            var lowerRating = RatingButton("decrease");
            lowerRating.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(lowerRating.IsEnabled, "rating one is the lower bound");
            for (int i = 0; i < 5; i++)
                raiseRating.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(raiseRating.IsEnabled, "increasing stops at Core maximum six");
            lowerRating.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(window.FindControl<Button>("FinishButton")!.IsEnabled, "rating changes void confirmation");
            // A rated power (rating 2) SURVIVES toggling the unrelated spell:
            // rating preservation applies across domains.
            checks.First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-spell-test-b").IsChecked = true;
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            var draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            Assert.IsTrue(draft.Spells!.CatalogIds.Contains("sr6-spell-test-b"), "the spell toggle landed");
            Assert.AreEqual(1, draft.TalentAllocation!.SelectedPowerPoints, "the explicit allocation survives other domain edits");
            var rated = draft.AdeptPowers!.Choices.Single(c => c.CatalogId == "sr6-power-test-a");
            Assert.AreEqual(5, rated.Rating, "the edited rating must survive an unrelated spell toggle");
            ownerCurrent = false;
            raiseRating.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.AreSame(stateObj, typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window),
                "a stale owner cannot mutate the held rating draft");
        });

    [TestMethod]
    public void Adept_power_rating_survives_toggling_another_power()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "adept", [])
            {
                AdeptPowers = new([new("sr6-power-test-a", 3)]),
            };
            presenter.SavedState = foundation with
            {
                AdeptPowerOptions = [new("sr6-power-test-a", "Test Power A", null, null, "use-a", 4, 6, "anchor-pa"),
                    new("sr6-power-test-b", "Test Power B", null, null, "use-b", 4, 6, "anchor-pb")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "adept";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // Toggle power B on: A's saved rating 3 must survive the rebuild; B
            // enters at rating 1 as a new pick.
            var powerB = window.GetVisualDescendants().OfType<CheckBox>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-talent-domain-sr6-power-test-b");
            powerB.IsChecked = true;
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            var draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            var a = draft.AdeptPowers!.Choices.Single(c => c.CatalogId == "sr6-power-test-a");
            var b = draft.AdeptPowers!.Choices.Single(c => c.CatalogId == "sr6-power-test-b");
            Assert.AreEqual(3, a.Rating, "the unchanged choice keeps its saved rating 3");
            Assert.AreEqual(1, b.Rating, "a newly picked power enters at rating 1");
            // Drop B again: the pick is discarded with its rating.
            powerB.IsChecked = false;
            stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            Assert.HasCount(1, draft.AdeptPowers!.Choices, "dropping the pick discards it");
            Assert.AreEqual(3, draft.AdeptPowers!.Choices.Single().Rating, "A still carries rating 3");
        });
    [TestMethod]
    public void Tradition_picker_renders_published_catalog_on_confirm_step()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "magician", [])
            {
                Spells = new(["sr6-spell-test-a"]),
            };
            presenter.SavedState = foundation with
            {
                SpellOptions = [new("sr6-spell-test-a", "Test Spell A", "spell", "combat", "anchor-a")],
                TraditionOptions = [new("shinto", "Shinto", "anchor-t"),
                    new("witchcraft", "Witchcraft", "anchor-w")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "magician";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // The confirm step surfaces the published tradition catalog as single-select
            // radio rows seeded from the saved selection (none saved yet -> none checked).
            var radios = window.GetVisualDescendants().OfType<RadioButton>()
                .Where(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c)?
                    .StartsWith("sr6-tradition-", StringComparison.Ordinal) == true).ToArray();
            Assert.HasCount(2, radios, "both published tradition options must render");
            Assert.IsFalse(radios.Any(r => r.IsChecked == true), "no saved tradition -> none checked");
            // Picking a tradition lands in the in-window draft selection.
            radios.First(r => global::Avalonia.Automation.AutomationProperties.GetAutomationId(r) == "sr6-tradition-shinto").IsChecked = true;
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            var draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            Assert.AreEqual("shinto", draft.Tradition!.TraditionId, "the pick lands in the in-window draft");
        });

    [TestMethod]
    public void Tradition_pick_voids_the_held_acknowledgement_and_survives_restep()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mystic-adept", [])
            {
                Spells = new(["sr6-spell-test-a"]),
                Tradition = new("shinto"),
            };
            presenter.SavedState = foundation with
            {
                SpellOptions = [new("sr6-spell-test-a", "Test Spell A", "spell", "combat", "anchor-a")],
                TraditionOptions = [new("shinto", "Shinto", "anchor-t"),
                    new("witchcraft", "Witchcraft", "anchor-w"),
                    new("hermetic", "Hermetic", "anchor-h")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mystic-adept";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // Saved tradition shinto seeds checked.
            var shinto = window.GetVisualDescendants().OfType<RadioButton>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-tradition-shinto");
            Assert.IsTrue(shinto.IsChecked == true, "the saved tradition seeds the radio state");
            var confirmCheck = window.GetVisualDescendants().OfType<CheckBox>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-confirm-checkbox");
            confirmCheck.IsChecked = true;
            // Switching to witchcraft stores the new id, voids the ack digest.
            var witch = window.GetVisualDescendants().OfType<RadioButton>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-tradition-witchcraft");
            witch.IsChecked = true;
            Assert.IsFalse(window.FindControl<Button>("FinishButton")!.IsEnabled,
                "a tradition change voids the earlier acknowledgement (finish needs a fresh ack)");
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            var draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            Assert.AreEqual("witchcraft", draft.Tradition!.TraditionId, "the switch landed in the draft");
            // Navigate back and forward again: the re-rendered picker seeds from the NEW saved id.
            Click(window, "BackButton");
            Click(window, "NextButton");
            var witchAfter = window.GetVisualDescendants().OfType<RadioButton>()
                .First(c => global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-tradition-witchcraft");
            Assert.IsTrue(witchAfter.IsChecked == true, "the new tradition survives the re-render");
        });

    [TestMethod]
    public void Store_read_failure_on_open_surfaces_as_blockers_not_crash()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter { ThrowOnLoad = true };
            using var scope = new WizardScope(presenter);
            StringAssert.Contains(scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text!, "store-read-failed");
        });

    [TestMethod]
    public void Store_read_failure_on_preview_surfaces_as_blockers_not_crash()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter { ThrowOnPrepare = true };
            using var scope = new WizardScope(presenter);
            Click(scope.Window, "NextButton");
            Click(scope.Window, "NextButton");
            Click(scope.Window, "NextButton");
            StringAssert.Contains(scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text!, "store-read-failed");
            Assert.AreEqual(1, presenter.Prepares);
        });

    [TestMethod]
    public void Commit_with_failed_refresh_is_reported_as_saved_not_total_failure()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter { RefreshFailsAfterCommit = true };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            Click(window, "FinishButton");
            Assert.AreEqual(1, presenter.Confirms);
            StringAssert.Contains(window.FindControl<TextBlock>("FooterStatusText")!.Text!, "Saved; the post-save refresh failed");
            StringAssert.Contains(window.FindControl<TextBlock>("AuthorityStatusText")!.Text!, "refresh-authority-required");
        });

    [TestMethod]
    public void Finish_gate_requires_acknowledgement_digest_to_match_the_held_preview()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // Reach the state the gate exists for: the held preview's digest has
            // changed since the user acknowledged (a replacement path that did
            // not void the ack). Reflection is the documented way to pin the
            // window field without a UI route that re-acks.
            window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            var field = typeof(Sr6CreationWizardWindow).GetField("_confirmedPreviewDigest",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.IsNotNull(field);
            field.SetValue(window, "sha256:stale-stale-stale");
            Click(window, "FinishButton");
            Assert.AreEqual(0, presenter.Confirms, "A mismatched acknowledgement must not dispatch.");
        });

    [TestMethod]
    public void Transient_workspace_unavailable_loads_recover_without_surface()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(async () =>
        {
            var presenter = new RecordingSr6WizardPresenter { TransientWorkspaceUnavailableLoads = 11 };
            using var scope = new WizardScope(presenter);
            // 11 transient loads inside the 12-attempt window: the 12th load is
            // the first success, so the wizard body renders and no blocker text
            // is surfaced. The load ladder is ASYNC now (Task.Delay, not
            // Thread.Sleep), so the headless dispatcher must pump until the
            // bounded ladder finished: wait until all 11 transient loads were
            // consumed, then one further dispatcher pump for the success
            // render. The ladder re-fences owner/close/cancel on every turn.
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (presenter.TransientWorkspaceUnavailableLoads > 0 && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            Assert.AreEqual(0, presenter.TransientWorkspaceUnavailableLoads, "The bounded async ladder must consume every seeded transient load.");
            await Task.Delay(100);
            Assert.IsFalse(
                (scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text ?? "").Contains("workspace-unavailable"),
                "Transient loads must recover without surfacing the Core blocker string.");
            Assert.IsFalse(
                (scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text ?? "").Contains("store-read-failed"),
                "Transient loads must not surface as store failures.");
        });

    [TestMethod]
    public void Persistent_workspace_unavailable_loads_surface_the_blocker_after_the_window()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(async () =>
        {
            var presenter = new RecordingSr6WizardPresenter { TransientWorkspaceUnavailableLoads = int.MaxValue };
            using var scope = new WizardScope(presenter);
            // Beyond the bounded window (12 async attempts) the transient
            // blocker must surface (never an empty state, never a crash): the
            // user sees the exact Core blocker string. Pump the dispatcher
            // until the bounded ladder exhausts, with a generous deadline.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                if ((scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text ?? "").Contains("workspace-unavailable"))
                    break;
                await Task.Delay(100);
            }
            StringAssert.Contains(scope.Window.FindControl<TextBlock>("AuthorityStatusText")!.Text!, "workspace-unavailable");
        });

    [TestMethod]
    public void Skill_editor_renders_published_catalog_and_stores_ratings()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, [])]),
            };
            presenter.SavedState = foundation with
            {
                SkillOptions = Sr6CreationSkillIds.Ordered.Take(4).Select(id =>
                    new Sr6CreationSkillOption(id, 6, true, null)).ToArray(),
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // The confirm step renders the published skill catalog with a bounded
            // rating input per row, seeded from the saved allocation.
            var ratings = window.GetVisualDescendants().OfType<NumericUpDown>().Where(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c)?
                    .StartsWith("sr6-skill-", StringComparison.Ordinal) == true).ToArray();
            Assert.HasCount(4, ratings, "every published skill option renders a bounded rating input");
            var athletics = ratings.First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating");
            Assert.AreEqual(2m, athletics.Value, "the saved allocation seeds the rating input");
            var astral = ratings.First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Astral-rating");
            Assert.AreEqual(0m, astral.Value, "no saved rating stays zero");
            // Editing a rating lands in the in-window draft and survives a re-render.
            var astralPicker = window.GetVisualDescendants().OfType<ComboBox>().Single(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Astral-rating-picker");
            astralPicker.SelectedIndex = 3;
            Assert.AreEqual(3m, astral.Value);
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
            var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
            var draft = (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            Assert.AreEqual(3, draft.Skills!.Allocations.Single(r => r.SkillId == "Astral").Rating,
                "the rating edit lands in the draft");
            Assert.AreEqual(2, draft.Skills!.Allocations.Single(r => r.SkillId == "Athletics").Rating,
                "other rows persist untouched");
            Click(window, "BackButton");
            Click(window, "NextButton");
            var astralAfter = window.GetVisualDescendants().OfType<NumericUpDown>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Astral-rating");
            Assert.AreEqual(3m, astralAfter.Value, "the edited rating survives the re-render");
            // Bounce regression: raising Astral then lowering it back to its
            // original zero must clear the draft row - the echo guard reads the
            // live draft, so the lowered store cannot be swallowed as an echo.
            astralAfter.Value = 0;
            // Re-read the window state: the bounce store replaces _state with a
            // new record, so the earlier foundationObj alias would read stale.
            var stateAfterBounce = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
            var foundationAfterBounce = stateAfterBounce.GetType().GetProperty("Foundation")!.GetValue(stateAfterBounce)!;
            var selStateAfter = foundationAfterBounce.GetType().GetProperty("Selection")!.GetValue(foundationAfterBounce)!;
            var draftAfterBounce = (Sr6CreationFoundationSelection)selStateAfter.GetType()
                .GetProperty("Selection")!.GetValue(selStateAfter)!;
            Assert.IsFalse(draftAfterBounce.Skills!.Allocations.Any(r => r.SkillId == "Astral"),
                "the bounce edit clears the raised draft row instead of leaking a stale rating");
        });

    [TestMethod]
    public void Skill_rating_edit_voids_the_held_acknowledgement()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, [])]),
            };
            presenter.SavedState = foundation with
            {
                SkillOptions = Sr6CreationSkillIds.Ordered.Take(4).Select(id =>
                    new Sr6CreationSkillOption(id, 6, true, null)).ToArray(),
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            var confirmCheck = window.GetVisualDescendants().OfType<CheckBox>().Single();
            confirmCheck.IsChecked = true;
            Assert.IsTrue(window.FindControl<Button>("FinishButton")!.IsEnabled);
            // A rating change rewrites the draft and must void the held ack.
            var athletics = window.GetVisualDescendants().OfType<NumericUpDown>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating");
            var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating-picker");
            picker.SelectedIndex = 4;
            Assert.AreEqual(4m, athletics.Value);
            Assert.IsFalse(window.FindControl<Button>("FinishButton")!.IsEnabled,
                "a skill edit voids the earlier acknowledgement (finish needs a fresh ack)");
        });

    [TestMethod]
    public void Skill_editor_blocks_add_and_raise_for_unavailable_skills()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, [])]),
            };
            // Catalog shape: two available options plus one unavailable option
            // carrying the Core reason. The draft already holds a legacy row for
            // the unavailable skill (an allocation that predates the gate), so
            // the row must stay clearable to zero but never raisable, and the
            // unavailable skill with NO row must never gain one.
            presenter.SavedState = foundation with
            {
                SkillOptions = new Sr6CreationSkillOption[]
                {
                    new("Athletics", 6, true, null),
                    new("Astral", 6, true, null),
                    new("Conjuring", 6, false, "aspect-not-supported"),
                },
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            // Cancellation baseline: whatever the navigation steps dispatched is
            // already counted; the skill edits below must add ZERO dispatches.
            int preparesBeforeEdits = presenter.Prepares;

            Sr6CreationFoundationSelection ReadDraft()
            {
                var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
                var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
                var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
                return (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            }

            var conjuring = window.GetVisualDescendants().OfType<NumericUpDown>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Conjuring-rating");
            Assert.IsFalse(conjuring.IsEnabled, "an unavailable skill with no draft row cannot be added");
            Assert.AreEqual(0m, conjuring.Maximum, "an unavailable skill with no draft row has a zero ceiling: the spinner range is [0,0]");
            var reasonVisible = window.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == "aspect-not-supported");
            Assert.IsTrue(reasonVisible, "the Core availability reason stays visible on the row");

            // Programmatically forcing a value through the input (the route a
            // stray spinner event or binding glitch would take) must not add or
            // raise the unavailable skill: the handler refuses positive values
            // and snaps the input back to the draft rating.
            conjuring.Value = 4;
            Assert.AreEqual(0m, conjuring.Value, "the refused add snaps the input back to the draft rating");
            Assert.IsFalse(ReadDraft().Skills!.Allocations.Any(r => r.SkillId == "Conjuring"),
                "the unavailable skill never gains a draft row through the editor");

            // The legacy row for the unavailable skill: the input is enabled only
            // to clear it, its ceiling is the existing rating, and the raise is
            // refused while the clear lands in the real draft.
            var athletics = window.GetVisualDescendants().OfType<NumericUpDown>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating");
            Assert.AreEqual(2m, athletics.Value);
            Assert.IsTrue(athletics.IsEnabled, "the available skill row stays editable");
            // Sanity: the available skill still edits normally (positive store).
            athletics.Value = 3;
            Assert.AreEqual(3, ReadDraft().Skills!.Allocations.Single(r => r.SkillId == "Athletics").Rating,
                "the available skill still accepts a raise through the editor");

            // A legacy row on an unavailable skill cannot be raised: the ceiling
            // clamps the input, and a forced store is refused with a snap-back.
            // The draft keeps exactly the legacy rating until the user clears it.
            // (Conjuring has no legacy row here; the raise-refusal above plus the
            // disabled add already pin both unavailable directions.)

            // Cancellation semantics: an unconfirmed edit never reaches the saved
            // workspace. The draft edits above dispatch nothing to the presenter
            // (the wizard persists only through the explicit confirm seam), so the
            // prepared state is exactly what navigation produced - unchanged.
            Assert.AreEqual(preparesBeforeEdits, presenter.Prepares,
                "skill draft edits dispatch nothing: unconfirmed edits never reach the presenter/workspace");
        });

    [TestMethod]
    public void Skill_editor_clears_legacy_unavailable_row_but_never_raises_it()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, []), new("Conjuring", 3, [])]),
            };
            // Legacy shape: the unavailable skill already sits at rating 3 in the
            // saved draft. The editor must cap its input at 3 (no raise), keep it
            // enabled (clear path), and refuse any positive store above 3.
            presenter.SavedState = foundation with
            {
                SkillOptions = new Sr6CreationSkillOption[]
                {
                    new("Athletics", 6, true, null),
                    new("Conjuring", 6, false, "aspect-not-supported"),
                },
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

            Sr6CreationFoundationSelection ReadDraft()
            {
                var stateObj = typeof(Sr6CreationWizardWindow).GetField("_state", Priv)!.GetValue(window)!;
                var foundationObj = stateObj.GetType().GetProperty("Foundation")!.GetValue(stateObj)!;
                var selStateObj = foundationObj.GetType().GetProperty("Selection")!.GetValue(foundationObj)!;
                return (Sr6CreationFoundationSelection)selStateObj.GetType().GetProperty("Selection")!.GetValue(selStateObj)!;
            }

            var conjuring = window.GetVisualDescendants().OfType<NumericUpDown>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Conjuring-rating");
            Assert.AreEqual(3m, conjuring.Value, "the legacy rating seeds the input");
            Assert.IsTrue(conjuring.IsEnabled, "the legacy row stays clearable");
            Assert.AreEqual(3m, conjuring.Maximum, "the ceiling is the legacy rating: no raise");

            // A positive store beyond the legacy rating is refused and snapped back.
            conjuring.Value = 5;
            Assert.AreEqual(3m, conjuring.Value, "the refused raise snaps the input back to the legacy rating");
            Assert.AreEqual(3, ReadDraft().Skills!.Allocations.Single(r => r.SkillId == "Conjuring").Rating,
                "the unavailable skill keeps exactly the legacy rating");

            var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Conjuring-rating-picker");
            picker.SelectedIndex = 1;
            Assert.AreEqual(3m, conjuring.Value, "positive edits to an unavailable skill are rejected");
            Assert.AreEqual(3, picker.SelectedIndex, "the picker must read back the accepted numeric value");
            Assert.AreEqual(3, ReadDraft().Skills!.Allocations.Single(r => r.SkillId == "Conjuring").Rating);

            // Clearing to zero is the permitted direction and lands in the draft.
            picker.SelectedIndex = 0;
            Assert.AreEqual(0m, conjuring.Value);
            Assert.IsFalse(ReadDraft().Skills!.Allocations.Any(r => r.SkillId == "Conjuring"),
                "clearing the legacy row drops it from the draft (the permitted direction)");
        });

    [TestMethod]
    public void Skill_editor_absent_without_published_catalog()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, [])]),
            };
            presenter.SavedState = foundation with
            {
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // Without a published catalog the confirm step stays as before: no
            // skill rows, no crash, and the confirm checkbox remains the single one.
            Assert.IsEmpty(window.GetVisualDescendants().OfType<NumericUpDown>().Where(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c)?
                    .StartsWith("sr6-skill-", StringComparison.Ordinal) == true).ToArray(),
                "no catalog -> no skill rating inputs");
            Assert.HasCount(1, window.GetVisualDescendants().OfType<CheckBox>().ToArray());
        });

    [TestMethod]
    [DataRow("magician", true)]
    [DataRow("adept", false)]
    [DataRow("technomancer", false)]
    public void Fresh_draft_offers_only_relevant_tradition_guidance(string talent, bool offersTradition)
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            // Saved zero-spend selection: seeds CurrentTalentId at
            // construction (the talent ListBox is driven by foundation.Talents)
            // while the domain/tradition/skill catalogs stay unpublished, so the
            // confirm step is exactly the guided-unlock surface under test.
            var selection = new Sr6CreationFoundationSelection("Human", talent, []);
            presenter.SavedState = foundation with
            {
                Talents = [new(talent, ["A", "B", "C", "D", "E"])],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            const string BannerId = "sr6-confirm-unlock-banner";
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == BannerId),
                "the unlock banner belongs to the confirm step only");
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = talent;
            Click(window, "NextButton");
            Click(window, "NextButton");
            var banner = window.GetVisualDescendants().OfType<TextBlock>().Single(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == BannerId);
            StringAssert.Contains(banner.Text!, "options available for your talent");
            var traditionNote = window.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-tradition-unlock-note");
            Assert.AreEqual(offersTradition, traditionNote is not null);
            if (offersTradition) StringAssert.Contains(traditionNote!.Text!, "choose a tradition");
            var skillNote = window.GetVisualDescendants().OfType<TextBlock>().Single(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-skill-unlock-note");
            StringAssert.Contains(skillNote.Text!, "Saved skill allocations: 0");
            Assert.HasCount(1, window.GetVisualDescendants().OfType<CheckBox>().ToArray(),
                "the guided unlock renders guidance, not phantom rows");
        });

    [TestMethod]
    public void T1107_confirm_step_guides_mundane_fresh_draft_to_the_skill_catalog_unlock()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            var banner = window.GetVisualDescendants().OfType<TextBlock>().Single(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-confirm-unlock-banner");
            StringAssert.Contains(banner.Text!, "open the skill editor");
            StringAssert.Contains(banner.Text!, "Confirm your current choices");
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-tradition-unlock-note"),
                "a mundane talent has no tradition domain to unlock");
            var skillNote = window.GetVisualDescendants().OfType<TextBlock>().Single(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-skill-unlock-note");
            StringAssert.Contains(skillNote.Text!, "Saved skill allocations: 0");
            Assert.HasCount(1, window.GetVisualDescendants().OfType<CheckBox>().ToArray());
        });

    [TestMethod]
    public void T1107_confirm_step_hides_the_unlock_banner_when_any_catalog_is_published()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, [])]),
            };
            presenter.SavedState = foundation with
            {
                SkillOptions = [new("Athletics", 6, true, null)],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-confirm-unlock-banner"),
                "a published skill catalog means the unlock already happened");
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-skill-unlock-note"));
            Assert.IsTrue(window.GetVisualDescendants().OfType<NumericUpDown>().Any(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating"),
                "the published catalog renders real skill rows");
        });

    [TestMethod]
    public void T1107_skill_unlock_note_counts_saved_allocations_waiting_for_the_catalog()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, []), new("Astral Combat", 1, [])]),
            };
            presenter.SavedState = foundation with
            {
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            var banner = window.GetVisualDescendants().OfType<TextBlock>().Single(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-confirm-unlock-banner");
            StringAssert.Contains(banner.Text!, "open the skill editor");
            var skillNote = window.GetVisualDescendants().OfType<TextBlock>().Single(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-skill-unlock-note");
            StringAssert.Contains(skillNote.Text!, "Saved skill allocations: 2");
            StringAssert.Contains(skillNote.Text!, "open the skill editor");
            Assert.IsEmpty(window.GetVisualDescendants().OfType<NumericUpDown>().Where(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c)?
                    .StartsWith("sr6-skill-", StringComparison.Ordinal) == true).ToArray(),
                "no catalog -> no skill rating inputs even with legacy saved rows");
        });

    [TestMethod]
    public void T1107_full_catalog_publication_renders_no_unlock_guidance()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 2, [])]),
            };
            presenter.SavedState = foundation with
            {
                SkillOptions = [new("Athletics", 6, true, null)],
                TraditionOptions = [new("shinto", "Shinto", "anchor-t")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-confirm-unlock-banner"),
                "fully published catalogs need no unlock guidance");
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-skill-unlock-note"));
            Assert.IsFalse(window.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "sr6-tradition-unlock-note"));
            Assert.IsTrue(window.GetVisualDescendants().OfType<CheckBox>().Any(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-confirm-checkbox"),
                "the confirm acknowledgement stays reachable");
        });

    [TestMethod]
    public void Gen7_attribute_sliders_are_default_and_picker_toggle_retains_the_draft()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            // Slider tracks are the default for SR6 attributes (controller restored
            // slider access); the NumericUpDown stays the draft holder.
            var slider = window.GetVisualDescendants().OfType<Slider>().Single(s =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "sr6-attribute-Body-points-slider");
            slider.Value = 2;
            var points = window.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            Assert.AreEqual(2m, points[0].Value, "slider edits the same draft input");
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(ts =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(ts) == "sr6-attribute-input-style-slider");
            toggle.IsChecked = false;
            var pickers = window.GetVisualDescendants().OfType<ComboBox>().ToDictionary(
                box => global::Avalonia.Automation.AutomationProperties.GetAutomationId(box)!);
            Assert.AreEqual(2, pickers["sr6-attribute-Body-points-picker"].SelectedIndex,
                "the Chummer5a picker adopts the draft value after the style switch");
            Assert.AreEqual(2m, window.GetVisualDescendants().OfType<NumericUpDown>().First().Value);
            toggle.IsChecked = true;
            var sliderAgain = window.GetVisualDescendants().OfType<Slider>().Single(s =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "sr6-attribute-Body-points-slider");
            Assert.AreEqual(2, sliderAgain.Value, "switching back retains the draft value");
        });

    [TestMethod]
    public void Gen7_skill_rows_offer_picker_default_and_slider_toggle()
        => CharacterCreationAiFinishGateAvaloniaTests.WithHeadlessUi(() =>
        {
            var presenter = new RecordingSr6WizardPresenter();
            var foundation = presenter.Load(CharacterOverviewState.Empty).State!.Foundation;
            var selection = new Sr6CreationFoundationSelection("Human", "mundane", [])
            {
                Skills = new Sr6CreationSkillSelection([new("Athletics", 0, [])]),
            };
            presenter.SavedState = foundation with
            {
                SkillOptions = [new("Athletics", 6, true, null)],
                TraditionOptions = [new("shinto", "Shinto", "anchor-t")],
                Selection = new(foundation.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], "saved-preview"),
            };
            using var scope = new WizardScope(presenter);
            var window = scope.Window;
            var ranks = window.GetVisualDescendants().OfType<ComboBox>().ToArray();
            string[] choices = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < ranks.Length; i++) ranks[i].SelectedItem = choices[i];
            Click(window, "NextButton");
            var lists = window.GetVisualDescendants().OfType<ListBox>().ToArray();
            lists[0].SelectedItem = "Human";
            lists[1].SelectedItem = "mundane";
            Click(window, "NextButton");
            Click(window, "NextButton");
            // The confirm step hosts the skill editor; pickers are the default.
            Assert.IsTrue(window.GetVisualDescendants().OfType<ComboBox>().Any(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating-picker"),
                "Chummer5a pickers stay the default for SR6 skill ratings");
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(ts =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(ts) == "sr6-skill-input-style-slider");
            toggle.IsChecked = true;
            var slider = window.GetVisualDescendants().OfType<Slider>().Single(s =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "sr6-skill-Athletics-rating-slider");
            slider.Value = 3;
            var input = window.GetVisualDescendants().OfType<NumericUpDown>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating");
            Assert.AreEqual(3m, input.Value, "slider edits the same rating draft");
            toggle.IsChecked = false;
            var picker = window.GetVisualDescendants().OfType<ComboBox>().First(c =>
                global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "sr6-skill-Athletics-rating-picker");
            Assert.AreEqual(3, picker.SelectedIndex, "picker adopts the draft after switching back");
        });

    private static void Click(Sr6CreationWizardWindow window, string name)
        => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class WizardScope : IDisposable
    {
        public Sr6CreationWizardWindow Window { get; }
        public WizardScope(RecordingSr6WizardPresenter presenter, Func<bool>? current = null)
        {
            Window = new(presenter, CharacterOverviewState.Empty, current);
            Window.Show();
        }
        public void Dispose() => Window.Close();
    }
}

public sealed class RecordingSr6WizardPresenter : ISr6CreationFoundationInteractionPresenter
{
    public int Prepares, Confirms;
    public bool PointBuy, ThrowOnConfirm, ThrowOnLoad, ThrowOnPrepare, RefreshFailsAfterCommit;
    public int TransientWorkspaceUnavailableLoads;
    public Sr6CreationFoundationSelection? LastSelection;
    public Sr6CreationFoundationState? SavedState;
    private Sr6CreationFoundationState State(CharacterOverviewState overview) => SavedState ?? new(
        new(overview.WorkspaceId ?? new CharacterWorkspaceId("sr6-test"), 1, 1, Digest, Digest, Digest),
        PointBuy ? Sr6CharacterCreationBuildMethods.PointBuy : Sr6CharacterCreationBuildMethods.Priority,
        [new("Human", ["A", "B", "C", "D", "E"])], [new("mundane", ["E"])], null)
    {
        AttributeOptions = [new("Body", 1, 6, true, true)],
        PointBuyLimits = new(100, 1, 1, 1, 20, 20, 20, 20, 1, 1, 1, 1, 1000, 10, 50)
    };
    private const string Digest = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public Sr6CreationFoundationInteractionLoadResult Load(CharacterOverviewState overview)
    {
        if (ThrowOnLoad) throw new IOException("test store read failed");
        if (TransientWorkspaceUnavailableLoads > 0)
        {
            TransientWorkspaceUnavailableLoads--;
            // Mirror the Core blocker string exactly: the wizard's transient
            // retry window keys on this ordinal substring.
            return new(
                CharacterCreationFoundationOutcomes.Blocked,
                null,
                ["sr6-creation-foundation-workspace-unavailable"]);
        }
        return new(CharacterCreationFoundationOutcomes.Success, new(State(overview), []), []);
    }
    public Sr6CreationFoundationInteractionPrepareResult Prepare(CharacterOverviewState overview, Sr6CreationFoundationSelection selection)
    {
        Prepares++;
        if (ThrowOnPrepare) throw new IOException("test store read failed");
        LastSelection = selection;
        var state = State(overview);
        var preview = new Sr6CreationFoundationPreview(state.Binding, selection, new(24, 32, 50000, 6, "E"), 0, 0, [], Digest);
        return new(CharacterCreationFoundationOutcomes.Success, new(state, []), new(state, preview, Digest), []);
    }
    public Sr6CreationFoundationInteractionConfirmResult Confirm(CharacterOverviewState overview, Sr6CreationFoundationInteractionConfirmation confirmation)
    {
        Confirms++;
        if (ThrowOnConfirm) throw new IOException("test uncertain outcome");
        if (RefreshFailsAfterCommit)
        {
            Sr6CreationFoundationConfirmRequest command = new(
                confirmation.PreparedPreview.Foundation.Binding,
                confirmation.PreparedPreview.Preview.Selection,
                confirmation.PreviewDigest,
                confirmation.OperationId,
                ExplicitlyConfirmed: true);
            Sr6CreationFoundationDecision seed = new(
                Sr6CreationFoundationDecision.SchemaV1,
                command,
                confirmation.PreparedPreview.Preview,
                CommittedContentRevision: confirmation.PreparedPreview.Foundation.Binding.ContentRevision + 1,
                Digest);
            Sr6CreationFoundationDecision decision = seed with
            {
                DecisionDigest = Sr6CreationFoundationIntegrity.DecisionDigest(seed),
            };
            return new(
                CharacterCreationFoundationOutcomes.Conflict,
                confirmation.PreparedPreview,
                new Sr6CreationFoundationCommit(decision, Replayed: false),
                null,
                [Sr6CreationFoundationInteractionBlockers.RefreshAuthorityRequired]);
        }
        return new(CharacterCreationFoundationOutcomes.Blocked, confirmation.PreparedPreview, null, null, ["test-blocked"]);
    }
    public Sr6CreationFinalizationInteractionReviewResult ReviewFinalization(CharacterOverviewState overview, Sr6CreationFoundationBinding binding)
        => new(CharacterCreationFoundationOutcomes.Blocked, null, ["test-blocked"]);
    public Sr6CreationFinalizationInteractionConfirmResult ConfirmFinalization(CharacterOverviewState overview, Sr6CreationFinalizationReview review, bool acceptUnspentLoss)
        => throw new AssertFailedException("No finalization expected");
}
