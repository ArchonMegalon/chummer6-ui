// WIN-012 gen27 (T1376): controller regression for typed-preset interpretation.
// Drives the real ALICE preview (CreateDialog + BuildPreviewDialog) across all 128
// checkbox masks x SR4/SR5/SR6 and asserts the interpretation set in BOTH proposal
// fields equals exactly the checked presets' canned tokens (split at ':').
// Interpretation contract: driven by typed preset IDs from checkbox selection through
// preview and handoff; never inferred from "+" or "illegal" inside a preset label --
// "Must have Intelligence 2+" must not fire the money grant, "Must be addicted to an
// illegal drug" must not fire the ware exception. Custom free text stays separate.
using System;
using System.Collections.Generic;
using System.Linq;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[DoNotParallelize]
[TestClass]
public sealed class DesktopAliceAssistantPresetInterpretationTests
{
    // Controller-supplied regression (comment 7671596936). The assertion harness is
    // verbatim; the dialog construction adapts to the real product API: CreateDialog's
    // 3rd parameter is activeSectionJson (not conversation mode), so origin_dossier is
    // selected through the conversation-mode FIELD exactly as the interview UI does,
    // and the checkbox field ids are the product ids "autoAliceGmConstraint" + suffix
    // (IllegalAddiction / MagicallyActive / IntelligenceFloor / WareException /
    // BonusNuyen / ExtraQuality / RequiredGear).
    [TestMethod]
    public void Alice_origin_preview_matches_only_the_checked_presets()
    {
        string[] ids = ["IllegalAddiction", "MagicallyActive", "IntelligenceFloor", "WareException",
                        "BonusNuyen", "ExtraQuality", "RequiredGear"];
        string[] expected = ["Drug addiction constraint", "Magical activity constraint", "Attribute floor",
                             "Ware or availability exception", "Money grant", "Quality grant", "Gear grant"];
        var errors = new List<string>();
        foreach (string edition in new[] { "sr4", "sr5", "sr6" })
        for (int mask = 0; mask < 128; mask++)
        {
            var dialog = DesktopAliceAssistant.CreateDialog(null, null, null, null, edition);
            var selected = ids.Select((id, i) => (Key: "autoAliceGmConstraint" + id, Index: i))
                              .ToDictionary(item => item.Key, item => item.Index);
            var fields = dialog.Fields.Select(f =>
                f.Id == "autoAliceConversationMode" ? f with { Value = "origin_dossier" } :
                selected.TryGetValue(f.Id, out int i) ?
                    f with { Value = (mask & (1 << i)) != 0 ? "true" : "false" } : f).ToArray();
            var preview = DesktopAliceAssistant.BuildPreviewDialog(dialog with { Fields = fields }, CharacterOverviewState.Empty);
            var wanted = expected.Where((_, i) => (mask & (1 << i)) != 0).ToHashSet(StringComparer.Ordinal);
            const string prefix = "GM Interpretation | ";
            foreach (var id in new[] { "autoAliceProposalChanges", "autoAliceProposalWarnings" })
            {
                var actual = preview.Fields.Single(f => f.Id == id).Value.Split('\n')
                    .Where(line => line.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(line => line[prefix.Length..].Split(':')[0].Trim()).ToArray();
                if (!wanted.SetEquals(actual) || actual.Length != wanted.Count)
                    errors.Add($"{edition} {mask} {id}");
            }
        }
        Assert.AreEqual(0, errors.Count, string.Join(", ", errors.Take(10)));
    }
}
