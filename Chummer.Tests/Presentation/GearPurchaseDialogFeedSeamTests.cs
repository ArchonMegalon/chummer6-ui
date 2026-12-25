using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Chummer.Presentation.Overview;

namespace Chummer.Tests.Presentation
{
    /// <summary>
    /// Gen38 item 2: dialog.ui.gear_add renders resolver-priced rows when the
    /// hidden owner-bound uiGearCatalogPayload field is present in the dialog
    /// state, and falls back to the legacy hardcoded catalog when the payload
    /// is absent or unreadable (zero regression). No ambient statics: the
    /// payload rides inside the dialog state (leak-free transport), mirroring
    /// exactly how the presenter attaches Core-priced rows on open. Drives the
    /// REAL factory entries CreateUiControlDialog + RebuildDynamicDialog (the
    /// compliance-pinned rebuild the presenter dispatches) and asserts the
    /// dialog projection the wizard user actually sees:
    /// uiGearCandidateList / uiGearName / uiGearSelectionDetails.
    /// </summary>
    [TestClass]
    public sealed class GearPurchaseDialogFeedSeamTests
    {
        private static string Payload(
            string name, decimal cost, string branch = "General", string group = "General") =>
            DesktopDialogFactory.EncodeGearCatalogPayload(
                new List<DesktopDialogFactory.GearCatalogPayloadRow>
                {
                    new(name, group, branch, "SR5", "SR5", "6A", cost, true),
                });

        private static DesktopDialogField PayloadField(string? value) =>
            new(
                DesktopDialogFactory.GearCatalogPayloadFieldId,
                "GearCatalog",
                value ?? string.Empty,
                string.Empty,
                IsReadOnly: true,
                InputType: "hidden",
                LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);

        private static DesktopDialogState RebuiltGearAdd(string? payload)
        {
            DesktopDialogState opened = new DesktopDialogFactory().CreateUiControlDialog(
                "gear_add", DesktopPreferenceState.Default);
            if (payload is null)
            {
                // Absent-payload case: rebuild directly, exactly as the presenter
                // dispatches the pinned static rebuild on field updates.
                return DesktopDialogFactory.RebuildDynamicDialog(opened, DesktopPreferenceState.Default);
            }
            DesktopDialogState attached = opened with
            {
                Fields = opened.Fields.Append(PayloadField(payload)).ToArray(),
            };
            return DesktopDialogFactory.RebuildDynamicDialog(attached, DesktopPreferenceState.Default);
        }

        private static string Field(DesktopDialogState dialog, string id)
        {
            DesktopDialogField? f = dialog.Fields.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            Assert.IsNotNull(f, "dialog field missing: " + id);
            return f.Value;
        }

        [TestMethod]
        public void Legacy_catalog_shown_when_payload_is_absent()
        {
            DesktopDialogState dialog = RebuiltGearAdd(null);
            string candidates = Field(dialog, "uiGearCandidateList");
            Assert.IsTrue(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                "legacy hardcoded catalog must include Ares Predator V: " + candidates);
            Assert.AreEqual("Ares Predator V", Field(dialog, "uiGearName"));
            Assert.IsTrue(Field(dialog, "uiGearSelectionDetails").Contains("Cost | \u00a5", StringComparison.Ordinal),
                "details grid must render the cost quote");
        }

        [TestMethod]
        public void Payload_supplies_resolver_priced_rows_and_fully_replaces_legacy()
        {
            DesktopDialogState dialog = RebuiltGearAdd(Payload("Ammunition (Heavy Pistol, 10)", 10m));
            string candidates = Field(dialog, "uiGearCandidateList");
            Assert.IsFalse(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                "legacy catalog must NOT leak when the payload is attached: " + candidates);
            Assert.IsTrue(candidates.Contains("Ammunition (Heavy Pistol, 10)", StringComparison.Ordinal),
                "payload resolver-priced row must appear in the candidate list: " + candidates);
            Assert.AreEqual("Ammunition (Heavy Pistol, 10)", Field(dialog, "uiGearName"));
            // The displayed quote is the resolver price: 10 nuyen (no markup, no discount)
            Assert.IsTrue(Field(dialog, "uiGearSelectionDetails").Contains("Cost | \u00a510", StringComparison.Ordinal),
                "displayed quote must equal the payload resolver price 10: "
                + Field(dialog, "uiGearSelectionDetails"));
        }

        [TestMethod]
        public void Unreadable_payload_falls_back_to_legacy_catalog()
        {
            DesktopDialogState dialog = RebuiltGearAdd("{not-json-at-all");
            string candidates = Field(dialog, "uiGearCandidateList");
            Assert.IsTrue(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                "unreadable payload must fall back to the legacy catalog: " + candidates);
        }

        [TestMethod]
        public void Payload_field_survives_rebuild_replace_dialog_fields()
        {
            // The hidden payload field is unlisted in ReplaceDialogFields, so the
            // compliance-pinned static rebuild must PRESERVE it: two successive
            // rebuilds keep the priced rows (no leakage, no loss).
            DesktopDialogState once = RebuiltGearAdd(Payload("Ammunition (Heavy Pistol, 10)", 10m));
            DesktopDialogState twice = DesktopDialogFactory.RebuildDynamicDialog(once, DesktopPreferenceState.Default);
            Assert.IsTrue(Field(twice, "uiGearCandidateList").Contains("Ammunition (Heavy Pistol, 10)", StringComparison.Ordinal),
                "payload must survive the second rebuild (ReplaceDialogFields preserves unlisted fields): "
                + Field(twice, "uiGearCandidateList"));
        }
    }
}
