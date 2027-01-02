using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chummer.Desktop.Runtime;

public static class DesktopMouseFirstJourneyRuntime
{
    private const string PortableProcessPathDisclosure = "file_name_only";
    public const string MouseFirstJourneySwitch = "--mouse-first-user-journey";
    public const string ReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_RECEIPT";
    public const string FailurePacketEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_FAILURE_PACKET";
    public const string ScreenshotDirectoryEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SCREENSHOT_DIR";
    public const string TracePathEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_TRACE";
    public const string ArtifactDigestEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_ARTIFACT_DIGEST";
    public const string HostClassEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_HOST_CLASS";
    public const string ReleaseVersionEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_RELEASE_VERSION";
    public const string RidEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_RID";
    public const string ReleaseChannelEnvironmentVariable = "CHUMMER_DESKTOP_RELEASE_CHANNEL";
    public const string ScenarioIdEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SCENARIO_ID";
    public const string CharacterNameEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_CHARACTER_NAME";
    public const string CharacterAliasEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_CHARACTER_ALIAS";
    public const string RulesetIdEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_RULESET_ID";
    public const string BuildMethodEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_BUILD_METHOD";
    public const string MetatypeCategoryEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_METATYPE_CATEGORY";
    public const string PriorityHeritageEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PRIORITY_HERITAGE";
    public const string MetatypeEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_METATYPE";
    public const string PriorityTalentEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PRIORITY_TALENT";
    public const string PriorityTalentChoiceEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PRIORITY_TALENT_CHOICE";
    public const string Sr6AdvanceEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_ADVANCE";
    public const string Sr6AdvanceReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_ADVANCE_RECEIPT";

    /// <summary>
    /// Gen33 item 1 (WIN-012): when set, the SR6 advance leg writes an
    /// offline-hold receipt (stranded-intent facts) to this path before
    /// exiting the process, so a fresh-process recovery leg can verify the
    /// stranded intent survives the process death and is resolved by the
    /// open-probe Lookup replay with exactly one expense.
    /// </summary>
    public const string Sr6OfflineHoldReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_HOLD_RECEIPT";

    /// <summary>
    /// Gen33 item 1 (WIN-012): when set, the SR6 advance leg treats the
    /// stranded apply (dispatch threw after the Core commit landed) as the
    /// journey: assert the unresolved-recovery error, write the hold receipt,
    /// save the workspace, and exit the process so the intent is stranded
    /// natively for the cold-reopen recovery leg.
    /// </summary>
    public const string Sr6OfflineHoldEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_HOLD";

    /// <summary>
    /// Gen33 item 1 (WIN-012): when set, the fresh-process recovery leg
    /// writes its resolved-facts receipt to this path after the open-probe
    /// replay resolves the stranded intent.
    /// </summary>
    public const string Sr6OfflineRecoverReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_RECEIPT";

    /// <summary>
    /// Gen33 item 1 (WIN-012): when set to 1, the fresh process runs the
    /// SR6 offline-recover leg: it loads the workspace named by the hold
    /// receipt, the presenter open-probe replays the stranded intent with
    /// exactly one expense, and the recovery receipt is written.
    /// </summary>
    public const string Sr6OfflineRecoverEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER";
    // Gen34 follow-up (controller review of 578ab0da): the saved-workspace
    // environment input is named once so the runner's ordinal gate and the QA
    // legs read the same constant.
    public const string SavedWorkspaceEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_WORKSPACE";

    /// <summary>
    /// Gen34 follow-up (controller review of 578ab0da): ordinal-gate helper -
    /// the env workspace id is REQUIRED for env-driven legs (missing/empty env
    /// = fail-closed, never a silent fallback).
    /// </summary>
    public static string GetSavedWorkspaceIdOrThrow()
    {
        string? value = Environment.GetEnvironmentVariable(SavedWorkspaceEnvironmentVariable);
        return !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException(
                "The journey leg requires " + SavedWorkspaceEnvironmentVariable + " to name the saved workspace.");
    }
    // QA isolation: SR6 offline receipt writers refuse paths outside this root
    // and no-op entirely when it is not declared.
    public const string QaEvidenceRootEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_QA_EVIDENCE_ROOT";
    // Lost-response seam: the base switch alone is INERT; the runner arms the
    // exact intended operation id after binding the pre-Apply identity.
    public const string Sr6AdvanceLostResponseEnvironmentVariable = "CHUMMER_DESKTOP_SR6_ADVANCE_LOST_RESPONSE";
    public const string Sr6AdvanceLostResponseOperationEnvironmentVariable = "CHUMMER_DESKTOP_SR6_ADVANCE_LOST_RESPONSE_OPERATION";
    // Zero-load / zero-store-read / zero-dispatch mismatch QA for the SR6
    // offline-recover ordinal gate.
    public const string Sr6OfflineRecoverMismatchEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_MISMATCH";
    public const string Sr6OfflineRecoverMismatchReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_MISMATCH_RECEIPT";
    public const string Sr6OfflineRecoverMismatchScenarioEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_MISMATCH_SCENARIO";
    public const string Sr6OfflineRecoverMismatchAggregateReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_MISMATCH_AGGREGATE_RECEIPT";
    public const string PdfSaveEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE";
    public const string PdfSaveReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE_RECEIPT";
    public const string PdfSaveTargetEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE_TARGET";
    public const string PdfSaveTraceEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE_TRACE";
    public const string MagicianExportEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MAGICIAN_EXPORT";
    public const string MagicianExportReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MAGICIAN_EXPORT_RECEIPT";
    // WIN-009 gen14 T1030: amended-runner portable export leg. When set, the journey
    // opens the saved amended workspace named by
    // CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_WORKSPACE (the T1029 karma-amended
    // career character), saves it through the product save command, then drives the
    // native .chum5 Save-As download and the portable export dialog download to
    // disk. Used to deliver the amended Windows runner transfer for Android with
    // checksum and expected values on the controller intake.
    public const string AmendedRunnerExportEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AMENDED_RUNNER_EXPORT";
    public const string AmendedRunnerExportReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AMENDED_RUNNER_EXPORT_RECEIPT";
    public const string AmendedRunnerExportExpectationsEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AMENDED_RUNNER_EXPORT_EXPECTED";
    public const string SettingsAmendEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SETTINGS_AMEND";
    public const string SettingsAmendReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SETTINGS_AMEND_RECEIPT";
    public const string SettingsAmendDirectoryEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SETTINGS_AMEND_DIRECTORY";
    public static bool SettingsAmendRequested => string.Equals(
        Environment.GetEnvironmentVariable(SettingsAmendEnvironmentVariable), "1", StringComparison.Ordinal);

