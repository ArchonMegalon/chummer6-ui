using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Chummer.Presentation.Overview;

namespace Chummer.Tests.Presentation
{
    /// <summary>
    /// Gen37 item 2: dialog.ui.gear_add renders resolver-priced rows when a
    /// catalog feed is set on DesktopDialogFactory.GearCatalogFeed, and falls
    /// back to the legacy hardcoded catalog when the feed is null (zero
    /// regression). Drives the REAL factory entry CreateUiControlDialog and
    /// asserts the dialog projection the wizard user actually sees:
    /// uiGearCandidateList / uiGearName / uiGearSelectionDetails / uiGearSource.
    /// </summary>
    [TestClass]
    public sealed class GearPurchaseDialogFeedSeamTests
    {
        private static DesktopDialogFactory.DesktopDialogGearCatalogRow Row(
            string name, decimal cost) =>
            new(name, "Ammunition", "General", "SR5", "SR5", "6A", cost, true);

        private static DesktopDialogState OpenGearAdd() =>
            new DesktopDialogFactory().CreateUiControlDialog("gear_add", DesktopPreferenceState.Default);

        private static string Field(DesktopDialogState dialog, string id)
        {
            DesktopDialogField? f = dialog.Fields.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            Assert.IsNotNull(f, "dialog field missing: " + id);
            return f.Value;
        }

        [TestMethod]
        public void Legacy_catalog_shown_when_feed_is_null()
        {
            DesktopDialogFactory.GearCatalogFeed = null;
            DesktopDialogState dialog = OpenGearAdd();
            string candidates = Field(dialog, "uiGearCandidateList");
            Assert.IsTrue(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                "legacy hardcoded catalog must include Ares Predator V: " + candidates);
            Assert.AreEqual("Ares Predator V", Field(dialog, "uiGearName"));
            Assert.IsTrue(Field(dialog, "uiGearSelectionDetails").Contains("Cost | \u00a5", StringComparison.Ordinal),
                "details grid must render the cost quote");
        }

        [TestMethod]
        public void Feed_supplies_resolver_priced_rows_and_fully_replaces_legacy()
        {
            try
            {
                DesktopDialogFactory.GearCatalogFeed = () => new List<DesktopDialogFactory.DesktopDialogGearCatalogRow>
                {
                    Row("Ammunition (Heavy Pistol, 10)", 10m),
                };
                DesktopDialogState dialog = OpenGearAdd();
                string candidates = Field(dialog, "uiGearCandidateList");
                Assert.IsFalse(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                    "legacy catalog must NOT leak when the feed is set: " + candidates);
                Assert.IsTrue(candidates.Contains("Ammunition (Heavy Pistol, 10)", StringComparison.Ordinal),
                    "fed resolver-priced row must appear in the candidate list: " + candidates);
                Assert.AreEqual("Ammunition (Heavy Pistol, 10)", Field(dialog, "uiGearName"));
                // The displayed quote is the resolver price: 10 nuyen (no markup, no discount)
                Assert.IsTrue(Field(dialog, "uiGearSelectionDetails").Contains("Cost | \u00a510", StringComparison.Ordinal),
                    "displayed quote must equal the fed resolver price 10: "
                    + Field(dialog, "uiGearSelectionDetails"));
            }
            finally
            {
                DesktopDialogFactory.GearCatalogFeed = null;
            }
        }

        [TestMethod]
        public void Feed_failure_falls_back_to_legacy_catalog()
        {
            try
            {
                DesktopDialogFactory.GearCatalogFeed = () => throw new InvalidOperationException("simulated feed failure");
                DesktopDialogState dialog = OpenGearAdd();
                string candidates = Field(dialog, "uiGearCandidateList");
                Assert.IsTrue(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                    "feed failure must fall back to the legacy catalog: " + candidates);
            }
            finally
            {
                DesktopDialogFactory.GearCatalogFeed = null;
            }
        }
    }
}
