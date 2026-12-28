using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Chummer.Presentation.Overview;

namespace Chummer.Tests.Presentation
{
    /// <summary>
    /// Gen39 item 2: dialog.ui.gear_add renders resolver-priced rows when the
    /// hidden owner-bound uiGearCatalogPayload field is present. Gen39 tightens
    /// the fallback contract: a payload that is PRESENT but unreadable or empty
    /// resolves to an EMPTY picker (no sample prices), the career-path pending
    /// state (PrepareGearCatalogPending) never offers the legacy catalog, and
    /// the absent-payload posture (creation quick-add preview) is unchanged.
    /// Drives the REAL factory entries CreateUiControlDialog +
    /// RebuildDynamicDialog (the compliance-pinned rebuild the presenter
    /// dispatches) and asserts the dialog projection the wizard user sees:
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

        private static DesktopDialogField StatusField(string value) =>
            new(
                DesktopDialogFactory.GearCatalogStatusFieldId,
                "GearCatalogStatus",
                value,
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

        private static void AssertCloseOnly(DesktopDialogState dialog, string because)
        {
            Assert.AreEqual(1, dialog.Actions.Count,
                "the empty picker must expose ONLY the close action (" + because + "): "
                + string.Join(",", dialog.Actions.Select(a => a.Id)));
            Assert.AreEqual("cancel", dialog.Actions[0].Id);
            Assert.AreEqual("Close", dialog.Actions[0].Label);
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
            Assert.IsTrue(Field(dialog, "uiGearSelectionDetails").Contains("Cost | \u00a510", StringComparison.Ordinal),
                "displayed quote must equal the payload resolver price 10: "
                + Field(dialog, "uiGearSelectionDetails"));
        }

        [TestMethod]
        public void Unreadable_payload_resolves_to_empty_picker_never_sample_rows()
        {
            DesktopDialogState dialog = RebuiltGearAdd("{not-json-at-all");
            string candidates = Field(dialog, "uiGearCandidateList");
            Assert.AreEqual("(no catalog rows)", candidates,
                "an unreadable payload must resolve to the empty picker, never sample rows: " + candidates);
            Assert.IsFalse(candidates.Contains("Ares Predator V", StringComparison.Ordinal),
                "sample rows must not appear on a present-but-unreadable payload: " + candidates);
            Assert.IsTrue(Field(dialog, "uiGearFilterSummary").Contains("unavailable", StringComparison.Ordinal),
                "the empty picker must surface the unavailable note: " + Field(dialog, "uiGearFilterSummary"));
            AssertCloseOnly(dialog, "unreadable payload");
        }

        [TestMethod]
        public void Empty_payload_resolves_to_empty_picker_never_sample_rows()
        {
            DesktopDialogState dialog = RebuiltGearAdd(string.Empty);
            string candidates = Field(dialog, "uiGearCandidateList");
            Assert.AreEqual("(no catalog rows)", candidates,
                "an empty payload must resolve to the empty picker, never sample rows: " + candidates);
            AssertCloseOnly(dialog, "empty payload");
        }

        [TestMethod]
        public void PrepareGearCatalogPending_never_offers_legacy_rows_and_sets_loading_status()
        {
            DesktopDialogState opened = new DesktopDialogFactory().CreateUiControlDialog(
                "gear_add", DesktopPreferenceState.Default);
            // Sanity: the freshly opened career dialog starts with the legacy
            // sample projection before the pending conversion.
            Assert.IsTrue(Field(opened, "uiGearCandidateList").Contains("Ares Predator V", StringComparison.Ordinal),
                "precondition: fresh dialog renders the legacy catalog before preparation");
            DesktopDialogState pending = DesktopDialogFactory.PrepareGearCatalogPending(opened);
            string candidates = Field(pending, "uiGearCandidateList");
            Assert.AreEqual("(no catalog rows)", candidates,
                "the pending picker must never offer legacy sample rows: " + candidates);
            Assert.AreEqual(DesktopDialogFactory.GearCatalogStatusLoading, Field(pending, DesktopDialogFactory.GearCatalogStatusFieldId),
                "the pending picker must carry the loading status");
            Assert.IsTrue(Field(pending, "uiGearFilterSummary").Contains("loading", StringComparison.Ordinal),
                "the pending picker must surface the loading note: " + Field(pending, "uiGearFilterSummary"));
            AssertCloseOnly(pending, "pending picker");
            // Idempotent: preparing twice does not stack status fields.
            DesktopDialogState twice = DesktopDialogFactory.PrepareGearCatalogPending(pending);
            Assert.AreEqual(1, twice.Fields.Count(f => string.Equals(f.Id, DesktopDialogFactory.GearCatalogStatusFieldId, StringComparison.Ordinal)),
                "preparation must be idempotent (single status field)");
        }

        [TestMethod]
        public void Status_ready_rebuild_shows_rows_status_unavailable_renders_close_only()
        {
            DesktopDialogState opened = new DesktopDialogFactory().CreateUiControlDialog(
                "gear_add", DesktopPreferenceState.Default);
            // Ready: payload attached + status ready -> rows visible with add actions.
            DesktopDialogState ready = opened with
            {
                Fields = opened.Fields.Append(PayloadField(Payload("Ammunition (Heavy Pistol, 10)", 10m)))
                                      .Append(StatusField(DesktopDialogFactory.GearCatalogStatusReady))
                                      .ToArray(),
            };
            ready = DesktopDialogFactory.RebuildDynamicDialog(ready, DesktopPreferenceState.Default);
            Assert.IsTrue(Field(ready, "uiGearCandidateList").Contains("Ammunition (Heavy Pistol, 10)", StringComparison.Ordinal),
                "a ready picker must show resolver-priced rows: " + Field(ready, "uiGearCandidateList"));
            Assert.IsFalse(ready.Actions.Any(a => string.Equals(a.Id, "cancel", StringComparison.Ordinal) && string.Equals(a.Label, "Close", StringComparison.Ordinal) && ready.Actions.Count == 1),
                "a ready picker must not be close-only");
            // Unavailable: status flipped without rows -> close-only empty state.
            DesktopDialogState unavailable = opened with
            {
                Fields = opened.Fields.Append(StatusField(DesktopDialogFactory.GearCatalogStatusUnavailable)).ToArray(),
            };
            unavailable = DesktopDialogFactory.RebuildDynamicDialog(unavailable, DesktopPreferenceState.Default);
            AssertCloseOnly(unavailable, "unavailable status");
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