    public static void WriteSettingsAmendReceipt(DesktopSettingsAmendReceipt receipt)
    {
        string? path = Environment.GetEnvironmentVariable(SettingsAmendReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Settings amend requires a private receipt path.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
    }

    public const string WizardCancelEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_WIZARD_CANCEL";
    public const string KeyboardMatrixEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_KEYBOARD_MATRIX";

    /// <summary>
    /// WIN-009 gen17: when launched with
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_MAGIC_EDIT=1, the journey runner
    /// executes the SR5 magic-resonance editor leg: drive the priority creation
    /// wizard to the magician talent, open the real CreationMagicResonanceWindow
    /// from the wizard magic step, choose a tradition, tick spells, confirm, then
    /// finalize and save. Verifies the gen17 editor fixes (seed-before-render and
    /// the confirm pre-read boundary) against native bytes.
    /// </summary>
    public const string Sr5MagicEditEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_MAGIC_EDIT";

    /// <summary>
    /// WIN-009 gen17: when launched with
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_MAGIC_EDIT=1, the journey runner
    /// executes the SR6 mystic-adept editor leg: create an SR6 draft, drive the
    /// Sr6CreationWizardWindow with the mystic-adept foundation, verify the confirm
    /// step renders BOTH talent domains (spells + adept powers), pick a spell and a
    /// power, confirm, finalize, and save. Verifies the gen17 dual-domain editor fix
    /// against native bytes.
    /// </summary>
    public const string Sr6MagicEditEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_MAGIC_EDIT";
    // WIN-009 gen18 (Controller9637): the magic-editor legs export their picked
    // spell/power ids to this sidecar after a successful save; the fresh-process
    // reopen-verify leg reads it and verifies the retained document carries the
    // same selections (spells by source id, powers by source id + rating).
    public const string MagicReopenSidecarEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MAGIC_REOPEN_SIDECAR";
    public const string SkillReopenSidecarEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SKILL_REOPEN_SIDECAR";
    public const string Sr6SkillEditEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_SKILL_EDIT";
    public const string Sr6SkillEditCancelEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_SKILL_EDIT_CANCEL";

    /// <summary>
    /// WIN-010 gen7: tradition-leg mode ("", "spell-capable",
    /// "non-spell-capable"). "spell-capable" adds the tradition interlude
    /// (select legal tradition -> inspect preview -> cancel once -> draft
    /// unchanged -> reopen -> confirm -> save -> fresh-process reopen).
    /// "non-spell-capable" walks a talent without a spell tradition and
    /// asserts the tradition prompt never renders (Core-backed gating).
    /// </summary>
    public const string Sr6TraditionLegEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_TRADITION_LEG";
    // T545/7867: two-process career reward recovery leg. Phase A awards karma
    // through the real reward route and leaves it CONFIRMED-UNACKNOWLEDGED
    // (process exits = process restart). Phase B is a fresh process that must
    // recover the confirmed result from the durable store and acknowledge it
    // through the actually-offered dialog action.
    public const string RewardHoldEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_HOLD";
    public const string RewardAckEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_ACK";
    /// <summary>Gen39 T87 gear purchase leg: fixture root (launcher-staged
    /// overlay packs at <root>\overlay\<config>).</summary>
    public const string GearPurchaseFixtureEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_AMEND_FIXTURE";

    /// <summary>Gen39 T87 gear purchase leg: conditioned config
    /// (baseline|ordered|reversed).</summary>
    public const string GearPurchaseConfigEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_AMEND_CONFIG";

    /// <summary>Gen39 T87 gear purchase leg: buy|cancel flow selector.</summary>
    public const string GearPurchaseModeEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_PURCHASE_MODE";
    public const string GearPurchaseQuantityEnvironmentVariable =
        "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_PURCHASE_QUANTITY";

    /// <summary>Gen39 T87 gear purchase leg: receipt JSON output path.</summary>
    public const string GearPurchaseReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_PURCHASE_RECEIPT";

    /// <summary>Gen41 T95 SR5 amend quote leg requested when set to "1".</summary>
    public const string Sr5AmendQuoteEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_AMEND_QUOTE";

    /// <summary>Gen41 T95 SR5 amend quote leg: private receipt JSON output path.</summary>
    public const string Sr5AmendQuoteReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_AMEND_RECEIPT";

    /// <summary>Gen41 T95 SR5 amend quote leg: amend authoring mode (settings|none).</summary>
    public const string Sr5AmendQuoteModeEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_AMEND_MODE";

    /// <summary>Gen41 T95: SR5 amend quote leg requested when set to "1".</summary>
    public static bool Sr5AmendQuoteRequested =>
        string.Equals(
            Environment.GetEnvironmentVariable(Sr5AmendQuoteEnvironmentVariable),
            "1",
            StringComparison.Ordinal);

    /// <summary>Gen39 T87: gear-purchase leg requested when set to "1".</summary>
    public const string GearPurchaseEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_PURCHASE";

    /// <summary>Gen39 T87: gear-purchase leg requested when set to "1".</summary>
    public static bool GearPurchaseRequested =>
        string.Equals(
            Environment.GetEnvironmentVariable(GearPurchaseEnvironmentVariable),
            "1",
            StringComparison.Ordinal);
    public const string RewardRecoveryReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_RECOVERY_RECEIPT";
    public const string CareerAwardReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_CAREER_AWARD_RECEIPT";

    public static bool RewardHoldRequested => string.Equals(
        Environment.GetEnvironmentVariable(RewardHoldEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    public static bool RewardAckRequested => string.Equals(
        Environment.GetEnvironmentVariable(RewardAckEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// T545/7867: writes the durable facts of the career reward recovery leg
    /// so the second process (and the harness) can assert the confirmed
    /// result survived the restart without a second reward write. No-op when
    /// no receipt path is configured.
    /// </summary>
    public static void WriteRewardRecoveryReceipt(
        string stage,
        string? workspaceId,
        decimal karmaBalance,
        string? operationId,
        bool acknowledged,
        bool recoveredFromDurableRecord)
    {
        string? path = Environment.GetEnvironmentVariable(RewardRecoveryReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            stage,
            workspaceId,
            karmaBalance,
            operationId,
            acknowledged,
            recoveredFromDurableRecord,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }


    /// <summary>
    /// Gen33 item 1 (WIN-012): writes the SR6 offline-hold leg's stranded-intent
    /// facts so a fresh-process recovery leg can verify the stranded intent
    /// survives the process death. No-op when no hold receipt path is configured
    /// via CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_HOLD_RECEIPT.
    /// </summary>
    /// <summary>
    /// Gen33 item 1 (WIN-012): writes the SR6 offline-recover leg's resolved
    /// facts (fresh-process replay evidence). No-op when the recover receipt
    /// path env var is not set via
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_RECEIPT.
    /// </summary>
    /// <summary>
    /// Gen34 follow-up (controller review of 578ab0da): SR6 offline receipts are
    /// QA artifacts. A configured path is honored ONLY when it resolves inside
    /// the declared QA evidence root; a path without the root, or outside it,
    /// throws (fail-closed) so a misconfigured harness cannot write anywhere.
    /// Returns the full path, or the empty string when the receipt is not
    /// configured (production stays inert).
    /// </summary>
    private static string RequireConfinedReceiptPath(string pathEnvironmentVariable)
    {
        string? configured = Environment.GetEnvironmentVariable(pathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            return string.Empty;
        }

        string? qaRoot = Environment.GetEnvironmentVariable(QaEvidenceRootEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(qaRoot))
        {
            throw new InvalidOperationException(
                "The SR6 offline receipt path " + pathEnvironmentVariable + " is configured but "
                + QaEvidenceRootEnvironmentVariable + " is not: receipt output is confined to the QA evidence root.");
        }

        string full = Path.GetFullPath(configured);
        string rootFull = Path.GetFullPath(qaRoot);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
        {
            rootFull += Path.DirectorySeparatorChar;
        }
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The SR6 offline receipt path '" + full + "' is outside the QA evidence root '" + rootFull + "'.");
        }

        return full;
    }

    /// <summary>
    /// Gen34 follow-up (controller review of 578ab0da): the lost-response seam
    /// is armed for EXACTLY ONE intended operation. The base switch alone stays
    /// inert (no environment-only production fault): the runner writes the
    /// armed operation id after binding the pre-Apply identity, and the seam
    /// throws only when the dispatched command carries that id.
    /// </summary>
    public static bool Sr6LostResponseSeamArmedFor(Guid operationId)
    {
        if (!string.Equals(
            Environment.GetEnvironmentVariable(Sr6AdvanceLostResponseEnvironmentVariable),
            "1",
            StringComparison.Ordinal))
        {
            return false;
        }

        string? armedOperation = Environment.GetEnvironmentVariable(Sr6AdvanceLostResponseOperationEnvironmentVariable);
        return !string.IsNullOrWhiteSpace(armedOperation)
            && Guid.TryParse(armedOperation, out Guid armed)
            && armed != Guid.Empty
            && armed == operationId;
    }

    /// <summary>
    /// Gen34 follow-up (controller review of 578ab0da): writes the zero-load /
    /// zero-store-read / zero-dispatch proof for the SR6 offline-recover
    /// mismatch QA mode. Confined to the QA evidence root like the other SR6
    /// offline receipts; no-op when no receipt path is configured.
    /// </summary>
    public static void WriteSr6OfflineRecoverMismatchReceipt(
        string holdWorkspaceId,
        string environmentWorkspaceId,
        string rejectionMessage,
        int loadsPerformed,
        int storeReadsPerformed,
        int dispatchesObserved)
    {
        string path = RequireConfinedReceiptPath(Sr6OfflineRecoverMismatchReceiptEnvironmentVariable);
        if (path.Length == 0)
        {
            return;
        }

        string scenario = Environment.GetEnvironmentVariable(
            Sr6OfflineRecoverMismatchScenarioEnvironmentVariable) ?? string.Empty;
        (int tryRead, int tryAdd, int tryClear) = DesktopMouseFirstJourneyRuntime
            .SnapshotSr6RecoveryStoreCounters();
        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            scenario,
            holdWorkspaceId,
            environmentWorkspaceId,
            rejectionMessage,
            loadsPerformed,
            storeReadsPerformed = tryRead,
            storeAddsPerformed = tryAdd,
            storeClearsPerformed = tryClear,
            dispatchesObserved,
            zeroLoadAsserted = loadsPerformed == 0,
            zeroStoreReadAsserted = tryRead == 0,
            zeroStoreAddAsserted = tryAdd == 0,
            zeroStoreClearAsserted = tryClear == 0,
            zeroDispatchAsserted = dispatchesObserved == 0,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    /// <summary>
    /// Gen34 controller review (of bad422fc): Windows has no Linux journey
    /// trace, so the mismatch-QA aggregate assertions are serialized into
    /// their own confined receipt. No-op when no aggregate path configured.
    /// </summary>
    public static void WriteSr6RecoverMismatchAggregateReceipt(
        string workflowId,
        System.Collections.Generic.IReadOnlyDictionary<string, bool> assertions,
        params string[] interactionNotes)
    {
        string path = RequireConfinedReceiptPath(Sr6OfflineRecoverMismatchAggregateReceiptEnvironmentVariable);
        if (path.Length == 0)
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workflowId,
            assertions,
            interactionNotes,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    /// <summary>QA-only: counters from the counting recovery-store decorator (0,0,0 when not instrumented).</summary>
    public static (int TryRead, int TryAdd, int TryClear) SnapshotSr6RecoveryStoreCounters()
        => CountingSr6CareerAttributeRecoveryStore.Snapshot();

    /// <summary>QA-only: arm the counting recovery-store decorator for this process.</summary>
    public static void EnableSr6RecoveryStoreCounting() => CountingSr6CareerAttributeRecoveryStore.Enable();

    /// <summary>QA-only: reset the counting recovery-store decorator counters.</summary>
    public static void ResetSr6RecoveryStoreCounting() => CountingSr6CareerAttributeRecoveryStore.Reset();

    private static int _dispatchAttempts;

    /// <summary>QA-only: record one real advance dispatch attempt (seam boundary).</summary>
    public static void ObserveSr6DispatchAttempt() => System.Threading.Interlocked.Increment(ref _dispatchAttempts);

    /// <summary>QA-only: the observed dispatch-attempt count.</summary>
    public static int DispatchAttemptsObserved => _dispatchAttempts;

    /// <summary>QA-only: reset the dispatch-attempt counter.</summary>
    public static void ResetSr6DispatchCounting() => _dispatchAttempts = 0;

    private static int _loadAttempts;

    /// <summary>QA-only: record one real workspace-load attempt (loader boundary).</summary>
    public static void ObserveSr6WorkspaceLoadAttempt() => System.Threading.Interlocked.Increment(ref _loadAttempts);

    /// <summary>QA-only: the observed load-attempt count.</summary>
    public static int LoadAttemptsObserved => _loadAttempts;

    /// <summary>QA-only: reset the load-attempt counter.</summary>
    public static void ResetSr6LoadCounting() => _loadAttempts = 0;

    /// <summary>QA-only: one aggregate snapshot of every real-boundary counter.</summary>
    public static (int Loads, int Reads, int Adds, int Clears, int Dispatches) SnapshotSr6QualityAssuranceCounters()
        => (_loadAttempts,
            CountingSr6CareerAttributeRecoveryStore.Snapshot().TryRead,
            CountingSr6CareerAttributeRecoveryStore.Snapshot().TryAdd,
            CountingSr6CareerAttributeRecoveryStore.Snapshot().TryClear,
            _dispatchAttempts);


    /// <summary>Gen36 (T68 review of 594bc6da): the REAL scenario rejection
    /// decision, used by both the runner's QA guard and the aggregate flag.
    /// A scenario counts as rejected-as-expected ONLY when the runner CAUGHT
    /// the scenario's specific rejection (caught == true) AND the observed
    /// real-boundary counters are all zero. Anything else - a leg that
    /// returned normally (unexpected completion), an unrelated failure, or
    /// nonzero counters proving a boundary was crossed - is rejected-as-
    /// expected == false and must fail the leg.</summary>
    public static bool Sr6MismatchScenarioRejectedAsExpected(
        bool caught,
        (int Loads, int Reads, int Adds, int Clears, int Dispatches) observed)
        => caught && Sr6ControlStoppedBeforeAnyBoundary(observed);

    /// <summary>Gen36 (T65): TRUE when every real-boundary counter is zero -
    /// the proof a rejection happened BEFORE any load/store/dispatch.</summary>
    public static bool Sr6ControlStoppedBeforeAnyBoundary(
        (int Loads, int Reads, int Adds, int Clears, int Dispatches) observed)
        => observed.Loads == 0 && observed.Reads == 0 && observed.Adds == 0
            && observed.Clears == 0 && observed.Dispatches == 0;

    /// <summary>Gen37 (item 3): drive the REAL equal-control store gate
    /// (the exact validator the counting store resolves through) with a
    /// candidate path WITHOUT touching any real store. Returns
    /// (refused, reason) where reason is blank/relative-path/absent/
    /// aliased-reparse/aliased-parent/aliased-second-path/previously-used, or
    /// (false, "admitted") when a fresh empty directory is accepted.</summary>
    public static (bool Refused, string Reason) ProbeSr6EqualControlStoreGate(string? candidate)
    {
        try
        {
            CountingSr6CareerAttributeRecoveryStore.ValidateSr6EqualControlStoreDirectory(candidate);
            return (false, "admitted");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("refused (", StringComparison.Ordinal))
        {
            const string marker = "refused (";
            int start = ex.Message.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
            int end = ex.Message.IndexOf(')', start);
            return (true, ex.Message[start..end]);
        }
    }

    /// <summary>Gen37 (item 3): clear the process-pinned equal-control
    /// admission (QA-only; refusal probes run before the real admission).</summary>
    public static void ResetSr6EqualControlGateForQa()
        => CountingSr6CareerAttributeRecoveryStore.ResetSr6EqualControlAdmissionForQa();

    /// <summary>Gen37 (item 3): the directory the gate admitted for the
    /// equal-ID control this process, for receipt evidence.</summary>
    public static string? Sr6EqualControlAdmittedPathForQa
        => CountingSr6CareerAttributeRecoveryStore.Sr6EqualControlAdmittedPath;

    /// <summary>Gen37 (item 3): create a directory junction (no admin rights
    /// required for junctions) for the aliased-path refusal probe. The
    /// junction points at an existing empty directory, so a naive exists-
    /// check admits it; the reparse-point gate must refuse it.</summary>
    public static string CreateSr6EqualControlJunctionForQa(string junctionPath, string targetPath)
    {
        if (Directory.Exists(junctionPath))
        {
            Directory.Delete(junctionPath, recursive: true);
        }
        var psi = new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", "/c mklink /J \"" + junctionPath + "\" \"" + targetPath + "\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("sr6 equal-ID control QA: junction process could not start.");
        _ = p.StandardOutput.ReadToEnd();
        _ = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(10000) || p.ExitCode != 0 || !Directory.Exists(junctionPath))
        {
            throw new InvalidOperationException(
                "sr6 equal-ID control QA: junction probe could not be created (exit " + p.ExitCode + ").");
        }
        return junctionPath;
    }

    /// <summary>Gen36 (T65): TRUE when the equal-ID control stopped at the
    /// EMPTY store: exactly the pre-open TryRead happened (reads==1) and no
    /// load, no add, no clear, no dispatch followed.</summary>
    public static bool Sr6ControlStoppedAtEmptyStore(
        (int Loads, int Reads, int Adds, int Clears, int Dispatches) observed)
        => observed.Loads == 0 && observed.Reads == 1 && observed.Adds == 0
            && observed.Clears == 0 && observed.Dispatches == 0;

    /// <summary>Gen36 (T68 review of 594bc6da): directory for the equal-ID
    /// control's ISOLATED recovery store. When set, the equal scenario's
    /// recovery-store reads resolve against this directory instead of the
    /// real recovery directory, so a matching pending intent from the real
    /// hold cannot be observed and the control provably stops at an EMPTY
    /// store before any load or write.</summary>
    public const string Sr6EqualControlStoreEnvironmentVariable =
        "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_EQUAL_CONTROL_STORE";

    /// <summary>Gen36 (T68): TRUE when the equal-ID control scenario is
    /// active right now. The counting store routes equal-scenario reads to
    /// the isolated empty directory when this holds.</summary>
    public static bool Sr6EqualControlActive => string.Equals(
        Environment.GetEnvironmentVariable(Sr6OfflineRecoverMismatchScenarioEnvironmentVariable),
        "equal", StringComparison.Ordinal);

    public const string Sr6OfflineRecoverControlReceiptEnvironmentVariable =
        "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_OFFLINE_RECOVER_CONTROL_RECEIPT";

    /// <summary>Gen36 (T65): per-scenario control receipts derive their own
    /// path from one configured base so each scenario has ONE writer to its
    /// OWN file (distinct receipts, provable).</summary>
    public static string Sr6ControlReceiptPathFor(string basePath, string scenario)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(basePath)) ?? ".";
        string name = Path.GetFileNameWithoutExtension(basePath);
        string ext = Path.GetExtension(basePath);
        if (string.IsNullOrEmpty(ext))
        {
            ext = ".json";
        }
        return Path.Combine(dir, name + "-" + scenario + ext);
    }

    /// <summary>Gen36 (T65): writes the equal-ID / missing-hold CONTROL
    /// scenario receipt to the scenario-suffixed path derived from the
    /// configured control receipt base path. No-op when the base path is not
    /// configured (production stays inert).</summary>
    public static void WriteSr6RecoverControlReceipt(
        string scenario,
        string rejectionMessage,
        (int Loads, int Reads, int Adds, int Clears, int Dispatches) observed)
    {
        string basePath = RequireConfinedReceiptPath(Sr6OfflineRecoverControlReceiptEnvironmentVariable);
        if (basePath.Length == 0)
        {
            return;
        }

        string path = Sr6ControlReceiptPathFor(basePath, scenario);
        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            scenario,
            rejectionMessage,
            observedLoads = observed.Loads,
            observedStoreReads = observed.Reads,
            observedStoreAdds = observed.Adds,
            observedStoreClears = observed.Clears,
            observedDispatches = observed.Dispatches,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    /// <summary>Gen36 (T65): validates the ORIGINAL hold receipt before the
    /// QA leg mutates anything — the QA leg must prove it inspected the real
    /// hold artifact (parses; non-empty workspaceId + operationId; the
    /// quoted cost/target fields the recover leg cross-checks are present).</summary>
    public static (bool Valid, string Detail) ValidateSr6HoldReceiptForQa(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            string? ws = root.TryGetProperty("workspaceId", out var wsEl) ? wsEl.GetString() : null;
            string? op = root.TryGetProperty("operationId", out var opEl) ? opEl.GetString() : null;
            bool hasCost = root.TryGetProperty("quotedKarmaCost", out var costEl)
                && costEl.ValueKind == System.Text.Json.JsonValueKind.Number;
            int costValue = hasCost ? costEl.GetInt32() : 0;
            bool hasTarget = root.TryGetProperty("quotedTargetNaturalRating", out var targetEl)
                && targetEl.ValueKind == System.Text.Json.JsonValueKind.Number;
            int targetValue = hasTarget ? targetEl.GetInt32() : 0;
            // Gen36 (T68 review of 594bc6da): the QA hold check must inspect the
            // TYPED quote values (positive integers), not just field presence -
            // a hold receipt with a zero or garbage quote cannot seed a sane
            // positive scenario and must fail validation up front.
            bool valid = !string.IsNullOrWhiteSpace(ws)
                && !string.IsNullOrWhiteSpace(op)
                && hasCost && hasTarget
                && costValue > 0
                && targetValue > 0;
            return (valid, "ws=" + (ws ?? "<null>") + ";op=" + (op ?? "<null>")
                + ";cost=" + (hasCost ? costValue.ToString() : "<none>")
                + ";target=" + (hasTarget ? targetValue.ToString() : "<none>")
                + ";valid=" + (valid ? "1" : "0"));
        }
        catch (Exception ex)
        {
            return (false, "parse-failed: " + ex.GetType().Name);
        }
    }

    public static void WriteSr6OfflineRecoverReceipt(
        string workspaceId,
        string? operationId,
        decimal karmaBefore,
        int quotedKarmaCost,
        decimal karmaAfter,
        bool recoveredFromDurableIntent,
        Guid? pendingEntryId = null,
        string? pendingCommandDigest = null,
        bool ledgerExpenseVerified = false,
        Guid? ledgerExpenseOperationId = new Guid?(),
        int? targetNaturalRatingObserved = null,
        bool pendingObservedBeforeOpen = false,
        bool pendingClearedAfterOpen = false)
    {
        string path = RequireConfinedReceiptPath(Sr6OfflineRecoverReceiptEnvironmentVariable);
        if (path.Length == 0)
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workspaceId,
            operationId,
            karmaBefore,
            quotedKarmaCost,
            karmaAfter,
            recoveredFromDurableIntent,
            pendingEntryId,
            pendingCommandDigest,
            ledgerExpenseVerified,
            ledgerExpenseOperationId,
            targetNaturalRatingObserved,
            pendingObservedBeforeOpen,
            pendingClearedAfterOpen,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    public static void WriteSr6OfflineHoldReceipt(
        string workspaceId,
        string operationId,
        string ownerStamp,
        decimal karmaBefore,
        int? quotedKarmaCost,
        int? quotedTargetNaturalRating)
    {
        string path = RequireConfinedReceiptPath(Sr6OfflineHoldReceiptEnvironmentVariable);
        if (path.Length == 0)
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workspaceId,
            operationId,
            ownerStamp,
            karmaBefore,
            quotedKarmaCost,
            quotedTargetNaturalRating,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }
    /// <summary>
    /// Gen5 (WIN-009): writes the genuine-mode career award's durable facts so
    /// a fresh-process reopen leg can assert the awarded karma persisted on
    /// the CREATED workspace (not the print/export sample) and that the
    /// persisted alias matches. No-op when no receipt path is configured via
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_CAREER_AWARD_RECEIPT.
    /// </summary>
    public static void WriteCareerAwardReceipt(
        decimal karmaBefore,
        decimal karmaAfter,
        bool karmaIncreased,
        string? workspaceId,
        string? characterName,
        string? characterAlias)
    {
        string? path = Environment.GetEnvironmentVariable(CareerAwardReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workspaceId,
            karmaBefore,
            karmaAfter,
            karmaIncreased,
            characterName,
            characterAlias,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    public const string UserJourneyTraceOutputEnvironmentVariable = "CHUMMER_DESKTOP_USER_JOURNEY_TRACE_OUTPUT";
    public const string UserJourneyTesterShardIdEnvironmentVariable = "CHUMMER_DESKTOP_USER_JOURNEY_TESTER_SHARD_ID";
    public const string UserJourneyFixShardIdEnvironmentVariable = "CHUMMER_DESKTOP_USER_JOURNEY_FIX_SHARD_ID";

    private const string UserJourneyTraceContractName = "chummer6-ui.user_journey_tester_trace";
    private const string CanonicalUserJourneyTraceFileName = "USER_JOURNEY_TESTER_TRACE.generated.json";
    private static readonly IReadOnlyDictionary<string, string[]> RequiredUserJourneyAssertions =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["master_index_search_focus_stability"] =
            [
                "focus_preserved_after_typing",
                "search_text_accumulates_keyboard_input"
            ],
            ["file_new_character_visible_workspace"] =
            [
                "new_character_action_opened_visible_workspace",
                "visible_workspace_nonblank",
                "starter_attributes_match_seeded_workspace",
                "section_preview_omits_review_copy"
            ],
            ["minimal_character_build_save_reload"] =
            [
                "character_created_saved_reloaded",
                "reload_preserved_character_identity"
            ],
            ["major_navigation_sanity"] =
            [
                "primary_navigation_clicks_change_visible_content",
                "no_unhandled_errors"
            ],
            ["validation_or_export_smoke"] =
            [
                "validation_or_export_action_completed",
                "result_visible_or_file_created"
            ]
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static bool ShouldRun(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args.Any(arg => string.Equals(arg, MouseFirstJourneySwitch, StringComparison.OrdinalIgnoreCase));
    }

    public static DesktopMouseFirstJourneyContext BuildContext(string headId, DateTimeOffset startedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);

        Assembly assembly = ResolveDesktopAssembly();
        string hostProcessPath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        (string? artifactDigest, string artifactDigestSource) = ResolveArtifactDigest(hostProcessPath);
        string resolvedVersion = ResolveVersion(assembly);
        string? screenshotDirectory = Environment.GetEnvironmentVariable(ScreenshotDirectoryEnvironmentVariable);
        string? tracePath = Environment.GetEnvironmentVariable(TracePathEnvironmentVariable);
        string? userJourneyTraceOutputPath = Environment.GetEnvironmentVariable(UserJourneyTraceOutputEnvironmentVariable);
        return new DesktopMouseFirstJourneyContext(
            HeadId: ReadAssemblyMetadata(assembly, "ChummerDesktopHeadId") ?? headId,
            Version: resolvedVersion,
            ReleaseVersion: ResolveReleaseVersion(assembly, resolvedVersion),
            ChannelId: ResolveChannelId(assembly),
            Platform: DetectPlatform(),
            Arch: DetectArchitecture(),
            Rid: ResolveRid(),
            HostClass: Environment.GetEnvironmentVariable(HostClassEnvironmentVariable) ?? Environment.MachineName,
            ProcessPath: ToPortableProcessReference(hostProcessPath),
            ArtifactDigest: artifactDigest,
            ArtifactDigestSource: artifactDigestSource,
            Framework: RuntimeInformation.FrameworkDescription,
            OperatingSystem: RuntimeInformation.OSDescription,
            StartedAtUtc: startedAtUtc,
            ReceiptPath: Environment.GetEnvironmentVariable(ReceiptEnvironmentVariable),
            FailurePacketPath: Environment.GetEnvironmentVariable(FailurePacketEnvironmentVariable),
            ScreenshotDirectory: string.IsNullOrWhiteSpace(screenshotDirectory) ? null : screenshotDirectory,
            TracePath: string.IsNullOrWhiteSpace(tracePath) ? null : tracePath,
            UserJourneyTraceOutputPath: NormalizeNullable(userJourneyTraceOutputPath),
            UserJourneyTesterShardId: NormalizeNullable(Environment.GetEnvironmentVariable(UserJourneyTesterShardIdEnvironmentVariable)),
            UserJourneyFixShardId: NormalizeNullable(Environment.GetEnvironmentVariable(UserJourneyFixShardIdEnvironmentVariable)));
    }

    public static void PrepareUserJourneyTraceOutput(DesktopMouseFirstJourneyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.UserJourneyTraceOutputPath))
        {
            return;
        }

        string outputPath = ValidateUserJourneyTraceTargetPath(context);
        DeleteUserJourneyTraceIfPresent(outputPath);
    }

    public static DesktopMouseFirstJourneyPlan ReadPlan()
    {
        string rulesetId = NormalizeOptional(
            Environment.GetEnvironmentVariable(RulesetIdEnvironmentVariable),
            "sr5");
        string buildMethod = NormalizeBuildMethod(Environment.GetEnvironmentVariable(BuildMethodEnvironmentVariable));
        string characterName = NormalizeOptional(
            Environment.GetEnvironmentVariable(CharacterNameEnvironmentVariable),
            "Mouse Journey Runner");
        string characterAlias = NormalizeOptional(
            Environment.GetEnvironmentVariable(CharacterAliasEnvironmentVariable),
            "MouseRoute");
        string? metatypeCategory = NormalizeNullable(Environment.GetEnvironmentVariable(MetatypeCategoryEnvironmentVariable));
        string? priorityHeritage = NormalizePriorityLetter(Environment.GetEnvironmentVariable(PriorityHeritageEnvironmentVariable));
        string? metatype = NormalizeNullable(Environment.GetEnvironmentVariable(MetatypeEnvironmentVariable));
        string? priorityTalent = NormalizePriorityLetter(Environment.GetEnvironmentVariable(PriorityTalentEnvironmentVariable));
        string? priorityTalentChoice = NormalizeNullable(Environment.GetEnvironmentVariable(PriorityTalentChoiceEnvironmentVariable));

        // WIN-009 gen2 (T748): Sum-to-Ten shares the Priority prerequisite
        // draft machinery (the same authority, grid and confirmation flow), so
        // the journey plan must retain the heritage/talent facts for SumToTen
        // as well - only genuinely table-less methods drop them.
        bool prerequisiteTableMethod = string.Equals(buildMethod, "Priority", StringComparison.OrdinalIgnoreCase)
            || string.Equals(buildMethod, "SumToTen", StringComparison.OrdinalIgnoreCase);
        if (!prerequisiteTableMethod)
        {
            priorityHeritage = null;
            priorityTalent = null;
            priorityTalentChoice = null;
        }

        string scenarioId = NormalizeOptional(
            Environment.GetEnvironmentVariable(ScenarioIdEnvironmentVariable),
            BuildScenarioId(rulesetId, buildMethod, metatypeCategory, priorityHeritage, metatype, priorityTalentChoice));

        return new DesktopMouseFirstJourneyPlan(
            ScenarioId: scenarioId,
            CharacterName: characterName,
            CharacterAlias: characterAlias,
            RulesetId: rulesetId,
            BuildMethod: buildMethod,
            MetatypeCategory: metatypeCategory,
            PriorityHeritage: priorityHeritage,
            Metatype: metatype,
            PriorityTalent: priorityTalent,
            PriorityTalentChoice: priorityTalentChoice);
    }

/// <summary>
    /// Gen-9 item 2: when this process is launched with
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_ADVANCE=1, the journey runner
    /// skips the SR5 creation flow and executes the SR6 row-to-confirm
    /// advancement round trip instead.
    /// </summary>
    public static bool Sr6AdvanceRequested => string.Equals(
        Environment.GetEnvironmentVariable(Sr6AdvanceEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-009 gen17: true when the SR5 magic-resonance editor leg is requested.
    /// </summary>
    public static bool Sr5MagicEditRequested => string.Equals(
        Environment.GetEnvironmentVariable(Sr5MagicEditEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-009 gen17: true when the SR6 mystic-adept editor leg is requested.
    /// </summary>
    public static bool Sr6MagicEditRequested => string.Equals(
        Environment.GetEnvironmentVariable(Sr6MagicEditEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-010: true when the SR6 skill editor leg is requested (edit_save or cancel mode).
    /// </summary>
    public static bool Sr6SkillEditRequested => string.Equals(
        Environment.GetEnvironmentVariable(Sr6SkillEditEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-010: true when the skill leg should CANCEL the wizard instead of saving.
    /// </summary>
    public static bool Sr6SkillEditWantsCancel => string.Equals(
        Environment.GetEnvironmentVariable(Sr6SkillEditCancelEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-010 gen7: tradition-leg mode string reader. Empty when the leg is
    /// off; "spell-capable" or "non-spell-capable" select the mode.
    /// </summary>
    public static string Sr6TraditionLeg => (Environment.GetEnvironmentVariable(Sr6TraditionLegEnvironmentVariable) ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// WIN-010 gen7: true when the non-spell-capable gating probe is
    /// requested (talent without a spell tradition).
    /// </summary>
    public static bool Sr6TraditionGateProbeRequested => Sr6TraditionLeg == "non-spell-capable";

    /// <summary>
    /// WIN-010 gen7: true when the spell-capable tradition leg is requested
    /// (tradition interlude added to the skill-editor route).
    /// </summary>
    public static bool Sr6TraditionSpellCapableRequested => Sr6TraditionLeg == "spell-capable";

    /// <summary>
    /// WIN-008 item 1: when this process is launched with
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE=1, the journey runner
    /// executes a dedicated native PDF save leg: the REAL production save
    /// path (compose-before-dialog + modal SaveFilePickerAsync with no
    /// SavePrintOverride installed), driven by an in-process Win32 dialog
    /// driver thread, with an independent extraction receipt for the
    /// produced PDF.
    /// </summary>
    public static bool PdfSaveRequested => string.Equals(
        Environment.GetEnvironmentVariable(PdfSaveEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-009 gen7: when this process is launched with
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_WIZARD_CANCEL=1, the journey runner
    /// executes a dedicated creation-wizard cancel leg: open the new-character
    /// dialog, create an SR5 draft, wait for the creation wizard footer, click
    /// the footer Cancel button (the real user route), and verify the draft is
    /// abandoned (no workspace published) and the inline host restored cleanly.
    /// </summary>
    public static bool WizardCancelRequested => string.Equals(
        Environment.GetEnvironmentVariable(WizardCancelEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-009 gen11: when launched with
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_KEYBOARD_MATRIX=1, the journey runner
    /// executes the Core-free keyboard matrix leg: open the real
    /// dialog.new_character dialog via the file menu, walk focus with delivered
    /// Tab/Shift+Tab keystrokes, close through the governed dialog Escape
    /// affordance (which invokes the same dialog action route the visible cancel
    /// button uses), observe bounded focus return, prove the workspace identity
    /// and content revision did not mutate, and record per-window render-scaling
    /// DPI facts for the owned-window matrix.
    /// </summary>
    public static bool KeyboardMatrixRequested => string.Equals(
        Environment.GetEnvironmentVariable(KeyboardMatrixEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gen-9 item 2: writes the SR6 row-to-confirm leg's durable facts so a
    /// fresh-process reopen leg can assert the advanced attribute rank and
    /// debited karma survived persistence. No-op when no receipt path is
    /// configured via CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_ADVANCE_RECEIPT.
    /// </summary>
    /// <summary>
    /// Gen9 (WIN-009 finding 6): one SR6 advance operation's own facts,
    /// so a multi-advance journey writes COHERENT per-operation records
    /// instead of splicing the first operation's karma with the final
    /// operation's target rating.
    /// </summary>
    public sealed record Sr6AdvanceOperationReceipt(
        int OperationIndex,
        string AttributeId,
        int RankBefore,
        int RankAfter,
        int QuotedKarmaCost,
        int KarmaBefore,
        int KarmaAfter);

    public static void WriteSr6AdvanceReceipt(
        decimal karmaBefore,
        decimal karmaAfter,
        bool debited,
        string? workspaceId,
        string? attributeId = null,
        int? quotedKarmaCost = null,
        int? quotedTargetNaturalRating = null,
        string? naturalRatingAfter = null,
        decimal? nuyenAfter = null,
        int? savedRevision = null,
        System.Collections.Generic.IReadOnlyList<Sr6AdvanceOperationReceipt>? operations = null,
        int? finalTargetNaturalRating = null)
    {
        string? path = Environment.GetEnvironmentVariable(Sr6AdvanceReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workspaceId,
            karmaBefore,
            karmaAfter,
            debited,
            attributeId,
            quotedKarmaCost,
            quotedTargetNaturalRating,
            naturalRatingAfter,
            nuyenAfter,
            savedRevision,
            operations,
            finalTargetNaturalRating,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    /// <summary>
    /// Controller9543 fictional-magician export checkpoint: when set, the
    /// mouse-first journey runs a dedicated leg that imports the bundled
    /// SR5 Career magician sample (Soma-Career.chum5) through the
    /// production import coordinator, saves it through the product save
    /// command, and drives the native .chum5 Save-As download and the
    /// portable export dialog download to disk, writing a durable receipt
    /// with the saved revision, file sizes, and sustained-spell counts.
    /// </summary>
    public static bool MagicianExportRequested => string.Equals(
        Environment.GetEnvironmentVariable(MagicianExportEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// WIN-009 gen14 T1030: when set, the mouse-first journey runs the
    /// amended-runner export leg: opens the saved amended workspace from
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_WORKSPACE (already carrying a
    /// supported amend applied through the real Windows client), saves it via the
    /// product save command, then drives the native .chum5 Save-As and the
    /// portable export dialog download to disk, writing a durable receipt with
    /// the saved revision, file sizes, spell counts and the amended karma value.
    /// </summary>
    public static bool AmendedRunnerExportRequested => string.Equals(
        Environment.GetEnvironmentVariable(AmendedRunnerExportEnvironmentVariable) ?? string.Empty,
        "1",
        StringComparison.OrdinalIgnoreCase);

    // Gen41 item 5 (T94): SR6 creation, play, restart and same-edition export route.
    public const string Sr6PlayRestartExportEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_PLAY_RESTART_EXPORT";
    public const string Sr6PlayRestartExportReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_PLAY_RESTART_EXPORT_RECEIPT";
    public const string Sr6PlayRestartExportPhaseEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_PLAY_RESTART_EXPORT_PHASE";
    public static bool Sr6PlayRestartExportRequested =>
        string.Equals(Environment.GetEnvironmentVariable(Sr6PlayRestartExportEnvironmentVariable), "1", StringComparison.Ordinal);
    public static bool Sr6PlayRestartExportPhase2 =>
        string.Equals(Environment.GetEnvironmentVariable(Sr6PlayRestartExportPhaseEnvironmentVariable), "2", StringComparison.Ordinal);

    public static bool Sr6PlayRestartExportPhase3 =>
        string.Equals(Environment.GetEnvironmentVariable(Sr6PlayRestartExportPhaseEnvironmentVariable), "3", StringComparison.Ordinal);

    /// <summary>
    /// T118 gen48 item 1 phase-3 handoff: the original (pre-reimport) workspace id
    /// recorded by phase 2, so the readback leg can prove the original was left
    /// unchanged. Soft accessor: null when the leg is not running phase 3.
    /// </summary>
    public static string? TryGetSr6BundleOriginalWorkspaceId()
    {
        string? value = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_BUNDLE_ORIGINAL_WORKSPACE");
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

        // Gen55 item 3(a): About window leg. Env-gated like the SR6 advance
        // leg: CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_ABOUT=1 dispatches the
        // about window drive; the receipt path env mirrors the other legs.
        public const string AboutEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_ABOUT";
        public const string AboutReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_ABOUT_RECEIPT";

        public static bool AboutRequested =>
            string.Equals(Environment.GetEnvironmentVariable(AboutEnvironmentVariable), "1", StringComparison.Ordinal);

        /// <summary>
        /// Gen55 item 3(a): writes the About leg's durable facts (title, version
        /// text, window presence) so the harness can assert the release stamp
        /// without re-running the journey. No-op when no receipt path is
        /// configured.
        /// </summary>
        public static void WriteAboutReceipt(
            string? versionText,
            string? windowTitle,
            bool windowVisible)
        {
            string? path = Environment.GetEnvironmentVariable(AboutReceiptEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string json = System.Text.Json.JsonSerializer.Serialize(new
            {
                versionText,
                windowTitle,
                windowVisible,
                timestamp = DateTimeOffset.UtcNow
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, json);
        }
        // Gen55 item 3(d): pending SR5 Local Play edition retention. Phase 1
        // creates an SR5 character, opens the real play window, appends a note
        // under the dispatch-refusal QA seam (pending stranded durably), saves
        // and exits. Phase 2 reopens in a fresh process, runs the real recover
        // action, and asserts the recovered pending stayed bound to its
        // original edition (ruleset id sr5) throughout.
        public const string Sr5RetainEditionEnvironmentVariable =
            "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_RETAIN_EDITION";
        public const string Sr5RetainEditionPhaseEnvironmentVariable =
            "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_RETAIN_EDITION_PHASE";
        public const string Sr5RetainEditionReceiptEnvironmentVariable =
            "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR5_RETAIN_EDITION_RECEIPT";

        public static bool Sr5RetainEditionRequested =>
            string.Equals(Environment.GetEnvironmentVariable(Sr5RetainEditionEnvironmentVariable),
                "1", StringComparison.Ordinal);

        public static string Sr5RetainEditionPhase =>
            Environment.GetEnvironmentVariable(Sr5RetainEditionPhaseEnvironmentVariable) ?? "1";

        public static void WriteSr5RetainEditionReceipt(
            string? phase,
            string? workspaceId,
            long? savedRevision,
            string? playWindowStatus,
            string? pendingText,
            bool? pendingStranded,
            string? editionBefore,
            string? editionAfter,
            bool? recoverOffered,
            bool? editionMismatchRefused,
            string? characterAlias,
            long? noteCountBefore,
            long? noteCountAfter)
        {
            string? path = Environment.GetEnvironmentVariable(Sr5RetainEditionReceiptEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string json = System.Text.Json.JsonSerializer.Serialize(new
            {
                phase,
                workspaceId,
                savedRevision,
                playWindowStatus,
                pendingText,
                pendingStranded,
                editionBefore,
                editionAfter,
                recoverOffered,
                editionMismatchRefused,
                characterAlias,
                noteCountBefore,
                noteCountAfter,
                timestamp = DateTimeOffset.UtcNow
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(path, json);
        }


    /// <summary>
    /// WIN-008 item 1: writes the native PDF save leg's durable facts so the
    /// harness can run an INDEPENDENT extraction (render + text) on the
    /// produced PDF. No-op when no receipt path is configured via
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE_RECEIPT.
    /// </summary>
    public static void WritePdfSaveReceipt(
        string? workspaceId,
        string targetPath,
        long pdfBytes,
        string? notice,
        string? characterName,
        string? characterAlias,
        string? rulesetId)
    {
        string? path = Environment.GetEnvironmentVariable(PdfSaveReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workspaceId,
            targetPath,
            pdfBytes,
            notice,
            characterName,
            characterAlias,
            rulesetId,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    /// <summary>
    /// Controller9543: writes the magician-export leg durable facts (the
    /// imported bundled SR5 Career magician sample, its saved revision,
    /// the native .chum5 Save-As download and portable export payloads)
    /// so the harness can independently verify the exported files. No-op
    /// when no receipt path is configured via
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MAGICIAN_EXPORT_RECEIPT.
    /// </summary>
    public static void WriteMagicianExportReceipt(
        string? workspaceId,
        long? savedRevision,
        string? saveAsFileName,
        long? saveAsBytes,
        string? exportFileName,
        long? exportBytes,
        string? rulesetId,
        string? sourceSample,
        int sustainedSpellCount,
        int totalSpellCount,
        string? tradition)
    {
        string? path = Environment.GetEnvironmentVariable(MagicianExportReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            workspaceId,
            savedRevision,
            saveAsFileName,
            saveAsBytes,
            exportFileName,
            exportBytes,
            rulesetId,
            sourceSample,
            sustainedSpellCount,
            totalSpellCount,
            tradition,
            timestamp = DateTimeOffset.UtcNow
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    /// <summary>
    /// WIN-009 gen14 T1030: writes the amended-runner export leg's durable facts
    /// (workspace id, saved revision, artifact paths/sizes, spell counts and the
    /// amended karma carried by the export). No-op when no receipt path is
    /// configured via CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AMENDED_RUNNER_EXPORT_RECEIPT.
    /// </summary>
    public static void WriteAmendedRunnerExportReceipt(
        string? workspaceId,
        long savedRevision,
        string saveAsFileName,
        long saveAsBytes,
        string exportFileName,
        long exportBytes,
        string rulesetId,
        string? characterName,
        string? characterAlias,
        int spellCount,
        int sustainedSpellCount,
        string? karmaValue,
        int physicalCm,
        int physicalCmOverflow,
        int physicalCmFilled,
        int stunCm,
        int stunCmFilled)
    {
        string? path = Environment.GetEnvironmentVariable(AmendedRunnerExportReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var receipt = new
        {
            workspaceId,
            savedRevision,
            saveAsFileName,
            saveAsBytes,
            exportFileName,
            exportBytes,
            rulesetId,
            characterName,
            characterAlias,
            spellCount,
            sustainedSpellCount,
            karmaValue,
            physicalCm,
            physicalCmOverflow,
            physicalCmFilled,
            stunCm,
            stunCmFilled,
            writtenAtUtc = DateTime.UtcNow.ToString("o"),
        };
        string json = System.Text.Json.JsonSerializer.Serialize(
            receipt,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }


    // Gen41 item 5 (T94): confined private receipt for the SR6 play/restart/export route.
    public static void WriteSr6PlayRestartExportReceipt(
        string? workspaceId,
        long savedRevision,
        string phase,
        string? playAdmitted,
        string? playRefusalReason,
        string? saveAsFileName,
        long? saveAsBytes,
        string? exportFileName,
        long? exportBytes,
        string rulesetId,
        string? characterAlias,
        string? karmaValue,
        string? bundleWorkspaceId = null,
        string? originalWorkspaceId = null,
        string? bundleReimportError = null,
        string? corruptedBundleError = null,
        string? bundleSavedRevision = null,
        string? chum6WorkspaceId = null,
        string? heroLabWorkspaceId = null,
        string? heroLabBalances = null,
        string? heroLabError = null,
        string? heroLabMatrix = null,
        string? heroLabFractionalRefused = null,
        string? heroLabFractionalError = null,
        string? heroLabFractionalWorkspaceId = null,
        bool? heroLabMalformedRefused = null)
    {
        string? path = Environment.GetEnvironmentVariable(Sr6PlayRestartExportReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var receipt = new
        {
            workspaceId,
            savedRevision,
            phase,
            playAdmitted,
            playRefusalReason,
            saveAsFileName,
            saveAsBytes,
            exportFileName,
            exportBytes,
            rulesetId,
            characterAlias,
            karmaValue,
            bundleWorkspaceId,
            originalWorkspaceId,
            bundleReimportError,
            corruptedBundleError,
            bundleSavedRevision,
            chum6WorkspaceId,
            heroLabWorkspaceId,
            heroLabBalances,
            heroLabError,
            heroLabMatrix,
            heroLabFractionalRefused,
            heroLabFractionalError,
            heroLabFractionalWorkspaceId,
            heroLabMalformedRefused,
            writtenAtUtc = DateTime.UtcNow.ToString("o"),
        };
        string json = System.Text.Json.JsonSerializer.Serialize(
            receipt,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    public static void WriteSuccessReceipt(
        DesktopMouseFirstJourneyContext context,
        DesktopMouseFirstJourneyEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(evidence);

        bool userJourneyTraceRequested = !string.IsNullOrWhiteSpace(context.UserJourneyTraceOutputPath);
        if (string.IsNullOrWhiteSpace(context.ReceiptPath))
        {
            if (userJourneyTraceRequested)
            {
                throw new InvalidOperationException("An explicit mouse-first receipt path is required when the user-journey trace producer is enabled.");
            }

            return;
        }

        // The user-journey trace producer was built for Linux CI and rejects
        // non-Linux platforms in ValidateUserJourneyRunBindings. Non-trace runs
        // and Windows trace-mode runs publish the pass receipt directly; Linux
        // trace runs validate every binding BEFORE any receipt byte reaches
        // disk, so a rejected run leaves neither a pass receipt nor a staged
        // trace behind (controller10558).
        DateTimeOffset receiptCompletedAtUtc = DateTimeOffset.UtcNow;
        DesktopMouseFirstJourneyReceipt passReceipt = new(
            Status: "pass",
            JourneyMode: "mouse_first_live_binary",
            HeadId: context.HeadId,
            Version: context.Version,
            ReleaseVersion: context.ReleaseVersion,
            ChannelId: context.ChannelId,
            Platform: context.Platform,
            Arch: context.Arch,
            Rid: context.Rid,
            HostClass: context.HostClass,
            ScenarioId: evidence.ScenarioId,
            ProcessPath: ToPortableProcessReference(context.ProcessPath),
            ProcessPathDisclosure: PortableProcessPathDisclosure,
            ArtifactDigest: context.ArtifactDigest,
            ArtifactDigestSource: context.ArtifactDigestSource,
            Framework: context.Framework,
            OperatingSystem: context.OperatingSystem,
            StartedAtUtc: context.StartedAtUtc,
            CompletedAtUtc: receiptCompletedAtUtc,
            RecordedAtUtc: receiptCompletedAtUtc,
            ScreenshotDirectory: context.ScreenshotDirectory,
            TracePath: context.TracePath,
            Steps: evidence.Steps,
            ScreenshotPaths: evidence.ScreenshotPaths,
            PointerActionCount: evidence.PointerActionCount,
            TextEntryActionCount: evidence.TextEntryActionCount,
            DirectTextMutationCount: evidence.DirectTextMutationCount,
            UsedForcedComboDropdownOpen: evidence.UsedForcedComboDropdownOpen,
            UsedComboSelectionFallback: evidence.UsedComboSelectionFallback,
            ObservedInputEvents: evidence.ObservedInputEvents,
            WorkspaceId: evidence.WorkspaceId,
            CharacterName: evidence.CharacterName,
            CharacterAlias: evidence.CharacterAlias,
            RulesetId: evidence.RulesetId,
            BuildMethod: evidence.BuildMethod,
            MetatypeCategory: evidence.MetatypeCategory,
            PriorityHeritage: evidence.PriorityHeritage,
            Metatype: evidence.Metatype,
            PriorityTalent: evidence.PriorityTalent,
            PriorityTalentChoice: evidence.PriorityTalentChoice,
            HasSavedWorkspace: evidence.HasSavedWorkspace,
            AuthenticationPortalOpened: evidence.AuthenticationPortalOpened,
            AuthenticationPortalUri: evidence.AuthenticationPortalUri,
            ActiveDialogId: evidence.ActiveDialogId,
            VerificationNotes: evidence.VerificationNotes,
            Error: null);
        if (!userJourneyTraceRequested)
        {
            WriteJson(context.ReceiptPath, passReceipt);
            return;
        }

        if (!string.Equals(context.Platform, "linux", StringComparison.OrdinalIgnoreCase))
        {
            // Windows trace-mode runs keep the receipt; only the Linux CI trace
            // JSON (tester/fixer shard bindings) is unavailable off Linux.
            WriteJson(context.ReceiptPath, passReceipt);
            return;
        }

        // Linux trace runs validate every trace binding BEFORE any receipt byte
        // reaches disk, so a rejected run leaves neither a pass receipt nor a
        // staged trace behind (controller10558).
        string? userJourneyTraceOutputPath = ValidateUserJourneyTraceTargetPath(context);
        ValidateUserJourneyRunBindings(context, evidence);
        IReadOnlyList<DesktopUserJourneyTraceWorkflow>? boundUserJourneyWorkflows = ValidateAndBindUserJourneyWorkflows(
            context,
            evidence.UserJourneyWorkflows!);

        WriteJson(context.ReceiptPath, passReceipt);

        DateTimeOffset completedAtUtc = DateTimeOffset.UtcNow;
        DesktopMouseFirstJourneyReceipt receipt = new(
            Status: "pass",
            JourneyMode: "mouse_first_live_binary",
            HeadId: context.HeadId,
            Version: context.Version,
            ReleaseVersion: context.ReleaseVersion,
            ChannelId: context.ChannelId,
            Platform: context.Platform,
            Arch: context.Arch,
            Rid: context.Rid,
            HostClass: context.HostClass,
            ScenarioId: evidence.ScenarioId,
            ProcessPath: ToPortableProcessReference(context.ProcessPath),
            ProcessPathDisclosure: PortableProcessPathDisclosure,
            ArtifactDigest: context.ArtifactDigest,
            ArtifactDigestSource: context.ArtifactDigestSource,
            Framework: context.Framework,
            OperatingSystem: context.OperatingSystem,
            StartedAtUtc: context.StartedAtUtc,
            CompletedAtUtc: completedAtUtc,
            RecordedAtUtc: completedAtUtc,
            ScreenshotDirectory: context.ScreenshotDirectory,
            TracePath: context.TracePath,
            Steps: evidence.Steps,
            ScreenshotPaths: evidence.ScreenshotPaths,
            PointerActionCount: evidence.PointerActionCount,
            TextEntryActionCount: evidence.TextEntryActionCount,
            DirectTextMutationCount: evidence.DirectTextMutationCount,
            UsedForcedComboDropdownOpen: evidence.UsedForcedComboDropdownOpen,
            UsedComboSelectionFallback: evidence.UsedComboSelectionFallback,
            ObservedInputEvents: evidence.ObservedInputEvents,
            WorkspaceId: evidence.WorkspaceId,
            CharacterName: evidence.CharacterName,
            CharacterAlias: evidence.CharacterAlias,
            RulesetId: evidence.RulesetId,
            BuildMethod: evidence.BuildMethod,
            MetatypeCategory: evidence.MetatypeCategory,
            PriorityHeritage: evidence.PriorityHeritage,
            Metatype: evidence.Metatype,
            PriorityTalent: evidence.PriorityTalent,
            PriorityTalentChoice: evidence.PriorityTalentChoice,
            HasSavedWorkspace: evidence.HasSavedWorkspace,
            AuthenticationPortalOpened: evidence.AuthenticationPortalOpened,
            AuthenticationPortalUri: evidence.AuthenticationPortalUri,
            ActiveDialogId: evidence.ActiveDialogId,
            VerificationNotes: evidence.VerificationNotes,
            Error: null);
        WriteJson(context.ReceiptPath, receipt);

        if (!userJourneyTraceRequested)
        {
            return;
        }

        try
        {
            WriteUserJourneyTesterTrace(
                context,
                receipt,
                completedAtUtc,
                userJourneyTraceOutputPath!,
                boundUserJourneyWorkflows!);
        }
        catch
        {
            InvalidateUserJourneyTraceOutput(context);
            throw;
        }
    }

    public static void WriteFailureArtifacts(
        DesktopMouseFirstJourneyContext context,
        Exception ex,
        IReadOnlyList<string> steps,
        IReadOnlyList<string>? screenshotPaths = null,
        int pointerActionCount = 0,
        int textEntryActionCount = 0,
        int directTextMutationCount = 0,
        bool usedForcedComboDropdownOpen = false,
        bool usedComboSelectionFallback = false,
        IReadOnlyList<DesktopMouseFirstJourneyObservedInputEvent>? observedInputEvents = null,
        string? scenarioId = null,
        string? buildMethod = null,
        string? metatypeCategory = null,
        string? priorityHeritage = null,
        string? metatype = null,
        string? priorityTalent = null,
        string? priorityTalentChoice = null,
        string? activeDialogId = null,
        string? workspaceId = null,
        bool authenticationPortalOpened = false,
        string? authenticationPortalUri = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(ex);
        ArgumentNullException.ThrowIfNull(steps);

        Exception artifactException = ex;
        try
        {
            InvalidateUserJourneyTraceOutput(context);
        }
        catch (Exception invalidationException)
        {
            artifactException = new AggregateException(
                "The journey failed and its staged user-journey trace output could not be safely invalidated.",
                ex,
                invalidationException);
        }

        if (!string.IsNullOrWhiteSpace(context.ReceiptPath))
        {
            DesktopMouseFirstJourneyReceipt receipt = new(
                Status: "fail",
                JourneyMode: "mouse_first_live_binary",
                HeadId: context.HeadId,
                Version: context.Version,
                ReleaseVersion: context.ReleaseVersion,
                ChannelId: context.ChannelId,
                Platform: context.Platform,
                Arch: context.Arch,
                Rid: context.Rid,
                HostClass: context.HostClass,
                ScenarioId: scenarioId,
                ProcessPath: ToPortableProcessReference(context.ProcessPath),
                ProcessPathDisclosure: PortableProcessPathDisclosure,
                ArtifactDigest: context.ArtifactDigest,
                ArtifactDigestSource: context.ArtifactDigestSource,
                Framework: context.Framework,
                OperatingSystem: context.OperatingSystem,
                StartedAtUtc: context.StartedAtUtc,
                CompletedAtUtc: DateTimeOffset.UtcNow,
                RecordedAtUtc: DateTimeOffset.UtcNow,
                ScreenshotDirectory: context.ScreenshotDirectory,
                TracePath: context.TracePath,
                Steps: steps,
                ScreenshotPaths: screenshotPaths ?? [],
                PointerActionCount: pointerActionCount,
                TextEntryActionCount: textEntryActionCount,
                DirectTextMutationCount: directTextMutationCount,
                UsedForcedComboDropdownOpen: usedForcedComboDropdownOpen,
                UsedComboSelectionFallback: usedComboSelectionFallback,
                ObservedInputEvents: observedInputEvents ?? [],
                WorkspaceId: workspaceId,
                CharacterName: null,
                CharacterAlias: null,
                RulesetId: null,
                BuildMethod: buildMethod,
                MetatypeCategory: metatypeCategory,
                PriorityHeritage: priorityHeritage,
                Metatype: metatype,
                PriorityTalent: priorityTalent,
                PriorityTalentChoice: priorityTalentChoice,
                HasSavedWorkspace: false,
                AuthenticationPortalOpened: authenticationPortalOpened,
                AuthenticationPortalUri: authenticationPortalUri,
                ActiveDialogId: activeDialogId,
                VerificationNotes: [],
                Error: artifactException.Message);
            WriteJson(context.ReceiptPath, receipt);
        }

        if (string.IsNullOrWhiteSpace(context.FailurePacketPath))
        {
            return;
        }

        DesktopMouseFirstJourneyFailurePacket packet = new(
            SignalClass: "desktop_mouse_first_journey_failure",
            HeadId: context.HeadId,
            Platform: context.Platform,
            Rid: context.Rid,
            ArtifactDigest: context.ArtifactDigest,
            ArtifactDigestSource: context.ArtifactDigestSource,
            StartedAtUtc: context.StartedAtUtc,
            RecordedAtUtc: DateTimeOffset.UtcNow,
            ScenarioId: scenarioId,
            BuildMethod: buildMethod,
            MetatypeCategory: metatypeCategory,
            PriorityHeritage: priorityHeritage,
            Metatype: metatype,
            PriorityTalent: priorityTalent,
            PriorityTalentChoice: priorityTalentChoice,
            Error: artifactException.ToString(),
            ActiveDialogId: activeDialogId,
            WorkspaceId: workspaceId,
            PointerActionCount: pointerActionCount,
            TextEntryActionCount: textEntryActionCount,
            DirectTextMutationCount: directTextMutationCount,
            UsedForcedComboDropdownOpen: usedForcedComboDropdownOpen,
            UsedComboSelectionFallback: usedComboSelectionFallback,
            ObservedInputEvents: observedInputEvents ?? [],
            AuthenticationPortalOpened: authenticationPortalOpened,
            AuthenticationPortalUri: authenticationPortalUri,
            Steps: steps);
        WriteJson(context.FailurePacketPath, packet);
    }

    public static void WriteObservedInputTrace(
        DesktopMouseFirstJourneyContext context,
        IReadOnlyList<DesktopMouseFirstJourneyObservedInputEvent> observedInputEvents)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(observedInputEvents);

        if (string.IsNullOrWhiteSpace(context.TracePath))
        {
            return;
        }

        WriteJson(
            context.TracePath,
            new DesktopMouseFirstJourneyObservedInputTrace(
                HeadId: context.HeadId,
                Platform: context.Platform,
                Rid: context.Rid,
                HostClass: context.HostClass,
                ProcessPath: ToPortableProcessReference(context.ProcessPath),
                ProcessPathDisclosure: PortableProcessPathDisclosure,
                RecordedAtUtc: DateTimeOffset.UtcNow,
                ObservedInputEvents: observedInputEvents));
    }

    public static void InvalidateUserJourneyTraceOutput(DesktopMouseFirstJourneyContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.UserJourneyTraceOutputPath))
        {
            return;
        }

        string outputPath = ValidateUserJourneyTraceTargetPath(context);
        DeleteUserJourneyTraceIfPresent(outputPath);
    }

    private static void WriteUserJourneyTesterTrace(
        DesktopMouseFirstJourneyContext context,
        DesktopMouseFirstJourneyReceipt receipt,
        DateTimeOffset completedAtUtc,
        string outputPath,
        IReadOnlyList<DesktopUserJourneyTraceWorkflow> workflows)
    {
        string receiptPath = Path.GetFullPath(context.ReceiptPath!);
        if (!File.Exists(receiptPath))
        {
            throw new InvalidOperationException("The mouse-first source receipt must exist before the user-journey trace is emitted.");
        }

        RejectReparsePoint(receiptPath, "mouse-first source receipt");
        FileInfo receiptBeforeRead = new(receiptPath);
        byte[] receiptBytes = File.ReadAllBytes(receiptPath);
        FileInfo receiptAfterRead = new(receiptPath);
        if (receiptBeforeRead.Length != receiptBytes.LongLength
            || receiptAfterRead.Length != receiptBytes.LongLength
            || receiptBeforeRead.LastWriteTimeUtc != receiptAfterRead.LastWriteTimeUtc)
        {
            throw new InvalidOperationException("The mouse-first source receipt changed while its digest binding was being captured.");
        }

        ValidateWrittenSourceReceipt(receiptBytes, context, receipt);
        string receiptDigest = ToSha256Digest(SHA256.HashData(receiptBytes));

        DesktopUserJourneyTesterTrace trace = new(
            ContractName: UserJourneyTraceContractName,
            Status: "pass",
            GeneratedAtUtc: completedAtUtc,
            TesterShardId: context.UserJourneyTesterShardId!,
            FixShardId: context.UserJourneyFixShardId!,
            LinuxBinaryUnderTest: string.Equals(context.Platform, "linux", StringComparison.OrdinalIgnoreCase),
            UsedInternalApis: false,
            OpenBlockingFindings: [],
            ReleaseVersion: context.ReleaseVersion,
            ReleaseChannel: context.ChannelId,
            ArtifactDigest: context.ArtifactDigest!,
            ArtifactDigestSource: context.ArtifactDigestSource,
            SourceMouseReceiptName: Path.GetFileName(receiptPath),
            SourceMouseReceiptPath: receiptPath,
            SourceMouseReceiptSha256: receiptDigest,
            Workflows: workflows);

        WriteJsonAtomic(outputPath, trace);
    }

    private static void ValidateUserJourneyRunBindings(
        DesktopMouseFirstJourneyContext context,
        DesktopMouseFirstJourneyEvidence evidence)
    {
        if (!string.Equals(context.Platform, "linux", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The user-journey trace producer requires a Linux live binary run.");
        }

        if (!IsSha256Digest(context.ArtifactDigest))
        {
            throw new InvalidOperationException("The user-journey trace producer requires a canonical sha256 artifact digest.");
        }

        if (string.IsNullOrWhiteSpace(context.ReleaseVersion))
        {
            throw new InvalidOperationException("The user-journey trace producer requires an explicit release version binding.");
        }

        if (string.IsNullOrWhiteSpace(context.ChannelId))
        {
            throw new InvalidOperationException("The user-journey trace producer requires an explicit release channel binding.");
        }

        if (string.IsNullOrWhiteSpace(context.ScreenshotDirectory))
        {
            throw new InvalidOperationException("The user-journey trace producer requires an explicit screenshot directory.");
        }

        if (string.IsNullOrWhiteSpace(context.UserJourneyTesterShardId)
            || string.IsNullOrWhiteSpace(context.UserJourneyFixShardId)
            || string.Equals(context.UserJourneyTesterShardId, context.UserJourneyFixShardId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Tester and fixer shard IDs must be explicit and distinct.");
        }

        if (evidence.UserJourneyWorkflows is null)
        {
            throw new InvalidOperationException("The user-journey trace producer requires all five routed workflow evidence rows.");
        }
    }

    private static IReadOnlyList<DesktopUserJourneyTraceWorkflow> ValidateAndBindUserJourneyWorkflows(
        DesktopMouseFirstJourneyContext context,
        IReadOnlyList<DesktopUserJourneyWorkflowEvidence> workflows)
    {
        if (workflows.Count != RequiredUserJourneyAssertions.Count)
        {
            throw new InvalidOperationException($"Expected exactly {RequiredUserJourneyAssertions.Count} user-journey workflows, but received {workflows.Count}.");
        }

        Dictionary<string, DesktopUserJourneyWorkflowEvidence> workflowsById = new(StringComparer.Ordinal);
        foreach (DesktopUserJourneyWorkflowEvidence workflow in workflows)
        {
            if (string.IsNullOrWhiteSpace(workflow.Id) || !workflowsById.TryAdd(workflow.Id, workflow))
            {
                throw new InvalidOperationException("User-journey workflow IDs must be non-empty and unique.");
            }
        }

        string screenshotRoot = Path.GetFullPath(context.ScreenshotDirectory!);
        if (!Directory.Exists(screenshotRoot))
        {
            throw new InvalidOperationException($"User-journey screenshot directory does not exist: {screenshotRoot}");
        }

        RejectReparsePoint(screenshotRoot, "screenshot directory");
        HashSet<string> screenshotPaths = new(StringComparer.Ordinal);
        HashSet<string> screenshotDigests = new(StringComparer.Ordinal);
        List<DesktopUserJourneyTraceWorkflow> boundWorkflows = [];

        foreach ((string workflowId, string[] requiredAssertions) in RequiredUserJourneyAssertions)
        {
            if (!workflowsById.TryGetValue(workflowId, out DesktopUserJourneyWorkflowEvidence? workflow))
            {
                throw new InvalidOperationException($"Missing required user-journey workflow '{workflowId}'.");
            }

            string[] failedOrMissingAssertions = requiredAssertions
                .Where(assertion => !workflow.Assertions.TryGetValue(assertion, out bool passed) || !passed)
                .ToArray();
            string[] unexpectedAssertions = workflow.Assertions.Keys
                .Where(assertion => !requiredAssertions.Contains(assertion, StringComparer.Ordinal))
                .OrderBy(static assertion => assertion, StringComparer.Ordinal)
                .ToArray();
            if (workflow.Assertions.Count != requiredAssertions.Length
                || failedOrMissingAssertions.Length > 0
                || unexpectedAssertions.Length > 0)
            {
                throw new InvalidOperationException(
                    $"Workflow '{workflowId}' assertions invalid: "
                    + $"failed_or_missing=[{string.Join(", ", failedOrMissingAssertions)}]; "
                    + $"unexpected=[{string.Join(", ", unexpectedAssertions)}]; "
                    + $"expected_count={requiredAssertions.Length}; actual_count={workflow.Assertions.Count}.");
            }

            if (workflow.ScreenshotPaths.Count != 2)
            {
                throw new InvalidOperationException($"Workflow '{workflowId}' must bind exactly two screenshot frames.");
            }

            List<string> relativeScreenshotPaths = [];
            Dictionary<string, string> screenshotHashes = new(StringComparer.Ordinal);
            foreach (string configuredScreenshotPath in workflow.ScreenshotPaths)
            {
                string fullScreenshotPath = Path.GetFullPath(configuredScreenshotPath);
                string relativeScreenshotPath = Path.GetRelativePath(screenshotRoot, fullScreenshotPath);
                if (Path.IsPathRooted(relativeScreenshotPath)
                    || relativeScreenshotPath.Equals("..", StringComparison.Ordinal)
                    || relativeScreenshotPath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Workflow '{workflowId}' screenshot is outside the configured screenshot directory.");
                }

                if (!screenshotPaths.Add(fullScreenshotPath))
                {
                    throw new InvalidOperationException($"Workflow '{workflowId}' reuses a screenshot path.");
                }

                ValidatePngScreenshot(fullScreenshotPath, workflowId);
                string screenshotDigest = ToSha256Digest(SHA256.HashData(File.ReadAllBytes(fullScreenshotPath)));
                if (!screenshotDigests.Add(screenshotDigest))
                {
                    throw new InvalidOperationException("All ten user-journey screenshot frames must have unique SHA-256 digests.");
                }

                string normalizedRelativePath = relativeScreenshotPath.Replace(Path.DirectorySeparatorChar, '/');
                relativeScreenshotPaths.Add(normalizedRelativePath);
                screenshotHashes.Add(normalizedRelativePath, screenshotDigest);
            }

            boundWorkflows.Add(new DesktopUserJourneyTraceWorkflow(
                Id: workflowId,
                Status: "pass",
                Screenshots: relativeScreenshotPaths,
                ScreenshotSha256: screenshotHashes,
                Assertions: workflow.Assertions.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
                InteractionNotes: workflow.InteractionNotes));
        }

        if (screenshotDigests.Count != 10)
        {
            throw new InvalidOperationException("The user-journey trace must bind exactly ten unique screenshot frames.");
        }

        return boundWorkflows;
    }

    private static void ValidatePngScreenshot(string path, string workflowId)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Workflow '{workflowId}' screenshot does not exist: {path}");
        }

        RejectReparsePoint(path, "screenshot");
        using FileStream stream = File.OpenRead(path);
        if (stream.Length < 33)
        {
            throw new InvalidOperationException($"Workflow '{workflowId}' screenshot is not a complete PNG: {path}");
        }

        Span<byte> header = stackalloc byte[33];
        stream.ReadExactly(header);
        ReadOnlySpan<byte> pngSignature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        bool hasIhdr = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]) == 13
            && header[12..16].SequenceEqual("IHDR"u8)
            && BinaryPrimitives.ReadUInt32BigEndian(header[16..20]) > 0
            && BinaryPrimitives.ReadUInt32BigEndian(header[20..24]) > 0;
        if (!header[..8].SequenceEqual(pngSignature) || !hasIhdr)
        {
            throw new InvalidOperationException($"Workflow '{workflowId}' screenshot is not a valid PNG frame: {path}");
        }
    }

    private static void ValidateWrittenSourceReceipt(
        byte[] receiptBytes,
        DesktopMouseFirstJourneyContext context,
        DesktopMouseFirstJourneyReceipt expectedReceipt)
    {
        using JsonDocument document = JsonDocument.Parse(receiptBytes);
        JsonElement root = document.RootElement;
        if (!string.Equals(root.GetProperty("status").GetString(), "pass", StringComparison.Ordinal)
            || !string.Equals(root.GetProperty("journeyMode").GetString(), "mouse_first_live_binary", StringComparison.Ordinal)
            || !string.Equals(root.GetProperty("artifactDigest").GetString(), context.ArtifactDigest, StringComparison.Ordinal)
            || !string.Equals(root.GetProperty("releaseVersion").GetString(), context.ReleaseVersion, StringComparison.Ordinal)
            || !string.Equals(root.GetProperty("channelId").GetString(), context.ChannelId, StringComparison.Ordinal)
            || root.GetProperty("completedAtUtc").GetDateTimeOffset() != expectedReceipt.CompletedAtUtc)
        {
            throw new InvalidOperationException("The written mouse-first receipt does not match the completed live-binary run bindings.");
        }
    }

    private static string ValidateUserJourneyTraceTargetPath(DesktopMouseFirstJourneyContext context)
    {
        if (string.IsNullOrWhiteSpace(context.UserJourneyTraceOutputPath))
        {
            throw new InvalidOperationException("An explicit user-journey trace output path is required.");
        }

        if (!Path.IsPathRooted(context.UserJourneyTraceOutputPath))
        {
            throw new InvalidOperationException("The user-journey trace output path must be absolute and caller-staged.");
        }

        string outputPath = Path.GetFullPath(context.UserJourneyTraceOutputPath);
        RejectExistingReparsePoints(outputPath, "user-journey trace output path");
        string normalizedOutputPath = outputPath.Replace('\\', '/');
        if (normalizedOutputPath.EndsWith($"/.codex-studio/published/{CanonicalUserJourneyTraceFileName}", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The live producer must never overwrite the canonical published user-journey trace.");
        }

        string[] conflictingPaths =
        [
            context.ReceiptPath ?? string.Empty,
            context.FailurePacketPath ?? string.Empty,
            context.TracePath ?? string.Empty
        ];
        if (conflictingPaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Any(path => string.Equals(path, outputPath, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("The user-journey trace output must be separate from mouse receipt, failure, and observed-input artifacts.");
        }

        if (Directory.Exists(outputPath))
        {
            throw new InvalidOperationException("The user-journey trace output path resolves to a directory.");
        }

        if (File.Exists(outputPath))
        {
            RejectReparsePoint(outputPath, "user-journey trace output");
        }

        return outputPath;
    }

    private static void DeleteUserJourneyTraceIfPresent(string outputPath)
    {
        if (File.Exists(outputPath))
        {
            File.Delete(outputPath);
        }
    }

    private static void RejectReparsePoint(string path, string description)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException($"The {description} must not be a symbolic link or reparse point: {path}");
        }
    }

    private static void RejectExistingReparsePoints(string path, string description)
    {
        string? currentPath = Path.GetFullPath(path);
        while (!string.IsNullOrWhiteSpace(currentPath))
        {
            if (File.Exists(currentPath) || Directory.Exists(currentPath))
            {
                RejectReparsePoint(currentPath, description);
            }

            string? parentPath = Directory.GetParent(currentPath)?.FullName;
            if (string.IsNullOrWhiteSpace(parentPath)
                || string.Equals(parentPath, currentPath, StringComparison.Ordinal))
            {
                break;
            }

            currentPath = parentPath;
        }
    }

    private static bool IsSha256Digest(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !value.StartsWith("sha256:", StringComparison.Ordinal)
            || value.Length != 71)
        {
            return false;
        }

        foreach (char character in value.AsSpan(7))
        {
            if (!(character is >= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    private static string ToSha256Digest(ReadOnlySpan<byte> digest)
        => $"sha256:{Convert.ToHexString(digest).ToLowerInvariant()}";

    private static string DetectPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return "windows";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "macos";
        }

        if (OperatingSystem.IsLinux())
        {
            return "linux";
        }

        return RuntimeInformation.OSDescription;
    }

    private static string DetectArchitecture()
        => RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
        };

    private static string ToPortableProcessReference(string? hostProcessPath)
    {
        string normalized = (hostProcessPath ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return "<redacted:process-path-unavailable>";
        }

        int separatorIndex = normalized.LastIndexOf('/');
        string leaf = separatorIndex >= 0 ? normalized[(separatorIndex + 1)..] : normalized;
        return string.IsNullOrWhiteSpace(leaf) ? "<redacted:process-path>" : leaf;
    }

    private static (string? ArtifactDigest, string ArtifactDigestSource) ResolveArtifactDigest(string processPath)
    {
        string? configuredDigest = Environment.GetEnvironmentVariable(ArtifactDigestEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configuredDigest))
        {
            return (NormalizeSha256Digest(configuredDigest), "environment");
        }

        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath))
        {
            return (null, "unavailable");
        }

        try
        {
            using FileStream stream = File.OpenRead(processPath);
            using SHA256 sha256 = SHA256.Create();
            return ($"sha256:{Convert.ToHexString(sha256.ComputeHash(stream)).ToLowerInvariant()}", "process_path");
        }
        catch
        {
            return (null, "unavailable");
        }
    }

    private static string NormalizeSha256Digest(string value)
    {
        string trimmed = value.Trim();
        return trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? $"sha256:{trimmed[7..].Trim().ToLowerInvariant()}"
            : $"sha256:{trimmed.ToLowerInvariant()}";
    }

    private static string? ReadAssemblyMetadata(Assembly assembly, string key)
    {
        return assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))?
            .Value;
    }

    private static string ResolveChannelId(Assembly assembly)
    {
        string? overrideChannel = Environment.GetEnvironmentVariable(ReleaseChannelEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideChannel))
        {
            return overrideChannel.Trim();
        }

        return ReadAssemblyMetadata(assembly, "ChummerDesktopReleaseChannel") ?? "local";
    }

    private static string ResolveVersion(Assembly assembly)
    {
        string? overrideVersion = Environment.GetEnvironmentVariable(ReleaseVersionEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideVersion))
        {
            return overrideVersion.Trim();
        }

        string? resolved = ReadAssemblyMetadata(assembly, "ChummerDesktopReleaseVersion")
            ?? assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString();
        return string.IsNullOrWhiteSpace(resolved) ? "local-build" : resolved;
    }

    private static string ResolveReleaseVersion(Assembly assembly, string fallbackVersion)
    {
        string? overrideVersion = Environment.GetEnvironmentVariable(ReleaseVersionEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideVersion))
        {
            return overrideVersion.Trim();
        }

        string? metadataVersion = ReadAssemblyMetadata(assembly, "ChummerDesktopReleaseVersion");
        if (!string.IsNullOrWhiteSpace(metadataVersion))
        {
            return metadataVersion;
        }

        return string.IsNullOrWhiteSpace(fallbackVersion) ? "local-build" : fallbackVersion;
    }

    private static string ResolveRid()
    {
        string? overrideRid = Environment.GetEnvironmentVariable(RidEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideRid))
        {
            return overrideRid.Trim().ToLowerInvariant();
        }

        string runtimeRid = RuntimeInformation.RuntimeIdentifier?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(runtimeRid))
        {
            return runtimeRid;
        }

        return $"{DetectPlatform()}-{DetectArchitecture()}";
    }

    private static Assembly ResolveDesktopAssembly()
    {
        Assembly? entryAssembly = Assembly.GetEntryAssembly();
        if (entryAssembly is not null && !string.IsNullOrWhiteSpace(ReadAssemblyMetadata(entryAssembly, "ChummerDesktopHeadId")))
        {
            return entryAssembly;
        }

        return AppDomain.CurrentDomain.GetAssemblies()
                   .FirstOrDefault(static assembly => !string.IsNullOrWhiteSpace(
                       assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                           .FirstOrDefault(attribute => string.Equals(attribute.Key, "ChummerDesktopHeadId", StringComparison.Ordinal))?
                           .Value))
               ?? Assembly.GetExecutingAssembly();
    }

    private static string NormalizeOptional(string? value, string fallback)
    {
        string? normalized = NormalizeNullable(value);
        return string.IsNullOrWhiteSpace(normalized) ? fallback : normalized;
    }

    private static string? NormalizeNullable(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    private static string NormalizeBuildMethod(string? value)
    {
        string normalized = NormalizeOptional(value, "Priority");
        if (normalized.Equals("karma", StringComparison.OrdinalIgnoreCase))
        {
            return "Karma";
        }

        if (normalized.Equals("bp", StringComparison.OrdinalIgnoreCase))
        {
            return "BP";
        }

        // WIN-009 gen16 (T1043): the Core-authoritative Life-Modules method id
        // is "LifeModule" (CharacterCreationBuildMethods.LifeModules), which is
        // also the exact value the new-character dialog exposes; fold the
        // common plural/hyphenated spellings onto the canonical form instead of
        // passing them through and failing the dialog select.
        if (normalized.Equals("lifemodules", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("lifemodule", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("life-modules", StringComparison.OrdinalIgnoreCase))
        {
            return "LifeModule";
        }

        return normalized.Equals("priority", StringComparison.OrdinalIgnoreCase)
            ? "Priority"
            : normalized;
    }

    private static string? NormalizePriorityLetter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string normalized = value.Trim().ToUpperInvariant();
        return normalized is "A" or "B" or "C" or "D" or "E"
            ? normalized
            : null;
    }

    private static string BuildScenarioId(
        string rulesetId,
        string buildMethod,
        string? metatypeCategory,
        string? priorityHeritage,
        string? metatype,
        string? priorityTalentChoice)
    {
        List<string> parts =
        [
            NormalizeOptional(rulesetId, "sr5").ToLowerInvariant(),
            NormalizeOptional(buildMethod, "Priority").ToLowerInvariant()
        ];

        if (!string.IsNullOrWhiteSpace(metatypeCategory))
        {
            parts.Add(Slugify(metatypeCategory));
        }

        if (!string.IsNullOrWhiteSpace(priorityHeritage))
        {
            parts.Add(priorityHeritage.ToLowerInvariant());
        }

        if (!string.IsNullOrWhiteSpace(metatype))
        {
            parts.Add(Slugify(metatype));
        }

        if (!string.IsNullOrWhiteSpace(priorityTalentChoice))
        {
            parts.Add(Slugify(priorityTalentChoice));
        }

        return string.Join("-", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string Slugify(string value)
    {
        Span<char> buffer = stackalloc char[value.Length];
        int index = 0;
        bool lastWasDash = false;
        foreach (char character in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                buffer[index++] = character;
                lastWasDash = false;
                continue;
            }

            if (!lastWasDash && index > 0)
            {
                buffer[index++] = '-';
                lastWasDash = true;
            }
        }

        return new string(buffer[..index]).Trim('-');
    }

    private static void WriteJson<T>(string path, T payload)
    {
        WriteJsonAtomic(path, payload);
    }

    private static void WriteJsonAtomic<T>(string path, T payload)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("The user-journey trace output must have a parent directory.");
        RejectExistingReparsePoints(directory, "JSON artifact output directory path");
        Directory.CreateDirectory(directory);
        RejectExistingReparsePoints(directory, "JSON artifact output directory path");
        if (File.Exists(fullPath))
        {
            RejectReparsePoint(fullPath, "JSON artifact output");
        }

        string tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = new(
                       tempPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 16 * 1024,
                       FileOptions.WriteThrough))
            using (StreamWriter writer = new(
                       stream,
                       new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                       bufferSize: 4096,
                       leaveOpen: true))
            {
                writer.Write(JsonSerializer.Serialize(payload, JsonOptions));
                writer.Write(Environment.NewLine);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
    /// <summary>Gen39 T87: the gear purchase leg writes this observation when
    /// the governed route settles (or refuses) - UI-thread store read of the
    /// real dossier at the moment of writing.</summary>
    public sealed record GearPurchaseObservation(
        string WorkspaceId,
        string Config,
        string Mode,
        string ExpectedCost,
        string ObservedUnitCost,
        string ReviewSourceId,
        string ReviewOperationId,
        string ReviewDigest,
        string ReopenNuyen,
        int ReopenRows,
        int ReopenExpenses,
        int ReceiptCount,
        string OwnerStamp,
        bool Observed,
        string Details);

    /// <summary>Gen39 T87: writes the gear purchase receipt (env-gated; no-op
    /// when the receipt path is unset).</summary>
    public static void WriteGearPurchaseReceipt(GearPurchaseObservation observation)
    {
        string? path = Environment.GetEnvironmentVariable(GearPurchaseReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        try
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            };
            string json = JsonSerializer.Serialize(observation, options);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, json);
        }
        catch
        {
            // Receipt-writing is best-effort evidence; never crash the leg.
        }
    }

    /// <summary>Gen55 item 2: env var naming the JSON file where the restart
    /// balance leg writes its own receipt (distinct path from the buy leg's
    /// receipt, which it reads as input).</summary>
    public const string GearPurchaseRestartReceiptEnvironmentVariable = "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GEAR_RESTART_RECEIPT";

    /// <summary>Gen55 item 2: the restart-balance receipt uses the same
    /// GearPurchaseObservation shape; this writer honors the restart env var
    /// so the buy run's receipt file is never overwritten.</summary>
    public static void WriteGearPurchaseRestartReceipt(GearPurchaseObservation observation)
    {
        string? path = Environment.GetEnvironmentVariable(GearPurchaseRestartReceiptEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        try
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            };
            string json = JsonSerializer.Serialize(observation, options);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, json);
        }
        catch
        {
            // Receipt-writing is best-effort evidence; never crash the leg.
        }
    }

}

public sealed record DesktopMouseFirstJourneyContext(
    string HeadId,
    string Version,
    string ReleaseVersion,
    string ChannelId,
    string Platform,
    string Arch,
    string Rid,
    string HostClass,
    string ProcessPath,
    string? ArtifactDigest,
    string ArtifactDigestSource,
    string Framework,
    string OperatingSystem,
    DateTimeOffset StartedAtUtc,
    string? ReceiptPath,
    string? FailurePacketPath,
    string? ScreenshotDirectory,
    string? TracePath,
    string? UserJourneyTraceOutputPath = null,
    string? UserJourneyTesterShardId = null,
    string? UserJourneyFixShardId = null);

public sealed record DesktopMouseFirstJourneyEvidence(
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> ScreenshotPaths,
    int PointerActionCount,
    int TextEntryActionCount,
    int DirectTextMutationCount,
    bool UsedForcedComboDropdownOpen,
    bool UsedComboSelectionFallback,
    IReadOnlyList<DesktopMouseFirstJourneyObservedInputEvent> ObservedInputEvents,
    string ScenarioId,
    string? WorkspaceId,
    string? CharacterName,
    string? CharacterAlias,
    string? RulesetId,
    string BuildMethod,
    string? MetatypeCategory,
    string? PriorityHeritage,
    string? Metatype,
    string? PriorityTalent,
    string? PriorityTalentChoice,
    bool HasSavedWorkspace,
    bool AuthenticationPortalOpened,
    string? AuthenticationPortalUri,
    string? ActiveDialogId,
    IReadOnlyList<string> VerificationNotes,
    IReadOnlyList<DesktopUserJourneyWorkflowEvidence>? UserJourneyWorkflows = null);

public sealed record DesktopUserJourneyWorkflowEvidence(
    string Id,
    IReadOnlyList<string> ScreenshotPaths,
    IReadOnlyDictionary<string, bool> Assertions,
    IReadOnlyList<string>? InteractionNotes = null);

internal sealed record DesktopUserJourneyTesterTrace(
    [property: JsonPropertyName("contract_name")] string ContractName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("generated_at_utc")] DateTimeOffset GeneratedAtUtc,
    [property: JsonPropertyName("tester_shard_id")] string TesterShardId,
    [property: JsonPropertyName("fix_shard_id")] string FixShardId,
    [property: JsonPropertyName("linux_binary_under_test")] bool LinuxBinaryUnderTest,
    [property: JsonPropertyName("used_internal_apis")] bool UsedInternalApis,
    [property: JsonPropertyName("open_blocking_findings")] IReadOnlyList<string> OpenBlockingFindings,
    [property: JsonPropertyName("release_version")] string ReleaseVersion,
    [property: JsonPropertyName("release_channel")] string ReleaseChannel,
    [property: JsonPropertyName("artifact_digest")] string ArtifactDigest,
    [property: JsonPropertyName("artifact_digest_source")] string ArtifactDigestSource,
    [property: JsonPropertyName("source_mouse_receipt_name")] string SourceMouseReceiptName,
    [property: JsonPropertyName("source_mouse_receipt_path")] string SourceMouseReceiptPath,
    [property: JsonPropertyName("source_mouse_receipt_sha256")] string SourceMouseReceiptSha256,
    [property: JsonPropertyName("workflows")] IReadOnlyList<DesktopUserJourneyTraceWorkflow> Workflows);

internal sealed record DesktopUserJourneyTraceWorkflow(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("screenshots")] IReadOnlyList<string> Screenshots,
    [property: JsonPropertyName("screenshot_sha256")] IReadOnlyDictionary<string, string> ScreenshotSha256,
    [property: JsonPropertyName("assertions")] IReadOnlyDictionary<string, bool> Assertions,
    [property: JsonPropertyName("interaction_notes")] IReadOnlyList<string>? InteractionNotes);

public sealed record DesktopMouseFirstJourneyReceipt(
    string Status,
    string JourneyMode,
    string HeadId,
    string Version,
    string ReleaseVersion,
    string ChannelId,
    string Platform,
    string Arch,
    string Rid,
    string HostClass,
    string? ScenarioId,
    string ProcessPath,
    string ProcessPathDisclosure,
    string? ArtifactDigest,
    string ArtifactDigestSource,
    string Framework,
    string OperatingSystem,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    DateTimeOffset RecordedAtUtc,
    string? ScreenshotDirectory,
    string? TracePath,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> ScreenshotPaths,
    int PointerActionCount,
    int TextEntryActionCount,
    int DirectTextMutationCount,
    bool UsedForcedComboDropdownOpen,
    bool UsedComboSelectionFallback,
    IReadOnlyList<DesktopMouseFirstJourneyObservedInputEvent> ObservedInputEvents,
    string? WorkspaceId,
    string? CharacterName,
    string? CharacterAlias,
    string? RulesetId,
    string? BuildMethod,
    string? MetatypeCategory,
    string? PriorityHeritage,
    string? Metatype,
    string? PriorityTalent,
    string? PriorityTalentChoice,
    bool HasSavedWorkspace,
    bool AuthenticationPortalOpened,
    string? AuthenticationPortalUri,
    string? ActiveDialogId,
    IReadOnlyList<string> VerificationNotes,
    string? Error);

public sealed record DesktopMouseFirstJourneyFailurePacket(
    string SignalClass,
    string HeadId,
    string Platform,
    string Rid,
    string? ArtifactDigest,
    string ArtifactDigestSource,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset RecordedAtUtc,
    string? ScenarioId,
    string? BuildMethod,
    string? MetatypeCategory,
    string? PriorityHeritage,
    string? Metatype,
    string? PriorityTalent,
    string? PriorityTalentChoice,
    string Error,
    string? ActiveDialogId,
    string? WorkspaceId,
    int PointerActionCount,
    int TextEntryActionCount,
    int DirectTextMutationCount,
    bool UsedForcedComboDropdownOpen,
    bool UsedComboSelectionFallback,
    bool AuthenticationPortalOpened,
    string? AuthenticationPortalUri,
    IReadOnlyList<DesktopMouseFirstJourneyObservedInputEvent> ObservedInputEvents,
    IReadOnlyList<string> Steps);

public sealed record DesktopMouseFirstJourneyObservedInputTrace(
    string HeadId,
    string Platform,
    string Rid,
    string HostClass,
    string ProcessPath,
    string ProcessPathDisclosure,
    DateTimeOffset RecordedAtUtc,
    IReadOnlyList<DesktopMouseFirstJourneyObservedInputEvent> ObservedInputEvents);

public sealed record DesktopMouseFirstJourneyObservedInputEvent(
    string EventKind,
    string ControlType,
    string? ControlName,
    string? ControlTag,
    string? DialogId,
    DateTimeOffset RecordedAtUtc);

public sealed record DesktopMouseFirstJourneyPlan(
    string ScenarioId,
    string CharacterName,
    string CharacterAlias,
    string RulesetId,
    string BuildMethod,
    string? MetatypeCategory,
    string? PriorityHeritage,
    string? Metatype,
    string? PriorityTalent,
    string? PriorityTalentChoice);

// A settings checkpoint is not a package-consumer or cross-device acceptance receipt.
public sealed record DesktopSettingsAmendReceipt(
    string WorkspaceId, long SavedRevision, string ProfileId, string Directory,
    string CoreRuntimeSource, string CorePackageRecipe, string RuntimePackageVersion,
    string ManifestGuid, string ManifestSha256, string AmendSha256,
    string PersistedCatalogSha256, bool DurableProfileReopened,
    Chummer.Contracts.Characters.CharacterCreationPrerequisiteState? CoreBefore,
    Chummer.Contracts.Characters.CharacterCreationPrerequisiteState? CoreAfter,
    bool CoreAmendObserved, bool Passed, string Scope);
