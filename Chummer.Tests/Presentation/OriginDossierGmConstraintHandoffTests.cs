using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Chummer.Avalonia;
using Chummer.Presentation.OriginBooks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

// WIN-012 gen27 (T1371): executable legs for the Alice Origin Dossier GM-constraint
// correction. The window and the origin-book models expose their internals to
// Chummer.Tests via InternalsVisibleTo, so these tests drive the real product surface:
// the 7-entry preset map, the label->id resolver, the edition->book-kind resolver, the
// OriginBookSourcePacket record, and the myfirstbook-origin-story.packet.json writer
// the window uses for draft-review and approved-story handoffs.
namespace Chummer.Tests.Presentation;

[DoNotParallelize]
[TestClass]
public sealed class OriginDossierGmConstraintHandoffTests
{
    private static readonly string[] Editions =
    [
        "Narrative Origin",
        "Runner Memoir",
        "Intelligence Casefile",
        "Origin Dossier"
    ];

    private static readonly Dictionary<string, string> EditionBookKinds = new()
    {
        ["Narrative Origin"] = "narrative_origin",
        ["Runner Memoir"] = "runner_memoir",
        ["Intelligence Casefile"] = "intelligence_casefile",
        ["Origin Dossier"] = "origin_dossier"
    };

    // Operator-authored custom GM requirement text: the two anchored requirements
    // (Intelligence 2+ at table start; sustained illegal-drug Addiction) composed into
    // one paragraph. The product must carry it verbatim - no humanizer rewriting.
    private const string VerbatimGmRequirements =
        "Must have Logic or Intuition 2+ (Intelligence 2 or higher at table start) "
        + "and be addicted to an illegal drug (Addiction rating 1+ sustained for the full run).";

    private static OriginBookSourcePacket BuildPacket(string bookKind, string[] labels, string[] ids, string? verbatim)
        => new(
            BookKind: bookKind,
            ProviderStrategy: "guided_dossier_draft",
            Alias: "Alice",
            Metatype: "Human",
            BuildMethod: "Karma",
            RulesetId: "SR5",
            ArchetypeHint: "Combat",
            Prompt: "Origin dossier for Alice",
            GmAllowanceNotes: null,
            BookSurface: null,
            PrimaryVoiceStyle: null,
            AlternateVoiceStyle: null,
            PortraitStyle: null,
            VideoStyle: null,
            GmConstraintLabels: labels,
            WorkspaceName: "Alice desk",
            LeadBuildPathTitle: null,
            LeadHandoffTitle: null,
            CausalityHints: [],
            StandoutSignals: [],
            ContradictionFlags: [],
            GmConstraintIds: ids,
            GmRequirementsVerbatim: verbatim);

