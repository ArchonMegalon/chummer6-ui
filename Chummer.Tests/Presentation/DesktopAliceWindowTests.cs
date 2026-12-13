using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class DesktopAliceWindowTests
{
    [TestMethod]
    public void DesktopAliceWindow_source_uses_build_handoffs_and_account_alice_routes()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string source = File.ReadAllText(Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"));

        StringAssert.Contains(source, "GetAccountCampaignSummaryAsync");
        StringAssert.Contains(source, "GetBuildPathSuggestionsAsync");
        StringAssert.Contains(source, "GetBuildPathPreviewAsync");
        StringAssert.Contains(source, "BuildLabHandoffs");
        StringAssert.Contains(source, "HasHandoffContext");
        StringAssert.Contains(source, "HasBuildPathContext");
        StringAssert.Contains(source, "AliceBuildPathCombo");
        StringAssert.Contains(source, "AliceProposalModeCombo");
        StringAssert.Contains(source, "OrderByDescending(item => item.UpdatedAtUtc)");
        StringAssert.Contains(source, "DesktopInstallLinkingRuntime.TryOpenRelativePortal(\"/account/alice\")");
        StringAssert.Contains(source, "DesktopInstallLinkingRuntime.TryOpenRelativePortal(\"/alice\")");
        StringAssert.Contains(source, "DesktopInstallLinkingRuntime.TryOpenRelativePortal($\"/account/alice/{Uri.EscapeDataString(lead.HandoffId)}\")");
        StringAssert.Contains(source, "CreateAssistantCard()");
        StringAssert.Contains(source, "AliceConversationModeCombo");
        StringAssert.Contains(source, "ShowOriginDraftAsync");
        StringAssert.Contains(source, "AliceModeGuideText");
        StringAssert.Contains(source, "AliceGmAllowanceGuideText");
        StringAssert.Contains(source, "AliceGmAllowanceTextBox");
        StringAssert.Contains(source, "global::Avalonia.Automation.AutomationProperties.SetName(promptBox, \"Ask Alice\")");
        StringAssert.Contains(source, "global::Avalonia.Automation.AutomationProperties.SetHelpText(promptBox");
        StringAssert.Contains(source, "ToolTip.SetTip(promptBox, null)");
        StringAssert.Contains(source, "global::Avalonia.Automation.AutomationProperties.SetName(gmAllowanceBox, \"GM notes for Alice\")");
        StringAssert.Contains(source, "global::Avalonia.Automation.AutomationProperties.SetHelpText(gmAllowanceBox");
        StringAssert.Contains(source, "ToolTip.SetTip(gmAllowanceBox, null)");
        StringAssert.Contains(source, "AliceConversationList");
        StringAssert.Contains(source, "AliceStarterPromptRow");
        StringAssert.Contains(source, "AliceQuestionTextBox");
        StringAssert.Contains(source, "AliceAskButton");
        StringAssert.Contains(source, "BuildConversationTurnView(");
        StringAssert.Contains(source, "BuildStarterPrompts(");
        StringAssert.Contains(source, "OriginDossierMode");
        StringAssert.Contains(source, "BuildNarrativePacket(");
        StringAssert.Contains(source, "BuildSeededAssistantMessage(");
        StringAssert.Contains(source, "OriginDossierBundle");
        StringAssert.Contains(source, "AliceOriginWizardPanel");
        StringAssert.Contains(source, "AliceOriginMetatypeCombo");
        StringAssert.Contains(source, "AliceOriginArchetypeCombo");
        StringAssert.Contains(source, "AliceOriginStorySteeringPanel");
        StringAssert.Contains(source, "Draft story");
        StringAssert.Contains(source, "Start with a story draft");
        StringAssert.Contains(source, "AliceOriginBuildFrameCombo");
        StringAssert.Contains(source, "AliceOriginPressureCombo");
        StringAssert.Contains(source, "AliceOriginBookSurfaceCombo");
        StringAssert.Contains(source, "AliceOriginPrimaryVoiceCombo");
        StringAssert.Contains(source, "AliceOriginAlternateVoiceCombo");
        StringAssert.Contains(source, "AliceOriginPortraitStyleCombo");
        StringAssert.Contains(source, "AliceOriginVideoStyleCombo");
        StringAssert.Contains(source, "AliceOriginGmConstraintList");
        StringAssert.Contains(source, "AliceOriginStartDossierButton");
        StringAssert.Contains(source, "BuildOriginStarterPrompt(");
        StringAssert.Contains(source, "BuildOriginMetatypeOptions()");
        StringAssert.Contains(source, "ResolveOriginMetatypeHint()");
        StringAssert.Contains(source, "Alice should use the finished story as the seed for later suggestions.");
        StringAssert.Contains(source, "Approved origin story prose");
        StringAssert.Contains(source, "Origin story draft prose");
        StringAssert.Contains(source, "starterPromptRow.IsVisible = !IsOriginDossierMode");
        StringAssert.Contains(source, "EnsureOriginDraftReviewPacket(");
        StringAssert.Contains(source, "BuildOriginDraftReviewEvidence()");
        StringAssert.Contains(source, "myfirstbook-origin-story.packet.json");
        StringAssert.Contains(source, "myfirstbook-origin-story.presentation.html");
        StringAssert.Contains(source, "Open story");
        StringAssert.Contains(source, "Race / metatype");
        StringAssert.Contains(source, "Open presentation");
        StringAssert.Contains(source, "\"Troll\"");
        StringAssert.Contains(source, "\"Decker\"");
        StringAssert.Contains(source, "SR4 BP");
        StringAssert.Contains(source, "Matrix identity theft");
        StringAssert.Contains(source, "Must be addicted to an illegal drug");
        StringAssert.Contains(source, "Must have Logic or Intuition 2+");
        StringAssert.Contains(source, "Approve story");
        StringAssert.Contains(source, "Build book");
        StringAssert.Contains(source, "Open book");
        StringAssert.Contains(source, "Book ready.");
        StringAssert.Contains(source, "Open book notes");
        StringAssert.Contains(source, "Create portraits");
        StringAssert.Contains(source, "Create scenes");
        StringAssert.Contains(source, "Set up main voice");
        StringAssert.Contains(source, "Set up alternate voice");
        StringAssert.Contains(source, "Set up audiobook");
        StringAssert.Contains(source, "Open voice notes");
        StringAssert.Contains(source, "Open video plan");
        StringAssert.Contains(source, "Create dossier video");
        StringAssert.Contains(source, "EnsureMyFirstBookAllowanceAsync()");
        StringAssert.Contains(source, "ConsumeMyFirstBookQuotaAsync(CancellationToken.None)");
        StringAssert.Contains(source, "GetMyFirstBookQuotaAsync(CancellationToken.None)");
        StringAssert.Contains(source, "MyFirstBook left this month:");
        StringAssert.Contains(source, "MyFirstBook is not available for this account.");
        StringAssert.Contains(source, "Free accounts can create 1 MyFirstBook origin book each month.");
        StringAssert.Contains(source, "Supporter accounts can create 2 MyFirstBook origin books each month.");
        StringAssert.Contains(source, "AliceOriginOpenBillingButton");
        StringAssert.Contains(source, "AliceOriginOpenAccessButton");
        Assert.IsFalse(source.Contains("Open FlipLink handoff", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open book handoff", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Render dossier PDF", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open dossier PDF", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Dossier PDF ready.", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open book source", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open audiobook request", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Render audiobook now", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Render dossier video now", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open audiobook log", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open video log", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Audiobook request ready.", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open MarkupGo packet", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open vidBoard packet", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Prepare render request", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Open render request", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Soundmadeseen file", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("Unmixr file", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("vidBoard file", StringComparison.Ordinal));
        StringAssert.Contains(source, "MarkupGo");
        StringAssert.Contains(source, "MyFirstBook");
        StringAssert.Contains(source, "Creative Direction");
        StringAssert.Contains(source, "Primary voice");
        StringAssert.Contains(source, "Alternate voice");
        StringAssert.Contains(source, "Portrait style");
        StringAssert.Contains(source, "Video style");
        StringAssert.Contains(source, "Inkfluence");
        StringAssert.Contains(source, "Unmixr");
        StringAssert.Contains(source, "vidBoard");
        StringAssert.Contains(source, "EnsureOriginPortraitSet(");
        StringAssert.Contains(source, "EnsureOriginSceneSet(");
        StringAssert.Contains(source, "EnsureOriginDossierVideoPacket(");
        StringAssert.Contains(source, "SelectOriginPortrait(");
        StringAssert.Contains(source, "SelectOriginScene(");
        StringAssert.Contains(source, "PortraitCandidatePaths");
        StringAssert.Contains(source, "SelectedPortraitPath");
        StringAssert.Contains(source, "SceneCandidatePaths");
        StringAssert.Contains(source, "SelectedScenePath");
        StringAssert.Contains(source, "VideoStoryboardPath");
        StringAssert.Contains(source, "VidBoardPacketPath");
        StringAssert.Contains(source, "VideoPosterPath");
        StringAssert.Contains(source, "RenderControlToPng(");
        StringAssert.Contains(source, "BuildOriginPortraitCard(");
        StringAssert.Contains(source, "BuildOriginSceneCard(");
        StringAssert.Contains(source, "BuildOriginVideoPoster(");
        StringAssert.Contains(source, "AliceOriginGeneratePortraitSetButton");
        StringAssert.Contains(source, "AliceOriginGenerateSceneSetButton");
        StringAssert.Contains(source, "AliceOriginGenerateDossierVideoButton");
        StringAssert.Contains(source, "AliceOriginSelectPortrait1Button");
        StringAssert.Contains(source, "AliceOriginSelectScene1Button");
        StringAssert.Contains(source, "EnsureUnmixrNarrationPacket(");
        StringAssert.Contains(source, "EnsureOriginMediaFactoryNarrationRequest(");
        StringAssert.Contains(source, "media-factory-origin-audiobook.request.json");
        StringAssert.Contains(source, "BuildOriginMediaFactoryNarrationRunbook(");
        StringAssert.Contains(source, "ownerRepo = \"chummer6-media-factory\"");
        StringAssert.Contains(source, "AliceOriginGenerateAlternateAudiobookPacketButton");
        StringAssert.Contains(source, "AliceOriginGenerateMediaFactoryNarrationRequestButton");
        StringAssert.Contains(source, "RenderOriginAudiobookNowAsync");
        StringAssert.Contains(source, "RenderOriginDossierVideoNowAsync");
        StringAssert.Contains(source, "AliceOriginRenderAudiobookNowButton");
        StringAssert.Contains(source, "AliceOriginRenderDossierVideoNowButton");
        StringAssert.Contains(source, "AliceOriginOpenMediaFactoryNarrationReceiptButton");
        StringAssert.Contains(source, "AliceOriginOpenMediaFactoryVideoReceiptButton");
        StringAssert.Contains(source, "AliceOriginOpenRenderedVideoButton");
        StringAssert.Contains(source, "ExecuteOriginMediaFactoryNarrationAsync(");
        StringAssert.Contains(source, "ExecuteOriginDossierVideoAsync(");
        StringAssert.Contains(source, "CHUMMER_MEDIA_FACTORY_ORIGIN_DOSSIER_REQUEST_PATH");
        StringAssert.Contains(source, "CHUMMER_MEDIA_FACTORY_ORIGIN_DOSSIER_VIDEO_REQUEST_PATH");
        StringAssert.Contains(source, "CHUMMER_MEDIA_FACTORY_REPO_ROOT");
        StringAssert.Contains(source, "CHUMMER_MEDIA_FACTORY_ORIGIN_DOSSIER_NARRATION_CLI_PROJECT");
        StringAssert.Contains(source, "CHUMMER_MEDIA_FACTORY_ORIGIN_DOSSIER_VIDEO_CLI_PROJECT");
        StringAssert.Contains(source, "ResolveMediaFactoryRepoRoot(");
        StringAssert.Contains(source, "CHUMMER_MEDIA_FACTORY_ALLOW_LIVE_EXECUTION");
        StringAssert.Contains(source, "CHUMMER_ORIGIN_ALLOW_LIVE_PREMIUM_CONSUMPTION");
        StringAssert.Contains(source, "Premium credit spend: deferred until live premium authoring is explicitly enabled.");
        StringAssert.Contains(source, "TryGetMyFirstBookQuotaSnapshotAsync()");
        StringAssert.Contains(source, "ShouldAllowLivePremiumConsumption()");
        StringAssert.Contains(source, "ShouldAllowLiveMediaFactoryExecution()");
        Assert.IsFalse(source.Contains("/docker/fleet/repos/chummer-media-factory", StringComparison.Ordinal));
        StringAssert.Contains(source, "MediaFactoryNarrationReceiptPath");
        StringAssert.Contains(source, "MediaFactoryVideoReceiptPath");
        StringAssert.Contains(source, "RenderedVideoPath");
        StringAssert.Contains(source, "BuildSimplePdfDocument(");
        StringAssert.Contains(source, "Strict avoids restricted picks");
        StringAssert.Contains(source, "Simple stays obvious");
        StringAssert.Contains(source, "Ware suggestions include the rules tradeoff");
        StringAssert.Contains(source, "Finished characters are not changed.");
        StringAssert.Contains(source, "GM notes can require addiction");
        StringAssert.Contains(source, "Must be addicted to an illegal drug");
        StringAssert.Contains(source, "Must be magically active");
        StringAssert.Contains(source, "attribute floors");
        StringAssert.Contains(source, "Clear GM notes");
        StringAssert.Contains(source, "GM notes:");
        StringAssert.Contains(source, "## GM Notes");
        StringAssert.Contains(source, "gmAllowanceNotes");
    }

    [TestMethod]
    public void DesktopAliceWindow_source_keeps_ruleset_aware_build_path_resolution_for_sr4()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string source = File.ReadAllText(Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"));

        StringAssert.Contains(source, "ResolveRulesetId(workspaces)");
        StringAssert.Contains(source, "RulesetDefaults.NormalizeOptional(workspaces.FirstOrDefault()?.RulesetId)");
        StringAssert.Contains(source, "GetBuildPathSuggestionsAsync(effectiveRulesetId, CancellationToken.None)");
        StringAssert.Contains(source, "GetBuildPathPreviewAsync(");
        StringAssert.Contains(source, "Proposal studio");
        StringAssert.Contains(source, "No build suggestions are available");
    }

    [TestMethod]
    public void DesktopAliceWindow_source_routes_rules_and_build_questions_through_coach_sidecar()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string source = File.ReadAllText(Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"));

        StringAssert.Contains(source, "IAvaloniaCoachSidecarClient");
        StringAssert.Contains(source, "AiConversationTurnRequest");
        StringAssert.Contains(source, "SendCoachTurnAsync");
        StringAssert.Contains(source, "SendBuildTurnAsync");
        StringAssert.Contains(source, "AiRouteTypes.Coach");
        StringAssert.Contains(source, "AiRouteTypes.Build");
    }

    [TestMethod]
    public void DesktopAliceWindow_source_supports_blank_state_build_help_without_workspace_dead_end()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string source = File.ReadAllText(Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"));

        StringAssert.Contains(source, "BuildScratchCharacterAnswer(");
        StringAssert.Contains(source, "BuildScratchCharacterEvidence(");
        StringAssert.Contains(source, "AliceDraftFromScratchButton");
        StringAssert.Contains(source, "Build a complete SR4 BP troll decker from scratch.");
        StringAssert.Contains(source, "InferScratchRuleset(");
        StringAssert.Contains(source, "return \"Karma\";");
        StringAssert.Contains(source, "Blank-state start is supported.");
        StringAssert.Contains(source, "No open workspace is required to draft a first full build proposal.");
        StringAssert.Contains(source, "Use this as a complete first draft");
        StringAssert.Contains(source, "Alice can draft a complete runner from the current settings even when no workspace is open.");
    }

    [TestMethod]
    public void DesktopAliceWindow_source_keeps_blank_state_attribute_guidance_readable_for_player_facing_build_help()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string source = File.ReadAllText(Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"));

        StringAssert.Contains(source, "Logic, Intuition, and Reaction first, then enough Body and Willpower to survive bad turns.");
        StringAssert.Contains(source, "Magic first, then Willpower, Logic, and Intuition");
        StringAssert.Contains(source, "Agility, Reaction, and Body first, then Strength or Willpower depending on the combat plan.");
        Assert.IsFalse(source.Contains("\"LOG, INT, REA, then enough BOD/WIL to survive bad turns.\"", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("\"MAG path first, then WIL, LOG, INT, with enough CHA or AGI to match tradition and table role.\"", StringComparison.Ordinal));
        Assert.IsFalse(source.Contains("\"AGI, REA, BOD, then STR or WIL depending on the combat plan.\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public void PlayerFacingCopyHumanizer_removes_provider_and_proof_language_from_visible_copy()
    {
        const string raw = "ALICE generated proofs and an Unmixr AI narration receipt from the approved origin canon through a media-factory provider lane after validation checks, audit verdict, registry posture, explain receipt, grounded explain receipt, explain companion, explain proof, proof trail, receipt-backed authority truth, environment truth, Public Proof Shelf, Rule Environment Studio, Before-after diffs, and available follow-up. The synthetic flagship client keeps reporter-ready release path copy visible in the signed-in support lane.";
        string cleaned = Chummer.Presentation.UndetectableHumanizerCopyAdapter.Humanize(raw);
        string direct = Chummer.Presentation.UndetectableHumanizerCopyAdapter.Humanize(raw);

        Assert.AreEqual(direct, cleaned);

        StringAssert.Contains(cleaned, "Alice");
        StringAssert.Contains(cleaned, "Unmixr");
        StringAssert.Contains(cleaned, "details");
        StringAssert.Contains(cleaned, "record");
        StringAssert.Contains(cleaned, "approved origin story");
        StringAssert.Contains(cleaned, "review");
        StringAssert.Contains(cleaned, "review decision");
        StringAssert.Contains(cleaned, "app record status");
        StringAssert.Contains(cleaned, "explanation");
        StringAssert.Contains(cleaned, "Current explanation");
        StringAssert.Contains(cleaned, "environment details");
        StringAssert.Contains(cleaned, "Public Files");
        StringAssert.Contains(cleaned, "Rules Setup");
        StringAssert.Contains(cleaned, "Changes");
        StringAssert.Contains(cleaned, "Next step");
        StringAssert.Contains(cleaned, "local");
        StringAssert.Contains(cleaned, "desktop app");
        StringAssert.Contains(cleaned, "available release");
        StringAssert.Contains(cleaned, "account support");
        Assert.IsFalse(cleaned.Contains("Proof Shelf", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("Rule Environment Studio", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("Before-after diffs", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("Grounded explain receipt", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("explain companion", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(cleaned, "available");
        Assert.IsFalse(cleaned.Contains("Unmixr AI", StringComparison.Ordinal));
        Assert.IsFalse(cleaned.Contains("generated", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("detailss", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("media-factory", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("provider", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("validation", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("audit", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("verdict", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("registry", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("posture", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("explain receipt", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("explain proof", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("proof trail", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("receipt-backed", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("authority truth", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("environment truth", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("follow-up", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("follow-through", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("synthetic", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("flagship", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("reporter-ready", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("signed-in support", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void PlayerFacingCopyHumanizer_preserves_paths_while_cleaning_surrounding_copy()
    {
        const string raw = "Watch Folder | /tmp/chummer-ai/tmp/chummer-roster-123\nOpen proof at https://chummer.run/downloads/files/chummer-ai-proof.json before validation.";

        string cleaned = Chummer.Presentation.UndetectableHumanizerCopyAdapter.Humanize(raw);

        StringAssert.Contains(cleaned, "/tmp/chummer-ai/tmp/chummer-roster-123");
        StringAssert.Contains(cleaned, "https://chummer.run/downloads/files/chummer-ai-proof.json");
        Assert.IsFalse(cleaned.Contains("/tmp/chummer-assistant", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("proof at", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("validation", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void PlayerFacingCopyHumanizer_does_not_treat_slash_separated_limits_as_a_literal_path_tail()
    {
        const string raw = "Limits: 50 Karma / 450000 nuyen. Build path focus keeps the next grounded handoff explicit.";

        string cleaned = Chummer.Presentation.UndetectableHumanizerCopyAdapter.Humanize(raw);

        StringAssert.Contains(cleaned, "50 Karma / 450000 nuyen");
        StringAssert.Contains(cleaned, "next step");
        Assert.IsFalse(cleaned.Contains("grounded", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(cleaned.Contains("handoff", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Active_presentation_surfaces_use_the_undetectable_humanizer_adapter_directly()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string[] activeSurfaceFiles =
        [
            Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopTrustReceiptText.cs"),
            Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"),
            Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopShellTheme.cs"),
            Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopHorizonsWindow.cs"),
            Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopHorizonWindowScaffold.cs"),
            Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopExplainCompanionLauncher.cs"),
            Path.Combine(repoRoot, "Chummer.Blazor", "Components", "Shell", "ImportPanel.razor"),
            Path.Combine(repoRoot, "Chummer.Blazor", "Components", "Shell", "DialogTrustReceiptText.cs"),
            Path.Combine(repoRoot, "Chummer.Blazor", "Components", "Shell", "ResultPanel.razor"),
            Path.Combine(repoRoot, "Chummer.Blazor", "Components", "Shared", "ExplainTracePanel.razor"),
            Path.Combine(repoRoot, "Chummer.Blazor", "Components", "Shared", "RuntimeInspectorPanel.razor"),
            Path.Combine(repoRoot, "Chummer.Presentation", "HttpChummerClient.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Rulesets", "RulesetUiDirectiveCatalog.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Overview", "DesktopHomeCampaignServerPlane.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Overview", "DesktopHomeCampaignProjector.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Overview", "DesktopHomeSupportProjector.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Overview", "DesktopHomeBuildExplainProjector.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Overview", "DesktopDialogFactory.cs"),
            Path.Combine(repoRoot, "Chummer.Presentation", "Overview", "DesktopLocalizationCatalog.cs"),
        ];

        foreach (string path in activeSurfaceFiles)
        {
            string source = File.ReadAllText(path);
            StringAssert.Contains(source, "UndetectableHumanizerCopyAdapter");
            Assert.IsFalse(source.Contains("PlayerFacingCopyHumanizer.Clean", StringComparison.Ordinal), path);
            Assert.IsFalse(source.Contains("PlayerFacingCopyHumanizer.CleanLines", StringComparison.Ordinal), path);
        }
    }

    [TestMethod]
    public void DesktopAliceWindow_origin_gm_constraint_presets_use_canonical_wizard_ids()
    {
        string repoRoot = TestContextLocator.ResolveChummerPresentationRepoRoot();
        string source = File.ReadAllText(Path.Combine(repoRoot, "Chummer.Avalonia", "DesktopAliceWindow.cs"));

        // Preset ids reuse the canonical new-character wizard family.
        StringAssert.Contains(source, "\"Must be addicted to an illegal drug\", \"illegal_addiction\"");
        StringAssert.Contains(source, "\"Must be magically active\", \"magically_active\"");
        StringAssert.Contains(source, "\"Must have Logic or Intuition 2+\", \"intelligence_2_plus\"");
        StringAssert.Contains(source, "\"Extra ware allowance\", \"restricted_ware_exception\"");

        // Dossier-only constraints get deterministic dossier_* tokens.
        StringAssert.Contains(source, "dossier_restricted_gear");
        StringAssert.Contains(source, "dossier_dangerous_contact");
        StringAssert.Contains(source, "dossier_hidden_sin");

        // No second competing id family, and the resolver stays label->id.
        Assert.IsFalse(source.Contains("gm_constraint_"));
        StringAssert.Contains(source, "internal static string? ResolveOriginGmConstraintId(string label)");

        // Dossier outputs carry both the ids and the verbatim GM requirements.
        StringAssert.Contains(source, "GM constraint ids: ");
        StringAssert.Contains(source, "GM requirements verbatim: ");
        StringAssert.Contains(source, "gmConstraintIds = packet.GmConstraintIds");
        StringAssert.Contains(source, "gmRequirementsVerbatim = packet.GmRequirementsVerbatim");
    }
}