    [TestMethod]
    [TestCategory("OriginDossier")]
    public void Approved_canon_and_project_persist_typed_ids_and_verbatim_text()
    {
        string[] ids = ["magically_active", "required_gear"];
        const string text = "Köln — 保護者 + 2! Keep ‘Leïla’.";
        var packet = BuildPacket("origin_dossier", ["Magic", "Gear"], ids, text);
        string directory = Directory.CreateTempSubdirectory("origin-review-").FullName;
        try
        {
            var artifacts = new OriginBookArtifactSet(
                directory, Path.Combine(directory, "origin-canon.json"), "canon.md",
                Path.Combine(directory, "origin-book-project.json"), "draft.json", "draft.html",
                DossierPdfPath: null, MarkupGoPacketPath: null,
                PortraitSetJsonPath: null, PortraitContactSheetPath: null,
                PortraitCandidatePaths: [], SelectedPortraitPath: null,
                SceneBriefMarkdownPath: null, SceneSetJsonPath: null,
                SceneCandidatePaths: [], SelectedScenePath: null,
                InkfluencePacketPath: null, InkfluenceScriptPath: null,
                UnmixrPacketPath: null, UnmixrScriptPath: null,
                MediaFactoryNarrationRequestPath: null, MediaFactoryNarrationRunbookPath: null,
                MediaFactoryNarrationReceiptPath: null, VidBoardPacketPath: null,
                VideoStoryboardPath: null, VideoPosterPath: null,
                MediaFactoryVideoReceiptPath: null, RenderedVideoPath: null);
            var project = new OriginBookProject(
                "test", "origin_dossier", "approved", packet, new("Summary", "Prose", []),
                new("ok", [], [], [], [], []), new("approved", "reviewed", DateTimeOffset.UtcNow, "author"),
                new(false, "idle", "local", "story", "review", true), new("done", "done", null, null, []),
                OriginBookGoldPublication.Pending(), artifacts, "Separate display note");

            typeof(DesktopAliceWindow).GetMethod("PersistOriginBookProjectFiles",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [project]);

            foreach (var (path, property) in new[] { (project.CanonJsonPath, "packet"), (project.ProjectArchiveJsonPath, "Packet") })
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                var saved = doc.RootElement.GetProperty(property);
                CollectionAssert.AreEqual(ids, saved.GetProperty("GmConstraintIds").EnumerateArray()
                    .Select(item => item.GetString()!).ToArray());
                Assert.AreEqual(text, saved.GetProperty("GmRequirementsVerbatim").GetString());
                Assert.IsFalse(saved.TryGetProperty("Prompt", out _));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [TestCategory("Win012Gen27")]
    [TestCategory("OriginDossier")]
    public void All_128_gm_constraint_preset_combinations_carry_ids_and_verbatim_gm_text_per_edition()
    {
        (string Label, string Id)[] presetMap = DesktopAliceWindow.OriginGmConstraintPresetMap;
        Assert.AreEqual(7, presetMap.Length, "the preset family must be the 7 ALICE presets");
        Assert.AreEqual(7, presetMap.Select(static pair => pair.Id).Distinct().Count(), "preset ids must be distinct");
        Assert.IsTrue(presetMap.All(static pair => !string.IsNullOrWhiteSpace(pair.Id)), "preset ids must be non-empty");

        foreach (string edition in Editions)
        {
            Assert.AreEqual(EditionBookKinds[edition], DesktopAliceWindow.ResolveOriginBookKind(edition),
                "edition must resolve to its canonical book kind");
        }

        int checkedPackets = 0;
        foreach (string edition in Editions)
        {
            string bookKind = DesktopAliceWindow.ResolveOriginBookKind(edition);
            for (int mask = 0; mask < 128; mask++)
            {
                List<string> labels = [];
                List<string> ids = [];
                for (int bit = 0; bit < 7; bit++)
                {
                    if ((mask & (1 << bit)) != 0)
                    {
                        labels.Add(presetMap[bit].Label);
                        ids.Add(presetMap[bit].Id);
                    }
                }

                OriginBookSourcePacket packet = BuildPacket(
                    bookKind, [.. labels], [.. ids], labels.Count == 0 ? null : VerbatimGmRequirements);

                CollectionAssert.AreEqual(ids, packet.GmConstraintIds.ToArray(),
                    "preset ids must survive the packet build exactly for edition " + edition + " mask " + mask);
                CollectionAssert.AreEqual(labels, packet.GmConstraintLabels.ToArray(),
                    "preset labels must survive the player-facing copy passage byte-exact for edition " + edition + " mask " + mask);

                if (labels.Count == 0)
                {
                    Assert.IsNull(packet.GmRequirementsVerbatim,
                        "empty selection must clear the verbatim text (edition " + edition + ")");
                }
                else
                {
                    Assert.AreEqual(VerbatimGmRequirements, packet.GmRequirementsVerbatim,
                        "verbatim GM text must not be rewritten for edition " + edition + " mask " + mask);
                }
                checkedPackets++;
            }
        }

        Assert.AreEqual(512, checkedPackets, "128 combinations x 4 editions must all be exercised");
    }

    [TestMethod]
    [TestCategory("Win012Gen27")]
    [TestCategory("OriginDossier")]
    public void Reviewed_constraints_reopen_identical_from_the_myfirstbook_packet_json()
    {
        // Both arrays are already in ordinal order - the same order the window writes
        // after its OrderBy(StringComparer.Ordinal) pass.
        string[] labels =
        [
            "Must be addicted to an illegal drug",
            "Must have Logic or Intuition 2+"
        ];
        string[] ids =
        [
            "illegal_addiction",
            "intelligence_2_plus"
        ];

        OriginBookCanonDraft draft = new(
            Summary: "Reviewed origin summary for Alice.",
            Prose: "Reviewed origin prose: Alice takes the run for the dossier record.",
            GmHooks: ["The contact leans on the debt before the first meet."]);

        string bookKind = DesktopAliceWindow.ResolveOriginBookKind("Origin Dossier");
        OriginBookSourcePacket packet = BuildPacket(bookKind, labels, ids, VerbatimGmRequirements);

        string draftDirectory = Path.Combine(
            Path.GetTempPath(), "chummer-gen27-t1371", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(draftDirectory);
        string markdownPath = Path.Combine(draftDirectory, "origin-story-draft.md");
        File.WriteAllText(markdownPath, "# Alice Origin Story\n\nReviewed draft body for the dossier record.\n");

        string json = DesktopAliceWindow.BuildMyFirstBookOriginStoryPacket(
            packet, draft, markdownPath, "approved_story", DateTimeOffset.UtcNow);

        // The window writes this same JSON to myfirstbook-origin-story.packet.json for
        // both the draft-review and approved-story handoffs; persist it exactly like the
        // product does, then reopen it from disk with a fresh read.
        string packetPath = Path.Combine(draftDirectory, "myfirstbook-origin-story.packet.json");
        File.WriteAllText(packetPath, json);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(packetPath));
        JsonElement root = document.RootElement;
        Assert.AreEqual(
            "chummer.origin_dossier.myfirstbook_presentation_handoff.v1",
            root.GetProperty("contractName").GetString());
        Assert.AreEqual("approved_story", root.GetProperty("status").GetString());
        Assert.AreEqual(false, root.GetProperty("publicationAllowed").GetBoolean());
        Assert.AreEqual(true, root.GetProperty("playerFacing").GetBoolean());

        JsonElement creativeDirection = root.GetProperty("creativeDirection");
        string[] reopenedLabels = creativeDirection.GetProperty("gmConstraints").EnumerateArray()
            .Select(static item => item.GetString()!).ToArray();
        string[] reopenedIds = creativeDirection.GetProperty("gmConstraintIds").EnumerateArray()
            .Select(static item => item.GetString()!).ToArray();
        string? reopenedVerbatim = creativeDirection.GetProperty("gmRequirementsVerbatim").GetString();

        CollectionAssert.AreEqual(labels, reopenedLabels, "reopened constraint labels must be identical");
        CollectionAssert.AreEqual(ids, reopenedIds, "reopened preset identifiers must be identical");
        Assert.AreEqual(VerbatimGmRequirements, reopenedVerbatim,
            "reopened custom GM requirements text must be byte-identical");
    }

    [TestMethod]
    [TestCategory("Win012Gen27")]
    [TestCategory("OriginDossier")]
    public void Canonical_handoff_resolves_the_two_anchored_requirement_ids_through_a_packet_build()
    {
        // The controller handoff records the native identifiers for the two anchored
        // requirements: Intelligence 2+ and illegal-drug Addiction.
        Assert.AreEqual(
            "illegal_addiction",
            DesktopAliceWindow.ResolveOriginGmConstraintId("Must be addicted to an illegal drug"));
        Assert.AreEqual(
            "intelligence_2_plus",
            DesktopAliceWindow.ResolveOriginGmConstraintId("Must have Logic or Intuition 2+"));

        // Every preset resolves to its own token, and unknown labels fail closed
        // (null) rather than inventing an id.
        (string Label, string Id)[] presetMap = DesktopAliceWindow.OriginGmConstraintPresetMap;
        foreach ((string label, string id) in presetMap)
        {
            Assert.AreEqual(id, DesktopAliceWindow.ResolveOriginGmConstraintId(label));
        }
        Assert.IsNull(DesktopAliceWindow.ResolveOriginGmConstraintId("Not a reviewed preset label"));

        // The two anchored ids ride through a real packet build unchanged.
        OriginBookSourcePacket packet = BuildPacket(
            DesktopAliceWindow.ResolveOriginBookKind("Origin Dossier"),
            ["Must be addicted to an illegal drug", "Must have Logic or Intuition 2+"],
            ["illegal_addiction", "intelligence_2_plus"],
            VerbatimGmRequirements);
        CollectionAssert.AreEqual(
            new[] { "illegal_addiction", "intelligence_2_plus" },
            packet.GmConstraintIds.ToArray());
        Assert.AreEqual(VerbatimGmRequirements, packet.GmRequirementsVerbatim);
    }
}
