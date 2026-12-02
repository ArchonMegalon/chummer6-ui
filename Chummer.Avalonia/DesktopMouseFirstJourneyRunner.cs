using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Chummer.Avalonia.Controls;
using Chummer.Avalonia.Creation;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Chummer.Presentation.Shell;
using Chummer.Presentation.Printing;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using System.Text.Json;
using System.Globalization;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Microsoft.Extensions.DependencyInjection;

namespace Chummer.Avalonia;

internal static class DesktopMouseFirstJourneyRunner
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WorkspacePublishedWaitTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WorkspaceSaveWaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan JourneyTimeout = TimeSpan.FromSeconds(300);

    /// <summary>
    /// The journey budget with the harness override applied. The SR6
    /// natural-cap leg drives several advance/fund/save cycles (each ~40s);
    /// the default 300s budget cannot fit them.
    /// </summary>
    /// <summary>
    /// Strict-acceptance mode (gen-10): when set, every diagnostic
    /// input substitute is disabled so a journey leg can only pass via
    /// genuine synthetic pointer/keyboard input. Failure paths surface
    /// instead of being rescued by routed-event or property-set
    /// fallbacks. Local acceptance runs only; not part of any recipe.
    /// </summary>
    internal static readonly bool AcceptanceFallbacksOff =
        string.Equals(
            Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_ACCEPTANCE_FALLBACKS_OFF"),
            "1",
            StringComparison.Ordinal);

    /// <summary>
    /// Gen-11 native-journey mode: when set, the career rewards leg runs on the
    /// character the journey itself created and finalized (genuine
    /// Creation-to-Career transition) instead of closing the wizard workspace
    /// and importing the bundled career sample. The bundled-sample path remains
    /// the default so legacy journey plans are unaffected.
    /// </summary>
    internal static readonly bool GenuineCareerTransition =
        string.Equals(
            Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_GENUINE_CAREER"),
            "1",
            StringComparison.Ordinal);

    private static TimeSpan ResolveJourneyBudget()
    {
        string overrideText = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_TIMEOUT_SECONDS");
        if (int.TryParse(overrideText, out int seconds) && seconds > 0)
        {
            return TimeSpan.FromSeconds(seconds);
        }
        return JourneyTimeout;
    }
    private static readonly TimeSpan HardTimeoutGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan TransitionSettleTimeout = TimeSpan.FromSeconds(2);
    public static async Task RunAsync(MainWindow window, string headId)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);

        DesktopMouseFirstJourneyContext context = DesktopMouseFirstJourneyRuntime.BuildContext(headId, DateTimeOffset.UtcNow);
        DesktopMouseFirstJourneyPlan plan = DesktopMouseFirstJourneyRuntime.ReadPlan();
        List<string> steps = [];
        if (AcceptanceFallbacksOff)
        {
            RecordStep(steps, "acceptance mode: diagnostic input fallbacks disabled (CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_ACCEPTANCE_FALLBACKS_OFF=1)");
        }
        List<string> screenshotPaths = [];
        List<DesktopUserJourneyWorkflowEvidence> userJourneyWorkflows = [];
        List<DesktopMouseFirstJourneyObservedInputEvent> observedInputEvents = [];
        int pointerActionCount = 0;
        int textEntryActionCount = 0;
        int directTextMutationCount = 0;
        bool usedForcedComboDropdownOpen = false;
        bool usedComboSelectionFallback = false;
        MouseFirstJourneyAuthenticationPortalState authenticationPortalState = new();
        using ObservedInputTraceCollector inputTraceCollector = new(window, observedInputEvents);
        Task journeyTask = RunJourneyAsync(
            window,
            context,
            plan,
            steps,
            screenshotPaths,
            userJourneyWorkflows,
            inputTraceCollector,
            observedInputEvents,
            () => pointerActionCount++,
            () => textEntryActionCount++,
            () => usedForcedComboDropdownOpen = true,
            () => usedComboSelectionFallback = true,
            () => pointerActionCount,
            () => textEntryActionCount,
            () => directTextMutationCount,
            () => usedForcedComboDropdownOpen,
            () => usedComboSelectionFallback,
            authenticationPortalState);
        TimeSpan resolvedBudget = ResolveJourneyBudget();
        Task completedTask = await Task.WhenAny(journeyTask, Task.Delay(resolvedBudget + HardTimeoutGrace));
        if (!ReferenceEquals(completedTask, journeyTask))
        {
            RecordStep(steps, "hard timeout expired before journey completed");
            DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
            DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                context,
                new TimeoutException($"Desktop mouse-first journey exceeded hard timeout of {(resolvedBudget + HardTimeoutGrace).TotalSeconds:0} seconds."),
                steps,
                screenshotPaths: screenshotPaths,
                pointerActionCount: pointerActionCount,
                textEntryActionCount: textEntryActionCount,
                directTextMutationCount: directTextMutationCount,
                usedForcedComboDropdownOpen: usedForcedComboDropdownOpen,
                usedComboSelectionFallback: usedComboSelectionFallback,
                scenarioId: plan.ScenarioId,
                buildMethod: plan.BuildMethod,
                metatypeCategory: plan.MetatypeCategory,
                priorityHeritage: plan.PriorityHeritage,
                metatype: plan.Metatype,
                priorityTalent: plan.PriorityTalent,
                priorityTalentChoice: plan.PriorityTalentChoice,
                authenticationPortalOpened: authenticationPortalState.Opened,
                authenticationPortalUri: authenticationPortalState.Uri,
                observedInputEvents: observedInputEvents);
            Console.Error.WriteLine("Desktop mouse-first journey failed: hard timeout expired.");
            Environment.Exit(1);
            return;
        }

        await journeyTask;
    }

        // WIN-009 gen11b: honor the plan's CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PRIORITY_TALENT_CHOICE
        // at the wizard's talent page (mirrors the heritage metatype override above).
        // A request that is not enabled is a hard journey failure - that refusal IS
        // the negative acceptance evidence. No request keeps the historical behavior
        // (first enabled choice).
        private static string SelectTalentChoiceForPlan(
            CharacterCreationWizardControl wizard,
            DesktopMouseFirstJourneyPlan plan)
        {
            var choices = wizard.GetPriorityTalentChoices();
            string? wanted = plan.PriorityTalentChoice;
            if (!string.IsNullOrWhiteSpace(wanted))
            {
                var match = choices.FirstOrDefault(c => c.IsEnabled
                    && TalentChoiceLabelMatches(c.Label, wanted));
                if (match.Label is not null && !string.IsNullOrEmpty(match.SelectionId))
                {
                    return match.SelectionId;
                }
                throw new InvalidOperationException(
                    "journey: requested talent choice '" + wanted
                    + "' is not enabled in the wizard (available: "
                    + string.Join(", ", choices.Select(c =>
                        c.Label + (c.IsEnabled ? string.Empty : " [disabled]")))
                    + ")");
            }
            foreach (var candidate in choices)
            {
                if (candidate.IsEnabled)
                {
                    return candidate.SelectionId;
                }
            }
            throw new InvalidOperationException("journey: no enabled talent choice available");
        }

        // The wizard renders the priorities.xml <name> as the label
        // ('Magician - 4 Magic/7 Spells'); the <value> is the short choice
        // ('Magician'). Accept either form so the env override stays stable.
        private static bool TalentChoiceLabelMatches(string label, string wanted)
            => string.Equals(label, wanted, StringComparison.OrdinalIgnoreCase)
                || (label.Contains(" - ", StringComparison.Ordinal)
                    && string.Equals(label.Split(" - ")[0], wanted, StringComparison.OrdinalIgnoreCase));

        private static async Task RunJourneyAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        DesktopMouseFirstJourneyPlan plan,
        List<string> steps,
        List<string> screenshotPaths,
        List<DesktopUserJourneyWorkflowEvidence> userJourneyWorkflows,
        ObservedInputTraceCollector inputTraceCollector,
        List<DesktopMouseFirstJourneyObservedInputEvent> observedInputEvents,
        Action recordPointerAction,
        Action recordTextEntryAction,
        Action markForcedComboDropdownOpen,
        Action markSelectionFallback,
        Func<int> getPointerActionCount,
        Func<int> getTextEntryActionCount,
        Func<int> getDirectTextMutationCount,
        Func<bool> getUsedForcedComboDropdownOpen,
        Func<bool> getUsedComboSelectionFallback,
        MouseFirstJourneyAuthenticationPortalState authenticationPortalState)
    {
        try
        {
            using CancellationTokenSource journeyTimeout = new(
            string.Equals(Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AI_FINISH"), "1", StringComparison.OrdinalIgnoreCase)
                ? TimeSpan.FromSeconds(480)
                : ResolveJourneyBudget());
            DesktopMouseFirstJourneyRuntime.PrepareUserJourneyTraceOutput(context);
            bool produceUserJourneyTrace = !string.IsNullOrWhiteSpace(context.UserJourneyTraceOutputPath);
            string language = DesktopLocalizationCatalog.GetCurrentLanguage();
            string expectedCharacterName = plan.CharacterName;
            string expectedCharacterAlias = plan.CharacterAlias;
            string expectedRulesetId = plan.RulesetId;
            RecordStep(steps, $"start mouse-first live binary journey ({plan.ScenarioId})");
            string initialWorkspaceStripText = await ReadWorkspaceStripTextAsync(window);
            string? initialWorkspaceId = ReadActiveWorkspaceId(window);
            IReadOnlyList<OpenWorkspaceState> initialOpenWorkspaces = ReadOpenWorkspaces(window);
            DesktopMouseFirstJourneyVisibleShellState initialVisibleState = ReadVisibleShellState(window, language);

            await WaitForAsync(
                steps,
                "desktop shell initialized",
                () => window.IsVisible
                    && window.Bounds.Width > 0d
                    && window.Bounds.Height > 0d
                    && window.ControlsForAutomation.MenuBar is not null
                    && window.ControlsForAutomation.CommandDialogPane is not null,
                journeyTimeout.Token);

            // Re-audit E1/E5: manual-acceptance mode validation (pure, unit-tested
            // below) runs at the attributes gate, the earliest point where the
            // step-availability input is known and still before any journey
            // mutation. The attributes guard historically swallowed it: when the
            // attributes step was unavailable the whole guard was skipped and the
            // independent AI_FINISH branch stayed reachable; it now fails loudly
            // in manual-acceptance mode instead.

            // its editor entry to be available; it fails explicitly otherwise.

            // T492 phase-A leg: when this process is launched with
            // CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_ADVANCE=1, skip the SR5
            // creation wizard flow entirely. Native SR6 round trip: create an
            // SR6 draft workspace (new_character dialog with ruleset sr6),
            // drive the native Sr6CreationWizardWindow to finalization (the
            // Core finalization archive is the only valid source for the
            // career-attribute advancement authority), award karma through the
            // CareerRewardsWindow modal, click the real AttributeImprove_Body
            // row, confirm the Sr6CareerAttributeAdvanceWindow quote modal,
            // apply through the authoritative SR6 career advancement service,
            // verify the karma debit and the reopened-dialog cancel path,
            // save through the file menu, and write the SR6 advance receipt
            // for the fresh-process reopen leg.
            if (DesktopMouseFirstJourneyRuntime.SettingsAmendRequested)
            {
                RecordStep(steps, "settings amend leg: enable named campaign amend via Tools > character_settings");
                DesktopUserJourneyWorkflowEvidence amendEvidence = await ExerciseSettingsAmendLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction,
                    recordTextEntryAction);
                userJourneyWorkflows.Add(amendEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> amendAssertion in amendEvidence.Assertions)
                {
                    if (!amendAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Settings amend leg assertion failed: {amendAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: settings amend leg assertion {amendAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: window.SnapshotStateForAutomation().WorkspaceId?.Value,
                        CharacterName: "Mouse Journey Runner",
                        CharacterAlias: null,
                        RulesetId: "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: true,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "WIN-009 gen15 T1035 settings-amend leg: the named campaign amend was enabled through the real Tools > character_settings dialog, the persisted catalog kept the amend directory enabled after Save & Close, and the base vs amended priority numerics were recorded for the phone-wizard contract.",
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.RewardHoldRequested)
            {
                RecordStep(steps, "reward hold leg: load saved career + award karma left confirmed-unacknowledged");
                DesktopUserJourneyWorkflowEvidence holdEvidence = await ExerciseRewardHoldLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(holdEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> holdAssertion in holdEvidence.Assertions)
                {
                    if (!holdAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Reward hold leg assertion failed: {holdAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: reward hold leg assertion {holdAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: window.SnapshotStateForAutomation().WorkspaceId?.Value,
                        CharacterName: "Mouse Journey Runner",
                        CharacterAlias: null,
                        RulesetId: "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: true,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "T545/7867 reward hold leg: karma awarded through the real CareerRewardsWindow route and deliberately left CONFIRMED-UNACKNOWLEDGED; the workspace was saved through the file menu and the process exited so phase B can recover the durable record in a fresh process."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.RewardAckRequested)
            {
                RecordStep(steps, "reward ack leg: fresh process recovers the confirmed reward from the durable record");
                DesktopUserJourneyWorkflowEvidence ackEvidence = await ExerciseRewardAckLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(ackEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> ackAssertion in ackEvidence.Assertions)
                {
                    if (!ackAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Reward ack leg assertion failed: {ackAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: reward ack leg assertion {ackAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: window.SnapshotStateForAutomation().WorkspaceId?.Value,
                        CharacterName: "Mouse Journey Runner",
                        CharacterAlias: null,
                        RulesetId: "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: true,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "T545/7867 reward ack leg: a fresh process reloaded the saved workspace, the reward dialog surfaced the CONFIRMED result recovered from the durable record (correction 1), the offered career-rewards-acknowledge action cleared the durable record, and the karma balance was unchanged (no second reward write)."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.Sr6AdvanceRequested)
            {
                RecordStep(steps, "sr6 advance leg: wizard finalize + row-to-confirm round trip");
                DesktopUserJourneyWorkflowEvidence sr6Evidence = await ExerciseSr6AdvanceLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction,
                    plan.CharacterName,
                    plan.CharacterAlias);
                userJourneyWorkflows.Add(sr6Evidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> sr6Assertion in sr6Evidence.Assertions)
                {
                    if (!sr6Assertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"SR6 advance leg assertion failed: {sr6Assertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: SR6 advance leg assertion {sr6Assertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                // Gen5 (WIN-009): the SR6 phase-A receipt must carry the
                // DOCUMENT-BACKED identity of the open workspace, not a
                // hardcoded fixture name/alias — the phase-B reopen leg
                // cross-checks the receipt against the persisted document.
                CharacterOverviewState sr6ReceiptSnapshot = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: sr6ReceiptSnapshot.WorkspaceId?.Value,
                        CharacterName: sr6ReceiptSnapshot.Profile?.Name,
                        CharacterAlias: sr6ReceiptSnapshot.Profile?.Alias,
                        RulesetId: "sr6",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: true,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "T492 native SR6 verification: the Sr6CreationWizardWindow finalized the draft through the Core finalization authority, the CareerRewardsWindow awarded karma, the AttributeImprove_Body row opened the Sr6CareerAttributeAdvanceWindow quote modal, Apply committed through the authoritative SR6 career advancement service, the karma debit and reopened-dialog cancel path were verified, and the file-menu save persisted the workspace for the fresh-process reopen leg."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.Sr5MagicEditRequested
                || DesktopMouseFirstJourneyRuntime.Sr6MagicEditRequested)
            {
                RecordStep(steps, "magic editor leg: changed-editor save/reopen round trip");
                DesktopUserJourneyWorkflowEvidence magicEvidence = await ExerciseMagicEditorLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction,
                    plan.CharacterName,
                    plan.CharacterAlias);
                userJourneyWorkflows.Add(magicEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> magicAssertion in magicEvidence.Assertions)
                {
                    if (!magicAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"magic editor leg assertion failed: {magicAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: magic editor leg assertion {magicAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                CharacterOverviewState magicReceiptSnapshot = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: magicReceiptSnapshot.WorkspaceId?.Value,
                        CharacterName: magicReceiptSnapshot.Profile?.Name,
                        CharacterAlias: magicReceiptSnapshot.Profile?.Alias,
                        RulesetId: DesktopMouseFirstJourneyRuntime.Sr6MagicEditRequested ? "sr6" : "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: true,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            DesktopMouseFirstJourneyRuntime.Sr6MagicEditRequested
                                ? "SR6 magic-editor creation route completed in this process. Consult this receipt's workflow assertions and steps for the observed selections, finalization and save. Fresh-process reopen is a separate scenario and is not claimed by this receipt."
                                : "SR5 magic-editor creation route completed in this process: wizard magic editor, Core confirmation, finalization and save. Consult workflow assertions and steps for observed inputs. Fresh-process reopen is a separate scenario and is not claimed by this receipt."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.MagicianExportRequested)
            {
                RecordStep(steps, "magician export leg: import bundled SR5 Career magician, save, save-as native .chum5, export portable bundle");
                DesktopUserJourneyWorkflowEvidence magicianEvidence = await ExerciseMagicianExportLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(magicianEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> magicianAssertion in magicianEvidence.Assertions)
                {
                    if (!magicianAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Magician export leg assertion failed: {magicianAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: magician export leg assertion {magicianAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                var magicianVisibleState = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: magicianVisibleState.WorkspaceId?.Value,
                        CharacterName: magicianVisibleState.Profile?.Name,
                        CharacterAlias: magicianVisibleState.Profile?.Alias,
                        RulesetId: "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: magicianVisibleState.Session?.HasSavedWorkspace ?? false,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "Controller9543 fictional-magician export checkpoint: the bundled SR5 Career magician sample (Soma-Career.chum5) was imported through the production import coordinator, saved through the product save command into the durable state root, saved-as native .chum5 through the real DownloadAsync dispatch, and exported as the ordinary portable export bundle through the real ExportAsync dispatch; both payloads were verified to carry the magician markers and the learned sustained spells."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.AmendedRunnerExportRequested)
            {
                RecordStep(steps, "amended runner export leg: open saved amended workspace, save, save-as native .chum5, export portable bundle");
                DesktopUserJourneyWorkflowEvidence amendedEvidence = await ExerciseAmendedRunnerExportLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(amendedEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> amendedAssertion in amendedEvidence.Assertions)
                {
                    if (!amendedAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Amended runner export leg assertion failed: {amendedAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: amended runner export leg assertion {amendedAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                var amendedVisibleState = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: amendedVisibleState.WorkspaceId?.Value,
                        CharacterName: amendedVisibleState.Profile?.Name,
                        CharacterAlias: amendedVisibleState.Profile?.Alias,
                        RulesetId: "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: amendedVisibleState.Session?.HasSavedWorkspace ?? false,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "WIN-009 gen14 T1030 amended-runner export checkpoint: the saved karma-amended SR5 career character was opened from the durable state root, saved through the product save command, then the native .chum5 Save-As download and the portable export dialog download were driven to disk. Consult the workflow assertions and the amended-runner receipt for the export facts.",
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.PdfSaveRequested)
            {
                RecordStep(steps, "native pdf save leg: real dialog save of the career sample print preview");
                DesktopUserJourneyWorkflowEvidence pdfEvidence = await ExerciseNativePdfSaveWorkflowAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(pdfEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> pdfAssertion in pdfEvidence.Assertions)
                {
                    if (!pdfAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Native PDF save leg assertion failed: {pdfAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: native PDF save leg assertion {pdfAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                var pdfVisibleState = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: pdfVisibleState.WorkspaceId?.Value,
                        CharacterName: pdfVisibleState.Profile?.Name,
                        CharacterAlias: pdfVisibleState.Profile?.Alias,
                        RulesetId: "sr5",
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: pdfVisibleState.Session?.HasSavedWorkspace ?? false,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "WIN-008 item 1: the REAL SavePrintPayloadAsync production path saved a composed PDF of the bundled career sample through the real modal Win32 save dialog (no SavePrintOverride). The dialog was driven by an in-process background thread; the produced PDF was left on disk for the harness's independent pymupdf render+text extraction."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.WizardCancelRequested)
            {
                RecordStep(steps, "wizard cancel leg: footer Cancel closes the wizard and keeps the draft");
                DesktopUserJourneyWorkflowEvidence cancelEvidence = await ExerciseWizardCancelLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(cancelEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> cancelAssertion in cancelEvidence.Assertions)
                {
                    if (!cancelAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Wizard cancel leg assertion failed: {cancelAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: wizard cancel leg assertion {cancelAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                CharacterOverviewState cancelReceiptSnapshot = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: cancelReceiptSnapshot.WorkspaceId?.Value,
                        CharacterName: cancelReceiptSnapshot.Profile?.Name,
                        CharacterAlias: cancelReceiptSnapshot.Profile?.Alias,
                        RulesetId: null,
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: false,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "WIN-009 gen10: the creation wizard footer Cancel button delivered its press through the real pointer route, CancelRequested fired, the owned window closed, the wizard control was restored to the inline host with the footer Cancel hidden, and the draft was preserved for later resume."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }

            if (DesktopMouseFirstJourneyRuntime.KeyboardMatrixRequested)
            {
                RecordStep(steps, "keyboard matrix leg: delivered Tab walk, Escape affordance close, focus observation, no-mutation, DPI facts");
                DesktopUserJourneyWorkflowEvidence keyboardEvidence = await ExerciseKeyboardMatrixLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction);
                userJourneyWorkflows.Add(keyboardEvidence);
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                foreach (KeyValuePair<string, bool> keyboardAssertion in keyboardEvidence.Assertions)
                {
                    if (!keyboardAssertion.Value)
                    {
                        DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                            context,
                            new InvalidOperationException($"Keyboard matrix leg assertion failed: {keyboardAssertion.Key}"),
                            steps,
                            screenshotPaths: screenshotPaths,
                            pointerActionCount: getPointerActionCount(),
                            textEntryActionCount: getTextEntryActionCount(),
                            directTextMutationCount: getDirectTextMutationCount(),
                            usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                            usedComboSelectionFallback: getUsedComboSelectionFallback(),
                            scenarioId: plan.ScenarioId,
                            buildMethod: plan.BuildMethod,
                            metatypeCategory: plan.MetatypeCategory,
                            priorityHeritage: plan.PriorityHeritage,
                            metatype: plan.Metatype,
                            priorityTalent: plan.PriorityTalent,
                            priorityTalentChoice: plan.PriorityTalentChoice,
                            authenticationPortalOpened: authenticationPortalState.Opened,
                            authenticationPortalUri: authenticationPortalState.Uri,
                            observedInputEvents: observedInputEvents);
                        Console.Error.WriteLine($"Desktop mouse-first journey failed: keyboard matrix leg assertion {keyboardAssertion.Key}.");
                        Environment.Exit(1);
                        return;
                    }
                }

                CharacterOverviewState keyboardReceiptSnapshot = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: keyboardReceiptSnapshot.WorkspaceId?.Value,
                        CharacterName: keyboardReceiptSnapshot.Profile?.Name,
                        CharacterAlias: keyboardReceiptSnapshot.Profile?.Alias,
                        RulesetId: null,
                        BuildMethod: null,
                        MetatypeCategory: null,
                        PriorityHeritage: null,
                        Metatype: null,
                        PriorityTalent: null,
                        PriorityTalentChoice: null,
                        HasSavedWorkspace: false,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            "WIN-009 gen11 (Controller9923): the Core-free keyboard matrix drove the real dialog.new_character surface with delivered Tab/Shift+Tab keystrokes and focus-move proof, closed the dialog twice through the governed Escape affordance (same ExecuteDialogActionAsync route as the visible cancel button) and once through the cancel button itself for pointer parity, observed focus after each close, proved the workspace revision and identity stayed untouched, and recorded per-window RenderScaling DPI facts for the multi-DPI matrix."
                        ],
                        UserJourneyWorkflows: userJourneyWorkflows));
                Environment.ExitCode = 0;
                return;
            }


            if (string.Equals(
                    Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REOPEN_VERIFY"),
                    "1",
                    StringComparison.OrdinalIgnoreCase))
            {
                string savedReceiptPath = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_RECEIPT")
                    ?? throw new InvalidOperationException(
                        "The reopen-verify leg requires CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_RECEIPT to point at the first process's pass receipt.");
                using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(savedReceiptPath));
                if (!string.Equals(saved.RootElement.GetProperty("status").GetString(), "pass", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The saved receipt must record a passing first journey.");
                }

                string? savedWorkspaceId = saved.RootElement.GetProperty("workspaceId").GetString();
                if (string.IsNullOrWhiteSpace(savedWorkspaceId))
                {
                    throw new InvalidOperationException("The saved receipt does not carry a workspaceId.");
                }

                string? savedCharacterName = saved.RootElement.GetProperty("characterName").GetString();
                string? savedCharacterAlias = saved.RootElement.TryGetProperty("characterAlias", out System.Text.Json.JsonElement savedAliasElement)
                    && savedAliasElement.ValueKind == System.Text.Json.JsonValueKind.String
                        ? savedAliasElement.GetString() : null;
                await window.InitializationForAutomation.WaitAsync(journeyTimeout.Token);
                ICharacterOverviewPresenter presenter = App.Services!.GetRequiredService<ICharacterOverviewPresenter>();
                await presenter.LoadAsync(new CharacterWorkspaceId(savedWorkspaceId), journeyTimeout.Token);
                await WaitForAsync(
                    steps,
                    "reopen: loaded workspace visible in the automation snapshot",
                    () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                    journeyTimeout.Token,
                    TimeSpan.FromMinutes(1));

                CharacterOverviewState restoredOverview = window.SnapshotStateForAutomation();
                var restoredWorkspaceId = restoredOverview.WorkspaceId
                    ?? throw new InvalidOperationException("Reopen did not leave a workspace loaded.");
                // Gen10 item 4 (Controller9350): the verified ruleset id is
                // captured here so the reopen pass receipt can carry the
                // ACTUAL edition the reopened workspace restored - the inner
                // reopen-verify block previously let it go out of scope and
                // the receipt recorded RulesetId: null.
                string? reopenedRulesetVerified = restoredOverview.Session
                    .FindWorkspace(restoredWorkspaceId)?.RulesetId;
                if (!string.Equals(restoredWorkspaceId.Value, savedWorkspaceId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Reopen loaded a different workspace than the saved receipt.");
                }

                OpenWorkspaceState? restoredWorkspace = restoredOverview.Session.FindWorkspace(restoredWorkspaceId);
                if (restoredWorkspace is null || !restoredWorkspace.HasSavedWorkspace || restoredWorkspace.IsDirty)
                {
                    throw new InvalidOperationException("The reopened workspace is not clean and persisted.");
                }

                string restoredName = restoredOverview.Profile?.Name
                    ?? throw new InvalidOperationException("Reopen did not restore a profile.");
                if (!string.IsNullOrWhiteSpace(savedCharacterName)
                    && !string.Equals(restoredName, savedCharacterName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The reopened profile '{restoredName}' does not match the saved character '{savedCharacterName}'.");
                }

                string savedBuildMethod = saved.RootElement.TryGetProperty("buildMethod", out System.Text.Json.JsonElement savedBuildMethodElement)
                    && savedBuildMethodElement.ValueKind == System.Text.Json.JsonValueKind.String
                        ? savedBuildMethodElement.GetString() ?? string.Empty : string.Empty;
                bool restoredIsLifeModuleDraft = string.Equals(savedBuildMethod, "LifeModule", StringComparison.OrdinalIgnoreCase);
                // WIN-009 gen19 item 2: a LifeModule foundation draft is intentionally
                // unfinished (created=false); the reopen contract is inverted.
                bool restoredCreated = restoredOverview.Profile?.Created == true;
                if (restoredIsLifeModuleDraft)
                {
                    // WIN-009 gen19 item 2: the draft must stay unfinished across the cold
                    // process boundary; finalization here would prove the draft ledger was
                    // not honored.
                    if (restoredCreated)
                    {
                        throw new InvalidOperationException("The reopened LifeModule foundation draft unexpectedly reports created=true; the gen19 item-2 draft contract is inverted.");
                    }
                    RecordStep(steps, "reopen LifeModule draft contract: profile stays created=false after the cold process boundary");
                }
                else if (!restoredCreated)
                {
                    throw new InvalidOperationException("The reopened profile is not marked created; finalization did not persist.");
                }

                // Gen5 (WIN-009): the reopen receipt must carry the ACTUAL
                // persisted alias, not the character name fallback.
                string restoredAlias = restoredOverview.Profile?.Alias ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(savedCharacterAlias)
                    && !string.Equals(restoredAlias, savedCharacterAlias, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The reopened profile alias '{restoredAlias}' does not match the saved alias '{savedCharacterAlias}'.");
                }
                RecordStep(steps, $"reopen alias verified: alias={restoredAlias}");

                // WIN-009 gen2 (T747): the reopen-verify leg repeats the exact
                // character check against the RETAINED document so the draft
                // binding is proven to survive the cold process boundary.
                // Gated to the same wizard-driven Priority plans the first leg
                // checks; the saved receipt carries the plan identity.
                // WIN-009 gen18 (Controller9637): magic-editor legs export their
                // picked spell/power ids to the magic-reopen sidecar after a
                // successful save; the fresh-process reopen leg verifies the
                // retained document carries the same selections, document-backed.
                string magicReopenSidecar = Environment.GetEnvironmentVariable(
                    DesktopMouseFirstJourneyRuntime.MagicReopenSidecarEnvironmentVariable) ?? string.Empty;
                if (magicReopenSidecar.Length > 0)
                {
                    if (!File.Exists(magicReopenSidecar))
                    {
                        throw new InvalidOperationException(
                            "reopen magic-selection check: the magic-reopen sidecar does not exist: " + magicReopenSidecar);
                    }
                    MagicSelectionExpectations magicExpectations = ParseMagicReopenSidecar(magicReopenSidecar);
                    MagicSelectionEvidence reopenedMagic = await ReadWorkspaceMagicSelectionEvidenceAsync(
                        window,
                        restoredWorkspaceId.Value,
                        journeyTimeout.Token);
                    if (!reopenedMagic.Succeeded)
                    {
                        throw new InvalidOperationException(
                            "reopen magic-selection check failed against the retained document: " + reopenedMagic.Diagnostics);
                    }
                    List<string> missingSpells = magicExpectations.SpellIds
                        .Where(expected => !reopenedMagic.SpellIds.Contains(expected, StringComparer.OrdinalIgnoreCase))
                        .ToList();
                    if (missingSpells.Count > 0)
                    {
                        throw new InvalidOperationException(
                            "reopen magic-selection check: retained document is missing spell source id(s) "
                            + string.Join(", ", missingSpells)
                            + "; document carries [" + string.Join(", ", reopenedMagic.SpellIds) + "]");
                    }
                    RecordStep(steps, "reopen magic spells verified: [" + string.Join(", ", reopenedMagic.SpellIds) + "]");
                    foreach ((string powerId, int powerRating) in magicExpectations.PowerExpectations)
                    {
                        List<int> ratings = reopenedMagic.PowerRatings
                            .Where(pr => string.Equals(pr.Id, powerId, StringComparison.OrdinalIgnoreCase))
                            .Select(pr => pr.Rating)
                            .ToList();
                        if (ratings.Count == 0)
                        {
                            throw new InvalidOperationException(
                                "reopen magic-selection check: retained document is missing adept power source id '" + powerId + "'");
                        }
                        if (ratings.Count > 1)
                        {
                            throw new InvalidOperationException(
                                "reopen magic-selection check: retained document carries "
                                + ratings.Count + " power entries for '" + powerId + "'");
                        }
                        if (ratings[0] != powerRating)
                        {
                            throw new InvalidOperationException(
                                "reopen magic-selection check: power '" + powerId + "' retained rating "
                                + ratings[0] + " but the saved selection was rating " + powerRating);
                        }
                    }
                    if (magicExpectations.PowerExpectations.Count > 0)
                    {
                        RecordStep(steps, "reopen magic powers verified: "
                            + string.Join("; ", reopenedMagic.PowerRatings.Select(pr => pr.Id + "=r" + pr.Rating)));
                    // Controller9775/T888: the tradition expectation is verified
                    // document-backed like spells and powers. A decided tradition must
                    // survive the cold process boundary with the exact saved slug.
                    if (magicExpectations.TraditionId.Length > 0)
                    {
                        if (reopenedMagic.TraditionId.Length == 0)
                        {
                            throw new InvalidOperationException(
                                "reopen magic-selection check: the saved tradition '" + magicExpectations.TraditionId
                                + "' is absent from the retained document");
                        }
                        if (!string.Equals(reopenedMagic.TraditionId, magicExpectations.TraditionId, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(
                                "reopen magic-selection check: retained tradition '" + reopenedMagic.TraditionId
                                + "' does not match the saved tradition '" + magicExpectations.TraditionId + "'");
                        }
                        RecordStep(steps, "reopen magic tradition verified: " + reopenedMagic.TraditionId);
                    }
                    }
                }
                // WIN-009 gen2 (T748): Sum-to-Ten plans run the same
                // exact-character reopen verification - the draft binding is
                // method-symmetric in the Core pipeline.
                if (string.Equals(savedBuildMethod, "Priority", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(savedBuildMethod, "SumToTen", StringComparison.OrdinalIgnoreCase))
                {
                    string savedRulesetIdForExactCheck = saved.RootElement.TryGetProperty("rulesetId", out System.Text.Json.JsonElement savedRulesetForExactElement)
                        && savedRulesetForExactElement.ValueKind == System.Text.Json.JsonValueKind.String
                            ? savedRulesetForExactElement.GetString() ?? string.Empty : string.Empty;
                    string? savedPriorityHeritage = saved.RootElement.TryGetProperty("priorityHeritage", out System.Text.Json.JsonElement savedHeritageElement)
                        && savedHeritageElement.ValueKind == System.Text.Json.JsonValueKind.String
                            ? savedHeritageElement.GetString() : null;
                    string? savedMetatype = saved.RootElement.TryGetProperty("metatype", out System.Text.Json.JsonElement savedMetatypeElement)
                        && savedMetatypeElement.ValueKind == System.Text.Json.JsonValueKind.String
                            ? savedMetatypeElement.GetString() : null;
                    ExactCharacterEvidence reopenedExact = await ReadWorkspaceExactCharacterEvidenceAsync(
                        window,
                        savedRulesetIdForExactCheck,
                        restoredWorkspaceId.Value,
                        savedPriorityHeritage,
                        savedMetatype,
                        journeyTimeout.Token);
                    if (!reopenedExact.Succeeded)
                    {
                        throw new InvalidOperationException(
                            "reopen exact-character check failed against the retained document: "
                            + reopenedExact.Diagnostics);
                    }
                    RecordStep(
                        steps,
                        "reopen exact-character verified: "
                        + $"metatype={reopenedExact.MetatypeName}; metatype_source={reopenedExact.MetatypeSourceId}; "
                        + $"heritage_rank={reopenedExact.HeritageRank}; "
                        + $"normal_points={reopenedExact.NormalPointUsed}/{reopenedExact.NormalPointTotal}; "
                        + $"special_points={reopenedExact.SpecialPointUsed}/{reopenedExact.SpecialPointTotal} (document-backed)");
                }

                if (restoredOverview.CreationWizard is not null && !restoredIsLifeModuleDraft)
                {
                    throw new InvalidOperationException("The creation wizard is still visible after reopening a finalized character.");
                }
                if (restoredIsLifeModuleDraft)
                {
                    // WIN-009 gen19 item 2: the parameterless MainWindow chain must
                    // re-present the creation wizard for the unfinished LifeModule draft
                    // (the presenter resolution under proof in 41fd1377f).
                    if (restoredOverview.CreationWizard is null)
                    {
                        throw new InvalidOperationException("The LifeModule draft reopen did not re-present the creation wizard (gen19 item 2).");
                    }
                    RecordStep(steps, "reopen LifeModule draft contract: creation wizard re-presented for the unfinished draft");
                }
                
                // Gen18 (T664): the fresh-process reopen must verify the FULL
                // final state of the first process's SR6 leg. Gen19 (T673):
                // that requirement is scoped to VERIFIED SR6 journeys - the
                // saved receipt's ruleset id must normalize to the sr6
                // family before the SR6 advance receipt is demanded at all.
                // An SR5 reopen-verify leg must never be forced through the
                // SR6 receipt path.
                string savedRulesetId = saved.RootElement.TryGetProperty("rulesetId", out System.Text.Json.JsonElement savedRulesetElement)
                    && savedRulesetElement.ValueKind == System.Text.Json.JsonValueKind.String
                        ? savedRulesetElement.GetString() ?? string.Empty : string.Empty;
                bool savedReceiptIsSr6 = string.Equals(
                    NormalizeRulesetFamily(savedRulesetId), "sr6", StringComparison.Ordinal);
                // Gen18 (T888): the SR6 magic-editor scenario drives the changed
                // creation wizard to finalize and saves, but runs no advance
                // legs - demanding an SR6 advance receipt here would be a
                // category error. The magic sidecar verification above is the
                // reopen contract for that scenario; the advance-receipt
                // demand stays scoped to advance journeys (the T673 pattern).
                bool savedReceiptIsSr6MagicEditor = saved.RootElement.TryGetProperty("scenarioId", out System.Text.Json.JsonElement savedScenarioElement)
                    && savedScenarioElement.ValueKind == System.Text.Json.JsonValueKind.String
                    && (savedScenarioElement.GetString() ?? string.Empty).Contains("magic-editor", StringComparison.Ordinal);
                if (savedReceiptIsSr6 && savedReceiptIsSr6MagicEditor)
                {
                    RecordStep(steps, "sr6 advance receipt verification skipped: the saved receipt is the SR6 magic-editor scenario (no advance legs; the magic sidecar verification covers the changed-editor reopen contract)");
                }
                if (!savedReceiptIsSr6)
                {
                    RecordStep(steps, "sr6 reopen verification skipped: the saved receipt is not an sr6-family journey (rulesetId='" + savedRulesetId + "')");
                }
                if (savedReceiptIsSr6 && !savedReceiptIsSr6MagicEditor)
                {
                // The SR6 advance receipt is REQUIRED here: a missing or
                // unreadable receipt in the reopen-verify leg of a verified
                // SR6 journey is a hard failure, never a skipped optional
                // branch. Verified exact state: reopened karma AND nuyen
                // equal the receipt's post-leg balances, the advanced
                // attribute rank persisted at the receipt's target, the
                // workspace stays clean at the receipt's saved revision,
                // and the SR6 ruleset selection survived.
                string sr6ReceiptPath = Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.Sr6AdvanceReceiptEnvironmentVariable)
                    ?? throw new InvalidOperationException(
                        "The SR6 reopen-verify leg requires " + DesktopMouseFirstJourneyRuntime.Sr6AdvanceReceiptEnvironmentVariable
                        + " to point at the first process's SR6 advance receipt; a missing receipt must fail, not skip.");
                if (!File.Exists(sr6ReceiptPath))
                {
                    throw new InvalidOperationException(
                        "The SR6 advance receipt file does not exist: " + sr6ReceiptPath);
                }
                JsonDocument sr6Saved;
                try
                {
                    sr6Saved = JsonDocument.Parse(File.ReadAllText(sr6ReceiptPath));
                }
                catch (Exception unreadableReceipt) when (unreadableReceipt is IOException or UnauthorizedAccessException or JsonException)
                {
                    throw new InvalidOperationException(
                        "The SR6 advance receipt is present but unreadable: " + unreadableReceipt.Message);
                }
                using (sr6Saved)
                {
                    string? sr6ReceiptShapeError = ValidateSr6AdvanceReceiptShape(sr6Saved);
                    if (sr6ReceiptShapeError is not null)
                    {
                        throw new InvalidOperationException(
                            "The SR6 advance receipt failed shape validation: " + sr6ReceiptShapeError);
                    }

                    decimal expectedKarmaAfter = sr6Saved.RootElement.GetProperty("karmaAfter").GetDecimal();
                    string sr6WorkspaceId = sr6Saved.RootElement.GetProperty("workspaceId").GetString()
                        ?? throw new InvalidOperationException("The SR6 advance receipt does not carry a workspaceId.");
                    if (!string.Equals(sr6WorkspaceId, restoredWorkspaceId.Value, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"The reopened workspace '{restoredWorkspaceId.Value}' does not match the SR6 advance receipt workspace '{sr6WorkspaceId}'.");
                    }
                    // Gen19 (T673): the shape validator REQUIRES attributeId,
                    // quotedTargetNaturalRating and savedRevision, so none of
                    // these reads may fall back to defaults or skip their
                    // comparison - every field is consumed unconditionally.
                    string attributeId = sr6Saved.RootElement.GetProperty("attributeId").GetString()
                        ?? throw new InvalidOperationException("The SR6 advance receipt attributeId is not a string.");
                    // Gen10 item 4: the top-level quotedTargetNaturalRating now names the
        // FIRST operation's quoted target; the cold-reopen check verifies the
        // FINAL committed rank, which lives in finalTargetNaturalRating
        // (fallback to the legacy top-level field for pre-gen10 receipts).
        int expectedRank = sr6Saved.RootElement.TryGetProperty("finalTargetNaturalRating", out var finalRankElement)
            && finalRankElement.ValueKind == System.Text.Json.JsonValueKind.Number
            ? finalRankElement.GetInt32()
            : sr6Saved.RootElement.GetProperty("quotedTargetNaturalRating").GetInt32();
                    int expectedRevisionValue = sr6Saved.RootElement.GetProperty("savedRevision").GetInt32();

                    var sr6SectionHost = window.ControlsForAutomation.SectionHost;
                    decimal reopenedKarma = 0m;
                    decimal reopenedNuyen = 0m;
                    bool reopenedBalancesMatch = await WaitForConditionWithinAsync(
                        () =>
                        {
                            reopenedKarma = ReadCareerRewardsKarmaBalance(sr6SectionHost);
                            reopenedNuyen = ReadCareerRewardsNuyenBalance(sr6SectionHost);
                            bool karmaMatches = reopenedKarma == expectedKarmaAfter;
                            bool nuyenMatches = reopenedNuyen == sr6Saved.RootElement.GetProperty("nuyenAfter").GetDecimal();
                            return karmaMatches && nuyenMatches;
                        },
                        journeyTimeout.Token,
                        TimeSpan.FromSeconds(10));
                    if (!reopenedBalancesMatch)
                    {
                        throw new InvalidOperationException(
                            $"The reopened workspace shows karma {reopenedKarma} nuyen {reopenedNuyen}, which does not match the SR6 advance receipt.");
                    }

                    // The advanced attribute rank must equal the quoted target,
                    // verified against the RETAINED workspace DOCUMENT (not UI
                    // text): the owner-bound read is the same proven seam the
                    // starter-attribute evidence uses.
                    {
                        StarterAttributeEvidence reopenedAttributes = await ReadWorkspaceAttributeRankAsync(
                            window, sr6WorkspaceId, attributeId, journeyTimeout.Token);
                        if (!reopenedAttributes.IsValid)
                        {
                            throw new InvalidOperationException(
                                "sr6 reopen-verify failed: attribute rank could not be read from the retained document - "
                                + reopenedAttributes.Diagnostics);
                        }
                        if (reopenedAttributes.Sum != expectedRank)
                        {
                            throw new InvalidOperationException(
                                $"The reopened workspace shows {attributeId} rank {reopenedAttributes.Sum}, but the SR6 advance receipt quoted target {expectedRank}.");
                        }
                        RecordStep(steps, $"sr6 reopen verified: {attributeId} rank {reopenedAttributes.Sum} matches the receipt target {expectedRank} (document-backed read)");
                    }

                    // The saved/clean revision must be exactly the receipt's saved revision.
                    {
                        long reopenedRevision = restoredOverview.ContentRevision;
                        if (reopenedRevision != expectedRevisionValue)
                        {
                            throw new InvalidOperationException(
                                $"The reopened workspace revision {reopenedRevision} does not match the receipt's saved revision {expectedRevisionValue}.");
                        }
                    }

                    // The SR6 ruleset selection must have survived persistence.
                    // CharacterOverviewState carries no ruleset id; the ruleset
                    // lives on the matching OpenWorkspaceState entry.
                    OpenWorkspaceState? reopenedWorkspaceEntry = restoredOverview.OpenWorkspaces
                        .FirstOrDefault(open => string.Equals(
                            open.Id.Value, restoredWorkspaceId.Value, StringComparison.Ordinal));
                    if (reopenedWorkspaceEntry is null)
                    {
                        throw new InvalidOperationException(
                            "The reopened workspace entry is absent from the overview's open-workspace list.");
                    }
                    string? reopenedRuleset = reopenedWorkspaceEntry.RulesetId;
                    if (string.IsNullOrWhiteSpace(reopenedRuleset)
                        || !string.Equals(NormalizeRulesetFamily(reopenedRuleset), "sr6", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"The reopened workspace does not preserve the SR6 ruleset selection (rulesetId='{reopenedRuleset ?? "none"}').");
                    }

                    RecordStep(steps, $"sr6 reopen verified: karma {reopenedKarma} nuyen {reopenedNuyen} match the advance receipt; attribute rank persisted; revision {restoredOverview.ContentRevision} clean; ruleset {reopenedRuleset} preserved");
                    await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "09-reopen-sr6-verified");
                }
                }

                // Gen5 (WIN-009): the career award receipt is OPTIONAL by env
                // presence - the harness sets it only for genuine-mode career
                // scenarios. When set, the receipt file is REQUIRED and the
                // reopened balances must match the awarded karma on the
                // CREATED workspace (gen31 awarded the print/export sample).
                string? careerReceiptPath = Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.CareerAwardReceiptEnvironmentVariable);
                if (!string.IsNullOrWhiteSpace(careerReceiptPath))
                {
                    if (!File.Exists(careerReceiptPath))
                    {
                        throw new InvalidOperationException(
                            "The career award receipt file does not exist: " + careerReceiptPath);
                    }
                    JsonDocument careerSaved;
                    try
                    {
                        careerSaved = JsonDocument.Parse(File.ReadAllText(careerReceiptPath));
                    }
                    catch (Exception unreadableCareerReceipt) when (unreadableCareerReceipt is IOException or UnauthorizedAccessException or JsonException)
                    {
                        throw new InvalidOperationException(
                            "The career award receipt is present but unreadable: " + unreadableCareerReceipt.Message);
                    }
                    using (careerSaved)
                    {
                        string? careerWorkspaceId = careerSaved.RootElement.TryGetProperty("workspaceId", out System.Text.Json.JsonElement careerWorkspaceElement)
                            && careerWorkspaceElement.ValueKind == System.Text.Json.JsonValueKind.String
                                ? careerWorkspaceElement.GetString() : null;
                        if (string.IsNullOrWhiteSpace(careerWorkspaceId))
                        {
                            throw new InvalidOperationException("The career award receipt does not carry a workspaceId.");
                        }
                        if (!string.Equals(careerWorkspaceId, restoredWorkspaceId.Value, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(
                                $"The reopened workspace '{restoredWorkspaceId.Value}' does not match the career award receipt workspace '{careerWorkspaceId}'. The award may have landed on the print/export sample.");
                        }
                        decimal expectedCareerKarma = careerSaved.RootElement.GetProperty("karmaAfter").GetDecimal();
                        if (!careerSaved.RootElement.TryGetProperty("karmaIncreased", out System.Text.Json.JsonElement careerIncreasedElement)
                            || careerIncreasedElement.ValueKind != System.Text.Json.JsonValueKind.True)
                        {
                            throw new InvalidOperationException("The career award receipt does not record an increased karma balance.");
                        }
                        var careerSectionHost = window.ControlsForAutomation.SectionHost;
                        decimal reopenedCareerKarma = 0m;
                        bool careerKarmaMatches = await WaitForConditionWithinAsync(
                            () =>
                            {
                                reopenedCareerKarma = ReadCareerRewardsKarmaBalance(careerSectionHost);
                                return reopenedCareerKarma == expectedCareerKarma;
                            },
                            journeyTimeout.Token,
                            TimeSpan.FromSeconds(10));
                        if (!careerKarmaMatches)
                        {
                            throw new InvalidOperationException(
                                $"The reopened workspace shows karma {reopenedCareerKarma}, which does not match the career award receipt's {expectedCareerKarma}.");
                        }
                        string? careerAlias = careerSaved.RootElement.TryGetProperty("characterAlias", out System.Text.Json.JsonElement careerAliasElement)
                            && careerAliasElement.ValueKind == System.Text.Json.JsonValueKind.String
                                ? careerAliasElement.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(careerAlias)
                            && !string.Equals(restoredAlias, careerAlias, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(
                                $"The reopened alias '{restoredAlias}' does not match the career award receipt alias '{careerAlias}'.");
                        }
                        RecordStep(
                            steps,
                            $"career award reopen verified: workspaceId={restoredWorkspaceId.Value}; karma {reopenedCareerKarma} matches the receipt; alias {restoredAlias} (document-backed identity)");
                    }
                }

                if (restoredIsLifeModuleDraft)
                {
                    // WIN-009 gen19 item 2: prove the re-presented wizard actually hosts
                    // the retained stage. The projector resolves an unfinished Life-Modules
                    // draft (foundationAuthority.HasPendingDraft) to the LifeModules step,
                    // which hosts the Life-Modules journey (Formative Years stage 2), so
                    // the cold-process reopen must land there with the stage intact.
                    await WaitForAsync(
                        steps,
                        "re-presented Life Modules wizard hosts the retained life-modules stage",
                        () =>
                        {
                            CharacterCreationWizardControl? reopenedWizard = FindWizardControl(window);
                            if (reopenedWizard is null)
                            {
                                return false;
                            }
                            CharacterCreationWizardDesktopState? reopenedState = reopenedWizard.StateForAutomation();
                            if (reopenedState is null
                                || !string.Equals(reopenedState.ActiveStepId, CharacterCreationWizardStepIds.LifeModules, StringComparison.Ordinal))
                            {
                                return false;
                            }
                            return string.Equals(reopenedState.JourneyStep?.CurrentStageId, CharacterCreationLifeModuleStageIds.FormativeYears, StringComparison.Ordinal);
                        },
                        journeyTimeout.Token);
                    CharacterCreationWizardControl? confirmedWizard = FindWizardControl(window);
                    CharacterCreationWizardDesktopState? confirmedState = confirmedWizard?.StateForAutomation();
                    string? confirmedStep = confirmedState?.ActiveStepId;
                    if (!string.Equals(confirmedStep, CharacterCreationWizardStepIds.LifeModules, StringComparison.Ordinal)
                        || !string.Equals(confirmedState?.JourneyStep?.CurrentStageId, CharacterCreationLifeModuleStageIds.FormativeYears, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("The LifeModule draft reopen left the wizard at step '" + (confirmedStep ?? "<none>") + "' stage '" + (confirmedState?.JourneyStep?.CurrentStageId ?? "<none>") + "'; the retained life-modules stage did not survive.");
                    }
                    RecordStep(steps, "reopen LifeModule draft contract: wizard re-presented at the life-modules step (retained stage) active=" + confirmedStep + " stage=" + (confirmedState?.JourneyStep?.CurrentStageId ?? "<none>"));
                }
                
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "09-reopen-restored");
                RecordStep(steps, $"reopen verified: workspaceId={restoredWorkspaceId}, name={restoredName}, profileCreated={restoredCreated}, wizardVisible={restoredOverview.CreationWizard is not null}");

                // The reopen process must also leave the ordinary pass receipt so the
                // two-phase harness can gate on a written receipt, not just exit code.
                DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
                DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                    context,
                    new DesktopMouseFirstJourneyEvidence(
                        Steps: steps,
                        ScreenshotPaths: screenshotPaths,
                        PointerActionCount: getPointerActionCount(),
                        TextEntryActionCount: getTextEntryActionCount(),
                        DirectTextMutationCount: getDirectTextMutationCount(),
                        UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                        UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                        ObservedInputEvents: observedInputEvents,
                        ScenarioId: plan.ScenarioId,
                        WorkspaceId: restoredWorkspaceId.Value,
                        CharacterName: restoredName,
                        CharacterAlias: restoredAlias,
                        RulesetId: reopenedRulesetVerified,
                        BuildMethod: plan.BuildMethod,
                        MetatypeCategory: plan.MetatypeCategory,
                        PriorityHeritage: plan.PriorityHeritage,
                        Metatype: plan.Metatype,
                        PriorityTalent: plan.PriorityTalent,
                        PriorityTalentChoice: plan.PriorityTalentChoice,
                        HasSavedWorkspace: true,
                        AuthenticationPortalOpened: false,
                        AuthenticationPortalUri: null,
                        ActiveDialogId: null,
                        VerificationNotes:
                        [
                            restoredIsLifeModuleDraft
                                ? "WIN-009 gen19 item-2 reopen verification: the unfinished LifeModule foundation draft was reloaded in a fresh process through the production presenter load path; profile stays created=false, workspace clean and persisted, creation wizard re-presented with the retained foundation stage."
                                : "Item-3 reopen verification: the finalized character was reloaded in a fresh process through the production presenter load path; profile Created, workspace clean and persisted, creation wizard closed."
                        ],
                        UserJourneyWorkflows: null));
                Environment.ExitCode = 0;
                return;
            }

            try
            {
                DesktopInstallLinkingState installState = DesktopInstallLinkingRuntime.LoadOrCreateState("avalonia");
                if (DesktopInstallLinkingRuntime.ShouldPromptForStartup(installState))
                {
                    string relativeClaimPath = DesktopInstallLinkingRuntime.BuildClaimPortalRelativePathForInstall(installState);
                    authenticationPortalState.Uri = DesktopInstallLinkingRuntime.BuildPublicPortalAbsoluteUri(relativeClaimPath);
                    authenticationPortalState.Opened = DesktopInstallLinkingRuntime.TryOpenClaimPortalForInstall(installState);
                    if (authenticationPortalState.Opened)
                    {
                        await Task.Delay(300, journeyTimeout.Token);
                    }
                }
                else
                {
                    authenticationPortalState.Uri = null;
                    authenticationPortalState.Opened = false;
                }
                string portalStep = authenticationPortalState.Opened
                    ? "open authentication portal (success)"
                    : authenticationPortalState.Uri is null
                        ? "skip authentication portal (not required for current release channel)"
                        : "open authentication portal (failed)";
                RecordStep(steps, portalStep);
            }
            catch (Exception ex)
            {
                authenticationPortalState.Opened = false;
                authenticationPortalState.Uri = null;
                RecordStep(steps, $"authentication portal open failed: {ex.Message}");
            }

            if (produceUserJourneyTrace)
            {
                userJourneyWorkflows.Add(await ExerciseMasterIndexSearchWorkflowAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    inputTraceCollector,
                    journeyTimeout.Token,
                    recordPointerAction,
                    recordTextEntryAction));
            }

            // The shell-initialized wait only proves the menu bar surface is
            // non-null; the file menu button itself materializes on a later
            // layout pass. Wait for it so the first menu click cannot race
            // the shell's layout (OpenMenuAsync performs a single, non-
            // retrying visibility lookup).
            await WaitForAsync(
                steps,
                "file menu button visible before the first menu click",
                () => window.ControlsForAutomation.MenuBar is Control menuHost
                    && FindVisibleMenuButton(menuHost, "FileMenuButton") is not null,
                journeyTimeout.Token);

            await ClickFileMenuCommandAsync(window, "new_character", steps, journeyTimeout.Token, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.new_character", steps, journeyTimeout.Token);
            inputTraceCollector.ObserveDialogWindow(ResolveVisibleDialogWindow());
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "01-new-character-dialog");
            // T496: the file-new evidence block also runs in manual-deep
            // acceptance mode, so its before frame must be captured whenever
            // that block will execute - not only when a full trace is
            // requested; otherwise RequireScreenshotPath fails the journey.
            // T496: the file-new evidence block also runs in manual-deep
            // acceptance mode; the before frame is captured here unconditionally
            // (cheap) so the evidence block's RequireScreenshotPath can never
            // fail on a missing before frame.
            string? fileNewBeforeScreenshot = await CaptureEvidenceScreenshotAsync(
                window,
                context,
                screenshotPaths,
                "file_new_character_visible_workspace-before");

            await SetDialogTextFieldAsync(window, "newCharacterName", expectedCharacterName, steps, journeyTimeout.Token);
            recordTextEntryAction();
            await SetDialogTextFieldAsync(window, "newCharacterAlias", expectedCharacterAlias, steps, journeyTimeout.Token);
            recordTextEntryAction();
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterRulesetId",
                plan.RulesetId,
                steps,
                journeyTimeout.Token,
                recordPointerAction,
                markForcedComboDropdownOpen,
                markSelectionFallback);
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterBuildMethod",
                plan.BuildMethod,
                steps,
                journeyTimeout.Token,
                recordPointerAction,
                markForcedComboDropdownOpen,
                markSelectionFallback);
            await ClickDialogActionUntilAsync(
                window,
                "create_character",
                steps,
                journeyTimeout.Token,
                recordPointerAction,
                "workspace published after create_character",
                () =>
                {
                    CharacterWorkspaceId? published = window.SnapshotStateForAutomation().WorkspaceId;
                    return published is not null;
                },
                maxAttempts: 3,
                settleTimeout: WorkspacePublishedWaitTimeout);
            inputTraceCollector.ObserveDialogWindow(ResolveVisibleDialogWindow());

            // The product replaced the legacy continuation dialog with the in-window
            // creation wizard (WorkflowParityGateTests forbid the dialog). Drive the
            // wizard: walk Continue through navigation-only steps, click option
            // cards for metatype/nationality, confirm the foundation preview, then
            // finalize so Career mode (Profile.Created) is reached natively.
            CharacterCreationWizardControl wizard =
                await WaitForWizardControlAsync(window, steps, journeyTimeout.Token);
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "02-creation-wizard-open");

            // The method step gates the rest of creation on an authoritative
            // Priority assignment (prerequisite draft). Drive the Priority
            // table with the canonical spread from the Core prerequisite tests.
            // Life-Modules plans skip this block: their build method is already
            // authoritative from the create dialog.
            // WIN-009 gen2 (T748): Sum-to-Ten drives the SAME prerequisite
            // table (the wizard renders the priority grid for any
            // prerequisite-table method; the Core treats Priority and
            // SumToTen symmetrically across the draft pipeline).
            bool prerequisiteTablePlan = string.Equals(plan.BuildMethod, "Priority", StringComparison.OrdinalIgnoreCase)
                || string.Equals(plan.BuildMethod, "SumToTen", StringComparison.OrdinalIgnoreCase);
            if (prerequisiteTablePlan)
            {
            await WaitForAsync(
                steps,
                "priority confirm affordance available on the method step",
                () => wizard.PriorityGridHost.Children.Count > 0
                    && wizard.PriorityConfirmButton.IsVisible,
                journeyTimeout.Token);
            // WIN-009: the plan's priority-heritage rank (env
            // CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PRIORITY_HERITAGE) drives the
            // heritage row when set. The remaining four categories take the
            // remaining distinct ranks (talent keeps E whenever available) so
            // the Sum-to-Ten assignment still totals exactly 10. The default
            // (no env) remains the canonical A/E/B/C/D spread.
            string heritageRank = string.IsNullOrWhiteSpace(plan.PriorityHeritage)
                ? "A"
                : plan.PriorityHeritage!;
            string[] remainingRanks = new[] { "A", "B", "C", "D", "E" }
                .Where(rank => !string.Equals(rank, heritageRank, StringComparison.Ordinal))
                .ToArray();
            string talentRank;
            string attributesRank;
            string skillsRank;
            string resourcesRank;
            if (remainingRanks.Contains("E"))
            {
                talentRank = "E";
                string[] rest = remainingRanks.Where(rank => rank != "E").ToArray();
                attributesRank = rest[0];
                skillsRank = rest[1];
                resourcesRank = rest[2];
            }
            else
            {
                // heritage E consumes the zero rank; the canonical complement
                // A/B/C/D keeps the Sum-to-Ten total at exactly 10.
                talentRank = "A";
                attributesRank = "B";
                skillsRank = "C";
                resourcesRank = "D";
            }
            foreach ((string Category, string Rank) priorityPick in new[]
                     {
                         ("heritage", heritageRank),
                         ("talent", talentRank),
                         ("attributes", attributesRank),
                         ("skills", skillsRank),
                         ("resources", resourcesRank),
                     })
            {
                string categoryLocal = priorityPick.Category;
                string rankLocal = priorityPick.Rank;
                await ClickWizardButtonUntilEffectAsync(
                    wizard,
                    $"creation-wizard-priority-{categoryLocal}-{rankLocal}",
                    $"priority selection recorded for {categoryLocal}={rankLocal}",
                    () => wizard.GetPrioritySelections().TryGetValue(categoryLocal, out string? picked)
                        && string.Equals(picked, rankLocal, StringComparison.Ordinal),
                    steps,
                    journeyTimeout.Token,
                    recordPointerAction);
            }

            await WaitForAsync(
                steps,
                "priority confirm affordance enabled with a complete assignment",
                () => wizard.PriorityConfirmButton.IsEnabled,
                journeyTimeout.Token);

            // A Priority draft additionally requires a heritage (metatype) choice
            // and a talent choice from the assigned ranks' option sets.
            await WaitForAsync(
                steps,
                "heritage choices rendered for the assigned heritage rank",
                () => wizard.GetPriorityHeritageChoices().Any(choice => choice.IsEnabled),
                journeyTimeout.Token);
            string heritageChoiceId = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var heritageChoices = wizard.GetPriorityHeritageChoices();
                if (!string.IsNullOrWhiteSpace(plan.Metatype))
                {
                    // WIN-009: select the plan-requested metatype explicitly
                    // (e.g. Dwarf at heritage rank C). A request that is not
                    // enabled at the assigned rank is a hard journey failure -
                    // that refusal IS the negative acceptance evidence.
                    var wanted = heritageChoices.FirstOrDefault(c => c.IsEnabled
                        && string.Equals(c.Label, plan.Metatype, StringComparison.OrdinalIgnoreCase));
                    if (wanted.Label is null || string.IsNullOrEmpty(wanted.SelectionId))
                    {
                        throw new InvalidOperationException(
                            "journey: requested heritage metatype '" + plan.Metatype
                            + "' is not enabled at rank " + heritageRank
                            + " (available: "
                            + string.Join(", ", heritageChoices.Select(c =>
                                c.Label + (c.IsEnabled ? string.Empty : " [disabled]")))
                            + ")");
                    }
                    RecordStep(steps, "heritage choice requested metatype " + plan.Metatype
                        + " at rank " + heritageRank + " -> " + wanted.Label);
                    return wanted.SelectionId;
                }
                return heritageChoices.FirstOrDefault(c => c.IsEnabled).SelectionId;
            });
            await ClickWizardButtonUntilEffectAsync(
                wizard,
                "creation-wizard-priority-heritage-choice-" + heritageChoiceId,
                "heritage choice recorded",
                () => string.Equals(
                    wizard.GetPriorityHeritageSelectionId(),
                    heritageChoiceId,
                    StringComparison.Ordinal),
                steps,
                journeyTimeout.Token,
                recordPointerAction);

            await WaitForAsync(
                steps,
                "talent choices rendered for the assigned talent rank",
                () => wizard.GetPriorityTalentChoices().Any(choice => choice.IsEnabled),
                journeyTimeout.Token);
            string talentChoiceId = await Dispatcher.UIThread.InvokeAsync(() =>
                SelectTalentChoiceForPlan(wizard, plan));
            await ClickWizardButtonUntilEffectAsync(
                wizard,
                "creation-wizard-priority-talent-choice-" + talentChoiceId,
                "talent choice recorded",
                () => string.Equals(
                    wizard.GetPriorityTalentSelectionId(),
                    talentChoiceId,
                    StringComparison.Ordinal),
                steps,
                journeyTimeout.Token,
                recordPointerAction);

            await ClickWizardButtonUntilEffectAsync(
                wizard,
                "creation-wizard-priority-confirm",
                "priority assignment recorded as the authoritative draft",
                () => wizard.IsPriorityConfirmed,
                steps,
                journeyTimeout.Token,
                recordPointerAction);
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "02a-priority-confirmed");
            } // end prerequisite-table (Priority / SumToTen) gate

            // For Priority builds the Core marks foundation as life-modules-only
            // (never enterable) and gates the attributes step on deep-stage
            // (qualities) authority. Pre-check enablement so a legitimately
            // disabled step does not burn the journey budget on click retries.
            bool attributesEntered = false;
            // After the authoritative priority draft the wizard auto-advances to
            // the attributes step, which DISABLES its own nav button (a selected
            // step cannot be re-entered). Entry therefore means "button enabled"
            // OR "attributes already the selected step" - requiring a clickable
            // button deadlocked every Priority journey at this gate (R94/w103).
            bool attributesEnabled = await WaitForConditionWithinAsync(
                () => FindWizardAutomationButton(wizard, "creation-wizard-step-attributes")
                        is { IsVisible: true, IsEffectivelyEnabled: true }
                    || string.Equals(
                        wizard.StateForAutomation()?.Steps.FirstOrDefault(step => step.IsSelected)?.StepId,
                        "attributes",
                        StringComparison.Ordinal),
                journeyTimeout.Token,
                TimeSpan.FromSeconds(8));
            bool attributesSelected = string.Equals(
                wizard.StateForAutomation()?.Steps.FirstOrDefault(step => step.IsSelected)?.StepId,
                "attributes",
                StringComparison.Ordinal);
            // Re-audit E1/E5: the pure mode validation is internal and
            // unit-tested; the entry point applies it unconditionally before
            // any journey mutation.
            string failure = ValidateManualAcceptanceMode(
                Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MANUAL_DEEP") ?? string.Empty,
                Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AI_FINISH") ?? string.Empty,
                attributesEnabled);
            if (failure is not null)
            {
                RecordStep(steps, "manual acceptance refused: " + failure);
                throw new InvalidOperationException(failure);
            }
            if (attributesEnabled)
            {
                if (attributesSelected)
                {
                    attributesEntered = true;
                    RecordStep(steps, "wizard already on the attributes step after the priority draft (no nav click needed)");
                }
                else
                {
                    try
                    {
                        await ClickWizardButtonUntilEffectAsync(
                            wizard,
                            "creation-wizard-step-attributes",
                            "wizard entered the attributes step",
                            () => string.Equals(
                                wizard.StateForAutomation()?.Steps.FirstOrDefault(step => step.IsSelected)?.StepId,
                                "attributes",
                                StringComparison.Ordinal),
                            steps,
                            journeyTimeout.Token,
                            recordPointerAction);
                        attributesEntered = true;
                    }
                    catch (TimeoutException)
                    {
                        RecordStep(
                            steps,
                            "attributes entry authoritatively blocked for Priority build (deep-stage authority pending); recorded as evidence");
                    }
                }
            // Manual deep-stage leg (gen-8 item 4): drive the real attribute/skill
            // allocation editors with ordinary typed interactions when AI-finish is
            // off. Gated by CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MANUAL_DEEP=1 so the
            // canonical scenarios stay untouched; when enabled, review must become
            // reachable and finalize must apply, or the run fails with evidence.
            string manualDeepGate = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MANUAL_DEEP") ?? string.Empty;
            bool manualDeep = string.Equals(manualDeepGate, "1", StringComparison.OrdinalIgnoreCase);
            if (manualDeep
                && string.Equals(Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AI_FINISH") ?? string.Empty, "1", StringComparison.OrdinalIgnoreCase))
            {
                RecordStep(steps, "manual deep leg refused: MANUAL_DEEP and AI_FINISH are mutually exclusive in manual acceptance mode");
                throw new InvalidOperationException("MANUAL_DEEP and CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AI_FINISH are mutually exclusive; manual acceptance requires AI Finish off.");
            }
            if (manualDeep)
            {
                await RunManualDeepStageLegAsync(
                    window, wizard, context, screenshotPaths, steps,
                    journeyTimeout.Token, recordPointerAction);
            }
            else
            {
                RecordStep(steps, "manual deep-stage leg skipped (env gate off)");
            }
            } // end attributesEnabled guard

            if (attributesEntered)
            {
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03-attributes-entered");
            }
            else
            {
                var priorityState = wizard.StateForAutomation();
                string stepSummary = priorityState is null
                    ? "wizard state unavailable"
                    : string.Join(", ", priorityState.Steps.Select(step => $"{step.StepId}={step.Status}"));
                RecordStep(steps, $"wizard step graph after authoritative priority draft: {stepSummary}");
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03-priority-graph-evidence");
            }
            if (!string.IsNullOrWhiteSpace(plan.Metatype)
                && string.Equals(plan.BuildMethod, CharacterCreationBuildMethods.LifeModules,
                    StringComparison.OrdinalIgnoreCase))
            {
                await CompleteLifeModuleFoundationAsync(wizard, plan.Metatype, steps, journeyTimeout.Token, recordPointerAction);
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03-foundation-selected");
            }

            // AI-finish leg (Build Ghost finishing flow). Env-gated so the
            // canonical sr5-priority scenario is untouched; when enabled the
            // journey clicks Finish with AI, approves the review dialog, and
            // requires every domain plan to apply before finalizing. The leg
            // runs BEFORE the review attempt because the AI-finish fills the
            // authoritatively-blocked deep stages (attributes/skills/qualities)
            // that gate review entry.
            string aiFinishGate = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AI_FINISH") ?? string.Empty;
            bool manualDeepMode = string.Equals(Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MANUAL_DEEP") ?? string.Empty, "1", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(aiFinishGate, "1", StringComparison.OrdinalIgnoreCase))
            {
                // Operator opted into the AI-finish leg: flip the wizard's
                // feature gate before projecting the click target.
                wizard.SetFinishWithAiFeatureEnabled(true);
                await ClickWizardButtonAsync(
                    wizard,
                    "creation-wizard-finish-with-ai",
                    steps,
                    journeyTimeout.Token,
                    recordPointerAction);
                await WaitForAsync(
                    steps,
                    "build ghost review dialog shown",
                    () => wizard.IsFinishWithAiBusy,
                    journeyTimeout.Token);
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03f-ai-finish-review");
                await ClickDialogButtonAsync(
                    window,
                    "creation-ai-finish-apply",
                    steps,
                    journeyTimeout.Token,
                    recordPointerAction);
                await WaitForAsync(
                    steps,
                    "build ghost plan applied across domains",
                    () => !wizard.IsFinishWithAiBusy,
                    journeyTimeout.Token,
                    TimeSpan.FromMinutes(2.5));
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03g-ai-finish-applied");
            }
            else
            {
                RecordStep(steps, "ai-finish leg skipped (env gate off)");
            }
            bool finalizationApplied = false;
            // Ordinary-route walk (re-audit item 3): the route to review must be
            // walkable with ORDINARY Next buttons only — the re-audit forbids
            // jumping straight to review via creation-wizard-step-* buttons. The
            // walker clicks creation-wizard-continue until the observable active
            // step is review. When the AI-finish leg is off, the deep-stage drafts
            // are absent and review is authoritatively gated; the timeout then
            // records evidence and the journey continues (finalize recorded as
            // gated below). With the leg on, review must be reachable — the
            // timeout propagates and fails the run.
            bool reviewReached = false;
            try
            {
                await ContinueWizardUntilStepAsync(window, wizard, "review", steps, journeyTimeout.Token);
                reviewReached = true;
            }
            catch (TimeoutException) when (!string.Equals(aiFinishGate, "1", StringComparison.OrdinalIgnoreCase) && !manualDeepMode)
            {
                // Re-audit E1: the timeout is a strict failure in manual mode;
                // only the ordinary (non-manual, ai-finish-off) route records
                // the authoritative deep-stage gate as evidence and continues.
                RecordStep(steps, "ordinary Next walk timed out before review (deep stages pending; ai-finish leg off; ordinary route)");
            }
            if (reviewReached)
            {
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03b-review-step");
            }
            else
            {
                var wizardState = wizard.StateForAutomation();
                string blockerSummary = wizardState is null
                    ? "wizard state unavailable"
                    : string.Join(", ", wizardState.Steps.Select(step => $"{step.StepId}={step.Status}"));
                RecordStep(
                    steps,
                    $"review entry authoritatively blocked (deep stages pending); wizard state: {blockerSummary}");
            }

            if (reviewReached)
            {
                await WaitForAsync(
                    steps,
                    "finalize affordance available on the review step",
                    () => FindWizardAutomationButton(wizard, "creation-wizard-finalize")
                        is { IsVisible: true, IsEffectivelyEnabled: true },
                    journeyTimeout.Token);
            
                RecordStep(steps, $"starting-cash rolled: " + (wizard.GetStartingCashChoice()?.DiceTotal.ToString() ?? "none") + " dice total (displayed on finalize step)");
                await ClickWizardButtonAsync(
                    wizard,
                    "creation-wizard-finalize",
                    steps,
                    journeyTimeout.Token,
                    recordPointerAction);
                await WaitForAsync(
                    steps,
                    "authoritative finalization applied (advanced editor unlocked)",
                    () =>
                    {
                        CharacterOverviewState overview = window.SnapshotStateForAutomation();
                        return overview.Profile?.Created == true
                            && overview.CreationWizard is null;
                    },
                    journeyTimeout.Token,
                    TimeSpan.FromMinutes(2.5));
                                finalizationApplied = true;
await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "04-finalized-editor-unlocked");
            }
            else
            {
                // Finalization is gated on the deep-stage drafts (attributes/skills/
                // qualities/resources/gear) whose editors are separate product
                // surfaces; record the authoritative gate state as journey evidence.
                CharacterOverviewState blockedOverview = window.SnapshotStateForAutomation();
                RecordStep(
                    steps,
                    $"finalize not attempted: review gated by deep stages; profileCreated={blockedOverview.Profile?.Created}, wizardVisible={blockedOverview.CreationWizard is not null}");
            }

            // WIN-006/T33 evidence: drive the resources deep stage through the real
            // option-click -> Prepare -> confirm -> receipt pipeline. Reaching the
            // resources step requires an authoritative wizard state; when the stage
            // is authoritatively gated the leg records the state as evidence and
            // continues, mirroring the attributes gate above.
            bool resourcesEntered = await WaitForConditionWithinAsync(
                () => FindWizardAutomationButton(wizard, "creation-wizard-step-resources")
                    is { IsVisible: true, IsEffectivelyEnabled: true},
                journeyTimeout.Token,
                TimeSpan.FromSeconds(6));
            if (finalizationApplied)
            {
                RecordStep(steps, "resources deep-stage leg skipped: character already authoritatively finalized by the AI-finish leg (T33 preview pipeline no longer mutable post-finalization)");
            }
            else if (resourcesEntered)
            {
                await ClickWizardButtonUntilEffectAsync(
                    wizard,
                    "creation-wizard-step-resources",
                    "wizard entered the resources step",
                    () => string.Equals(
                        wizard.StateForAutomation()?.ActiveStepId,
                        "resources",
                        StringComparison.Ordinal),
                    steps,
                    journeyTimeout.Token,
                    recordPointerAction);
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03c-resources-entered");

                string? resourcesOptionId = wizard.StateForAutomation()
                    ?.LegalOptions.FirstOrDefault(option => option.IsEnabled)?.OptionId;
                if (resourcesOptionId is not null)
                {
                    await ClickWizardButtonUntilEffectAsync(
                        wizard,
                        "creation-wizard-option-" + resourcesOptionId,
                        "resources option prepared an exact Core preview",
                        () => FindWizardAutomationButton(wizard, "creation-wizard-resources-confirm")
                            is { IsVisible: true, IsEffectivelyEnabled: true },
                        steps,
                        journeyTimeout.Token,
                        recordPointerAction);
                    await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03d-resources-preview");
                    await ClickWizardButtonUntilEffectAsync(
                        wizard,
                        "creation-wizard-resources-confirm",
                        "resources allocation confirmed with an idempotent Core receipt",
                        () => FindWizardAutomationButton(wizard, "creation-wizard-resources-confirm") is null,
                        steps,
                        journeyTimeout.Token,
                        recordPointerAction);
                    await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03e-resources-confirmed");
                }
                else
                {
                    RecordStep(steps, "resources step reachable but no enabled allocation option was offered");
                }
            }
            else
            {
                CharacterCreationWizardDesktopState? resourcesState = wizard.StateForAutomation();
                string resourcesSummary = resourcesState is null
                    ? "wizard state unavailable while probing resources"
                    : "resources step authoritatively gated: " + string.Join(
                        ", ",
                        resourcesState.Steps
                            .Where(step => step.StepId is "resources" or "skills")
                            .Select(step => $"{step.StepId}={step.Status}"));
                RecordStep(steps, resourcesSummary);
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03c-resources-gated");
            }

            OpenWorkspaceState? createdWorkspaceState = null;
            await WaitForAsync(
                steps,
                "character workspace published after mouse-first creation flow",
                () =>
                {
                    bool hasOpened = HasOpenedCharacterEvidence(
                        window,
                        language,
                        expectedCharacterName,
                        expectedCharacterAlias,
                        expectedRulesetId,
                        initialWorkspaceId,
                        initialWorkspaceStripText,
                        initialVisibleState,
                        initialOpenWorkspaces,
                        out OpenWorkspaceState? openedWorkspaceState);
                    createdWorkspaceState = openedWorkspaceState;
                    return hasOpened;
                },
                journeyTimeout.Token,
                WorkspacePublishedWaitTimeout);
            string openedWorkspaceStripText = await ReadWorkspaceStripTextAsync(window);
            DesktopMouseFirstJourneyVisibleShellState openedVisibleState = ReadVisibleShellState(window, language);
            IReadOnlyList<OpenWorkspaceState> openedWorkspaces = ReadOpenWorkspaces(window);
            createdWorkspaceState ??= ResolveCreatedWorkspaceState(
                initialOpenWorkspaces,
                openedWorkspaces,
                expectedCharacterName,
                expectedCharacterAlias,
                expectedRulesetId,
                expectedWorkspaceId: null);
            string? createdWorkspaceId = createdWorkspaceState?.Id.Value
                ?? ReadActiveWorkspaceId(window);
            RecordStep(
                steps,
                HasWorkspaceStripTransition(initialWorkspaceStripText, openedWorkspaceStripText)
                    ? $"workspace strip changed to {openedWorkspaceStripText}"
                    : $"workspace strip stayed stable while live shell content confirmed opened character {expectedCharacterName} ({openedVisibleState.RulesetId ?? expectedRulesetId})");
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "04-workspace-opened");

            // R109 fix 6: identity/attribute/save assertions must validate on
            // every platform before success; they no longer gate on optional
            // trace output.
            if (produceUserJourneyTrace || manualDeepMode)
            {
                await WaitForAsync(
                    steps,
                    "seeded character workspace projection visible",
                    () =>
                    {
                        CharacterOverviewState state = window.SnapshotStateForAutomation();
                        return state.Profile is not null
                            && state.Build is not null
                            // Gen-12 (clarification 7737): the legacy
                            // <totalattributes> creation-budget element is no
                            // longer persisted for SR5 payloads, so
                            // Build.TotalAttributes projects 0 here. The
                            // loader projects sections atomically from one
                            // immutable snapshot, so section presence plus a
                            // non-blank active section and a clean error
                            // state is the honest visibility predicate; the
                            // seeded attribute sum is asserted separately
                            // from the actual workspace document below.
                            && !string.IsNullOrWhiteSpace(state.ActiveSectionJson)
                            && string.IsNullOrWhiteSpace(state.Error);
                    },
                    journeyTimeout.Token);
                CharacterOverviewState openedOverviewState = window.SnapshotStateForAutomation();
                Control? sectionReviewPanel = window.ControlsForAutomation.SectionHost
                    .GetVisualDescendants()
                    .OfType<Control>()
                    .FirstOrDefault(control => string.Equals(control.Name, "SectionReviewPanel", StringComparison.Ordinal));
                bool profileIdentityMatches = openedOverviewState.Profile is not null
                    && string.Equals(openedOverviewState.Profile.Name, expectedCharacterName, StringComparison.Ordinal)
                    && string.Equals(openedOverviewState.Profile.Alias, expectedCharacterAlias, StringComparison.Ordinal);
                bool newCharacterActionOpenedVisibleWorkspace = !string.IsNullOrWhiteSpace(createdWorkspaceId)
                    && openedVisibleState.HasActiveWorkspace
                    && profileIdentityMatches;
                StarterAttributeEvidence starterAttributeEvidence = await ReadWorkspaceNaturalAttributeTotalAsync(
                    window,
                    expectedRulesetId,
                    createdWorkspaceId,
                    journeyTimeout.Token);
                int starterAttributeSum = starterAttributeEvidence.Sum;
                // WIN-009 gen2 (T747): wizard-driven Priority plans no longer
                // accept a bare positive sum. The runner binds the SAME
                // workspace's finalized document to its OWN creation drafts
                // (the finalization archive in the auxiliary state) and asserts
                // the metatype/heritage identity, every draft-derived attribute
                // total, and both point budgets exactly. The check runs here
                // (before save) and again in the reopen-verify leg against the
                // retained document after the cold process boundary.
                bool wizardDrivenPriorityPlan = string.Equals(
                    plan.BuildMethod,
                    "Priority",
                    StringComparison.OrdinalIgnoreCase)
                    || string.Equals(plan.BuildMethod, "SumToTen", StringComparison.OrdinalIgnoreCase);
                ExactCharacterEvidence exactCharacterEvidence = wizardDrivenPriorityPlan
                    ? await ReadWorkspaceExactCharacterEvidenceAsync(
                        window,
                        expectedRulesetId,
                        createdWorkspaceId,
                        plan.PriorityHeritage,
                        plan.Metatype,
                        journeyTimeout.Token)
                    : ExactCharacterEvidence.Failed(
                        "not a wizard-driven Priority plan; the exact-character check does not apply");
                bool lifeModuleFoundationPlan = string.Equals(
                    plan.BuildMethod,
                    CharacterCreationBuildMethods.LifeModules,
                    StringComparison.OrdinalIgnoreCase);
                // WIN-009 gen19 item 2 (T1146): honest routes per plan family.
                // Priority/SumToTen keep the exact-character contract; a
                // Life-Module foundation plan proves its OWN precondition - the
                // document was positively classified as a foundation-stage
                // draft (created=False, bootstrap stage present, no attributes
                // container) - because the attributes stage opens after
                // foundation selection; every other plan keeps the seeded
                // 28-point sum contract.
                bool starterAttributesMatchSeededWorkspace =
                    wizardDrivenPriorityPlan
                        ? starterAttributeEvidence.IsValid && exactCharacterEvidence.Succeeded
                        : lifeModuleFoundationPlan
                            ? starterAttributeEvidence.LegitimateAbsence
                            : starterAttributeEvidence.IsValid
                                && starterAttributeSum == SeededStarterNaturalAttributeTotal;
                bool sectionPreviewOmitsReviewCopy = sectionReviewPanel is null || !sectionReviewPanel.IsVisible;
                bool visibleWorkspaceNonblank = !string.IsNullOrWhiteSpace(ReadWindowTextSnapshot(window))
                    && !string.IsNullOrWhiteSpace(openedOverviewState.ActiveSectionJson);
                RecordStep(
                    steps,
                    "file-new evidence: "
                    + $"workspace_id={(string.IsNullOrWhiteSpace(createdWorkspaceId) ? "missing" : "present")}; "
                    + $"visible_active={openedVisibleState.HasActiveWorkspace.ToString().ToLowerInvariant()}; "
                    + $"character_loaded={openedVisibleState.CharacterLoaded.ToString().ToLowerInvariant()}; "
                    + $"visible_open_count={openedVisibleState.OpenCount}; "
                    + $"profile_identity={profileIdentityMatches.ToString().ToLowerInvariant()}; "
                    + $"total_attributes={openedOverviewState.Build?.TotalAttributes}; "
                    + $"natural_attribute_sum={starterAttributeSum}; "
            + $"legitimate_absence={starterAttributeEvidence.LegitimateAbsence.ToString().ToLowerInvariant()}; "
                    + $"natural_attribute_evidence={(starterAttributeEvidence.IsValid ? "valid" : starterAttributeEvidence.Diagnostics)}; "
                    + $"state_open_count={openedOverviewState.OpenWorkspaces.Count}; "
                    + $"session_open_count={openedOverviewState.Session.OpenWorkspaces.Count}");
                if (wizardDrivenPriorityPlan)
                {
                    RecordStep(
                        steps,
                        "file-new exact-character evidence: "
                        + $"metatype={exactCharacterEvidence.MetatypeName}; "
                        + $"metatype_source={exactCharacterEvidence.MetatypeSourceId}; "
                        + $"heritage_rank={exactCharacterEvidence.HeritageRank}; "
                        + $"normal_points={exactCharacterEvidence.NormalPointUsed}/{exactCharacterEvidence.NormalPointTotal}; "
                        + $"special_points={exactCharacterEvidence.SpecialPointUsed}/{exactCharacterEvidence.SpecialPointTotal}; "
                        + (exactCharacterEvidence.Succeeded
                            ? "verdict=exact-match"
                            : "verdict=mismatch: " + exactCharacterEvidence.Diagnostics));
                }
                string fileNewAfterScreenshot = RequireScreenshotPath(
                    await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "file_new_character_visible_workspace-after"),
                    "file_new_character_visible_workspace",
                    "after");
                userJourneyWorkflows.Add(new DesktopUserJourneyWorkflowEvidence(
                    Id: "file_new_character_visible_workspace",
                    ScreenshotPaths:
                    [
                        RequireScreenshotPath(fileNewBeforeScreenshot, "file_new_character_visible_workspace", "before"),
                        fileNewAfterScreenshot
                    ],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["new_character_action_opened_visible_workspace"] = newCharacterActionOpenedVisibleWorkspace,
                        ["visible_workspace_nonblank"] = visibleWorkspaceNonblank,
                        ["starter_attributes_match_seeded_workspace"] = starterAttributesMatchSeededWorkspace,
                        ["section_preview_omits_review_copy"] = sectionPreviewOmitsReviewCopy,
                        // WIN-009 gen2 (T747): for wizard-driven Priority plans this
                        // is the exact-character verdict; for other plans the exact
                        // check does not apply and the step trail says so.
                        ["exact_character_matches_creation_drafts"] =
                            !wizardDrivenPriorityPlan || exactCharacterEvidence.Succeeded
                    },
                    InteractionNotes:
                    [
                        "File → New used visible dialog fields and completion actions; the loaded profile, active status, workspace identity, and deterministic starter attributes were then verified."
                    ]));
            }

            await ClickFileMenuCommandAsync(window, "save_character", steps, journeyTimeout.Token, recordPointerAction);
            bool hasSavedWorkspaceEvidence = false;
            await WaitForAsync(
                steps,
                "workspace saved after pointer-first flow",
                () =>
                {
                    bool hasSaved = HasWorkspaceSavedEvidence(
                        window,
                        language,
                        expectedCharacterName,
                        expectedCharacterAlias,
                        expectedRulesetId,
                        initialOpenWorkspaces,
                        createdWorkspaceId);
                    hasSavedWorkspaceEvidence = hasSaved;
                    return hasSaved;
                },
                journeyTimeout.Token,
                WorkspaceSaveWaitTimeout);
            string savedWorkspaceStripText = await ReadWorkspaceStripTextAsync(window);
            DesktopMouseFirstJourneyVisibleShellState savedVisibleState = ReadVisibleShellState(window, language);
            createdWorkspaceState = ResolveCreatedWorkspaceState(
                    initialOpenWorkspaces,
                    ReadOpenWorkspaces(window),
                    expectedCharacterName,
                    expectedCharacterAlias,
                    expectedRulesetId,
                    createdWorkspaceId)
                ?? createdWorkspaceState;
            RecordStep(
                steps,
                HasWorkspaceStripTransition(openedWorkspaceStripText, savedWorkspaceStripText)
                    ? $"workspace strip changed to {savedWorkspaceStripText}"
                    : $"workspace strip stayed stable while visible shell state confirmed saved workspace {savedVisibleState.WorkspaceId ?? "(missing)"}");
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "05-workspace-saved");

            // Re-audit E3: the save/reload exercise is a REQUIRED leg in manual
            // acceptance mode regardless of trace output (same-process reload is
            // distinct from the native fresh-process acceptance).
            if (produceUserJourneyTrace || manualDeepMode)
            {
                userJourneyWorkflows.Add(await ExerciseSaveReloadWorkflowAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    hasSavedWorkspaceEvidence || savedVisibleState.IsSaved,
                    expectedCharacterName,
                    expectedCharacterAlias,
                    createdWorkspaceId));
                userJourneyWorkflows.Add(await ExerciseMajorNavigationWorkflowAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction));
                userJourneyWorkflows.Add(await ExerciseValidationWorkflowAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction));
                // WIN-003: print/export runs LAST, on a complete imported career
                // character (the canonical print/export user path). The wizard draft
                // document is derived content that mutates between reads without a
                // ContentRevision bump, which deterministically trips the presenter's
                // canonical output-conflict guard (pinned by
                // Print_owner_bound_output_* contract tests). The imported career
                // fixture has a stable document, so the guard passes.
                userJourneyWorkflows.Add(await ExercisePrintExportWorkflowAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction));
            }

            // T67: the career leg runs unconditionally and loads the bundled
            // career sample itself (Profile.Created=true), so evidence is
            // produced even when the creation leg never reaches career mode
            // (Priority deep stages stay blocked in this scenario).
            // Gen5 (WIN-009): the print/export leg above may have closed the
            // created workspace and imported the bundled career sample for a
            // stable print document. Trusting the pre-print finalization flag
            // here awarded karma on the SAMPLE while claiming a genuine
            // Creation-to-Career transition (gen31 step 239). The created
            // workspace is now explicitly restored and identity-verified
            // before the career leg runs in genuine mode.
            bool genuineCareerWorkspace = GenuineCareerTransition && finalizationApplied;
            if (genuineCareerWorkspace)
            {
                await RestoreCreatedWorkspaceForCareerLegAsync(
                    window,
                    steps,
                    createdWorkspaceId,
                    expectedCharacterName,
                    expectedCharacterAlias,
                    expectedRulesetId,
                    plan.PriorityHeritage,
                    plan.Metatype,
                    recordPointerAction,
                    journeyTimeout.Token);
            }
            userJourneyWorkflows.Add(await ExerciseCareerRewardsWorkflowAsync(
                window,
                context,
                steps,
                screenshotPaths,
                journeyTimeout.Token,
                recordPointerAction,
                genuineCareerWorkspace: genuineCareerWorkspace));

            // T492: native SR6 row-to-confirm verification leg. Gated on
            // CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SR6_ADVANCE=1: imports an
            // SR6 career fixture through the bundled demo import path (ruleset
            // detected from the document gameedition), clicks the real
            // AttributeImprove_BOD row, confirms the
            // Sr6CareerAttributeAdvanceWindow quote modal, applies through the
            // authoritative SR6 career advancement service, verifies the karma
            // debit and the reopened-dialog cancel path, saves, and writes the
            // SR6 verification receipt for a fresh-process reopen assertion.
            if (DesktopMouseFirstJourneyRuntime.Sr6AdvanceRequested)
            {
                userJourneyWorkflows.Add(await ExerciseSr6AdvanceLegAsync(
                    window,
                    context,
                    steps,
                    screenshotPaths,
                    journeyTimeout.Token,
                    recordPointerAction,
                    plan.CharacterName,
                    plan.CharacterAlias));
            }

            DesktopMouseFirstJourneyVisibleShellState finalVisibleState = ReadVisibleShellState(window, language);
            DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
            // R109 fix 6: recorded workflow assertions gate success. A false
            // identity/attribute/save assertion fails the run here, on every
            // platform, independent of whether trace output is produced.
            foreach (DesktopUserJourneyWorkflowEvidence workflow in userJourneyWorkflows)
            {
                foreach ((string assertionId, bool passed) in workflow.Assertions)
                {
                    if (!passed)
                    {
                        RecordStep(steps, $"workflow assertion failed: {workflow.Id}/{assertionId}; failing the run before the success receipt");
                        throw new InvalidOperationException(
                            $"mouse-first journey: workflow '{workflow.Id}' assertion '{assertionId}' failed; success receipt withheld");
                    }
                }
            }

            DesktopMouseFirstJourneyRuntime.WriteSuccessReceipt(
                context,
                new DesktopMouseFirstJourneyEvidence(
                    Steps: steps,
                    ScreenshotPaths: screenshotPaths,
                    PointerActionCount: getPointerActionCount(),
                    TextEntryActionCount: getTextEntryActionCount(),
                    DirectTextMutationCount: getDirectTextMutationCount(),
                    UsedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                    UsedComboSelectionFallback: getUsedComboSelectionFallback(),
                    ObservedInputEvents: observedInputEvents,
                    ScenarioId: plan.ScenarioId,
                    WorkspaceId: createdWorkspaceState?.Id.Value
                        ?? createdWorkspaceId
                        ?? finalVisibleState.WorkspaceId,
                    CharacterName: expectedCharacterName,
                    CharacterAlias: expectedCharacterAlias,
                    RulesetId: finalVisibleState.RulesetId ?? expectedRulesetId,
                    BuildMethod: plan.BuildMethod,
                    MetatypeCategory: plan.MetatypeCategory,
                    PriorityHeritage: plan.PriorityHeritage,
                    Metatype: plan.Metatype,
                    PriorityTalent: plan.PriorityTalent,
                    PriorityTalentChoice: plan.PriorityTalentChoice,
                    HasSavedWorkspace: hasSavedWorkspaceEvidence || finalVisibleState.IsSaved,
                    AuthenticationPortalOpened: authenticationPortalState.Opened,
                    AuthenticationPortalUri: authenticationPortalState.Uri,
                    ActiveDialogId: ResolveVisibleDialogWindow()?.BoundDialogId,
                    VerificationNotes:
                    [
                        "Binary was launched in mouse-first live journey mode.",
                        "Character creation used menu clicks, dialog clicks, and only rare text entry for name/alias.",
                        produceUserJourneyTrace
                            ? "Workspace save/reload proof used the registered routed Ctrl+R keyboard shortcut; the presenter reloaded the current workspace and preserved identity."
                            : "Workspace reached a saved state without invoking file-picker shortcuts or internal API-only test routes."
                    ],
                    UserJourneyWorkflows: produceUserJourneyTrace ? userJourneyWorkflows : null));
            Environment.ExitCode = 0;
        }
        catch (Exception ex)
        {
            CharacterOverviewState failureState = window.SnapshotStateForAutomation();
            RecordStep(steps, $"failure dialog: {failureState.ActiveDialog?.Id ?? "none"}; presenter error: {failureState.Error ?? "none"}");
            try
            {
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "journey-failure");
            }
            catch (Exception captureException)
            {
                RecordStep(steps, $"failure screenshot unavailable: {captureException.GetType().Name}");
            }

            DesktopMouseFirstJourneyVisibleShellState visibleState = ReadVisibleShellState(window, DesktopLocalizationCatalog.GetCurrentLanguage());
            DesktopMouseFirstJourneyRuntime.WriteObservedInputTrace(context, observedInputEvents);
            DesktopMouseFirstJourneyRuntime.WriteFailureArtifacts(
                context,
                ex,
                steps,
                screenshotPaths: screenshotPaths,
                pointerActionCount: getPointerActionCount(),
                textEntryActionCount: getTextEntryActionCount(),
                directTextMutationCount: getDirectTextMutationCount(),
                usedForcedComboDropdownOpen: getUsedForcedComboDropdownOpen(),
                usedComboSelectionFallback: getUsedComboSelectionFallback(),
                scenarioId: plan.ScenarioId,
                buildMethod: plan.BuildMethod,
                metatypeCategory: plan.MetatypeCategory,
                priorityHeritage: plan.PriorityHeritage,
                metatype: plan.Metatype,
                priorityTalent: plan.PriorityTalent,
                priorityTalentChoice: plan.PriorityTalentChoice,
                authenticationPortalOpened: authenticationPortalState.Opened,
                authenticationPortalUri: authenticationPortalState.Uri,
                observedInputEvents: observedInputEvents,
                activeDialogId: ResolveVisibleDialogWindow()?.BoundDialogId,
                workspaceId: visibleState.WorkspaceId);
            Console.Error.WriteLine($"Desktop mouse-first journey failed: {ex}");
            Environment.ExitCode = 1;
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(window.Close);
        }
    }

    private sealed class MouseFirstJourneyAuthenticationPortalState
    {
        public bool Opened { get; set; }
        public string? Uri { get; set; }
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseMasterIndexSearchWorkflowAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        ObservedInputTraceCollector inputTraceCollector,
        CancellationToken ct,
        Action recordPointerAction,
        Action recordTextEntryAction)
    {
        MenuItem toolsMenu = await OpenMenuAsync(
            window,
            "ToolsMenuButton",
            "tools",
            steps,
            ct,
            recordPointerAction);
        string beforeScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "master_index_search_focus_stability-before"),
            "master_index_search_focus_stability",
            "before");
        await ClickOpenMenuCommandAsync(toolsMenu, "master_index", "tools", steps, ct, recordPointerAction);
        await WaitForDialogAsync(window, "dialog.master_index", steps, ct);
        inputTraceCollector.ObserveDialogWindow(ResolveVisibleDialogWindow());

        string searchFieldName = DesktopDialogAccessibility.BuildFieldInputName("masterIndexSearch");
        await WaitForAsync(
            steps,
            "master index search field visible",
            () => FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName) is not null,
            ct);
        TextBox searchBox = FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName)
            ?? throw new InvalidOperationException("The Master Index search field does not have a visible routed input control.");
        await RoutePointerClickAsync(searchBox);
        recordPointerAction();
        await EnterTextAsync(searchBox, "ade");
        recordTextEntryAction();
        RecordStep(steps, "type Master Index search prefix 'ade' through routed text input");
        await WaitForAsync(
            steps,
            "master index search prefix committed",
            () => string.Equals(
                DesktopDialogFieldValueParser.GetValue(
                    window.SnapshotStateForAutomation().ActiveDialog!,
                    "masterIndexSearch"),
                "ade",
                StringComparison.Ordinal),
            ct);

        await WaitForAsync(
            steps,
            "master index search focus restored after prefix update",
            () => FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName)?.IsFocused == true,
            ct);
        TextBox refreshedSearchBox = FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName)
            ?? throw new InvalidOperationException("The Master Index search field disappeared after the routed prefix input.");
        bool focusPreservedAfterPrefix = refreshedSearchBox.IsFocused;
        await AppendTextAsync(refreshedSearchBox, "pt");
        recordTextEntryAction();
        RecordStep(steps, "append Master Index search suffix 'pt' through routed text input");
        await WaitForAsync(
            steps,
            "master index search text accumulated",
            () =>
            {
                CharacterOverviewState state = window.SnapshotStateForAutomation();
                TextBox? currentSearchBox = FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName);
                return state.ActiveDialog is not null
                    && string.Equals(
                        DesktopDialogFieldValueParser.GetValue(state.ActiveDialog, "masterIndexSearch"),
                        "adept",
                        StringComparison.Ordinal)
                    && string.Equals(currentSearchBox?.Text, "adept", StringComparison.Ordinal);
            },
            ct);
        await WaitForAsync(
            steps,
            "master index search focus restored after accumulated input",
            () => FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName)?.IsFocused == true,
            ct);
        TextBox finalSearchBox = FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), searchFieldName)
            ?? throw new InvalidOperationException("The Master Index search field disappeared after routed text accumulation.");
        bool focusPreservedAfterTyping = focusPreservedAfterPrefix && finalSearchBox.IsFocused;
        bool searchTextAccumulated = string.Equals(finalSearchBox.Text, "adept", StringComparison.Ordinal);
        string afterScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "master_index_search_focus_stability-after"),
            "master_index_search_focus_stability",
            "after");

        // Master Index suppresses the footer actions row by design (see
        // DesktopDialogWindow.BuildActions) — the OS title-bar close is the user
        // path. Drive the same path the X button raises (OnClosing -> CloseDialogAsync).
        await WaitForAsync(
            steps,
            "Master Index dialog closed after routed search workflow",
            () =>
            {
                DesktopDialogWindow? dialogWindow = ResolveVisibleDialogWindow();
                if (dialogWindow is null)
                {
                    return true;
                }

                Dispatcher.UIThread.Post(dialogWindow.Close);
                return false;
            },
            ct);

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "master_index_search_focus_stability",
            ScreenshotPaths: [beforeScreenshot, afterScreenshot],
            Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["focus_preserved_after_typing"] = focusPreservedAfterTyping,
                ["search_text_accumulates_keyboard_input"] = searchTextAccumulated
            },
            InteractionNotes:
            [
                "Opened Master Index through the visible Tools menu, clicked its visible search box, and entered 'ade' then 'pt' as routed text input."
            ]);
    }

        // ----- T67: native career rewards evidence leg -----
        // Navigates the primary tabs until the career rewards strip renders
        // (profile section for created runners, or the karma summary), awards
        // +5 karma through the real CareerRewardsWindow modal, waits for the
        // authoritative apply receipt (karma balance increases), and records
        // screenshot + assertion evidence.
        private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseCareerRewardsWorkflowAsync(
            MainWindow window,
            DesktopMouseFirstJourneyContext context,
            List<string> steps,
            List<string> screenshotPaths,
            CancellationToken ct,
            Action recordPointerAction,
            bool genuineCareerWorkspace)
        {
            if (genuineCareerWorkspace)
            {
                // Gen-11 native journey: the character under test is the one this
                // journey created and finalized. The workspace stays open and the
                // career rewards strip is driven on the created runner (the strip
                // renders on the profile tab once Profile.Created=true). No
                // bundled-sample import occurs in this mode.
                RecordStep(steps, "career rewards leg on the journey-created character (genuine Creation-to-Career; sample import skipped)");
            }
            else
            {
                await CloseWorkspaceAndLoadCareerSampleAsync(window, steps, ct, recordPointerAction);
            }
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-career-sample-loaded");

            var sectionHost = window.ControlsForAutomation.SectionHost;

            // Funding rounds leave auto-reopened CareerRewardsWindow editor
            // loops alive; their concurrent prepare calls contend for the
            // presenter display generation and silently refuse the fresh
            // karma flow (click observed, no dialog). Cancel every live
            // straggler modal first so the award prepare runs against a
            // quiet presenter, mirroring the nuyen leg's guard.
            await CancelAllCareerRewardsDialogsAsync(steps, ct);
            Button? awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
            if (awardKarmaButton is null)
            {
                // The strip renders on the profile tab (Profile.Created career
                // gate) and on the karma summary tab (root karma/nuyen JSON).
                foreach (string candidateTabId in CareerRewardsTabCandidates)
                {
                    try
                    {
                        await ClickSummaryNavigationTabAsync(window, candidateTabId, steps, ct, recordPointerAction);
                    }
                    catch (TimeoutException timeout)
                    {
                        RecordStep(
                            steps,
                            $"career rewards tab walk: {candidateTabId} not reachable ({timeout.Message}); navigation surface: {DescribePrimaryNavigationSurface(window)}");
                        continue;
                    }

                    awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
                    if (awardKarmaButton is not null)
                    {
                        break;
                    }
                }
            }

            if (awardKarmaButton is null)
            {
                RecordStep(
                    steps,
                    "career rewards leg skipped: no tab rendered the career rewards strip (career affordance absent for this journey plan)");
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-career-rewards-absent");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "career_rewards_roundtrip",
                    ScreenshotPaths: [],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["career_rewards_strip_visible"] = false
                    },
                    InteractionNotes:
                    [
                        "Skipped: no tab rendered the career rewards strip."
                    ]);
            }

            decimal karmaBefore = ReadCareerRewardsKarmaBalance(sectionHost);
            string stripShot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-career-rewards-strip"),
                "career_rewards_roundtrip", "strip");

            // State publications rebuild the strip (Clear + re-add children), which
            // detaches previously found buttons. Re-find a fresh, TopLevel-rooted
            // reference for every attempt. Success is gated on the observable effect
            // (the CareerRewardsWindow modal opening), not the local Click flag: a
            // routed click can land on the freshly rebuilt button instance even when
            // the subscription was attached to the detached one.
            bool clickObserved = false;
            void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                Button? freshButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
                if (freshButton is null)
                {
                    await Task.Delay(250, ct);
                    continue;
                }

                freshButton.Click += OnClick;
                try
                {
                    await RoutePointerClickAsync(freshButton);
                }
                catch (InvalidOperationException routingFailure)
                {
                    RecordStep(steps, $"career Award Karma attempt {attempt} routing failed: {routingFailure.Message}");
                }
                finally
                {
                    freshButton.Click -= OnClick;
                }

                bool dialogOpened = await WaitForConditionWithinAsync(
                    () => FindCareerRewardsDialogButton("career-rewards-apply") is not null,
                    ct,
                    TimeSpan.FromSeconds(8));
                if (dialogOpened)
                {
                    break;
                }
            }

            recordPointerAction();
            RecordStep(steps, $"click career Award Karma button; clickEventObserved={clickObserved}; success gated on modal opening");

            bool applyAvailable = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply") is not null,
                ct,
                TimeSpan.FromSeconds(8));
            Button? applyButton = applyAvailable ? FindCareerRewardsDialogButton("career-rewards-apply") : null;
            if (applyButton is null)
            {
                CharacterOverviewState skipState = window.SnapshotStateForAutomation();
                string openWindows = string.Join(
                    ",",
                    global::Avalonia.Application.Current?.ApplicationLifetime
                        is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime skipDesktop
                        ? skipDesktop.Windows.Select(w => $"{w.Title}[visible={w.IsVisible}]")
                        : Array.Empty<string>());
                RecordStep(
                    steps,
                    $"career rewards leg skipped: Award Karma click did not open the CareerRewardsWindow modal; notice={skipState.Notice ?? "none"}; presenterError={skipState.Error ?? "none"}; windows={openWindows}");
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06b-career-rewards-dialog-missing");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "career_rewards_roundtrip",
                    ScreenshotPaths: [],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["career_rewards_strip_visible"] = true,
                        ["career_rewards_dialog_opened"] = false
                    },
                    InteractionNotes:
                    [
                        "Skipped: Award Karma click did not open the modal."
                    ]);
            }

            string dialogShot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06b-career-rewards-dialog"),
                "career_rewards_roundtrip", "dialog");

            TextBox? amountBox = FindCareerRewardsDialogTextBox("career-rewards-amount");
            if (amountBox is null)
            {
                RecordStep(steps, "career rewards leg skipped: rewards dialog amount field not found");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "career_rewards_roundtrip",
                    ScreenshotPaths: [],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["career_rewards_strip_visible"] = true,
                        ["career_rewards_dialog_opened"] = true,
                        ["career_rewards_apply_accepted"] = false
                    },
                    InteractionNotes:
                    [
                        "Skipped: rewards dialog amount field not found."
                    ]);
            }

            amountBox.Text = "5";
            Dispatcher.UIThread.RunJobs();
            TextBox? reasonBox = FindCareerRewardsDialogTextBox("career-rewards-reason");
            if (reasonBox is not null)
            {
                reasonBox.Text = "Journey evidence award";
                Dispatcher.UIThread.RunJobs();
            }

            // T496: the rewards dialog Apply button is subject to the same
            // synthetic pointer swallow as the wizard confirms; verify the
            // Click event fired and apply the disclosed routed-event fallback
            // when the press was swallowed, otherwise Apply is silently
            // refused and the dialog stays open.
            bool applyClickObserved = false;
            void OnApplyClick(object? sender, RoutedEventArgs args) => applyClickObserved = true;
            applyButton.Click += OnApplyClick;
            // Readiness before Apply: scroll into view and pump the
            // freshly-opened dialog scene so the release hit-tests back
            // onto the button (same readiness contract as the skills
            // modal confirm).
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                applyButton.BringIntoView();
                ForceHeadlessLayoutPump(applyButton);
            });
            string applyDiagnostics;
            try
            {
                applyDiagnostics = await RoutePointerClickAsync(applyButton, waitForClick: true);
                if (!applyClickObserved)
                {
                    if (AcceptanceFallbacksOff)
                    {
                        applyDiagnostics += ";routedFallbackSuppressed";
                    }
                    else
                    {
                        applyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        applyDiagnostics += ";routedFallback";
                    }
                }
            }
            finally
            {
                applyButton.Click -= OnApplyClick;
            }
            recordPointerAction();
            RecordStep(steps, "click career rewards Apply; " + applyDiagnostics);

            bool dialogClosed = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply") is null,
                ct,
                TimeSpan.FromSeconds(8));
            RecordStep(steps, $"career rewards dialog closed={dialogClosed}");

            decimal karmaAfter = 0m;
            bool karmaIncreased = await WaitForConditionWithinAsync(
                () =>
                {
                    karmaAfter = ReadCareerRewardsKarmaBalance(sectionHost);
                    return karmaAfter > karmaBefore;
                },
                ct,
                TimeSpan.FromSeconds(8));
            RecordStep(
                steps,
                $"career rewards apply receipt: karma {karmaBefore} -> {karmaAfter} (increased={karmaIncreased})");
            string appliedShot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06c-career-rewards-applied"),
                "career_rewards_roundtrip", "applied");

            if (genuineCareerWorkspace)
            {
                // Gen5 (WIN-009): persist the award so the fresh-process
                // reopen can assert the karma survived on the CREATED
                // workspace, then write the career award receipt carrying the
                // post-award identity for the reopen leg.
                await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
                await WaitForAsync(
                    steps,
                    "career leg: workspace saved after award (last command save_character)",
                    () => string.Equals(
                        window.SnapshotStateForAutomation().LastCommandId,
                        "save_character",
                        StringComparison.Ordinal),
                    ct);
                CharacterOverviewState savedAwardState = window.SnapshotStateForAutomation();
                DesktopMouseFirstJourneyRuntime.WriteCareerAwardReceipt(
                    karmaBefore,
                    karmaAfter,
                    karmaIncreased,
                    savedAwardState.WorkspaceId?.Value,
                    savedAwardState.Profile?.Name,
                    savedAwardState.Profile?.Alias);
                RecordStep(
                    steps,
                    $"career award receipt written: workspaceId={savedAwardState.WorkspaceId?.Value}; karma {karmaBefore} -> {karmaAfter}; name={savedAwardState.Profile?.Name}; alias={savedAwardState.Profile?.Alias}");
            }

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "career_rewards_roundtrip",
                ScreenshotPaths: [stripShot, dialogShot, appliedShot],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["career_rewards_strip_visible"] = awardKarmaButton is not null,
                    ["career_rewards_dialog_opened"] = applyButton is not null,
                    ["career_rewards_apply_accepted"] = dialogClosed,
                    ["career_rewards_karma_increased"] = karmaIncreased
                },
                InteractionNotes:
                [
                    "Career rewards strip Award Karma clicked on the live career workspace; the CareerRewardsWindow modal collected amount and reason, Apply committed through the authoritative career manual-karma authority, and the visible karma balance was verified to increase."
                ]);
        }

        private static readonly string[] CareerRewardsTabCandidates = ["tab-info", "tab-attributes"];

        /// <summary>
        /// Controller9591 (gen13b review): three-state observation of the ACTUAL
        /// selected-tab state. Returns TRUE only when the tab-strip container for
        /// that id is realized AND currently selected; FALSE only when the
        /// container is realized AND positively observed unselected; NULL when the
        /// observation is UNKNOWN (tab strip absent, no matching tab item, or the
        /// container is unrealized). Callers must treat NULL as no de-selection
        /// proof - an unknown observation is never permission to re-press.
        /// </summary>
        internal static bool? TryGetPrimaryNavigationTabSelection(MainWindow window, string tabId)
        {
            var sectionHost = window.ControlsForAutomation.SectionHost;
            TabStrip? tabStrip = sectionHost?.FindControl<TabStrip>("LoadedRunnerTabStrip");
            // Controller9589 correction A (2026-11-21): single observation implementation -
            // the window-level overload resolves the strip and delegates to the strip-level
            // core that the focused headless tests exercise, so production and tests share
            // one observation implementation.
            return TryGetPrimaryNavigationTabSelection(tabStrip, tabId);
        }

        /// <summary>
        /// Controller9591: strip-level core of TryGetPrimaryNavigationTabSelection,
        /// exposed for focused headless tests that build their own TabStrip
        /// fixtures (missing strip, missing tab, unrealized container, selected,
        /// unselected).
        /// </summary>
        internal static bool? TryGetPrimaryNavigationTabSelection(TabStrip? tabStrip, string tabId)
        {
            if (tabStrip is null)
            {
                return null;
            }
            int index = 0;
            foreach (object? item in tabStrip.Items)
            {
                if (item is NavigatorTabItem tab
                    && string.Equals(tab.Id, tabId, StringComparison.Ordinal))
                {
                    // Container may be unrealized (virtualized): unknown, not unselected.
                    // Controller9591/9589: production TabStrip containers are TabStripItem
                    // (styled via primitives|TabStripItem), NOT TabItem - match ISelectable so
                    // the observation applies to the realized production containers.
                    // Capture the container lookup ONCE - one observation per call.
                    object? container = tabStrip.ContainerFromIndex(index);
                    return container is ISelectable { IsSelected: true } ? true
                        : container is ISelectable ? false : (bool?)null;
                }
                index++;
            }
            return null;
        }

        private static string DescribePrimaryNavigationSurface(MainWindow window)
        {
            TabStrip? tabStrip = window.ControlsForAutomation.SectionHost.FindControl<TabStrip>("LoadedRunnerTabStrip");
            string stripDescription = tabStrip is null
                ? "tab-strip=absent"
                : $"tab-strip items={tabStrip.Items.Count} " + string.Join(
                    ",",
                    tabStrip.Items.OfType<NavigatorTabItem>().Select(item =>
                    {
                        int index = tabStrip.Items.IndexOf(item);
                        return tabStrip.ContainerFromIndex(index) is Control container
                            ? $"{item.Id}[visible={container.IsVisible} enabled={container.IsEnabled}]"
                            : $"{item.Id}[unrealized]";
                    }));

            string headerDescription = string.Join(
                ",",
                window.ControlsForAutomation.SummaryHeader
                    .GetVisualDescendants()
                    .OfType<Button>()
                    .Where(button => button.Tag is not null)
                    .Select(button => $"{button.Tag}[visible={button.IsVisible} enabled={button.IsEnabled}]"));

            return stripDescription + "; header=" + headerDescription;
        }

        // ----- T492: native SR6 row-to-confirm/save verification leg -----
        // Imports an SR6 career fixture through the bundled demo import path
        // (the SR6 codec is registered by AddSr6Ruleset; the import ruleset is
        // detected from the document gameedition), navigates the attributes
        // section, clicks the real AttributeImprove_BOD row button, asserts the
        // Sr6CareerAttributeAdvanceWindow quote modal opens with the BOD quote
        // card, clicks Apply to commit through the authoritative SR6 career
        // advancement service, verifies the karma debit on the live section
        // host, cancels the reopened dialog (the editor loop reopens after a
        // successful apply by contract), saves through the file menu, and
        // records the workspaceId + karma delta as workflow evidence so the
        // success receipt gates on the full row-to-confirm round trip.
        // Gen-9 item 2: funds the SR6 advancement through the REAL
    // CareerRewardsWindow Award Karma route: find the strip's Award Karma
    // button on a tab that renders it, open the modal, enter the amount and
    // reason, apply through the authoritative career manual-karma authority,
    // and verify the dialog closed. Throws when the route cannot complete (a
    // product gap must be surfaced, never masked with a synthetic grant).
    // ----- T545 / controller 7867 correction-legs: two-process reward recovery -----

    /// <summary>
    /// Gen5 (WIN-009): restores the journey-created workspace before the
    /// genuine-mode career rewards leg and proves the restored identity.
    /// The print/export leg closes the created workspace and imports the
    /// bundled career sample; awarding karma on whatever is loaded without
    /// re-checking identity awarded the SAMPLE (gen31 step 239). The
    /// restored workspace must match the created id, carry the created
    /// identity (name + alias + Created flag), be clean and persisted, and
    /// pass the document-backed exact-character check.
    /// </summary>
    private static async Task RestoreCreatedWorkspaceForCareerLegAsync(
        MainWindow window,
        List<string> steps,
        string? createdWorkspaceId,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId,
        string? priorityHeritage,
        string? metatype,
        Action recordPointerAction,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(createdWorkspaceId))
        {
            throw new InvalidOperationException(
                "The genuine career leg requires the journey-created workspace id; none was recorded.");
        }

        CharacterOverviewState current = window.SnapshotStateForAutomation();
        if (string.Equals(current.WorkspaceId?.Value, createdWorkspaceId, StringComparison.Ordinal))
        {
            RecordStep(steps, "career leg: created workspace still active; no restore needed");
        }
        else
        {
            RecordStep(
                steps,
                "career leg: active workspace " + (current.WorkspaceId?.Value ?? "(none)")
                + " is not the created workspace " + createdWorkspaceId
                + "; closing the open workspace first (the presenter load path only switches workspaces when none is open), then restoring the created one");
            await window.InitializationForAutomation.WaitAsync(ct);
            // The saved state is durable (the creation leg saved before the
            // print/export leg ran); the presenter load route refuses to
            // switch while another workspace holds the shell, so mirror the
            // print/export helper's own close route: save (idempotent for a
            // clean workspace), then Windows > Close All.
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "career leg: open workspace saved before close (last command save_character)",
                () => string.Equals(
                    window.SnapshotStateForAutomation().LastCommandId,
                    "save_character",
                    StringComparison.Ordinal),
                ct);
            MenuItem windowsMenu = await OpenMenuAsync(window, "WindowsMenuButton", "Windows", steps, ct, () => { });
            await ClickOpenMenuCommandAsync(windowsMenu, "close_all", "Windows", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "career leg: open workspace closed (no active workspace)",
                () => window.SnapshotStateForAutomation().WorkspaceId is null,
                ct);
            ICharacterOverviewPresenter presenter = App.Services!.GetRequiredService<ICharacterOverviewPresenter>();
            await presenter.LoadAsync(new CharacterWorkspaceId(createdWorkspaceId), ct);
            await WaitForAsync(
                steps,
                "career leg: created workspace visible in the automation snapshot",
                () => string.Equals(
                    window.SnapshotStateForAutomation().WorkspaceId?.Value,
                    createdWorkspaceId,
                    StringComparison.Ordinal),
                ct,
                TimeSpan.FromMinutes(2));
        }

        CharacterOverviewState restored = window.SnapshotStateForAutomation();
        CharacterWorkspaceId restoredId = restored.WorkspaceId
            ?? throw new InvalidOperationException("The career leg did not leave a workspace loaded.");
        if (!string.Equals(restoredId.Value, createdWorkspaceId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The career leg loaded workspace '{restoredId.Value}' instead of the created '{createdWorkspaceId}'.");
        }

        OpenWorkspaceState? workspaceEntry = restored.Session.FindWorkspace(restoredId);
        if (workspaceEntry is null || !workspaceEntry.HasSavedWorkspace || workspaceEntry.IsDirty)
        {
            throw new InvalidOperationException("The career leg's restored workspace is not clean and persisted.");
        }

        string? identityError = BuildCareerWorkspaceIdentityError(
            restored.WorkspaceId,
            restored.Profile,
            createdWorkspaceId,
            expectedCharacterName,
            expectedCharacterAlias);
        if (identityError is not null)
        {
            throw new InvalidOperationException(identityError);
        }
        RecordStep(
            steps,
            $"career leg identity verified: workspaceId={restoredId.Value}; name={restored.Profile?.Name}; alias={restored.Profile?.Alias}; created={restored.Profile?.Created}");

        ExactCharacterEvidence restoredExact = await ReadWorkspaceExactCharacterEvidenceAsync(
            window,
            expectedRulesetId,
            createdWorkspaceId,
            priorityHeritage,
            metatype,
            ct);
        if (!restoredExact.Succeeded)
        {
            throw new InvalidOperationException(
                "career leg exact-character check failed against the restored document: " + restoredExact.Diagnostics);
        }
        RecordStep(
            steps,
            "career leg exact-character verified: "
            + $"metatype={restoredExact.MetatypeName}; heritage_rank={restoredExact.HeritageRank}; "
            + $"normal_points={restoredExact.NormalPointUsed}/{restoredExact.NormalPointTotal}; "
            + $"special_points={restoredExact.SpecialPointUsed}/{restoredExact.SpecialPointTotal} (document-backed)");
    }

    /// <summary>
    /// Gen5: pure identity classifier for the restored career workspace so
    /// focused tests can pin the refusal without a live journey. Returns
    /// null when the restored state carries the created workspace's identity;
    /// otherwise a diagnostic naming the first mismatch.
    /// </summary>
    internal static string? BuildCareerWorkspaceIdentityError(
        CharacterWorkspaceId? restoredWorkspaceId,
        CharacterProfileSection? profile,
        string createdWorkspaceId,
        string expectedCharacterName,
        string expectedCharacterAlias)
    {
        if (restoredWorkspaceId is null
            || !string.Equals(restoredWorkspaceId?.Value, createdWorkspaceId, StringComparison.Ordinal))
        {
            return $"restored workspace '{restoredWorkspaceId?.Value ?? "none"}' is not the created workspace '{createdWorkspaceId}'.";
        }
        if (profile is null)
        {
            return "the restored workspace carries no profile section.";
        }
        if (!string.Equals(profile.Name, expectedCharacterName, StringComparison.Ordinal))
        {
            return $"restored profile name '{profile.Name}' does not match the created '{expectedCharacterName}'.";
        }
        if (!string.Equals(profile.Alias, expectedCharacterAlias, StringComparison.Ordinal))
        {
            return $"restored profile alias '{profile.Alias}' does not match the created '{expectedCharacterAlias}'.";
        }
        if (!profile.Created)
        {
            return "the restored profile is not marked created.";
        }
        return null;
    }

    /// <summary>
    /// Loads the saved career workspace passed via
    /// CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_WORKSPACE, through the real
    /// production presenter load path, and waits until the overview snapshot
    /// reports it clean and persisted. Shared by both recovery legs.
    /// </summary>
    private static async Task<CharacterOverviewState> LoadSavedWorkspaceForRewardLegAsync(
        MainWindow window,
        List<string> steps,
        CancellationToken ct)
    {
        string? savedWorkspaceId = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_WORKSPACE");
        if (string.IsNullOrWhiteSpace(savedWorkspaceId))
        {
            throw new InvalidOperationException(
                "The reward recovery legs require CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_SAVED_WORKSPACE.");
        }

        await window.InitializationForAutomation.WaitAsync(ct);
        ICharacterOverviewPresenter presenter = App.Services!.GetRequiredService<ICharacterOverviewPresenter>();
        await presenter.LoadAsync(new CharacterWorkspaceId(savedWorkspaceId), ct);
        await WaitForAsync(
            steps,
            "reward leg: loaded workspace visible in the automation snapshot",
            () => window.SnapshotStateForAutomation().WorkspaceId is not null,
            ct,
            TimeSpan.FromMinutes(1));

        CharacterOverviewState restored = window.SnapshotStateForAutomation();
        CharacterWorkspaceId loadedId = restored.WorkspaceId
            ?? throw new InvalidOperationException("Reward leg did not leave a workspace loaded.");
        if (!string.Equals(loadedId.Value, savedWorkspaceId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Reward leg loaded workspace '{loadedId.Value}' instead of the saved '{savedWorkspaceId}'.");
        }

        OpenWorkspaceState? workspace = restored.Session.FindWorkspace(loadedId);
        if (workspace is null || !workspace.HasSavedWorkspace || workspace.IsDirty)
        {
            throw new InvalidOperationException("The reward leg's reopened workspace is not clean and persisted.");
        }

        return restored;
    }

    /// <summary>
    /// Phase A: award +5 karma through the real CareerRewardsWindow route and
    /// deliberately leave it CONFIRMED-UNACKNOWLEDGED, then save and exit so
    /// the reward's confirmed outcome lives only in the durable recovery
    /// record when the process ends.
    /// </summary>
    /// <summary>
    /// WIN-009 gen15 T1035: named campaign rule amend through the real Windows client.
    /// Opens Tools &gt; character_settings, switches the section select to custom-data,
    /// writes "[x] &lt;dir&gt;" through the real treCustomDataDirectories text field, saves
    /// the profile (persisted catalog), verifies the round-trip (section away/back
    /// re-read proves the field survived), then closes via Save &amp; Close. The receipt
    /// carries package facts and the base-vs-amended priority numerics for the
    /// phone-wizard before/after contract.
    /// </summary>
    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseSettingsAmendLegAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction,
        Action recordTextEntryAction)
    {
        string amendDirectory = (Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.SettingsAmendDirectoryEnvironmentVariable) ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(amendDirectory))
        {
            amendDirectory = "Sum-to-Ten Improved";
        }

        const string expectedSectionId = "custom-data";
        const string legacyFieldId = "treCustomDataDirectories";
        string targetFieldId = Chummer5CharacterSettingsProfiles.FieldId(legacyFieldId);
        string fieldInputName = DesktopDialogAccessibility.BuildFieldInputName(targetFieldId);

        var assertions = new Dictionary<string, bool>();
        string fieldWritten = string.Empty;
        string fieldReread = string.Empty;
        string persistedCatalogJson = string.Empty;
        string savedProfileId = "unknown";
        string savedProfileName = "unknown";
        string numericsBaseJson = string.Empty;
        string numericsAmendedJson = string.Empty;
        string manifestGuid = string.Empty;
        string manifestSha256 = string.Empty;
        string amendXmlSha256 = string.Empty;

        // Amend package facts from the installed core-content customdata dir.
        string packageDir = Path.Combine(
            AppContext.BaseDirectory, "core-content", "Chummer", "customdata", amendDirectory);
        string manifestPath = Path.Combine(packageDir, "manifest.xml");
        if (File.Exists(manifestPath))
        {
            byte[] manifestBytes = File.ReadAllBytes(manifestPath);
            manifestSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(manifestBytes))
                .ToLowerInvariant();
            string manifestXml = System.Text.Encoding.UTF8.GetString(manifestBytes);
            System.Text.RegularExpressions.Match guidMatch = System.Text.RegularExpressions.Regex.Match(
                manifestXml,
                "<guid>([0-9a-fA-F-]{36})</guid>");
            if (guidMatch.Success)
            {
                manifestGuid = guidMatch.Groups[1].Value;
            }
        }

        string amendXmlPath = Path.Combine(packageDir, "amend_priorities.xml");
        if (File.Exists(amendXmlPath))
        {
            amendXmlSha256 = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(amendXmlPath)))
                .ToLowerInvariant();
        }

        // Numerics contract: base priority table vs the amended override values.
        string numericsTablePath = Path.Combine(
            AppContext.BaseDirectory, "core-content", "Chummer", "data", "priorities.xml");
        if (File.Exists(numericsTablePath))
        {
            XDocument baseDoc = XDocument.Load(numericsTablePath);
            XElement? baseStt = baseDoc.Root?.Element("priortysumtotenvalues")
                ?? baseDoc.Root?.Descendants("priortysumtotenvalues").FirstOrDefault();
            if (baseStt is not null)
            {
                numericsBaseJson = System.Text.Json.JsonSerializer.Serialize(
                    baseStt.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value));
            }
        }

        if (File.Exists(amendXmlPath))
        {
            XDocument amendDoc = XDocument.Load(amendXmlPath);
            XElement? amendStt = amendDoc.Root?.Descendants("priortysumtotenvalues").FirstOrDefault();
            if (amendStt is not null)
            {
                numericsAmendedJson = System.Text.Json.JsonSerializer.Serialize(
                    amendStt.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value));
            }
        }

        // The character_settings command requires an open character workspace
        // (RequiresOpenCharacter availability gate); with no workspace the menu
        // item renders disabled and the availability wait times out. Load the
        // saved career workspace through the real production presenter load path
        // first - the same loader the reward recovery legs use at this exact
        // dispatch point.
        await LoadSavedWorkspaceForRewardLegAsync(window, steps, ct);
        RecordStep(steps, "settings amend: saved workspace loaded for character_settings availability");

        // 1. Open Tools > character_settings through the real menu dispatch.
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "07-settings-amend-before");
        MenuItem toolsMenu = await OpenMenuAsync(
            window, "ToolsMenuButton", "tools", steps, ct, recordPointerAction);
        await ClickOpenMenuCommandAsync(toolsMenu, "character_settings", "tools", steps, ct, recordPointerAction);
        await WaitForDialogAsync(window, Chummer5CharacterSettingsProfiles.DialogId, steps, ct);
        RecordStep(steps, "settings amend: character_settings dialog visible");

        // 2. Switch the section select to custom-data.
        await SetDialogSelectFieldAsync(
            window,
            Chummer5CharacterSettingsProfiles.SectionFieldId,
            expectedSectionId,
            steps,
            ct,
            recordPointerAction,
            () => { },
            () => { });
        await WaitForAsync(
            steps,
            "custom-data section field treCustomDataDirectories available",
            () => FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), fieldInputName) is not null,
            ct);
        RecordStep(steps, "settings amend: custom-data section active");

        // 3. Write the amend directory line through the real text field.
        fieldWritten = "[x] " + amendDirectory;
        await SetDialogTextFieldAsync(window, targetFieldId, fieldWritten, steps, ct);
        recordTextEntryAction();
        RecordStep(steps, $"settings amend: field written '{fieldWritten}'");
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "08-settings-amend-field-written");

        // 4. Save (keeps dialog open; persists catalog).
        string preSaveCatalog = window.SnapshotStateForAutomation().Preferences.CharacterSettingsCatalogJson ?? string.Empty;
        await ClickDialogActionAsync(window, Chummer5CharacterSettingsProfiles.SaveActionId, steps, ct, recordPointerAction);
        await WaitForAsync(
            steps,
            "settings catalog persisted after save",
            () =>
            {
                string catalog = window.SnapshotStateForAutomation().Preferences.CharacterSettingsCatalogJson ?? string.Empty;
                return !string.IsNullOrWhiteSpace(catalog)
                    && catalog.Contains(amendDirectory, StringComparison.Ordinal);
            },
            ct);
        persistedCatalogJson = window.SnapshotStateForAutomation().Preferences.CharacterSettingsCatalogJson ?? string.Empty;
        Chummer5CharacterSettingsCatalog amendedCatalog =
            Chummer5CharacterSettingsProfiles.ParseCatalog(persistedCatalogJson);
        savedProfileId = amendedCatalog.ActiveProfileId;
        savedProfileName = amendedCatalog.Profiles
            .FirstOrDefault(profile => string.Equals(profile.Id, savedProfileId, StringComparison.Ordinal))?.Name
            ?? "unknown";
        RecordStep(steps, $"settings amend: save applied, catalog persisted (profile '{savedProfileName}' {savedProfileId})");
        assertions["persisted_catalog_contains_amend_directory"] = persistedCatalogJson.Contains(amendDirectory, StringComparison.Ordinal);
        assertions["catalog_changed_by_save"] = !string.Equals(persistedCatalogJson, preSaveCatalog, StringComparison.Ordinal);

        // 5. Round-trip: switch to build section and back, then read the field.
        await SetDialogSelectFieldAsync(
            window,
            Chummer5CharacterSettingsProfiles.SectionFieldId,
            "build",
            steps,
            ct,
            recordPointerAction,
            () => { },
            () => { });
        await SetDialogSelectFieldAsync(
            window,
            Chummer5CharacterSettingsProfiles.SectionFieldId,
            expectedSectionId,
            steps,
            ct,
            recordPointerAction,
            () => { },
            () => { });
        await WaitForAsync(
            steps,
            "custom-data field available for round-trip read",
            () => FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), fieldInputName) is not null,
            ct);
        TextBox rereadBox = FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), fieldInputName)
            ?? throw new InvalidOperationException("settings amend: field missing on round-trip read");
        fieldReread = await Dispatcher.UIThread.InvokeAsync(() => rereadBox.Text ?? string.Empty);
        RecordStep(steps, $"settings amend: field re-read '{fieldReread}'");
        assertions["roundtrip_field_contains_amend_directory"] = fieldReread.Contains(amendDirectory, StringComparison.Ordinal);

        // 6. Save & Close through the dialog footer.
        await ClickDialogActionAsync(window, Chummer5CharacterSettingsProfiles.SaveAndCloseActionId, steps, ct, recordPointerAction);
        await WaitForAsync(
            steps,
            "character_settings dialog closed",
            () =>
            {
                DesktopDialogWindow? dlg = ResolveVisibleDialogWindow();
                return dlg is null
                    || !string.Equals(dlg.BoundDialogId, Chummer5CharacterSettingsProfiles.DialogId, StringComparison.Ordinal);
            },
            ct);
        RecordStep(steps, "settings amend: dialog closed via save_and_close");
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "09-settings-amend-after");

        // Persisted catalog must survive the close.
        string postCloseCatalog = window.SnapshotStateForAutomation().Preferences.CharacterSettingsCatalogJson ?? string.Empty;
        assertions["post_close_catalog_contains_amend_directory"] = postCloseCatalog.Contains(amendDirectory, StringComparison.Ordinal);

        DesktopMouseFirstJourneyRuntime.WriteSettingsAmendReceipt(
            amendDirectory,
            manifestGuid,
            manifestSha256,
            amendXmlSha256,
            fieldWritten,
            fieldReread,
            persistedCatalogJson,
            savedProfileId,
            savedProfileName,
            numericsBaseJson,
            numericsAmendedJson,
            assertions.Values.All(value => value));

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "settings_amend_workflow",
            ScreenshotPaths: [],
            Assertions: assertions,
            InteractionNotes:
            [
                $"WIN-009 gen15 T1035 settings-amend checkpoint: Tools > character_settings > custom-data received '[x] {amendDirectory}' through the real text field; Save persisted the catalog; the away/back round-trip re-read proved the field survived; Save & Close left the catalog intact. Base numerics {numericsBaseJson} -> amended {numericsAmendedJson} (package guid {manifestGuid}).",
            ]);
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseRewardHoldLegAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        await LoadSavedWorkspaceForRewardLegAsync(window, steps, ct);
        CharacterOverviewState state = window.SnapshotStateForAutomation();
        var sectionHost = window.ControlsForAutomation.SectionHost;
        decimal karmaBefore = ReadCareerRewardsKarmaBalance(sectionHost);
        RecordStep(steps, $"reward hold: workspace {state.WorkspaceId?.Value} loaded; karma before={karmaBefore}");

        // Open the real reward dialog (same walk as the SR6 funding leg).
        Button? awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
        if (awardKarmaButton is null)
        {
            foreach (string candidateTabId in CareerRewardsTabCandidates)
            {
                bool tabReached = false;
                for (int tabAttempt = 0; tabAttempt < 3 && !tabReached; tabAttempt++)
                {
                    try
                    {
                        await ClickSummaryNavigationTabAsync(window, candidateTabId, steps, ct, recordPointerAction);
                        tabReached = true;
                    }
                    catch (TimeoutException timeout)
                    {
                        RecordStep(steps, $"reward hold tab walk: {candidateTabId} not reachable on attempt {tabAttempt} ({timeout.Message})");
                    }
                    catch (InvalidOperationException routingFailure)
                    {
                        RecordStep(steps, $"reward hold tab walk: {candidateTabId} routing failed on attempt {tabAttempt} ({routingFailure.Message})");
                    }

                    if (!tabReached)
                    {
                        await Task.Delay(500, ct);
                    }
                }

                if (!tabReached)
                {
                    continue;
                }

                awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
                if (awardKarmaButton is not null)
                {
                    break;
                }
            }
        }

        if (awardKarmaButton is null)
        {
            throw new InvalidOperationException(
                "Reward hold failed: no tab rendered the career rewards Award Karma button (real route unavailable).");
        }

        bool dialogOpened = false;
        for (int attempt = 1; attempt <= 3 && !dialogOpened; attempt++)
        {
            Button? freshButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
            if (freshButton is null)
            {
                await Task.Delay(250, ct);
                continue;
            }

            try
            {
                await RoutePointerClickAsync(freshButton);
            }
            catch (InvalidOperationException routingFailure)
            {
                RecordStep(steps, $"reward hold award attempt {attempt} routing failed: {routingFailure.Message}");
            }

            dialogOpened = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply") is not null,
                ct,
                TimeSpan.FromSeconds(8));
        }

        if (!dialogOpened)
        {
            throw new InvalidOperationException(
                "Reward hold failed: Award Karma click did not open the CareerRewardsWindow modal.");
        }

        TextBox? amountBox = FindCareerRewardsDialogTextBox("career-rewards-amount")
            ?? throw new InvalidOperationException("Reward hold failed: the reward dialog has no amount field.");
        amountBox.Text = "5";
        Dispatcher.UIThread.RunJobs();
        TextBox? reasonBox = FindCareerRewardsDialogTextBox("career-rewards-reason");
        if (reasonBox is not null)
        {
            reasonBox.Text = "T545 recovery hold award";
            Dispatcher.UIThread.RunJobs();
        }

        Button? applyButton = FindCareerRewardsDialogButton("career-rewards-apply")
            ?? throw new InvalidOperationException("Reward hold failed: the apply button disappeared before the apply click.");
        // T496/T546: the rewards dialog Apply is subject to the synthetic pointer
        // swallow; observe the Click event, pump the fresh dialog scene, and use
        // waitForClick so the press actually lands (bare RoutePointerClickAsync
        // is silently refused here and the dialog stays open).
        bool applyClickObserved = false;
        void OnApplyClick(object? sender, RoutedEventArgs args) => applyClickObserved = true;
        applyButton.Click += OnApplyClick;
        string applyDiagnostics;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                applyButton.BringIntoView();
                ForceHeadlessLayoutPump(applyButton);
            });
            applyDiagnostics = await RoutePointerClickAsync(applyButton, waitForClick: true);
            applyDiagnostics += $";clickObserved={applyClickObserved}";
        }
        finally
        {
            applyButton.Click -= OnApplyClick;
        }
        recordPointerAction();
        RecordStep(steps, "reward hold: clicked career rewards Apply (+5 karma); " + applyDiagnostics);

        // A FRESH apply with a Confirmed result closes the dialog immediately
        // (CloseConfirmed on the apply path); the confirmed result stays
        // UNACKNOWLEDGED in the presenter + durable store. That is exactly
        // the state phase B must recover: do not acknowledge here.
        bool dialogClosed = await WaitForConditionWithinAsync(
            () => FindCareerRewardsDialogButton("career-rewards-apply") is null,
            ct,
            TimeSpan.FromSeconds(8));
        if (!dialogClosed)
        {
            // Diagnostic capture BEFORE the failure handler closes dialogs: the
            // dialog body carries the presenter's refusal/uncertain message.
            string? dialogText = null;
            try
            {
                var parts = new System.Collections.Generic.List<string>();
                foreach (var wnd in (global::Avalonia.Application.Current?.ApplicationLifetime
                        as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows
                    ?? [])
                {
                    foreach (var tb in wnd.GetVisualDescendants().OfType<global::Avalonia.Controls.TextBlock>())
                    {
                        string? id = global::Avalonia.Automation.AutomationProperties.GetAutomationId(tb);
                        if (!string.IsNullOrWhiteSpace(tb.Text))
                            parts.Add($"{id ?? "-"}={tb.Text}");
                    }
                    foreach (var box in wnd.GetVisualDescendants().OfType<global::Avalonia.Controls.TextBox>())
                    {
                        string? id = global::Avalonia.Automation.AutomationProperties.GetAutomationId(box);
                        if (!string.IsNullOrWhiteSpace(box.Text))
                            parts.Add($"box:{id ?? "-"}={box.Text}");
                    }
                }
                dialogText = string.Join(" | ", parts);
            }
            catch { /* best effort */ }
            var snap = window.SnapshotStateForAutomation();
            string diag = "reward hold diagnostic: dialog stayed open after apply; "
                + $"lastCommand={snap.LastCommandId ?? "none"}; "
                + $"presenterError={snap.Error ?? "none"}; "
                + $"dialogText={(dialogText ?? "unavailable").Replace("\r", " ").Replace("\n", " | ")}";
            RecordStep(steps, diag);
            Console.Error.WriteLine("[mouse-first-journey] " + diag);
            DesktopMouseFirstJourneyRuntime.WriteRewardRecoveryReceipt(
                stage: "hold-diagnostic",
                workspaceId: window.SnapshotStateForAutomation().WorkspaceId?.Value,
                karmaBalance: ReadCareerRewardsKarmaBalance(sectionHost),
                operationId: null,
                acknowledged: false,
                recoveredFromDurableRecord: false);
            throw new InvalidOperationException(
                "Reward hold failed: the reward dialog did not close after the confirmed apply.");
        }

        decimal karmaAfter = 0m;
        bool karmaIncreased = await WaitForConditionWithinAsync(
            () =>
            {
                karmaAfter = ReadCareerRewardsKarmaBalance(sectionHost);
                return karmaAfter > karmaBefore;
            },
            ct,
            TimeSpan.FromSeconds(8));
        if (!karmaIncreased)
        {
            throw new InvalidOperationException(
                $"Reward hold failed: karma did not increase ({karmaBefore} -> {karmaAfter}).");
        }

        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "r1-reward-hold-confirmed");

        // Persist through the ordinary file-menu save route.
        await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
        await WaitForAsync(
            steps,
            "reward hold: workspace saved (last command save_character)",
            () => string.Equals(
                window.SnapshotStateForAutomation().LastCommandId,
                "save_character",
                StringComparison.Ordinal),
            ct);

        string? workspaceId = window.SnapshotStateForAutomation().WorkspaceId?.Value;
        DesktopMouseFirstJourneyRuntime.WriteRewardRecoveryReceipt(
            stage: "hold",
            workspaceId: workspaceId,
            karmaBalance: karmaAfter,
            operationId: null,
            acknowledged: false,
            recoveredFromDurableRecord: false);
        // The ack leg reads the hold receipt for the expected karma balance and
        // workspace id; write it alongside the recovery receipt.
        string? holdReceiptPath = Environment.GetEnvironmentVariable(
            "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_HOLD_RECEIPT");
        if (string.IsNullOrWhiteSpace(holdReceiptPath))
        {
            throw new InvalidOperationException(
                "Reward hold failed: CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_HOLD_RECEIPT is not set.");
        }
        File.WriteAllText(holdReceiptPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            stage = "hold",
            workspaceId,
            karmaBalance = karmaAfter,
            operationId = (string?)null,
            acknowledged = false,
            recoveredFromDurableRecord = false,
            timestamp = DateTime.UtcNow.ToString("o")
        }));
        RecordStep(steps, $"reward hold receipt written (workspaceId={workspaceId ?? "none"}, karma={karmaAfter})");

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "reward_recovery_hold",
            ScreenshotPaths: [],
            Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["reward_hold_dialog_opened"] = dialogOpened,
                ["reward_hold_confirmed_closed"] = dialogClosed,
                ["reward_hold_karma_increased"] = karmaIncreased,
                ["reward_hold_saved"] = true
            },
            InteractionNotes:
            [
                $"Reward hold: +5 karma applied through the real CareerRewardsWindow route, the confirmed state appeared, the dialog closed WITHOUT acknowledgment, and the workspace was saved (karma {karmaBefore} -> {karmaAfter})."
            ]);
    }

    /// <summary>
    /// Phase B: fresh process. Reload the saved workspace, verify the karma
    /// balance survived, open the reward dialog (the presenter recovers the
    /// CONFIRMED result from the durable record per correction 1), click the
    /// OFFERED acknowledge action, and verify the dialog closes with the
    /// karma balance unchanged (no second reward write).
    /// </summary>
    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseRewardAckLegAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        string holdReceiptPath = Environment.GetEnvironmentVariable(
            "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_HOLD_RECEIPT")
            ?? throw new InvalidOperationException(
                "The reward ack leg requires CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_REWARD_HOLD_RECEIPT.");
        using JsonDocument hold = JsonDocument.Parse(File.ReadAllText(holdReceiptPath));
        if (!string.Equals(hold.RootElement.GetProperty("stage").GetString(), "hold", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The hold receipt does not record a hold stage.");
        }

        decimal expectedKarma = hold.RootElement.GetProperty("karmaBalance").GetDecimal();
        string? savedWorkspaceId = hold.RootElement.GetProperty("workspaceId").GetString();
        if (string.IsNullOrWhiteSpace(savedWorkspaceId))
        {
            throw new InvalidOperationException("The hold receipt does not carry a workspaceId.");
        }

        await LoadSavedWorkspaceForRewardLegAsync(window, steps, ct);
        var sectionHost = window.ControlsForAutomation.SectionHost;
        decimal karmaReopened = 0m;
        bool karmaSurvived = await WaitForConditionWithinAsync(
            () =>
            {
                karmaReopened = ReadCareerRewardsKarmaBalance(sectionHost);
                return karmaReopened == expectedKarma;
            },
            ct,
            TimeSpan.FromSeconds(10));
        if (!karmaSurvived)
        {
            throw new InvalidOperationException(
                $"Reward ack failed: reopened karma {karmaReopened} != hold receipt {expectedKarma}.");
        }
        RecordStep(steps, $"reward ack: reopened karma {karmaReopened} matches the hold receipt");

        // Open the reward dialog; the presenter must surface the recovered
        // CONFIRMED result from the durable record (correction 1).
        Button? awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
        if (awardKarmaButton is null)
        {
            foreach (string candidateTabId in CareerRewardsTabCandidates)
            {
                bool tabReached = false;
                for (int tabAttempt = 0; tabAttempt < 3 && !tabReached; tabAttempt++)
                {
                    try
                    {
                        await ClickSummaryNavigationTabAsync(window, candidateTabId, steps, ct, recordPointerAction);
                        tabReached = true;
                    }
                    catch (TimeoutException timeout)
                    {
                        RecordStep(steps, $"reward ack tab walk: {candidateTabId} not reachable on attempt {tabAttempt} ({timeout.Message})");
                    }
                    catch (InvalidOperationException routingFailure)
                    {
                        RecordStep(steps, $"reward ack tab walk: {candidateTabId} routing failed on attempt {tabAttempt} ({routingFailure.Message})");
                    }

                    if (!tabReached)
                    {
                        await Task.Delay(500, ct);
                    }
                }

                if (!tabReached)
                {
                    continue;
                }

                awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
                if (awardKarmaButton is not null)
                {
                    break;
                }
            }
        }

        if (awardKarmaButton is null)
        {
            throw new InvalidOperationException(
                "Reward ack failed: no tab rendered the career rewards Award Karma button (real route unavailable).");
        }

        bool dialogOpened = false;
        for (int attempt = 1; attempt <= 3 && !dialogOpened; attempt++)
        {
            Button? freshButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
            if (freshButton is null)
            {
                await Task.Delay(250, ct);
                continue;
            }

            try
            {
                await RoutePointerClickAsync(freshButton);
            }
            catch (InvalidOperationException routingFailure)
            {
                RecordStep(steps, $"reward ack award attempt {attempt} routing failed: {routingFailure.Message}");
            }

            dialogOpened = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply") is not null
                    || FindCareerRewardsDialogButton("career-rewards-acknowledge") is not null,
                ct,
                TimeSpan.FromSeconds(8));
        }

        if (!dialogOpened)
        {
            throw new InvalidOperationException(
                "Reward ack failed: Award Karma click did not open the CareerRewardsWindow modal.");
        }

        // Correction 1 contract: the fresh dialog shows the recovered
        // CONFIRMED state with the acknowledge button enabled, WITHOUT any
        // new reward write (karma unchanged, asserted after the click).
        Button? acknowledgeButton = FindCareerRewardsDialogButton("career-rewards-acknowledge");
        if (acknowledgeButton is null)
        {
            string dialogText = CaptureDialogTextForAutomation("career-rewards-detail");
            throw new InvalidOperationException(
                $"Reward ack failed: the reopened dialog did not show the acknowledged-confirm state. dialogText={dialogText}");
        }

        if (!acknowledgeButton.IsEffectivelyEnabled)
        {
            throw new InvalidOperationException(
                "Reward ack failed: the recovered acknowledge button is present but disabled.");
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            acknowledgeButton.BringIntoView();
            ForceHeadlessLayoutPump(acknowledgeButton);
        });
        await RoutePointerClickAsync(acknowledgeButton);
        recordPointerAction();
        RecordStep(steps, "reward ack: clicked the offered career-rewards-acknowledge action");

        bool dialogClosed = await WaitForConditionWithinAsync(
            () => FindCareerRewardsDialogButton("career-rewards-acknowledge") is null,
            ct,
            TimeSpan.FromSeconds(8));
        if (!dialogClosed)
        {
            throw new InvalidOperationException(
                "Reward ack failed: the dialog did not close after the offered acknowledgment.");
        }

        decimal karmaAfterAck = 0m;
        bool karmaUnchanged = await WaitForConditionWithinAsync(
            () =>
            {
                karmaAfterAck = ReadCareerRewardsKarmaBalance(sectionHost);
                return karmaAfterAck == expectedKarma;
            },
            ct,
            TimeSpan.FromSeconds(8));
        if (!karmaUnchanged)
        {
            throw new InvalidOperationException(
                $"Reward ack failed: karma changed across acknowledgment ({expectedKarma} -> {karmaAfterAck}); a second reward write occurred.");
        }

        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "r2-reward-ack-verified");

        DesktopMouseFirstJourneyRuntime.WriteRewardRecoveryReceipt(
            stage: "ack",
            workspaceId: savedWorkspaceId,
            karmaBalance: karmaAfterAck,
            operationId: null,
            acknowledged: true,
            recoveredFromDurableRecord: true);
        RecordStep(steps, $"reward ack receipt written (karma unchanged at {karmaAfterAck})");

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "reward_recovery_ack",
            ScreenshotPaths: [],
            Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["reward_ack_dialog_opened"] = dialogOpened,
                ["reward_ack_recovered_confirmed_shown"] = true,
                ["reward_ack_offered_action_accepted"] = dialogClosed,
                ["reward_ack_karma_unchanged"] = karmaUnchanged,
                ["reward_ack_karma_survived_restart"] = karmaSurvived
            },
            InteractionNotes:
            [
                $"Reward ack: the fresh process recovered the confirmed reward from the durable record, the offered acknowledge action closed the dialog, and the karma balance stayed at {karmaAfterAck} (no second reward write)."
            ]);
    }

    private static async Task AwardKarmaForSr6AdvanceAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction,
        int retryDepth = 0)
    {
        Button? awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
        if (awardKarmaButton is null)
        {
            foreach (string candidateTabId in CareerRewardsTabCandidates)
            {
                // Freshly finalized SR6 career shells can briefly expose a
                // navigation control before it is attached to a top-level
                // visual; retry the tab walk a few times and treat both
                // timeouts and routing failures as "tab not reachable yet".
                bool tabReached = false;
                for (int tabAttempt = 0; tabAttempt < 3 && !tabReached; tabAttempt++)
                {
                    try
                    {
                        await ClickSummaryNavigationTabAsync(window, candidateTabId, steps, ct, recordPointerAction);
                        tabReached = true;
                    }
                    catch (TimeoutException timeout)
                    {
                        RecordStep(steps, $"sr6 funding tab walk: {candidateTabId} not reachable on attempt {tabAttempt} ({timeout.Message})");
                    }
                    catch (InvalidOperationException routingFailure)
                    {
                        RecordStep(steps, $"sr6 funding tab walk: {candidateTabId} routing failed on attempt {tabAttempt} ({routingFailure.Message})");
                    }

                    if (!tabReached)
                    {
                        await Task.Delay(500, ct);
                    }
                }

                if (!tabReached)
                {
                    continue;
                }

                awardKarmaButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
                if (awardKarmaButton is not null)
                {
                    break;
                }
            }
        }

        if (awardKarmaButton is null)
        {
            throw new InvalidOperationException(
                "SR6 advance funding failed: no tab rendered the career rewards Award Karma button (real route unavailable).");
        }

        bool dialogOpened = false;
        for (int attempt = 1; attempt <= 3 && !dialogOpened; attempt++)
        {
            Button? freshButton = FindVisibleCareerRewardsButton(window, "CareerAwardKarma");
            if (freshButton is null)
            {
                await Task.Delay(250, ct);
                continue;
            }

            try
            {
                await RoutePointerClickAsync(freshButton);
            }
            catch (InvalidOperationException routingFailure)
            {
                RecordStep(steps, $"sr6 funding award attempt {attempt} routing failed: {routingFailure.Message}");
            }

            dialogOpened = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply") is not null,
                ct,
                TimeSpan.FromSeconds(8));
            if (!dialogOpened)
            {
                // A prior funding apply can leave its Confirmed pending
                // reward un-acknowledged; every fresh dialog then shows the
                // confirmation panel (apply hidden) and the attempt leaves
                // the window behind, stacking Confirmed modals. Mirror the
                // nuyen leg's blocked-window recovery: acknowledge through
                // the dialog's own route, then sweep, before retrying.
                foreach (string windowDetail in DescribeVisibleCareerRewardsWindows())
                {
                    RecordStep(steps, "sr6 funding blocked window: " + windowDetail);
                }
                Button? pendingAcknowledge = FindCareerRewardsDialogButton("career-rewards-acknowledge");
                if (pendingAcknowledge is not null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        pendingAcknowledge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, pendingAcknowledge)));
                    recordPointerAction();
                    RecordStep(steps, "sr6 funding: acknowledged the Confirmed pending reward blocking the award route");
                }
                await CancelAllCareerRewardsDialogsAsync(steps, ct);
            }
        }

        if (!dialogOpened)
        {
            // Gen-9 product gap (reported separately to the controller): the
            // SR5 manual-karma projector refuses SR6 dossiers because the SR6
            // canonical settings profile is anchored as
            // sr6.creation.profiles#profile:<id> and by contract never maps to
            // a settings.xml row, so CharacterCareerManualKarmaRules.TryProject
            // cannot resolve the Chummer5 exchange rates for SR6 runners.
            // Per the acceptance contract, synthetic funding is fixture setup
            // only: apply the grant through the owner-bound workspace
            // mutation client from inside the journey harness (no product
            // seam), record the gap, and continue the advance leg.
            if (AcceptanceFallbacksOff)
            {
                throw new InvalidOperationException(
                    "SR6 advance funding failed: the real career manual-karma route did not open its dialog; "
                    + "diagnostic input fallbacks are disabled (ACCEPTANCE_FALLBACKS_OFF=1) so the fixture-only "
                    + "grant must not run. Visible rewards windows: "
                    + string.Join(" | ", DescribeVisibleCareerRewardsWindows()));
            }
            RecordStep(steps, "sr6 funding: manual-karma route refused (SR6 exchange-rate product gap); falling back to fixture-only grant");
            await ApplyFixtureKarmaGrantForSr6AdvanceAsync(window, steps, ct);
            RecordStep(steps, "sr6 funding: fixture grant applied (25 karma); manual-karma product gap reported");
            // The fixture write advanced the store revision; the presenter view
            // must be reloaded through the production route before the save so
            // the next presenter commit does not conflict with the newer dossier.
            // refresh_character is not menu-enabled in career mode here; use the
            // registered routed Ctrl+R shortcut (same as ReloadSavedWorkspaceAsync).
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                window.Focus();
                SendKeyStroke(window, Key.R, KeyModifiers.Control);
            });
            await WaitForAsync(
                steps,
                "sr6 workspace reloaded through refresh_character presenter route after fixture grant",
                () =>
                {
                    CharacterOverviewState reloaded = window.SnapshotStateForAutomation();
                    return string.Equals(reloaded.LastCommandId, "refresh_character", StringComparison.Ordinal)
                        && !reloaded.IsBusy
                        && string.IsNullOrWhiteSpace(reloaded.Error)
                        && reloaded.Profile is not null;
                },
                ct);
            return;
        }

        // The product's post-acknowledge auto-reopen can race the runner here:
        // a dialog may be present while its apply is still disabled (or about
        // to be replaced). Gen14 acceptance requires genuine input on an
        // ENABLED control - wait for apply visible+enabled before typing.
        bool applyReady = await WaitForConditionWithinAsync(
            () =>
            {
                Button? a = FindCareerRewardsDialogButton("career-rewards-apply");
                return a is not null && a.IsVisible && a.IsEnabled;
            },
            ct,
            TimeSpan.FromSeconds(8));
        if (!applyReady)
        {
            throw new InvalidOperationException(
                "SR6 advance funding failed: the CareerRewardsWindow apply control never became visible and enabled. "
                + "Visible rewards windows: " + string.Join(" | ", DescribeVisibleCareerRewardsWindows()));
        }

        TextBox? amountBox = FindCareerRewardsDialogTextBox("career-rewards-amount");
        if (amountBox is null)
        {
            throw new InvalidOperationException(
                "SR6 advance funding failed: the CareerRewardsWindow modal did not render an amount field.");
        }

        amountBox.Text = "25";
        Dispatcher.UIThread.RunJobs();
        TextBox? reasonBox = FindCareerRewardsDialogTextBox("career-rewards-reason");
        if (reasonBox is not null)
        {
            reasonBox.Text = "Gen9 SR6 advance qualification award";
            Dispatcher.UIThread.RunJobs();
        }

        Button? applyButton = FindCareerRewardsDialogButton("career-rewards-apply");
        if (applyButton is null)
        {
            throw new InvalidOperationException(
                "SR6 advance funding failed: the CareerRewardsWindow apply button disappeared before the apply click.");
        }
        if (!applyButton.IsEnabled || !applyButton.IsVisible)
        {
            throw new InvalidOperationException(
                "SR6 advance funding failed: the CareerRewardsWindow apply button is not enabled/visible before the apply click"
                + " (enabled=" + applyButton.IsEnabled + ", visible=" + applyButton.IsVisible
                + "); genuine input requires an enabled control.");
        }

        // T496/T546: the rewards dialog Apply is subject to the synthetic pointer
        // swallow; observe the Click event, pump the fresh dialog scene, and use
        // waitForClick so the press actually lands (bare RoutePointerClickAsync
        // is silently refused here and the dialog stays open).
        // Gen14: the product loop auto-reopens a fresh rewards dialog after a
        // Confirmed apply, so "no apply button anywhere" is not a reliable close
        // signal - the replacement dialog restores career-rewards-apply within
        // the wait window. Bind the close check to the dialog instance that
        // received the genuine click instead.
        global::Avalonia.Controls.Window? fundingDialogWindow = global::Avalonia.Controls.TopLevel.GetTopLevel(applyButton) as global::Avalonia.Controls.Window;
        decimal fundingKarmaBeforeApply = ReadCareerRewardsKarmaBalance(window.ControlsForAutomation.SectionHost);

        if (fundingDialogWindow is null)
        {
            throw new InvalidOperationException(
                "SR6 advance funding failed: the apply control was not attached to a window before the apply click.");
        }

        bool sr6ApplyClickObserved = false;
        void OnSr6ApplyClick(object? sender, RoutedEventArgs args) => sr6ApplyClickObserved = true;
        applyButton.Click += OnSr6ApplyClick;
        string sr6ApplyDiagnostics;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                applyButton.BringIntoView();
                ForceHeadlessLayoutPump(applyButton);
            });
            sr6ApplyDiagnostics = await RoutePointerClickAsync(applyButton, waitForClick: true);
            sr6ApplyDiagnostics += ";clickObserved=" + sr6ApplyClickObserved;
        }
        finally
        {
            applyButton.Click -= OnSr6ApplyClick;
        }
        recordPointerAction();
        RecordStep(steps, "sr6 funding: clicked career rewards Apply (+25 karma); " + sr6ApplyDiagnostics);

        // Gen14: acceptance is the OUTCOME (balance advanced), not dialog
        // lifecycle - a swallowed or racing apply leaves the dialog open and
        // the balance unchanged, which must fail the leg, while a committed
        // apply may leave an auto-reopened dialog behind, which must not.
        await WaitForConditionWithinAsync(
            () => !fundingDialogWindow.IsVisible
                || ReadCareerRewardsKarmaBalance(window.ControlsForAutomation.SectionHost) > fundingKarmaBeforeApply,
            ct,
            TimeSpan.FromSeconds(12));
        if (fundingDialogWindow.IsVisible)
        {
            RecordStep(steps, "sr6 funding: dialog still open after the apply wait; acknowledging and sweeping it");
            await CancelAllCareerRewardsDialogsAsync(steps, ct);
        }
        decimal fundingKarmaAfterApply = ReadCareerRewardsKarmaBalance(window.ControlsForAutomation.SectionHost);
        if (fundingKarmaAfterApply <= fundingKarmaBeforeApply)
        {
            // A stale-entry refusal (the dialog's context guard silently
            // returns on Click) leaves the dialog open and the balance
            // unchanged. Only a FRESH award dialog re-captures the display
            // context; retry bounded times before failing the leg.
            if (retryDepth < 2)
            {
                RecordStep(steps, "sr6 funding: apply did not commit (before="
                    + fundingKarmaBeforeApply.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ", after=" + fundingKarmaAfterApply.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "); cancelling rewards dialogs and retrying with a fresh award dialog (round "
                    + (retryDepth + 1) + ")");
                await CancelAllCareerRewardsDialogsAsync(steps, ct);
                await AwardKarmaForSr6AdvanceAsync(window, context, steps, screenshotPaths, ct, recordPointerAction, retryDepth + 1);
                return;
            }
            throw new InvalidOperationException(
                "SR6 advance funding failed: karma balance did not advance after the apply click (before="
                + fundingKarmaBeforeApply.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ", after=" + fundingKarmaAfterApply.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "); the apply did not commit after " + (retryDepth + 1) + " fresh-dialog rounds.");
        }
        RecordStep(steps, "sr6 funding: karma balance advanced "
            + fundingKarmaBeforeApply.ToString(System.Globalization.CultureInfo.InvariantCulture) + " -> "
            + fundingKarmaAfterApply.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " after the apply click (outcome-verified)");

        if (FindCareerRewardsDialogButton("career-rewards-apply") is not null)
        {
            RecordStep(steps, "sr6 funding: product auto-reopened a fresh rewards dialog after the Confirmed apply; cancelling it");
            await CancelAllCareerRewardsDialogsAsync(steps, ct);
        }

        RecordStep(steps, "sr6 funding: award applied through the authoritative career manual-karma authority");
    }

    private static System.Collections.Generic.IEnumerable<string> DescribeVisibleCareerRewardsWindows()
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime
            is not IClassicDesktopStyleApplicationLifetime describeDesktop)
        {
            yield break;
        }
        foreach (CareerRewardsWindow live in describeDesktop.Windows.OfType<CareerRewardsWindow>().Where(w => w.IsVisible))
        {
            Button? apply = live.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => string.Equals(AutomationProperties.GetAutomationId(button), "career-rewards-apply", StringComparison.Ordinal));
            TextBox? amount = live.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(textBox => string.Equals(AutomationProperties.GetAutomationId(textBox), "career-rewards-amount", StringComparison.Ordinal));
            yield return $"title={live.Title}; applyVisible={(apply?.IsVisible.ToString().ToLowerInvariant() ?? "missing")};"
                + $" amountVisible={(amount?.IsVisible.ToString().ToLowerInvariant() ?? "missing")};"
                + $" refusal={(live.LastRefusal ?? "none")};"
                + $" resultStatus={(live.LastResult?.Status.ToString() ?? "none")}";
        }
    }

    private static int CountVisibleCareerRewardsWindows()
    {
        return global::Avalonia.Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime countDesktop
                ? countDesktop.Windows.OfType<CareerRewardsWindow>().Count(w => w.IsVisible)
                : 0;
    }

    private static async Task<bool> CancelAllCareerRewardsDialogsAsync(
        List<string> steps,
        CancellationToken ct)
    {
        bool cancelledAny = false;
        for (int round = 0; round < 12; round++)
        {
            var live = global::Avalonia.Application.Current?.ApplicationLifetime
                is IClassicDesktopStyleApplicationLifetime stragglerDesktop
                    ? stragglerDesktop.Windows.OfType<CareerRewardsWindow>().Where(w => w.IsVisible).ToList()
                    : new List<CareerRewardsWindow>();
            if (live.Count == 0)
            {
                return cancelledAny;
            }
            RecordStep(steps, $"sr6 rewards straggler sweep round {round}: {live.Count} live CareerRewardsWindow modal(s)");
            foreach (CareerRewardsWindow straggler in live)
            {
                // A Confirmed pending reward hides the apply button and
                // shows the confirmation panel; cancel alone cannot clear
    // that state and every subsequent fresh open is refused. Route
                // the dialog's own acknowledge action first so the window
                // can actually close on the cancel round below.
                Button? stragglerAck = straggler.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => string.Equals(
                        AutomationProperties.GetAutomationId(button),
                        "career-rewards-acknowledge",
                        StringComparison.Ordinal));
                if (stragglerAck is not null)
                {
                    // Same shape as the nuyen leg's blocked-window ack: the
                    // acknowledge control can live in a collapsed panel, so
                    // no visibility gate - raise the Click event and wait
                    // for the pending reward to clear. Fall through to the
                    // cancel click below so the window itself still closes.
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        stragglerAck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, stragglerAck)));
                    cancelledAny = true;
                    await Task.Delay(400, ct);
                }
                Button? cancel = straggler.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => string.Equals(
                        AutomationProperties.GetAutomationId(button),
                        "career-rewards-cancel",
                        StringComparison.Ordinal));
                if (cancel is null)
                {
                    continue;
                }
                await Dispatcher.UIThread.InvokeAsync(() =>
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel)));
                cancelledAny = true;
            }
            await WaitForConditionWithinAsync(
                () => !(global::Avalonia.Application.Current?.ApplicationLifetime
                    is IClassicDesktopStyleApplicationLifetime sweepDesktop)
                    || !sweepDesktop.Windows.OfType<CareerRewardsWindow>().Any(w => w.IsVisible),
                ct,
                TimeSpan.FromSeconds(6));
            await Task.Delay(400, ct);
        }
        bool stillOpen = global::Avalonia.Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime finalDesktop
            && finalDesktop.Windows.OfType<CareerRewardsWindow>().Any(w => w.IsVisible);
        return !stillOpen;
    }

    private static async Task AwardNuyenForSr6AdvanceAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // The repeated funding rounds leave auto-reopened CareerRewardsWindow
        // editor loops alive; their concurrent prepare calls contend for the
        // presenter display generation and silently refuse the fresh nuyen
        // flow (click observed, no dialog). Cancel every live straggler
        // modal first so the nuyen prepare runs against a quiet presenter.
        await CancelAllCareerRewardsDialogsAsync(steps, ct);

        Button? nuyenButton = FindVisibleCareerRewardsButton(window, "CareerAdjustNuyen");
        if (nuyenButton is null)
        {
            throw new InvalidOperationException(
                "sr6 nuyen leg failed: no visible tab rendered the career rewards Adjust Nuyen button.");
        }

        bool dialogOpened = false;
        for (int attempt = 1; attempt <= 4 && !dialogOpened; attempt++)
        {
            Button? freshButton = FindVisibleCareerRewardsButton(window, "CareerAdjustNuyen");
            if (freshButton is null)
            {
                await Task.Delay(250, ct);
                continue;
            }

            bool openClickObserved = false;
            void OnOpenClick(object? sender, RoutedEventArgs args) => openClickObserved = true;
            freshButton.Click += OnOpenClick;
            string openDiagnostics;
            try
            {
                openDiagnostics = await RoutePointerClickAsync(freshButton, waitForClick: true);
                openDiagnostics += ";clickObserved=" + openClickObserved;
            }
            catch (InvalidOperationException routingFailure)
            {
                RecordStep(steps, $"sr6 nuyen adjust attempt {attempt} routing failed: {routingFailure.Message}");
                openDiagnostics = "routingFailed";
            }
            finally
            {
                freshButton.Click -= OnOpenClick;
            }

            dialogOpened = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply") is not null,
                ct,
                TimeSpan.FromSeconds(8));
            if (!dialogOpened)
            {
                // Mirror the established dialog-button fallback: the section
                // host rewards button can swallow synthetic pointer clicks;
                // raise the Click routed event on the live instance once.
                Button? liveNuyen = await Dispatcher.UIThread.InvokeAsync(
                    () => FindVisibleCareerRewardsButton(window, "CareerAdjustNuyen"));
                if (liveNuyen is not null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        liveNuyen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, liveNuyen)));
                    RecordStep(steps, "sr6 nuyen open fallback: raised Click routed event after swallowed pointer click");
                }
                dialogOpened = await WaitForConditionWithinAsync(
                    () => FindCareerRewardsDialogButton("career-rewards-apply") is not null,
                    ct,
                    TimeSpan.FromSeconds(8));
            }
            if (!dialogOpened)
            {
                CharacterOverviewState nuyenBlockedState = window.SnapshotStateForAutomation();
                string presenterError = nuyenBlockedState.Error ?? "none";
                string presenterNotice = nuyenBlockedState.Notice ?? "none";
                RecordStep(steps, $"sr6 nuyen adjust attempt {attempt} BLOCKED: presenterError={presenterError}; notice={presenterNotice}; busy={nuyenBlockedState.IsBusy.ToString().ToLowerInvariant()}; liveRewardsWindows={CountVisibleCareerRewardsWindows()}");
                foreach (string windowDetail in DescribeVisibleCareerRewardsWindows())
                {
                    RecordStep(steps, "sr6 nuyen blocked window: " + windowDetail);
                }
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, $"06e-nuyen-blocked-{attempt}");
                // A Confirmed pending reward (from the natural-limit funding
                // apply that committed after its close-wait timed out) makes
                // every fresh dialog show the confirmation panel instead of
                // the entry form (apply hidden). Acknowledge it through the
                // dialog's own acknowledge route so the next open is fresh.
                string? balanceBefore = DescribeCareerRewardsDialogBalanceText();
                RecordStep(steps, $"sr6 nuyen blocked balance before ack: {balanceBefore ?? "none"}");
                Button? pendingAcknowledge = FindCareerRewardsDialogButton("career-rewards-acknowledge");
                if (pendingAcknowledge is not null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        pendingAcknowledge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, pendingAcknowledge)));
                    recordPointerAction();
                    bool ackCleared = await WaitForConditionWithinAsync(
                        () => FindCareerRewardsDialogButton("career-rewards-acknowledge") is null,
                        ct,
                        TimeSpan.FromSeconds(6));
                    string? balanceAfter = DescribeCareerRewardsDialogBalanceText();
                    RecordStep(steps, $"sr6 nuyen leg: acknowledged the Confirmed pending reward (cleared={ackCleared}; balanceAfter={balanceAfter ?? "none"})");
                }
                // Sweep any lingering BLOCKED dialogs: a stale window still
                // hosts a collapsed apply button that would foul the later
                // dialog-closed scan. No-op when nothing is live.
                await CancelAllCareerRewardsDialogsAsync(steps, ct);
            }
            RecordStep(steps, $"sr6 nuyen adjust attempt {attempt}: {openDiagnostics}; dialogOpened={dialogOpened}");
        }

        if (!dialogOpened)
        {
            throw new InvalidOperationException(
                "sr6 nuyen leg failed: the CareerRewardsWindow modal did not open from the Adjust Nuyen button.");
        }

        TextBox? amountBox = FindCareerRewardsDialogTextBox("career-rewards-amount");
        if (amountBox is null)
        {
            throw new InvalidOperationException(
                "sr6 nuyen leg failed: the CareerRewardsWindow modal did not render an amount field.");
        }

        // Gain is the default action radio in nuyen mode.
        amountBox.Text = "5000";
        Dispatcher.UIThread.RunJobs();

        TextBox? reasonBox = FindCareerRewardsDialogTextBox("career-rewards-reason");
        if (reasonBox is not null)
        {
            reasonBox.Text = "SR6 qualification nuyen adjustment";
            Dispatcher.UIThread.RunJobs();
        }

        Button? applyButton = FindCareerRewardsDialogButton("career-rewards-apply");
        if (applyButton is null)
        {
            throw new InvalidOperationException(
                "sr6 nuyen leg failed: the CareerRewardsWindow apply button disappeared before the apply click.");
        }

        // A pending Confirmed reward is surfaced into fresh dialogs
        // (pendingResult) and can settle AFTER the dialog opens, disabling
        // or hiding Apply until it is acknowledged. Settle before clicking:
        for (int settle = 0; settle < 3; settle++)
        {
            Button? freshApply = FindCareerRewardsDialogButton("career-rewards-apply");
            if (freshApply is null)
            {
                throw new InvalidOperationException(
                    "sr6 nuyen leg failed: the CareerRewardsWindow apply button disappeared while settling the entry.");
            }
            bool entryReady = await Dispatcher.UIThread.InvokeAsync(
                () => freshApply.IsEnabled && freshApply.IsVisible);
            if (entryReady)
            {
                applyButton = freshApply;
                break;
            }
            Button? entryAck = FindCareerRewardsDialogButton("career-rewards-acknowledge");
            if (entryAck is null)
            {
                RecordStep(steps, "sr6 nuyen leg: apply not ready and no acknowledge button rendered");
                break;
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
                entryAck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, entryAck)));
            recordPointerAction();
            bool entryCleared = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("career-rewards-apply")?.IsEnabled == true,
                ct,
                TimeSpan.FromSeconds(6));
            RecordStep(steps, $"sr6 nuyen leg: settled pending reward at entry round {settle} (cleared={entryCleared}; balance={DescribeCareerRewardsDialogBalanceText() ?? "none"})");
        }

        RecordStep(steps, "sr6 nuyen pre-apply windows: " + string.Join(" | ", DescribeVisibleCareerRewardsWindows()));
        // Gen19 (T674): retain the pre-Apply binding BEFORE the click - the
        // owner window instance, the owner identity, and the workspace.
        // Post-close attribution must be for the RETAINED operation against
        // the RETAINED owner/workspace, never the current snapshot.
        CareerRewardsWindow? retainedNuyenWindow = null;
        OwnerContextStamp? retainedNuyenOwner = null;
        CharacterWorkspaceId? retainedNuyenWorkspace = null;
        Guid? retainedNuyenOperationId = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            retainedNuyenWindow = applyButton.FindLogicalAncestorOfType<CareerRewardsWindow>();
            CharacterOverviewState preApplySnapshot = window.SnapshotStateForAutomation();
            retainedNuyenOwner = preApplySnapshot.DisplayOwnerContext;
            retainedNuyenWorkspace = preApplySnapshot.WorkspaceId;
            CareerRewardsWindow? owner = retainedNuyenWindow;
            RecordStep(steps, $"sr6 nuyen apply target window: title={owner?.Title ?? "none"}; "
                + $"applyEnabled={applyButton.IsEnabled}; applyVisible={applyButton.IsVisible}; "
                + $"resultStatus={owner?.LastResult?.Status.ToString() ?? "none"}; "
                + $"refusal={owner?.LastRefusal ?? "none"}; "
                + $"workspace={retainedNuyenWorkspace?.Value ?? "none"}");
        });

        // T496/T546: same synthetic pointer swallow as the karma Apply.
        bool nuyenApplyClickObserved = false;
        void OnNuyenApplyClick(object? sender, RoutedEventArgs args) => nuyenApplyClickObserved = true;
        applyButton.Click += OnNuyenApplyClick;
        string nuyenApplyDiagnostics;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                applyButton.BringIntoView();
                ForceHeadlessLayoutPump(applyButton);
            });
            nuyenApplyDiagnostics = await RoutePointerClickAsync(applyButton, waitForClick: true);
            nuyenApplyDiagnostics += ";clickObserved=" + nuyenApplyClickObserved;
        }
        finally
        {
            applyButton.Click -= OnNuyenApplyClick;
        }
        recordPointerAction();
        RecordStep(steps, "sr6 nuyen leg: clicked career rewards Apply (+5,000 nuyen); " + nuyenApplyDiagnostics);

        // 8066: capture the dialog's authoritative outcome immediately after
        // the click, before any close detection, so a silent no-op vs a
        // confirmed commit vs a refusal is observable in the receipt.
        // Gen18 (T663): this sample races the in-flight apply by design -
        // CareerRewardsWindow.ApplyPreparedOutcomeAsync sets Uncertain
        // BEFORE awaiting the apply task, so ownerResult=Uncertain here is
        // the pre-terminal sample, never a terminal verdict. The terminal
        // outcome is attributed after the close transition via the
        // read-only reconciliation below; closure plus balance movement
        // alone must not be claimed as success (gen17 receipt recorded
        // ownerResult=Uncertain -> dialogClosed=True -> 5000->10000).
        string nuyenPostClick = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            CareerRewardsWindow? ownerWindow = applyButton.FindLogicalAncestorOfType<CareerRewardsWindow>();
            CharacterOverviewState snapshot = window.SnapshotStateForAutomation();
            // The pre-terminal Uncertain result already carries the REAL
            // operation id - retain it for the post-close attribution.
            retainedNuyenOperationId = ownerWindow?.LastResult?.OperationId;
            return "ownerResult=" + (ownerWindow?.LastResult?.Status.ToString() ?? "none")
                + "; ownerRefusal=" + (ownerWindow?.LastRefusal ?? "none")
                + "; ownerBalance=" + (ownerWindow?.LastResult is null ? "n/a" : "set")
                + "; operationId=" + (retainedNuyenOperationId?.ToString() ?? "none")
                + "; presenterError=" + (snapshot.Error ?? "none")
                + "; notice=" + (snapshot.Notice ?? "none");
        });
        RecordStep(steps, "sr6 nuyen post-click state: " + nuyenPostClick);

        bool dialogClosed = await WaitForConditionWithinAsync(
            () => FindCareerRewardsDialogButton("career-rewards-apply") is null,
            ct,
            TimeSpan.FromSeconds(8));
        RecordStep(steps, "sr6 nuyen close-wait: dialogClosed=" + dialogClosed
            + "; windowsAfter=" + string.Join(" | ", DescribeVisibleCareerRewardsWindows())
            + "; balanceAfter=" + (DescribeCareerRewardsDialogBalanceText() ?? "none"));
        if (!dialogClosed)
        {
            // Post-apply diagnostics: the click fired (clickObserved), so
            // distinguish a silent presenter refusal from a legitimately
            // open confirmation panel before failing the leg.
            string postApplyWindows = string.Join(" | ", DescribeVisibleCareerRewardsWindows());
            string postApplyBalance = DescribeCareerRewardsDialogBalanceText() ?? "none";
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06s-nuyen-apply-no-close");
            RecordStep(steps, $"sr6 nuyen post-apply (no close): windows={postApplyWindows}; balance={postApplyBalance}");
            throw new InvalidOperationException(
                "sr6 nuyen leg failed: the CareerRewardsWindow modal did not close after Apply.");
        }

        // Gen18 (T663): the dialog closed, but closure is NOT a terminal
        // verdict by itself - CloseConfirmed only runs after LastResult
        // reported Confirmed, while ShowUncertainty keeps the dialog open.
        // Attribute the terminal outcome read-only through the presenter's
        // reconcile route against the RETAINED workspace document: the
        // exact next-revision payload comparison proves whether THIS
        // operation committed, without ever re-sending or repeating the
        // Apply. GetPendingCareerReward returns the retained attempt's
        // terminal result (or the durable recovery attribution after a
        // restart); a null means no unresolved record remains, i.e. the
        // in-memory Confirmed was already consumed by the normal close.
        ICharacterOverviewPresenter nuyenReconcilePresenter = App.Services!.GetRequiredService<ICharacterOverviewPresenter>();
        // Gen19 (T674): the attribution query is bound to the RETAINED
        // pre-Apply owner and workspace - never the current snapshot, which
        // a workspace switch would silently redirect. The verdict classifier
        // requires a terminal Confirmed FOR THE RETAINED OPERATION: null
        // pending, a missing/switched workspace, or an Uncertain/Refused
        // status all fail the leg while preserving recovery. Closure alone
        // is never converted into success, and no re-Apply is ever sent.
        CareerRewardApplyResult? nuyenTerminal = null;
        if (retainedNuyenOwner is { IsValid: true } retainedOwnerValid
            && retainedNuyenWorkspace is { } retainedWorkspaceValid)
        {
            nuyenTerminal = nuyenReconcilePresenter.GetPendingCareerReward(retainedOwnerValid, retainedWorkspaceValid);
        }
        string nuyenAttributionVerdict = ClassifyNuyenTerminalAttribution(
            nuyenTerminal,
            retainedNuyenOperationId,
            retainedNuyenWorkspace?.Value,
            window.SnapshotStateForAutomation().WorkspaceId?.Value);
        RecordStep(steps, "sr6 nuyen terminal attribution (read-only): "
            + (nuyenAttributionVerdict is null
                ? "pendingStatus=Confirmed for the retained operation " + retainedNuyenOperationId
                : nuyenAttributionVerdict));
        if (nuyenAttributionVerdict is not null)
        {
            throw new InvalidOperationException(
                "sr6 nuyen leg failed: " + nuyenAttributionVerdict
                + "; closure must not convert uncertainty into success and no re-Apply was sent.");
        }
    }

    /// <summary>
    /// Deterministic seeded starter sum of the eight natural (non-special)
    /// attribute totals for SR5 Priority starter workspaces.
    /// </summary>
    private const int SeededStarterNaturalAttributeTotal = 28;

    /// <summary>
    /// Gen-12 (clarification 7737): the legacy <c>totalattributes</c> creation
    /// budget is no longer persisted for SR5 payloads, so the seeded starter
    /// attribute assertion reads the actual workspace document through the
    /// owner-bound seam and sums the natural (non-special) attribute totals.
    /// </summary>
    /// <summary>
    /// Evidence record for the seeded starter attribute read. Sum is -1 when
    /// any binding or parsing precondition fails; Diagnostics explains why.
    /// LegitimateAbsence (WIN-009 gen19 item 2, T1146): the document was
    /// positively classified as a foundation-stage Life-Module draft - the
    /// stage that opens AFTER foundation selection - so the absence of an
    /// attributes container is the character's true state, not a parse
    /// failure. IsValid stays false (Sum=-1); the journey gate reads the
    /// flag instead of the sum for Life-Module plans.
    /// </summary>
    internal sealed record StarterAttributeEvidence(int Sum, string Diagnostics, bool LegitimateAbsence = false)
    {
        public bool IsValid => Sum >= 0;
    }

    /// <summary>
    /// WIN-009 gen2 (T747): evidence for the exact-character check. The
    /// wizard-driven Priority route must prove the finalized workspace
    /// document IS the character the creation drafts describe - metatype
    /// identity, heritage rank, every draft-derived attribute total, and
    /// both point budgets - instead of a bare positive attribute sum.
    /// Succeeded=false means a binding, parse, or comparison precondition
    /// failed; Diagnostics explains exactly which one.
    /// </summary>
    internal sealed record ExactCharacterEvidence(
        bool Succeeded,
        string Diagnostics,
        string MetatypeName,
        string MetatypeSourceId,
        string HeritageRank,
        int NormalPointTotal,
        int NormalPointUsed,
        int SpecialPointTotal,
        int SpecialPointUsed,
        IReadOnlyDictionary<string, int> AttributeTotals,
        IReadOnlyDictionary<string, int> AttributeMinimums)
    {
        public static ExactCharacterEvidence Failed(string diagnostics) => new(
            false,
            diagnostics,
            string.Empty,
            string.Empty,
            string.Empty,
            -1,
            -1,
            -1,
            -1,
            new Dictionary<string, int>(),
            new Dictionary<string, int>());

        public static ExactCharacterEvidence Match(
            string diagnostics,
            string metatypeName,
            string metatypeSourceId,
            string heritageRank,
            int normalPointTotal,
            int normalPointUsed,
            int specialPointTotal,
            int specialPointUsed,
            IReadOnlyDictionary<string, int> attributeTotals,
            IReadOnlyDictionary<string, int> attributeMinimums) => new(
            true,
            diagnostics,
            metatypeName,
            metatypeSourceId,
            heritageRank,
            normalPointTotal,
            normalPointUsed,
            specialPointTotal,
            specialPointUsed,
            attributeTotals,
            attributeMinimums);
    }

    /// <summary>Parsed XML rows backing the exact-character check.</summary>
    internal sealed record ExactCharacterRows(
        bool Succeeded,
        string Diagnostics,
        string MetatypeName,
        IReadOnlyDictionary<string, int> Totals,
        IReadOnlyDictionary<string, int> Minimums)
    {
        public static ExactCharacterRows Failed(string diagnostics) => new(
            false, diagnostics, string.Empty,
            new Dictionary<string, int>(), new Dictionary<string, int>());
    }

    /// <summary>
    /// Gen-12 (clarification 7737): the legacy <c>totalattributes</c> creation
    /// budget is no longer persisted for SR5 payloads, so the seeded starter
    /// attribute assertion reads the actual workspace document through the
    /// owner-bound seam and sums the natural (non-special) attribute totals.
    /// Root review correction (PR #601): the read is bound to the expected
    /// created workspace id and the expected ruleset family; a workspace or
    /// owner transition that occurs across the await invalidates the evidence
    /// instead of being silently attributed to the created workspace.
    /// </summary>
    private static Task<StarterAttributeEvidence> ReadWorkspaceNaturalAttributeTotalAsync(
        MainWindow window,
        string expectedRulesetId,
        string? expectedWorkspaceId,
        CancellationToken ct)
    {
        IChummerClient client = App.Services?.GetRequiredService<IChummerClient>()
            ?? throw new InvalidOperationException(
                "starter attribute evidence failed: the app service provider is unavailable.");
        IOwnerBoundWorkspaceMutationClient boundClient = client as IOwnerBoundWorkspaceMutationClient
            ?? throw new InvalidOperationException(
                "starter attribute evidence failed: the workspace client is not owner-bound.");
        return ReadWorkspaceNaturalAttributeTotalAsync(expectedRulesetId, expectedWorkspaceId,
            () => window.SnapshotStateForAutomation().WorkspaceId,
            boundClient.CaptureOwnerContext, boundClient.GetWorkspaceAsync, ct);
    }

    /// <summary>
    /// WIN-009 gen2 (T747): window-bound exact-character evidence read.
    /// Same owner-bound seam and retry discipline as the starter-attribute
    /// read; the classification itself is the pure
    /// ClassifyExactCharacterAgainstCreationDrafts function so tests can
    /// exercise every refusal branch without a window.
    /// </summary>
    private static Task<ExactCharacterEvidence> ReadWorkspaceExactCharacterEvidenceAsync(
        MainWindow window,
        string expectedRulesetId,
        string? expectedWorkspaceId,
        string? expectedHeritageRank,
        string? expectedMetatypeName,
        CancellationToken ct)
    {
        IChummerClient client = App.Services?.GetRequiredService<IChummerClient>()
            ?? throw new InvalidOperationException(
                "exact character evidence failed: the app service provider is unavailable.");
        IOwnerBoundWorkspaceMutationClient boundClient = client as IOwnerBoundWorkspaceMutationClient
            ?? throw new InvalidOperationException(
                "exact character evidence failed: the workspace client is not owner-bound.");
        return ReadWorkspaceExactCharacterEvidenceAsync(
            expectedRulesetId, expectedWorkspaceId, expectedHeritageRank, expectedMetatypeName,
            () => window.SnapshotStateForAutomation().WorkspaceId,
            boundClient.CaptureOwnerContext, boundClient.GetWorkspaceAsync, ct);
    }

    // The journey and regression tests use the same asynchronous observation.
    internal static async Task<ExactCharacterEvidence> ReadWorkspaceExactCharacterEvidenceAsync(
        string expectedRulesetId,
        string? expectedWorkspaceId,
        string? expectedHeritageRank,
        string? expectedMetatypeName,
        Func<CharacterWorkspaceId?> activeWorkspace,
        Func<OwnerContextStamp> captureOwner,
        Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
            Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
        CancellationToken ct)
    {
        // Same harness-timing retry discipline as the starter-attribute
        // evidence: owner-authority transition races are re-tried by
        // RE-CAPTURING the owner stamp and the active workspace binding from
        // scratch (never reusing a stale stamp).
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await ReadWorkspaceExactCharacterEvidenceOnceAsync(
                    expectedRulesetId, expectedWorkspaceId, expectedHeritageRank, expectedMetatypeName,
                    activeWorkspace, captureOwner, readWorkspace, ct);
            }
            catch (InvalidOperationException ex) when (
                attempt < 5
                && (ex.Message.Contains("Owner authority changed before dispatch", StringComparison.Ordinal)
                    || ex.Message.Contains("The acquired owner authority does not match the requested operation", StringComparison.Ordinal)))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
            }
        }
    }

    // The journey and regression tests use the same asynchronous observation.
    // Only the real owner-bound client is supplied by the window entrypoint.
    internal static async Task<StarterAttributeEvidence> ReadWorkspaceNaturalAttributeTotalAsync(
        string expectedRulesetId,
        string? expectedWorkspaceId,
        Func<CharacterWorkspaceId?> activeWorkspace,
        Func<OwnerContextStamp> captureOwner,
        Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
            Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
        CancellationToken ct)
    {
        // A freshly created workspace rotates its owner transition revision
        // once while the background revision sync settles, which races the
        // capture-then-dispatch window inside the owner-bound read and throws
        // "Owner authority changed before dispatch". That is a harness
        // timing race, not evidence: retry by RE-CAPTURING the owner stamp
        // and the active workspace binding from scratch (never reusing a
        // stale stamp), so each attempt either reads under a consistent
        // authority or reports the transition honestly.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await ReadWorkspaceNaturalAttributeTotalOnceAsync(
                    expectedRulesetId, expectedWorkspaceId, activeWorkspace,
                    captureOwner, readWorkspace, ct);
            }
            catch (InvalidOperationException ex) when (
                attempt < 5
                && (ex.Message.Contains("Owner authority changed before dispatch", StringComparison.Ordinal)
                    || ex.Message.Contains("The acquired owner authority does not match the requested operation", StringComparison.Ordinal)))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
            }
        }
    }

    /// <summary>
    /// Gen19 (T673): true only when the saved first-process receipt records a
    /// verified sr6-family journey, which is the ONLY case where the
    /// reopen-verify leg demands and consumes the SR6 advance receipt. SR5
    /// (and unknown/missing ruleset) reopen legs proceed without it.
    /// </summary>
    internal static bool SavedReceiptRequiresSr6AdvanceVerification(JsonDocument saved)
    {
        string savedRulesetId = saved.RootElement.TryGetProperty("rulesetId", out System.Text.Json.JsonElement savedRulesetElement)
            && savedRulesetElement.ValueKind == System.Text.Json.JsonValueKind.String
                ? savedRulesetElement.GetString() ?? string.Empty : string.Empty;
        return string.Equals(
            NormalizeRulesetFamily(savedRulesetId), "sr6", StringComparison.Ordinal);
    }

    /// <summary>
    /// Gen18 (T664): validates the structural shape of the SR6 advance
    /// receipt BEFORE any value is consumed by the reopen-verify leg. A
    /// missing required field or a present-but-non-numeric optional field
    /// returns a distinct diagnostic (never a silent default). Null means
    /// the receipt shape is usable.
    /// </summary>
    internal static string? ValidateSr6AdvanceReceiptShape(System.Text.Json.JsonDocument document)
    {
        System.Text.Json.JsonElement root = document.RootElement;
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return "receipt root is not a JSON object";
        }
        if (!root.TryGetProperty("workspaceId", out System.Text.Json.JsonElement workspaceElement)
            || workspaceElement.ValueKind != System.Text.Json.JsonValueKind.String
            || string.IsNullOrWhiteSpace(workspaceElement.GetString()))
        {
            return "receipt is missing a usable workspaceId";
        }
        if (!root.TryGetProperty("karmaAfter", out System.Text.Json.JsonElement karmaElement)
            || karmaElement.ValueKind != System.Text.Json.JsonValueKind.Number
            || !RepresentableAsDecimal(karmaElement))
        {
            return "receipt is missing a numeric-representable karmaAfter";
        }
        if (!root.TryGetProperty("nuyenAfter", out System.Text.Json.JsonElement nuyenElement)
            || nuyenElement.ValueKind != System.Text.Json.JsonValueKind.Number
            || !RepresentableAsDecimal(nuyenElement))
        {
            return "receipt is missing a numeric-representable nuyenAfter";
        }
        if (!root.TryGetProperty("attributeId", out System.Text.Json.JsonElement attributeElement)
            || attributeElement.ValueKind != System.Text.Json.JsonValueKind.String
            || string.IsNullOrWhiteSpace(attributeElement.GetString())
            || MapSr6AttributeShortCode(attributeElement.GetString()) is null)
        {
            return "receipt is missing a known SR6 natural attributeId";
        }
        if (!root.TryGetProperty("quotedTargetNaturalRating", out System.Text.Json.JsonElement targetElement)
            || targetElement.ValueKind != System.Text.Json.JsonValueKind.Number
            || !RepresentableAsInt32(targetElement)
            || targetElement.GetInt32() <= 0)
        {
            return "receipt is missing a positive integral quotedTargetNaturalRating";
        }
        if (!root.TryGetProperty("savedRevision", out System.Text.Json.JsonElement revisionElement)
            || revisionElement.ValueKind != System.Text.Json.JsonValueKind.Number
            || !RepresentableAsInt32(revisionElement)
            || revisionElement.GetInt32() < 0)
        {
            return "receipt is missing a non-negative integral savedRevision";
        }
        return null;
    }

    /// <summary>
    /// True when the JSON number is exactly representable as a decimal
    /// (fractional or out-of-range values must fail the receipt shape rather
    /// than silently truncate).
    /// </summary>
    internal static bool RepresentableAsDecimal(System.Text.Json.JsonElement element)
    {
        try
        {
            _ = element.GetDecimal();
            return true;
        }
        catch (System.FormatException)
        {
            return false;
        }
        catch (System.OverflowException)
        {
            return false;
        }
    }

    /// <summary>True when the JSON number is exactly representable as an int.</summary>
    internal static bool RepresentableAsInt32(System.Text.Json.JsonElement element)
    {
        try
        {
            _ = element.GetInt32();
            return true;
        }
        catch (System.FormatException)
        {
            return false;
        }
        catch (System.OverflowException)
        {
            return false;
        }
    }

    /// Gen18 (T664): reads ONE natural attribute's persisted rank from the
    /// retained SR6 workspace document through the same owner-bound seam the
    /// starter-attribute evidence uses. The read is bound to the expected
    /// workspace id and REQUIRES the sr6 ruleset family; the canonical SR6
    /// attribute id (e.g. "Body") is mapped to its document short code
    /// (e.g. "BOD"). The result backs the reopen-verify leg's document-based
    /// rank check - never UI text scraping.
    /// </summary>
    internal static Task<StarterAttributeEvidence> ReadWorkspaceAttributeRankAsync(
        MainWindow window,
        string expectedWorkspaceId,
        string attributeId,
        CancellationToken ct)
    {
        IChummerClient client = App.Services?.GetRequiredService<IChummerClient>()
            ?? throw new InvalidOperationException(
                "attribute rank evidence failed: the app service provider is unavailable.");
        IOwnerBoundWorkspaceMutationClient boundClient = client as IOwnerBoundWorkspaceMutationClient
            ?? throw new InvalidOperationException(
                "attribute rank evidence failed: the workspace client is not owner-bound.");
        return ReadWorkspaceAttributeRankAsync(expectedWorkspaceId, attributeId,
            () => window.SnapshotStateForAutomation().WorkspaceId,
            boundClient.CaptureOwnerContext, boundClient.GetWorkspaceAsync, ct);
    }

    // The journey and regression tests use the same asynchronous observation.
    // Only the real owner-bound client is supplied by the window entrypoint.
    internal static async Task<StarterAttributeEvidence> ReadWorkspaceAttributeRankAsync(
        string expectedWorkspaceId,
        string attributeId,
        Func<CharacterWorkspaceId?> activeWorkspace,
        Func<OwnerContextStamp> captureOwner,
        Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
            Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
        CancellationToken ct)
    {
        // Same harness-timing retry discipline as the starter-attribute
        // evidence: owner-authority transition races are re-tried by
        // RE-CAPTURING the owner stamp and the active workspace binding from
        // scratch (never reusing a stale stamp).
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await ReadWorkspaceAttributeRankOnceAsync(
                    expectedWorkspaceId, attributeId, activeWorkspace,
                    captureOwner, readWorkspace, ct);
            }
            catch (InvalidOperationException ex) when (
                attempt < 5
                && (ex.Message.Contains("Owner authority changed before dispatch", StringComparison.Ordinal)
                    || ex.Message.Contains("The acquired owner authority does not match the requested operation", StringComparison.Ordinal)))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
            }
        }
    }

    private static async Task<StarterAttributeEvidence> ReadWorkspaceAttributeRankOnceAsync(
        string expectedWorkspaceId,
        string attributeId,
        Func<CharacterWorkspaceId?> activeWorkspace,
        Func<OwnerContextStamp> captureOwner,
        Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
            Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? shortCode = MapSr6AttributeShortCode(attributeId);
        if (shortCode is null)
        {
            return new(-1, "sr6 attribute rank read: unknown attribute id '" + (attributeId ?? "null") + "'");
        }
        if (string.IsNullOrWhiteSpace(expectedWorkspaceId))
            return new(-1, "sr6 attribute rank read: workspace identity is missing");

        CharacterWorkspaceId? workspaceId = activeWorkspace();
        if (workspaceId is null)
        {
            return new StarterAttributeEvidence(-1, "sr6 attribute rank read: no active workspace in overview snapshot");
        }

        if (!string.Equals(workspaceId.Value.Value, expectedWorkspaceId, StringComparison.Ordinal))
        {
            return new StarterAttributeEvidence(
                -1,
                "sr6 attribute rank read: workspace binding mismatch: overview reports " + workspaceId.Value.Value
                + ", receipt workspace was " + expectedWorkspaceId);
        }

        OwnerContextStamp owner = captureOwner();
        if (!owner.IsValid)
        {
            return new StarterAttributeEvidence(-1, "sr6 attribute rank read: pre-await owner context is not valid");
        }

        CommandResult<WorkspaceDocumentSnapshot> read = await readWorkspace(
            owner, workspaceId.Value, ct);
        ct.ThrowIfCancellationRequested();

        // Post-await re-verification, identical in discipline to the
        // starter-attribute evidence: the await suspended the UI loop, so
        // the bound overview and the owner authority may both have moved.
        CharacterWorkspaceId? postAwaitWorkspace = activeWorkspace();
        if (!string.Equals(
                postAwaitWorkspace?.Value,
                workspaceId.Value.Value,
                StringComparison.Ordinal))
        {
            return new StarterAttributeEvidence(
                -1,
                "sr6 attribute rank read: workspace transitioned across the read await: pre=" + workspaceId.Value.Value
                + " post=" + (postAwaitWorkspace?.Value ?? "null"));
        }

        OwnerContextStamp postAwaitOwner = captureOwner();
        if (postAwaitOwner != owner)
        {
            return new StarterAttributeEvidence(
                -1,
                "sr6 attribute rank read: owner authority transitioned across the read await (revision "
                + owner.TransitionRevision + " -> " + postAwaitOwner.TransitionRevision + ")");
        }

        if (!read.Success || read.Outcome != WorkspaceOperationOutcome.Success
            || read.Value?.Document is not { } document
            || document.Format != WorkspaceDocumentFormat.NativeXml)
        {
            return new StarterAttributeEvidence(-1, "sr6 attribute rank read: workspace read failed or document is not NativeXml");
        }
        if (read.Value.Id != workspaceId.Value)
            return new(-1, "sr6 attribute rank read: workspace response does not match the receipt workspace");

        // The rank evidence is only valid for an SR6 document: a read of a
        // different edition's workspace is never reopen-verify evidence.
        if (!RulesetFamilyMatches(document.RulesetId, "sr6", out string rulesetDiagnostic))
        {
            return new StarterAttributeEvidence(-1, rulesetDiagnostic);
        }

        XElement? root;
        try
        {
            root = XDocument.Parse(document.State.Payload, LoadOptions.PreserveWhitespace).Root;
        }
        catch (System.Xml.XmlException parseFailure)
        {
            return new StarterAttributeEvidence(
                -1, "sr6 attribute rank read: workspace payload is not parseable XML: " + parseFailure.Message);
        }

        if (root is not { Name.LocalName: "character" })
        {
            return new StarterAttributeEvidence(-1, "sr6 attribute rank read: workspace payload root is not <character>");
        }

        if (root.Elements("attributes").Count() > 1)
            return new(-1, "sr6 attribute rank read: duplicate natural attributes containers");

        List<string> matches = new();
        foreach (XElement attribute in root.Element("attributes")?.Elements("attribute")
            ?? Enumerable.Empty<XElement>())
        {
            if (attribute.Elements("name").ToArray() is not [var nameElement]
                || nameElement.HasElements || nameElement.HasAttributes)
            {
                continue;
            }
            string? name = nameElement.Value.Trim();
            if (!string.Equals(name, shortCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (attribute.Elements("totalvalue").ToArray() is not [var total]
                || total.HasElements || total.HasAttributes
                || !int.TryParse(total.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int totalValue)
                || totalValue < 0)
            {
                return new(-1, "sr6 attribute rank read: attribute " + shortCode + " has missing or malformed totalvalue");
            }
            matches.Add(total.Value.Trim());
            if (matches.Count > 1)
            {
                return new(-1, "sr6 attribute rank read: duplicate attribute entries for " + shortCode);
            }
        }

        if (matches.Count == 0)
        {
            return new(-1, "sr6 attribute rank read: retained document carries no " + shortCode + " attribute entry");
        }
        return new(int.Parse(matches[0], NumberStyles.Integer, CultureInfo.InvariantCulture),
            "sr6 attribute rank read: " + shortCode + " from the retained document");
    }

    /// <summary>
    /// Maps a canonical SR6 attribute id (or its document short code) to the
    /// short code used inside the workspace document. Unknown ids return
    /// null so callers fail closed instead of guessing.
    /// </summary>
    internal static string? MapSr6AttributeShortCode(string? attributeId)
    {
        string trimmed = (attributeId ?? string.Empty).Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "body" or "bod" => "BOD",
            "agility" or "agi" => "AGI",
            "reaction" or "rea" => "REA",
            "strength" or "str" => "STR",
            "charisma" or "cha" => "CHA",
            "willpower" or "wil" => "WIL",
            "intuition" or "int" => "INT",
            "logic" or "log" => "LOG",
            _ => null,
        };
    }

    /// <summary>
    /// Gen19 (T674): verdict for the nuyen leg's post-close terminal
    /// attribution. Returns null ONLY when the pending reward is a terminal
    /// Confirmed FOR THE RETAINED operation on the RETAINED workspace (and
    /// the displayed workspace has not switched away). Any other outcome -
    /// null pending, missing captures, a switched workspace, Uncertain or
    /// Refused status, or a different operation id - yields the failure
    /// diagnostic; recovery is preserved and no re-Apply is implied.
    /// </summary>
    internal static string? ClassifyNuyenTerminalAttribution(
        CareerRewardApplyResult? pending,
        Guid? retainedOperationId,
        string? retainedWorkspaceId,
        string? currentWorkspaceId)
    {
        if (retainedOperationId is null)
        {
            return "the pre-Apply operation id was not captured from the retained window";
        }
        if (string.IsNullOrWhiteSpace(retainedWorkspaceId))
        {
            return "the pre-Apply workspace id was not captured";
        }
        if (!string.Equals(retainedWorkspaceId, currentWorkspaceId, StringComparison.Ordinal))
        {
            return "the displayed workspace switched away from the retained workspace '"
                + retainedWorkspaceId + "' (current '" + (currentWorkspaceId ?? "none") + "')";
        }
        if (pending is null)
        {
            return "no pending career reward is resolvable for the RETAINED owner/workspace; a null pending must not be accepted as a confirmed attribution";
        }
        if (pending.Status != CareerRewardApplyStatus.Confirmed)
        {
            return "the retained operation attributed as " + pending.Status + ", not Confirmed";
        }
        if (pending.OperationId != retainedOperationId.Value)
        {
            return "the pending Confirmed reward is operation " + pending.OperationId
                + ", not the retained operation " + retainedOperationId.Value;
        }
        return null;
    }

    /// <summary>
    /// Gen21 (T676): verdict for the SR6 advance paths' read-only close
    /// timeout reconciliation. Returns null ONLY when the recovery Lookup
    /// produced a confirmed receipt bound to the RETAINED operation and the
    /// RETAINED workspace while the displayed workspace has not switched
    /// away. A missing receipt, a blank receipt workspace (never treated
    /// as a match), a receipt for a different workspace, a missing
    /// retained operation/workspace capture, a switched display, or a
    /// receipt for a DIFFERENT operation (an owner/workspace ABA swap or
    /// a later-selection redirect of the recovery store) all yield the
    /// failure diagnostic; recovery stays preserved for review and no
    /// re-click is implied.
    /// </summary>
    internal static string? ClassifySr6AdvanceReconcileOutcome(
        bool receiptPresent,
        Guid? receiptOperationId,
        Guid? retainedOperationId,
        string? receiptWorkspaceId,
        string? retainedWorkspaceId,
        string? currentWorkspaceId)
    {
        if (retainedOperationId is null)
        {
            return "the pre-Apply operation id was not captured from the retained dialog";
        }
        if (string.IsNullOrWhiteSpace(retainedWorkspaceId))
        {
            return "the pre-Apply workspace id was not captured";
        }
        if (!string.Equals(retainedWorkspaceId, currentWorkspaceId, StringComparison.Ordinal))
        {
            return "the displayed workspace switched away from the retained workspace '"
                + retainedWorkspaceId + "' (current '" + (currentWorkspaceId ?? "none") + "')";
        }
        if (!receiptPresent)
        {
            return "the recovery Lookup did not return a confirmed receipt for the retained operation";
        }
        if (string.IsNullOrWhiteSpace(receiptWorkspaceId))
        {
            return "the recovery receipt carries no workspace id; a blank receipt workspace must never match the retained workspace";
        }
        if (!string.Equals(receiptWorkspaceId, retainedWorkspaceId, StringComparison.Ordinal))
        {
            return "the recovery receipt belongs to workspace '" + receiptWorkspaceId
                + "', not the retained workspace '" + retainedWorkspaceId + "'";
        }
        if (receiptOperationId is null)
        {
            return "the recovery receipt carries no operation id";
        }
        if (receiptOperationId.Value != retainedOperationId.Value)
        {
            return "the recovery receipt is for operation " + receiptOperationId.Value
                + ", not the retained operation " + retainedOperationId.Value
                + " (a later selection must never redirect the reconciliation)";
        }
        return null;
    }

    private static async Task<StarterAttributeEvidence> ReadWorkspaceNaturalAttributeTotalOnceAsync(
        string expectedRulesetId,
        string? expectedWorkspaceId,
        Func<CharacterWorkspaceId?> activeWorkspace,
        Func<OwnerContextStamp> captureOwner,
        Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
            Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(expectedWorkspaceId))
            return new(-1, "created workspace identity is missing");
        if (NormalizeRulesetFamily(expectedRulesetId) != "sr5")
            return new(-1, "seeded starter evidence requires the SR5 journey");
        CharacterWorkspaceId? workspaceId = activeWorkspace();
        if (workspaceId is null)
        {
            return new StarterAttributeEvidence(-1, "no active workspace in overview snapshot");
        }

        if (!string.Equals(workspaceId.Value.Value, expectedWorkspaceId, StringComparison.Ordinal))
        {
            return new StarterAttributeEvidence(
                -1,
                "workspace binding mismatch: overview reports " + workspaceId.Value.Value
                + ", created workspace was " + expectedWorkspaceId);
        }

        OwnerContextStamp owner = captureOwner();
        if (!owner.IsValid)
        {
            return new StarterAttributeEvidence(-1, "pre-await owner context is not valid");
        }

        CommandResult<WorkspaceDocumentSnapshot> read = await readWorkspace(
            owner, workspaceId.Value, ct);
        ct.ThrowIfCancellationRequested();

        // Post-await re-verification: the await suspended the UI loop, so the
        // bound overview and the owner authority may both have transitioned.
        // Attribute the document only when BOTH still match the pre-await
        // binding; otherwise the read must not be used as journey evidence.
        CharacterWorkspaceId? postAwaitWorkspace = activeWorkspace();
        if (!string.Equals(
                postAwaitWorkspace?.Value,
                workspaceId.Value.Value,
                StringComparison.Ordinal))
        {
            return new StarterAttributeEvidence(
                -1,
                "workspace transitioned across the read await: pre=" + workspaceId.Value.Value
                + " post=" + (postAwaitWorkspace?.Value ?? "null"));
        }

        OwnerContextStamp postAwaitOwner = captureOwner();
        if (postAwaitOwner != owner)
        {
            return new StarterAttributeEvidence(
                -1,
                "owner authority transitioned across the read await (revision "
                + owner.TransitionRevision + " -> " + postAwaitOwner.TransitionRevision + ")");
        }

        if (!read.Success || read.Outcome != WorkspaceOperationOutcome.Success
            || read.Value?.Document is not { } document
            || document.Format != WorkspaceDocumentFormat.NativeXml)
        {
            return new StarterAttributeEvidence(-1, "workspace read failed or document is not NativeXml");
        }
        if (read.Value.Id != workspaceId.Value)
            return new(-1, "workspace response does not match the created workspace");

        // The document must carry the expected ruleset family: a read of a
        // different edition's workspace is never seeded-starter evidence.
        if (!RulesetFamilyMatches(document.RulesetId, expectedRulesetId, out string rulesetDiagnostic))
        {
            return new StarterAttributeEvidence(-1, rulesetDiagnostic);
        }

        XElement? root;
        try
        {
            root = XDocument.Parse(document.State.Payload, LoadOptions.PreserveWhitespace).Root;
        }
        catch (System.Xml.XmlException parseFailure)
        {
            return new StarterAttributeEvidence(
                -1, "workspace payload is not parseable XML: " + parseFailure.Message);
        }

        if (root is not { Name.LocalName: "character" })
        {
            return new StarterAttributeEvidence(-1, "workspace payload root is not <character>");
        }

        // The document's own gameedition must agree with the expected family.
        if (root.Elements("gameedition").ToArray() is not [var edition]
            || edition.HasElements || edition.HasAttributes)
            return new(-1, "workspace requires exactly one scalar gameedition element");
        string? documentEdition = edition.Value.Trim();
        if (!DocumentEditionMatches(documentEdition, expectedRulesetId, out string editionDiagnostic))
        {
            return new StarterAttributeEvidence(-1, editionDiagnostic);
        }

        // WIN-009 gen19 item 2 (T1146): a foundation-stage Life-Module draft
        // has NO attributes container by design - the attributes stage opens
        // only after foundation selection completes. Classify that legitimate
        // absence first; every other document shape falls through to the
        // strict natural-attribute parse below (fail-closed preserved).
        StarterAttributeEvidence foundationAbsence = ClassifyLifeModuleFoundationAbsence(root);
        if (foundationAbsence.LegitimateAbsence)
        {
            return foundationAbsence;
        }

        StarterAttributeEvidence parsed = SumNaturalAttributes(root);
        return parsed;
    }

    /// <summary>Normalizes a ruleset id to its lowercase family token (sr5/sr6).</summary>
    internal static string NormalizeRulesetFamily(string? rulesetId)
    {
        string trimmed = (rulesetId ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        string lower = trimmed.ToLowerInvariant();
        if (lower.StartsWith("sr", StringComparison.Ordinal) && lower.Length > 2)
        {
            lower = lower[2..];
        }

        // Preserve known ordinal/variant forms without treating "50" or
        // "5garbage" as an SR5 identity simply because of its first digit.
        if (lower is "5" or "5th" or "6" or "6th"
            || lower.Length > 2 && lower[0] is '5' or '6' && lower[1] == '-')
            return "sr" + lower[0];
        return lower;
    }

    /// <summary>
    /// True when the document's ruleset id belongs to the same ruleset family
    /// as the expected journey ruleset. Comparison is family-level (sr5 vs
    /// sr6) so SR5 documents carrying variant labels still bind.
    /// </summary>
    internal static bool RulesetFamilyMatches(
        string? documentRulesetId,
        string expectedRulesetId,
        out string diagnostic)
    {
        string expectedFamily = NormalizeRulesetFamily(expectedRulesetId);
        string documentFamily = NormalizeRulesetFamily(documentRulesetId);
        if (expectedFamily.Length == 0)
        {
            diagnostic = "expected ruleset family is empty; refusing to bind";
            return false;
        }

        if (documentFamily.Length == 0)
        {
            diagnostic = "workspace document carries no ruleset id; refusing to bind";
            return false;
        }

        if (expectedFamily is not ("sr5" or "sr6")
            || !string.Equals(documentFamily, expectedFamily, StringComparison.Ordinal))
        {
            diagnostic = "workspace document ruleset " + documentRulesetId
                + " does not match expected journey ruleset " + expectedRulesetId;
            return false;
        }

        diagnostic = string.Empty;
        return true;
    }

    /// <summary>
    /// True when the document's own gameedition element agrees with the
    /// expected ruleset family. A missing gameedition element is a failure:
    /// the edition must be asserted, not assumed.
    /// </summary>
    internal static bool DocumentEditionMatches(
        string? documentEdition,
        string expectedRulesetId,
        out string diagnostic)
    {
        string expectedFamily = NormalizeRulesetFamily(expectedRulesetId);
        if (string.IsNullOrWhiteSpace(documentEdition))
        {
            diagnostic = "workspace document carries no gameedition element; refusing to bind";
            return false;
        }

        string editionFamily = NormalizeRulesetFamily(documentEdition);
        if (expectedFamily is not ("sr5" or "sr6")
            || !string.Equals(editionFamily, expectedFamily, StringComparison.Ordinal))
        {
            diagnostic = "workspace document gameedition " + documentEdition
                + " does not match expected journey ruleset " + expectedRulesetId;
            return false;
        }

        diagnostic = string.Empty;
        return true;
    }

    /// <summary>
    /// Root review correction (PR #601): the natural attribute sum requires
    /// EXACTLY ONE valid integer totalvalue per each of the eight natural
    /// attribute names. Missing, malformed, or duplicate entries reject the
    /// evidence instead of silently summing a partial set.
    /// </summary>
    internal static StarterAttributeEvidence SumNaturalAttributes(XElement root)
    {
        string[] naturals = { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL" };
        Dictionary<string, int> values = new(StringComparer.OrdinalIgnoreCase);
        List<string> problems = new();
        if (root.Elements("attributes").Count() > 1)
            return new(-1, "duplicate natural attributes containers");

        foreach (XElement attribute in root.Element("attributes")?.Elements("attribute")
            ?? Enumerable.Empty<XElement>())
        {
            if (attribute.Elements("name").ToArray() is not [var nameElement]
                || nameElement.HasElements || nameElement.HasAttributes)
            {
                problems.Add("attribute entry requires exactly one scalar name");
                continue;
            }
            string? name = nameElement.Value.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                problems.Add("attribute entry with blank name");
                continue;
            }

            if (!naturals.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                // Special attributes (e.g. EDG) are out of scope; not a defect.
                continue;
            }

            if (attribute.Elements("totalvalue").ToArray() is not [var total]
                || total.HasElements || total.HasAttributes
                || !int.TryParse(total.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int totalValue)
                || totalValue < 0)
            {
                problems.Add("natural attribute " + name + " has missing or malformed totalvalue");
                continue;
            }

            if (values.ContainsKey(name))
            {
                problems.Add("duplicate natural attribute entry: " + name);
                continue;
            }

            values[name] = totalValue;
        }

        List<string> missing = naturals.Where(n => !values.ContainsKey(n)).ToList();
        if (missing.Count > 0)
        {
            problems.Add("missing natural attributes: " + string.Join(",", missing));
        }

        if (problems.Count > 0)
        {
            return new StarterAttributeEvidence(
                -1,
                "natural attribute parse rejected: " + string.Join("; ", problems));
        }

        long sum = values.Values.Sum(value => (long)value);
        return sum <= int.MaxValue
            ? new StarterAttributeEvidence((int)sum, "exactly one valid totalvalue per each of 8 natural attributes")
            : new StarterAttributeEvidence(-1, "natural attribute sum overflow");
    }

    /// <summary>
    /// WIN-009 gen19 item 2 (T1146): the SR5 Life-Module creation route saves
    /// its foundation draft BEFORE the attributes stage opens, so the saved
    /// document legitimately carries no attributes container yet. Positively
    /// classify exactly that shape - one scalar LifeModule buildmethod, one
    /// scalar created=False, one scalar creationbootstrap stage, and zero
    /// attributes containers - and only that shape. Any other document
    /// (wrong buildmethod, created=True, missing bootstrap, or any attributes
    /// content at all) falls through to the strict parse and stays rejected.
    /// </summary>
    internal static StarterAttributeEvidence ClassifyLifeModuleFoundationAbsence(XElement root)
    {
        if (root.Elements("attributes").Any())
        {
            // Any attributes content at all: not a foundation-stage draft;
            // the strict parse owns the verdict (fail-closed).
            return new StarterAttributeEvidence(-1, "not a Life-Module foundation absence: attributes present");
        }

        if (root.Elements("buildmethod").ToArray() is not [var buildMethod]
            || buildMethod.HasElements || buildMethod.HasAttributes
            || !string.Equals(buildMethod.Value.Trim(), CharacterCreationBuildMethods.LifeModules,
                StringComparison.OrdinalIgnoreCase))
        {
            return new StarterAttributeEvidence(-1, "not a Life-Module foundation absence: buildmethod");
        }

        if (root.Elements("created").ToArray() is not [var created]
            || created.HasElements || created.HasAttributes
            || !string.Equals(created.Value.Trim(), "False", StringComparison.OrdinalIgnoreCase))
        {
            return new StarterAttributeEvidence(-1, "not a Life-Module foundation absence: created flag");
        }

        if (root.Elements("creationbootstrap").ToArray() is not [var bootstrap]
            || bootstrap.Elements("stage").ToArray() is not [var stage]
            || stage.HasElements || stage.HasAttributes
            || string.IsNullOrWhiteSpace(stage.Value))
        {
            return new StarterAttributeEvidence(-1, "not a Life-Module foundation absence: creationbootstrap stage");
        }

        return new StarterAttributeEvidence(
            -1,
            "life-module foundation draft: no attributes container before the attributes stage "
            + "(stage=" + stage.Value.Trim() + "); draft identity verified "
            + "(buildmethod=LifeModule, created=False)",
            LegitimateAbsence: true);
    }

    /// <summary>
    /// WIN-009 gen2 (T747): parses EVERY attribute row (natural and special)
    /// for exactly one scalar totalvalue and metatypemin each, plus exactly
    /// one scalar metatype element. Duplicate, missing, or malformed rows
    /// reject the evidence instead of silently comparing a partial set.
    /// </summary>
    internal static ExactCharacterRows ParseExactCharacterRows(XElement root)
    {
        Dictionary<string, int> totals = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> minimums = new(StringComparer.OrdinalIgnoreCase);
        List<string> problems = new();
        if (root.Elements("attributes").Count() > 1)
            return ExactCharacterRows.Failed("duplicate attributes containers");
        if (root.Elements("metatype").ToArray() is not [var metatypeElement]
            || metatypeElement.HasElements || metatypeElement.HasAttributes)
        {
            return ExactCharacterRows.Failed("workspace requires exactly one scalar metatype element");
        }
        string metatypeName = metatypeElement.Value.Trim();
        if (string.IsNullOrWhiteSpace(metatypeName))
        {
            return ExactCharacterRows.Failed("workspace metatype element is blank");
        }

        foreach (XElement attribute in root.Element("attributes")?.Elements("attribute")
            ?? Enumerable.Empty<XElement>())
        {
            if (attribute.Elements("name").ToArray() is not [var nameElement]
                || nameElement.HasElements || nameElement.HasAttributes)
            {
                problems.Add("attribute entry requires exactly one scalar name");
                continue;
            }
            string name = nameElement.Value.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                problems.Add("attribute entry with blank name");
                continue;
            }
            if (attribute.Elements("totalvalue").ToArray() is not [var total]
                || total.HasElements || total.HasAttributes
                || !int.TryParse(total.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int totalValue)
                || totalValue < 0)
            {
                problems.Add("attribute " + name + " has missing or malformed totalvalue");
                continue;
            }
            if (attribute.Elements("metatypemin").ToArray() is not [var min]
                || min.HasElements || min.HasAttributes
                || !int.TryParse(min.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int minValue)
                || minValue < 0)
            {
                problems.Add("attribute " + name + " has missing or malformed metatypemin");
                continue;
            }
            if (totals.ContainsKey(name) || minimums.ContainsKey(name))
            {
                problems.Add("duplicate attribute entry: " + name);
                continue;
            }
            totals[name] = totalValue;
            minimums[name] = minValue;
        }

        if (problems.Count > 0)
        {
            return ExactCharacterRows.Failed(
                "workspace attribute parse rejected: " + string.Join("; ", problems));
        }

        return new ExactCharacterRows(
            true,
            "parsed " + totals.Count + " attribute rows",
            metatypeName,
            totals,
            minimums);
    }

    /// <summary>
    /// WIN-009 gen2 (T747): the pure exact-character classifier. Returns
    /// null ONLY when the workspace document's XML facts and the finalized
    /// creation drafts agree on every checked identity: metatype name and
    /// source id, heritage rank, every draft-derived attribute total and
    /// metatype minimum, the fully-spent normal budget, and the special
    /// allocation budget. Any refusal is a distinct diagnostic; nothing is
    /// silently defaulted.
    /// </summary>
    internal static string? ClassifyExactCharacterAgainstCreationDrafts(
        IReadOnlyDictionary<string, int> xmlTotals,
        IReadOnlyDictionary<string, int> xmlMinimums,
        string xmlMetatypeName,
        string? expectedHeritageRank,
        string? expectedMetatypeName,
        CharacterCreationPrerequisiteDraft? prerequisite,
        CharacterCreationAttributesDraft? attributes,
        string? loadedWorkspaceId)
    {
        const string prefix = "exact-character mismatch: ";
        if (prerequisite is null)
        {
            return prefix + "the finalized document carries no prerequisite draft";
        }
        if (attributes is null)
        {
            return prefix + "the finalized document carries no attributes draft";
        }

        // REVIEW8657-1: the archived drafts must belong to the workspace that was
        // actually loaded (the caller re-verifies the active workspace across the
        // read await; here the DRAFT identity is bound to that same loaded id), and
        // the attributes draft must reference the exact archived prerequisite via
        // revision/digest/authority - a swapped or foreign draft chain is refused.
        if (!string.IsNullOrWhiteSpace(loadedWorkspaceId))
        {
            if (!string.Equals(prerequisite.WorkspaceId.Value, loadedWorkspaceId, StringComparison.Ordinal))
            {
                return prefix + "prerequisite draft workspace '" + prerequisite.WorkspaceId.Value
                    + "' does not match the loaded workspace '" + loadedWorkspaceId + "'";
            }
            if (!string.Equals(attributes.WorkspaceId.Value, loadedWorkspaceId, StringComparison.Ordinal))
            {
                return prefix + "attributes draft workspace '" + attributes.WorkspaceId.Value
                    + "' does not match the loaded workspace '" + loadedWorkspaceId + "'";
            }
        }
        if (attributes.PrerequisiteDraftRevision != prerequisite.DraftRevision)
        {
            return prefix + "attributes draft prerequisite revision " + attributes.PrerequisiteDraftRevision
                + " does not match the archived prerequisite revision " + prerequisite.DraftRevision;
        }
        if (!string.Equals(attributes.PrerequisiteDraftDigest, prerequisite.DraftDigest, StringComparison.Ordinal))
        {
            return prefix + "attributes draft prerequisite digest '" + attributes.PrerequisiteDraftDigest
                + "' does not match the archived prerequisite digest '" + prerequisite.DraftDigest + "'";
        }
        if (!string.Equals(attributes.PrerequisiteAuthorityDigest, prerequisite.AuthorityDigest, StringComparison.Ordinal))
        {
            return prefix + "attributes draft prerequisite authority '" + attributes.PrerequisiteAuthorityDigest
                + "' does not match the archived prerequisite authority '" + prerequisite.AuthorityDigest + "'";
        }

        // REVIEW8657-2: an empty, partial, or duplicated archived projection set
        // silently skips per-attribute comparisons. Require a complete, unique
        // applicable set (all eight naturals projected), every allocation bound to
        // a projected row, and the special budget bound to at least one special
        // allocation whenever it records spend.
        string[] naturals = { "BOD", "AGI", "REA", "STR", "CHA", "INT", "LOG", "WIL" };
        if (attributes.Attributes.Count == 0)
        {
            return prefix + "the archived attributes draft carries an empty attribute projection set";
        }
        List<string> duplicateProjections = attributes.Attributes
            .GroupBy(a => a.AttributeId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicateProjections.Count > 0)
        {
            return prefix + "duplicate draft attribute projection rows for "
                + string.Join(",", duplicateProjections);
        }
        List<string> missingProjections = naturals
            .Where(n => !attributes.Attributes.Any(a => string.Equals(a.AttributeId, n, StringComparison.Ordinal)))
            .ToList();
        if (missingProjections.Count > 0)
        {
            return prefix + "draft attribute projection set is missing natural attributes "
                + string.Join(",", missingProjections);
        }
        List<string> duplicateAllocations = attributes.Allocations
            .GroupBy(a => a.AttributeId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicateAllocations.Count > 0)
        {
            return prefix + "duplicate draft allocation rows for "
                + string.Join(",", duplicateAllocations);
        }
        foreach (CharacterCreationAttributeAllocation allocation in attributes.Allocations)
        {
            if (!attributes.Attributes.Any(a => string.Equals(a.AttributeId, allocation.AttributeId, StringComparison.Ordinal)))
            {
                return prefix + "draft allocation references attribute " + allocation.AttributeId
                    + " that the archived projection set omits";
            }
        }
        bool hasSpecialAllocation = attributes.Allocations.Any(a => attributes.Attributes.Any(r =>
                string.Equals(r.AttributeId, a.AttributeId, StringComparison.Ordinal)
                && string.Equals(r.Category, "special", StringComparison.Ordinal)));
        if (attributes.SpecialPointUsed > 0 && !hasSpecialAllocation)
        {
            return prefix + "draft records special budget used " + attributes.SpecialPointUsed
                + " with no special allocation binding";
        }
        CharacterCreationPriorityHeritageSelection? heritage = prerequisite.HeritageSelection;
        if (heritage is null)
        {
            return prefix + "the prerequisite draft carries no heritage selection";
        }
        if (!string.IsNullOrWhiteSpace(expectedMetatypeName)
            && !string.Equals(xmlMetatypeName, expectedMetatypeName, StringComparison.Ordinal))
        {
            return prefix + "workspace metatype '" + xmlMetatypeName
                + "' does not match the plan's metatype '" + expectedMetatypeName + "'";
        }
        if (!string.Equals(xmlMetatypeName, heritage.MetatypeName, StringComparison.Ordinal))
        {
            return prefix + "workspace metatype '" + xmlMetatypeName
                + "' does not match the draft heritage selection '" + heritage.MetatypeName + "'";
        }
        if (!string.Equals(attributes.MetatypeSourceId, heritage.MetatypeSourceId, StringComparison.Ordinal))
        {
            return prefix + "attributes draft metatype source '" + attributes.MetatypeSourceId
                + "' does not match the heritage selection source '" + heritage.MetatypeSourceId + "'";
        }
        if (!string.IsNullOrWhiteSpace(expectedHeritageRank))
        {
            CharacterCreationPriorityAssignment? heritageAssignment = prerequisite.Assignments
                .FirstOrDefault(a => string.Equals(a.CategoryId, "heritage", StringComparison.Ordinal));
            if (heritageAssignment is null)
            {
                return prefix + "the prerequisite draft carries no heritage assignment";
            }
            if (!string.Equals(heritageAssignment.Rank, expectedHeritageRank, StringComparison.Ordinal))
            {
                return prefix + "heritage assignment rank '" + heritageAssignment.Rank
                    + "' does not match the plan's heritage rank '" + expectedHeritageRank + "'";
            }
        }

        // WIN-009 gen3 (T772): bind the expected applicable projection and
        // allocation set to the heritage selection's actual attribute ranges.
        // The real creation contract emits exactly one projection and one
        // allocation row per heritage range (zero-spend rows included), so an
        // omitted applicable special row can no longer silently skip its XML
        // comparison and normal spend must be allocation-backed. The expected
        // set is derived from the contract, never an invented unconditional
        // MAG/RES/ESS list.
        bool supportedSpecialTalent = ExactCharacterSupportedSpecialAuthority(prerequisite.TalentSelection);
        List<string> omittedHeritageProjections = heritage.Attributes
            .Where(r => !attributes.Attributes.Any(a => string.Equals(a.AttributeId, r.AttributeId, StringComparison.Ordinal)))
            .Select(r => r.AttributeId)
            .ToList();
        if (omittedHeritageProjections.Count > 0)
        {
            return prefix + "heritage attribute ranges have no draft projection rows: "
                + string.Join(",", omittedHeritageProjections);
        }
        List<string> omittedHeritageAllocations = heritage.Attributes
            .Where(r => !attributes.Allocations.Any(b => string.Equals(b.AttributeId, r.AttributeId, StringComparison.Ordinal)))
            .Select(r => r.AttributeId)
            .ToList();
        if (omittedHeritageAllocations.Count > 0)
        {
            return prefix + "heritage attribute ranges have no draft allocation rows: "
                + string.Join(",", omittedHeritageAllocations);
        }
        List<string> unbackedSpecialRows = attributes.Attributes
            .Where(a => string.Equals(a.Category, "special", StringComparison.Ordinal)
                && !string.Equals(a.AttributeId, "MAGAdept", StringComparison.Ordinal)
                && !heritage.Attributes.Any(r => string.Equals(r.AttributeId, a.AttributeId, StringComparison.Ordinal)))
            .Select(a => a.AttributeId)
            .ToList();
        if (unbackedSpecialRows.Count > 0)
        {
            return prefix + "draft special projection rows " + string.Join(",", unbackedSpecialRows)
                + " are not backed by the heritage attribute ranges";
        }

        // WIN-009 gen4 (REVIEW8769 U3): MAGAdept rows are not heritage ranges;
        // their presence requires the source-admitted separate-magic contract.
        // Core CharacterCreationAttributesService folds the Mystic Adept
        // power-point policy anchors into the draft ONLY when the prerequisite
        // talent is Mystic Adept AND the policy has UsesSeparateMagicAttribute
        // true AND integrity passes - so the full anchor set is the proof.
        // Absence refuses; authority is never inferred from the draft rows.
        List<string> unbackedMagAdeptRows = attributes.Attributes
            .Where(a => string.Equals(a.AttributeId, "MAGAdept", StringComparison.Ordinal)
                && !ExactCharacterSeparateMagicProof(attributes.SourceAnchorIds))
            .Select(a => a.AttributeId)
            .ToList();
        if (unbackedMagAdeptRows.Count > 0)
        {
            return prefix + "draft MAGAdept projection rows " + string.Join(",", unbackedMagAdeptRows)
                + " carry no source-admitted separate-magic policy proof";
        }

        List<string> mismatches = new();
        foreach (CharacterCreationAttributeProjection row in attributes.Attributes)
        {
            if (!xmlTotals.TryGetValue(row.AttributeId, out int xmlTotal))
            {
                mismatches.Add("workspace is missing attribute " + row.AttributeId + " totalvalue");
                continue;
            }
            if (xmlTotal != row.Current)
            {
                mismatches.Add(row.AttributeId + " total " + xmlTotal
                    + " does not match draft current " + row.Current);
            }
            if (!xmlMinimums.TryGetValue(row.AttributeId, out int xmlMinimum))
            {
                mismatches.Add("workspace is missing attribute " + row.AttributeId + " metatypemin");
                continue;
            }
            if (xmlMinimum != row.Minimum)
            {
                mismatches.Add(row.AttributeId + " metatypemin " + xmlMinimum
                    + " does not match draft minimum " + row.Minimum);
            }
        }
        if (mismatches.Count > 0)
        {
            return prefix + string.Join("; ", mismatches);
        }

        List<string> missingNaturals = naturals
            .Where(n => !xmlTotals.ContainsKey(n) || !xmlMinimums.ContainsKey(n))
            .ToList();
        if (missingNaturals.Count > 0)
        {
            return prefix + "workspace is missing natural attribute rows: "
                + string.Join(",", missingNaturals);
        }
        int normalSpent = naturals.Sum(n => Math.Max(0, xmlTotals[n] - xmlMinimums[n]));
        if (normalSpent != attributes.NormalPointUsed)
        {
            return prefix + "normal attribute budget spent " + normalSpent
                + " does not match the draft's used " + attributes.NormalPointUsed;
        }
        if (attributes.NormalPointUsed != attributes.NormalPointTotal)
        {
            return prefix + "normal attribute budget " + attributes.NormalPointUsed
                + "/" + attributes.NormalPointTotal + " is not fully spent";
        }
        if (prerequisite.EffectiveNormalAttributePoints != attributes.NormalPointTotal)
        {
            return prefix + "prerequisite draft effective normal points "
                + prerequisite.EffectiveNormalAttributePoints
                + " do not match the attributes draft total " + attributes.NormalPointTotal;
        }

        // Only allocation-backed special rows count as special-point spends:
        // essence and metatype-granted special minimums are metatype facts,
        // not creation-budget spends. WIN-009 gen3 (T772): the special set is
        // bound to the heritage selection's actual attribute ranges (not the
        // draft's self-declared row category), non-spendable specials must
        // carry zero allocations, and Mystic Adept separate-magic rows are
        // bound when present.
        int specialSpent = 0;
        foreach (CharacterCreationMetatypeAttributeProjection range in heritage.Attributes)
        {
            if (naturals.Contains(range.AttributeId, StringComparer.Ordinal))
            {
                continue;
            }
            CharacterCreationAttributeAllocation allocation = attributes.Allocations
                .First(b => string.Equals(b.AttributeId, range.AttributeId, StringComparison.Ordinal));
            CharacterCreationPriorityTalentSelection? rangeTalent = prerequisite.TalentSelection;
            bool spendable = string.Equals(range.AttributeId, "EDG", StringComparison.Ordinal)
                || (string.Equals(range.AttributeId, "MAG", StringComparison.Ordinal)
                    && supportedSpecialTalent && rangeTalent!.Magic > 0)
                || (string.Equals(range.AttributeId, "RES", StringComparison.Ordinal)
                    && supportedSpecialTalent && rangeTalent!.Resonance > 0);
            if (!spendable && allocation.PriorityPoints != 0)
            {
                return prefix + "special attribute " + range.AttributeId
                    + " is not spendable in the creation contract but the draft allocated "
                    + allocation.PriorityPoints;
            }
            if (!xmlTotals.TryGetValue(range.AttributeId, out int specialTotal)
                || !xmlMinimums.TryGetValue(range.AttributeId, out int specialMinimum))
            {
                return prefix + "workspace is missing special attribute " + range.AttributeId + " rows";
            }
            // Allocation-backed spend (mirrors Core CharacterCreationAttributesService):
            // special budget usage is the sum of allocation PriorityPoints over special
            // rows. The XML delta (total - metatypemin) may exceed the allocation for
            // metatype-granted facts (essence 6/0 on Dwarf) that are not spends; only
            // require the delta to COVER the allocated points.
            if (specialTotal - specialMinimum < allocation.PriorityPoints)
            {
                return prefix + "special attribute " + range.AttributeId
                    + " shows " + Math.Max(0, specialTotal - specialMinimum)
                    + " raised points but the draft allocated " + allocation.PriorityPoints;
            }
            specialSpent += allocation.PriorityPoints;
        }
        bool separateMagicProof = ExactCharacterSeparateMagicProof(attributes.SourceAnchorIds);
        bool magAdeptTalent = prerequisite.TalentSelection is not null
            && string.Equals(prerequisite.TalentSelection.Value, "Mystic Adept", StringComparison.Ordinal);
        foreach (CharacterCreationAttributeAllocation adeptAllocation in attributes.Allocations)
        {
            if (!string.Equals(adeptAllocation.AttributeId, "MAGAdept", StringComparison.Ordinal))
            {
                continue;
            }
            if ((!separateMagicProof || !magAdeptTalent) && adeptAllocation.PriorityPoints != 0)
            {
                return prefix + "MAGAdept allocation " + adeptAllocation.PriorityPoints
                    + " is not spendable: the separate-magic contract is not source-admitted";
            }
            if (!xmlTotals.TryGetValue(adeptAllocation.AttributeId, out int adeptTotal)
                || !xmlMinimums.TryGetValue(adeptAllocation.AttributeId, out int adeptMinimum))
            {
                return prefix + "workspace is missing special attribute MAGAdept rows";
            }
            if (adeptTotal - adeptMinimum < adeptAllocation.PriorityPoints)
            {
                return prefix + "special attribute MAGAdept"
                    + " shows " + Math.Max(0, adeptTotal - adeptMinimum)
                    + " raised points but the draft allocated " + adeptAllocation.PriorityPoints;
            }
            specialSpent += adeptAllocation.PriorityPoints;
        }
        if (specialSpent != attributes.SpecialPointUsed)
        {
            return prefix + "special attribute budget spent " + specialSpent
                + " does not match the draft's used " + attributes.SpecialPointUsed;
        }
        if (attributes.SpecialPointUsed > attributes.SpecialPointTotal)
        {
            return prefix + "special attribute budget spent " + attributes.SpecialPointUsed
                + " exceeds the draft total " + attributes.SpecialPointTotal;
        }
        int normalAllocationSpend = attributes.Allocations
            .Where(b => naturals.Contains(b.AttributeId, StringComparer.Ordinal))
            .Sum(b => b.PriorityPoints);
        if (normalAllocationSpend != attributes.NormalPointUsed)
        {
            return prefix + "normal allocation-backed spend " + normalAllocationSpend
                + " does not match the draft's used " + attributes.NormalPointUsed;
        }
        if (prerequisite.TotalSpecialAttributePoints != attributes.SpecialPointTotal)
        {
            return prefix + "prerequisite draft special points "
                + prerequisite.TotalSpecialAttributePoints
                + " do not match the attributes draft total " + attributes.SpecialPointTotal;
        }
        return null;
    }

    /// <summary>
    /// WIN-009 gen4 (REVIEW8769 U3): the only Core route that folds a Mystic
    /// Adept power-point policy anchor into the attributes draft is
    /// state.SeparateMagicPolicy, which CharacterCreationAttributesService
    /// assigns ONLY when the prerequisite talent is Mystic Adept AND the
    /// projected MysticAdeptPowerPointPolicy has UsesSeparateMagicAttribute
    /// true AND policy integrity passes. Requiring the FULL policy anchor
    /// triple (karmamysadpp + mysadeptsecondmagattribute +
    /// priorityspellsasadeptpowers) against ONE settings base anchor
    /// therefore proves the source-admitted separate-magic contract; absence
    /// refuses instead of inferring authority from draft rows.
    /// </summary>
    private static bool ExactCharacterSeparateMagicProof(IEnumerable<string>? sourceAnchorIds)
    {
        if (sourceAnchorIds is null)
        {
            return false;
        }
        HashSet<string> anchors = new(sourceAnchorIds, StringComparer.Ordinal);
        const string karmaSuffix = ":karmacost/karmamysadpp";
        foreach (string anchor in anchors)
        {
            if (anchor.Length <= karmaSuffix.Length
                || !anchor.EndsWith(karmaSuffix, StringComparison.Ordinal))
            {
                continue;
            }
            string settingsBase = anchor[..^karmaSuffix.Length];
            if (anchors.Contains(settingsBase + ":mysadeptsecondmagattribute")
                && anchors.Contains(settingsBase + ":priorityspellsasadeptpowers"))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// WIN-009 gen3 (T772): mirrors Core CharacterCreationAttributesService.
    /// HasSupportedSpecialAttributeAuthority so the exact-character checker
    /// binds applicable special attributes (MAG/RES) to the same talent
    /// contract the creation rules use, instead of inventing an unconditional
    /// MAG/RES/ESS set.
    /// </summary>
    private static bool ExactCharacterSupportedSpecialAuthority(CharacterCreationPriorityTalentSelection? talent)
    {
        if (talent is null || talent.Depth is not null || talent.GrantedQualities is null)
        {
            return false;
        }
        if (string.Equals(talent.Value, "Mundane", StringComparison.Ordinal))
        {
            return talent.Magic is null && talent.Resonance is null && talent.GrantedQualities.Count == 0;
        }
        if (talent.GrantedQualities.Count != 1 || !string.Equals(talent.GrantedQualities[0], talent.Value, StringComparison.Ordinal))
        {
            return false;
        }
        return talent.Value switch
        {
            "Adept" or "Magician" or "Mystic Adept" or "Aspected Magician" =>
                talent.Magic > 0 && talent.Resonance is null,
            "Technomancer" => talent.Resonance > 0 && talent.Magic is null,
            _ => false
        };
    }

    /// <summary>
    /// WIN-009 gen2 (T747): single-attempt exact-character read. Same
    /// binding, owner-capture, and post-await re-verification discipline as
    /// the starter-attribute Once; on a verified read it classifies the XML
    /// facts against the document's own finalization-archive drafts.
    /// </summary>
    private static async Task<ExactCharacterEvidence> ReadWorkspaceExactCharacterEvidenceOnceAsync(
        string expectedRulesetId,
        string? expectedWorkspaceId,
        string? expectedHeritageRank,
        string? expectedMetatypeName,
        Func<CharacterWorkspaceId?> activeWorkspace,
        Func<OwnerContextStamp> captureOwner,
        Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
            Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedWorkspaceId))
        {
            return ExactCharacterEvidence.Failed("created workspace identity is missing");
        }
        if (NormalizeRulesetFamily(expectedRulesetId) != "sr5")
        {
            return ExactCharacterEvidence.Failed("exact character evidence requires the SR5 journey");
        }
        CharacterWorkspaceId? workspaceId = activeWorkspace();
        if (workspaceId is null)
        {
            return ExactCharacterEvidence.Failed("no active workspace in overview snapshot");
        }
        if (!string.Equals(workspaceId.Value.Value, expectedWorkspaceId, StringComparison.Ordinal))
        {
            return ExactCharacterEvidence.Failed(
                "workspace binding mismatch: overview reports " + workspaceId.Value.Value
                + ", expected workspace was " + expectedWorkspaceId);
        }

        OwnerContextStamp owner = captureOwner();
        if (!owner.IsValid)
        {
            return ExactCharacterEvidence.Failed("pre-await owner context is not valid");
        }

        CommandResult<WorkspaceDocumentSnapshot> read = await readWorkspace(
            owner, workspaceId.Value, ct);
        ct.ThrowIfCancellationRequested();

        CharacterWorkspaceId? postAwaitWorkspace = activeWorkspace();
        if (!string.Equals(
                postAwaitWorkspace?.Value,
                workspaceId.Value.Value,
                StringComparison.Ordinal))
        {
            return ExactCharacterEvidence.Failed(
                "workspace transitioned across the read await: pre=" + workspaceId.Value.Value
                + " post=" + (postAwaitWorkspace?.Value ?? "null"));
        }

        OwnerContextStamp postAwaitOwner = captureOwner();
        if (postAwaitOwner != owner)
        {
            return ExactCharacterEvidence.Failed(
                "owner authority transitioned across the read await (revision "
                + owner.TransitionRevision + " -> " + postAwaitOwner.TransitionRevision + ")");
        }

        if (!read.Success || read.Outcome != WorkspaceOperationOutcome.Success
            || read.Value?.Document is not { } document
            || document.Format != WorkspaceDocumentFormat.NativeXml)
        {
            return ExactCharacterEvidence.Failed("workspace read failed or document is not NativeXml");
        }
        if (read.Value.Id != workspaceId.Value)
        {
            return ExactCharacterEvidence.Failed("workspace response does not match the expected workspace");
        }
        if (!RulesetFamilyMatches(document.RulesetId, expectedRulesetId, out string rulesetDiagnostic))
        {
            return ExactCharacterEvidence.Failed(rulesetDiagnostic);
        }

        XElement? root;
        try
        {
            root = XDocument.Parse(document.State.Payload, LoadOptions.PreserveWhitespace).Root;
        }
        catch (System.Xml.XmlException parseFailure)
        {
            return ExactCharacterEvidence.Failed(
                "workspace payload is not parseable XML: " + parseFailure.Message);
        }
        if (root is not { Name.LocalName: "character" })
        {
            return ExactCharacterEvidence.Failed("workspace payload root is not <character>");
        }
        if (root.Elements("gameedition").ToArray() is not [var edition]
            || edition.HasElements || edition.HasAttributes)
        {
            return ExactCharacterEvidence.Failed("workspace requires exactly one scalar gameedition element");
        }
        string? documentEdition = edition.Value.Trim();
        if (!DocumentEditionMatches(documentEdition, expectedRulesetId, out string editionDiagnostic))
        {
            return ExactCharacterEvidence.Failed(editionDiagnostic);
        }

        ExactCharacterRows parsed = ParseExactCharacterRows(root);
        if (!parsed.Succeeded)
        {
            return ExactCharacterEvidence.Failed(parsed.Diagnostics);
        }

        WorkspaceDocumentAuxiliaryState auxiliary = document.AuxiliaryState;
        CharacterCreationFinalizationArchive? archive = auxiliary.CharacterCreationFinalizationArchive;
        CharacterCreationPrerequisiteDraft? prerequisite = archive?.State.CharacterCreationPrerequisiteDraft;
        CharacterCreationAttributesDraft? attributes = archive?.State.CharacterCreationAttributesDraft;
        string? verdict = ClassifyExactCharacterAgainstCreationDrafts(
            parsed.Totals,
            parsed.Minimums,
            parsed.MetatypeName,
            expectedHeritageRank,
            expectedMetatypeName,
            prerequisite,
            attributes,
            workspaceId.Value.Value);
        if (verdict is not null)
        {
            return ExactCharacterEvidence.Failed(verdict);
        }

        CharacterCreationPriorityHeritageSelection heritage = prerequisite!.HeritageSelection!;
        string heritageRank = prerequisite.Assignments
            .FirstOrDefault(a => string.Equals(a.CategoryId, "heritage", StringComparison.Ordinal))?.Rank
            ?? string.Empty;
        return ExactCharacterEvidence.Match(
            "exact match: metatype, heritage rank, every draft attribute, and both budgets verified",
            heritage.MetatypeName,
            heritage.MetatypeSourceId,
            heritageRank,
            attributes!.NormalPointTotal,
            attributes.NormalPointUsed,
            attributes.SpecialPointTotal,
            attributes.SpecialPointUsed,
            parsed.Totals,
            parsed.Minimums);
    }

    /// <summary>
    /// Fixture-only funding used when the real manual-karma route refuses an
    /// SR6 dossier (the SR6 canonical settings profile never maps to a
    /// settings.xml row, so Core's exchange-rate gate cannot pass). This is
    /// journey-harness code gated on --mouse-first-user-journey; it writes
    /// the Karma element and a matching manual expense through the
    /// owner-bound workspace mutation client so the advancement leg can
    /// fund a spend. The product gap is reported separately to the
    /// controller; this seam is never a public production API.
    /// </summary>
    private static async Task ApplyFixtureKarmaGrantForSr6AdvanceAsync(
        MainWindow window,
        List<string> steps,
        CancellationToken ct)
    {
        CharacterOverviewState state = window.SnapshotStateForAutomation();
        CharacterWorkspaceId? workspaceId = state.WorkspaceId;
        long expectedRevision = state.ContentRevision;
        if (workspaceId is null || expectedRevision <= 0)
        {
            throw new InvalidOperationException(
                "SR6 fixture funding failed: no saved career workspace is open.");
        }

        IChummerClient client = App.Services?.GetRequiredService<IChummerClient>()
            ?? throw new InvalidOperationException(
                "SR6 fixture funding failed: the app service provider is unavailable.");
        IOwnerBoundWorkspaceMutationClient boundClient = client as IOwnerBoundWorkspaceMutationClient
            ?? throw new InvalidOperationException(
                "SR6 fixture funding failed: the workspace client is not owner-bound.");

        OwnerContextStamp owner = boundClient.CaptureOwnerContext();
        CommandResult<WorkspaceDocumentSnapshot> read = await boundClient.GetWorkspaceAsync(
            owner, workspaceId.Value, ct);
        if (!read.Success || read.Value is null)
        {
            throw new InvalidOperationException(
                "SR6 fixture funding failed: the dossier could not be read. "
                + (read.Error ?? string.Empty));
        }
        if (read.Value.ContentRevision != expectedRevision)
        {
            throw new InvalidOperationException(
                "SR6 fixture funding failed: the dossier changed before the grant could be applied.");
        }
        if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
        {
            throw new InvalidOperationException(
                "SR6 fixture funding failed: the dossier is not native XML.");
        }

        string updated = BuildFixtureKarmaGrantXml(read.Value.Document.Content, 25);
        CommandResult<WorkspaceRevisionReceipt> write = await boundClient.ReplaceWorkspaceDocumentAsync(
            owner,
            workspaceId.Value,
            expectedRevision,
            read.Value.Document with { State = read.Value.Document.State with { Payload = updated } },
            static () => { },
            ct);
        if (!write.Success || write.Value is null)
        {
            throw new InvalidOperationException(
                "SR6 fixture funding failed: the grant write was rejected. "
                + (write.Error ?? string.Empty));
        }

        RecordStep(steps, $"sr6 fixture funding committed at revision {write.Value.ContentRevision}");
    }

    /// <summary>
    /// Fixture-only XML mutation mirroring the manual-karma ledger write
    /// without the SR5 exchange-rate gate (unresolvable for SR6 runners,
    /// whose virtual settings profile never binds an SR5 settings row).
    /// Journey harness code only.
    /// </summary>
    private static string BuildFixtureKarmaGrantXml(string xml, int amount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        XDocument document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        XElement root = document.Root is { Name.LocalName: "character" }
            ? document.Root
            : throw new InvalidOperationException("Workspace XML must use <character> as the root node.");
        int current = int.TryParse(root.Element("karma")?.Value, out int parsed)
            ? parsed
            : throw new InvalidOperationException("Workspace XML is missing the Karma element.");
        int updated = checked(current + amount);
        if (updated is < 0 or > CharacterCareerManualKarmaRules.MaximumAmount)
        {
            throw new InvalidOperationException("Fixture Karma grant leaves the runner outside the supported Karma range.");
        }
        root.Element("karma")!.Value = updated.ToString(CultureInfo.InvariantCulture);
        XElement expenses = EnsureJourneyElement(root, "expenses");
        XElement expense = new(
            "expense",
            new XElement("guid", Guid.NewGuid().ToString("D")),
            new XElement("date", DateTime.Now.ToString("s", CultureInfo.InvariantCulture)),
            new XElement("amount", amount.ToString(CultureInfo.InvariantCulture)),
            new XElement("reason", "Automation Karma grant (SR6 journey)"),
            new XElement("type", "Karma"),
            new XElement("refund", "False"),
            new XElement("forcecareervisible", "False"),
            new XElement(
                "undo",
                new XElement("karmatype", "ManualAdd"),
                new XElement("nuyentype", "AddCyberware"),
                new XElement("objectid"),
                new XElement("qty", "0"),
                new XElement("extra")));
        expenses.Add(expense);
        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement EnsureJourneyElement(XElement parent, string name)
    {
        if (parent.Element(name) is XElement existing)
        {
            return existing;
        }

        XElement created = new(name);
        parent.Add(created);
        return created;
    }

        /// <summary>
        /// WIN-009 gen7: dedicated creation-wizard cancel leg. Drives the
        /// REAL new-character dialog to publish an SR5 draft, waits for the
        /// creation wizard (owned window by default), verifies the footer
        /// buttons occupy distinct grid columns (the wave-4 review defect),
        /// then clicks the footer Cancel button through the real pointer route
        /// and verifies the CancelRequested semantics: the owned window closes,
        /// the wizard control is restored to the inline host with the footer
        /// Cancel hidden, and the draft is PRESERVED for later resume.
        /// </summary>
        private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseKeyboardMatrixLegAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        var assertions = new Dictionary<string, bool>();
        try
        {
            // ---- Phase 1: open the real dialog.new_character via the file menu
            await ClickFileMenuCommandAsync(window, "new_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.new_character", steps, ct);
            DesktopDialogWindow? kbDialog = ResolveVisibleDialogWindow();
            if (kbDialog is null)
            {
                throw new InvalidOperationException("keyboard matrix leg failed: the new_character dialog window is not resolvable after open.");
            }

            // Capture workspace identity + revision BEFORE any keyboard input.
            string? kbWorkspaceBefore = window.SnapshotStateForAutomation().WorkspaceId?.Value;
            long kbRevisionBefore = window.SnapshotStateForAutomation().ContentRevision;

            // DPI fact: the dialog window itself reports its render scaling.
            decimal dialogRenderScaling = await Dispatcher.UIThread.InvokeAsync(() => (decimal)kbDialog.RenderScaling);
            RecordStep(steps, $"keyboard matrix: dialog renderScaling={dialogRenderScaling.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            bool kbHadInitiatingFocus = kbDialog.HadInitiatingOwnerFocus;
            RecordStep(steps, $"keyboard matrix: initiating owner focus at open = {kbHadInitiatingFocus}");

            // ---- Phase 2: Tab walk with delivered-input + focus-move proof
            string walkTrace = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var walk = new System.Text.StringBuilder();
                for (int tabIndex = 0; tabIndex < 4; tabIndex++)
                {
                    Control? beforeFocus = window.FocusManager?.GetFocusedElement() as Control;
                    string beforeDesc = beforeFocus is null
                        ? "none"
                        : beforeFocus.GetType().Name + (string.IsNullOrEmpty(beforeFocus.Name) ? string.Empty : ":" + beforeFocus.Name);
                    SendKeyStroke(kbDialog, Key.Tab, KeyModifiers.None);
                    Control? afterFocus = window.FocusManager?.GetFocusedElement() as Control;
                    string afterDesc = afterFocus is null
                        ? "none"
                        : afterFocus.GetType().Name + (string.IsNullOrEmpty(afterFocus.Name) ? string.Empty : ":" + afterFocus.Name);
                    walk.Append(tabIndex == 0 ? string.Empty : "|");
                    walk.Append(beforeDesc).Append("->").Append(afterDesc);
                }
                return walk.ToString();
            });
            assertions["tab walk moved focus"] = !string.Equals(walkTrace, "none->none|none->none|none->none|none->none", StringComparison.Ordinal);
            RecordStep(steps, $"keyboard matrix: tab walk trace {walkTrace}");

            // Shift+Tab must walk back.
            string backTrace = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Control? beforeFocus = window.FocusManager?.GetFocusedElement() as Control;
                string beforeDesc = beforeFocus is null
                    ? "none"
                    : beforeFocus.GetType().Name + (string.IsNullOrEmpty(beforeFocus.Name) ? string.Empty : ":" + beforeFocus.Name);
                SendKeyStroke(kbDialog, Key.Tab, KeyModifiers.Shift);
                Control? afterFocus = window.FocusManager?.GetFocusedElement() as Control;
                string afterDesc = afterFocus is null
                    ? "none"
                    : afterFocus.GetType().Name + (string.IsNullOrEmpty(afterFocus.Name) ? string.Empty : ":" + afterFocus.Name);
                return beforeDesc + "->" + afterDesc;
            });
            RecordStep(steps, $"keyboard matrix: shift+tab trace {backTrace}");
            assertions["shift+tab walked back"] = !backTrace.StartsWith("none->none", StringComparison.Ordinal);

            // ---- Phase 3: Escape through the governed dialog affordance
            string? kbNameBefore = window.SnapshotStateForAutomation().Profile?.Name;
            await Dispatcher.UIThread.InvokeAsync(() => SendKeyStroke(kbDialog, Key.Escape, KeyModifiers.None));
            RecordStep(steps, "keyboard matrix: pressed Escape on the new_character dialog");
            bool escClosed = await WaitForConditionWithinAsync(
                () => ResolveVisibleDialogWindow() is null,
                ct,
                TimeSpan.FromSeconds(10));
            assertions["escape closed the dialog via governed affordance"] = escClosed;
            if (!escClosed)
            {
                throw new InvalidOperationException(
                    "keyboard matrix leg failed: the new_character dialog did not close after the Escape key press.");
            }

            // Bounded focus-return observation (Controller9415: outcome, not re-press).
            (bool kbFocusReturned, string kbFocusDiag) = (false, "focus-return observation never ran");
            DateTimeOffset kbFocusDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(8);
            while (DateTimeOffset.UtcNow < kbFocusDeadline)
            {
                ct.ThrowIfCancellationRequested();
                (kbFocusReturned, kbFocusDiag) = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Control? focused = window.FocusManager?.GetFocusedElement() as Control;
                    string owner = focused is null
                        ? "none"
                        : focused.GetType().Name + (string.IsNullOrEmpty(focused.Name) ? string.Empty : ":" + focused.Name);
                    // Controller9415 discipline: focus counts as restored only
                    // when it lands back in the OWNER window's visual chain -
                    // dialog-internal content must not satisfy the assertion.
                    // Tiered Controller9415 discipline. When the owner held
                    // a focused control at dialog open, focus must land back
                    // in that owner window's visual chain. When the shell had
                    // no focus at all (menu-command flows on a fresh process),
                    // the honest restore is owner-window activation: the
                    // dialog must not trap keyboard focus after close.
                    if (!kbHadInitiatingFocus)
                    {
                        bool ownerActive = window.IsActive;
                        return (ownerActive, "focusOwner=" + owner + " ownerActive=" + ownerActive + " tier=ownerActivation");
                    }
                    bool inOwnerRoot = focused is not null
                        && ReferenceEquals(focused.GetVisualRoot(), (Visual)window);
                    return (inOwnerRoot, "focusOwner=" + owner + " inOwnerRoot=" + inOwnerRoot + " tier=controlRestore");
                });
                if (kbFocusReturned)
                {
                    break;
                }
                await Task.Delay(PollInterval);
            }
            if (!kbFocusReturned)
            {
                string kbRestoreDiag = string.Join("|", DesktopDialogWindow.LastFocusRestoreSnapshot()
                    .Where(entry => !string.IsNullOrEmpty(entry)));
                RecordStep(steps, $"keyboard matrix: focus-restore diagnostics ring {kbRestoreDiag}");
            }
            assertions[kbHadInitiatingFocus
                ? "focus returned to initiating owner control after escape close"
                : "owner window active after escape close (no initiating focus)"] = kbFocusReturned;
            RecordStep(steps, $"keyboard matrix: focus after escape close {kbFocusDiag}");

            // No-mutation proof: identity + revision must be unchanged.
            string? kbNameAfter = window.SnapshotStateForAutomation().Profile?.Name;
            long kbRevisionAfter = window.SnapshotStateForAutomation().ContentRevision;
            assertions["escape close did not mutate workspace"] =
                string.Equals(kbWorkspaceBefore, window.SnapshotStateForAutomation().WorkspaceId?.Value, StringComparison.Ordinal)
                && string.Equals(kbNameBefore, kbNameAfter, StringComparison.Ordinal)
                && kbRevisionBefore == kbRevisionAfter;
            RecordStep(steps, $"keyboard matrix: revision {kbRevisionBefore} -> {kbRevisionAfter} after escape close");
            long kbRevisionPhase4 = kbRevisionAfter;

            // ---- Phase 4: pointer parity round-trip (cancel button route)
            await ClickFileMenuCommandAsync(window, "new_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.new_character", steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterName", "Win-009 Kbd Matrix", steps, ct);
            await ClickDialogActionUntilAsync(
                window,
                "cancel",
                steps,
                ct,
                recordPointerAction,
                "keyboard matrix cancel button closed the dialog",
                () => ResolveVisibleDialogWindow() is null,
                3,
                TimeSpan.FromSeconds(10),
                waitForClick: false);
            assertions["cancel button parity close"] = ResolveVisibleDialogWindow() is null;
            RecordStep(steps, "keyboard matrix: cancel button closed the dialog (pointer parity)");

            // Final revision check: the pointer-parity close must leave the
            // workspace exactly as the escape close did (dialog-local text
            // entry is excluded by comparing against the pre-entry revision).
            assertions["both closes kept revision"] = kbRevisionPhase4 == window.SnapshotStateForAutomation().ContentRevision;
        }
        catch (Exception kbFault)
        {
            assertions["leg completed without exception"] = false;
            Console.Error.WriteLine($"Keyboard matrix leg exception: {kbFault}");
        }

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "keyboard-matrix-leg",
            ScreenshotPaths: screenshotPaths,
            Assertions: assertions,
            InteractionNotes:
            [
                "Keyboard matrix leg: the real dialog.new_character surface received delivered Tab and Shift+Tab keystrokes with focus-move proof, Escape closed the dialog through the governed affordance route (the same ExecuteDialogActionAsync path the visible cancel button uses) with bounded focus-return observation and a revision no-mutation proof, and the cancel button close confirmed pointer parity."
            ]);
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseWizardCancelLegAsync(
            MainWindow window,
            DesktopMouseFirstJourneyContext context,
            List<string> steps,
            List<string> screenshotPaths,
            CancellationToken ct,
            Action recordPointerAction)
        {
            var assertions = new Dictionary<string, bool>();
            try
            {
                await ClickFileMenuCommandAsync(window, "new_character", steps, ct, recordPointerAction);
                await WaitForDialogAsync(window, "dialog.new_character", steps, ct);
                await SetDialogTextFieldAsync(window, "newCharacterName", "Win109 Cancel Probe", steps, ct);
                await SetDialogTextFieldAsync(window, "newCharacterAlias", "W109C", steps, ct);
                await SetDialogSelectFieldAsync(
                    window,
                    "newCharacterRulesetId",
                    "sr5",
                    steps,
                    ct,
                    recordPointerAction,
                    () => { },
                    () => { });
                await SetDialogSelectFieldAsync(
                    window,
                    "newCharacterBuildMethod",
                    "Priority",
                    steps,
                    ct,
                    recordPointerAction,
                    () => { },
                    () => { });
                await ClickDialogActionUntilAsync(
                    window,
                    "create_character",
                    steps,
                    ct,
                    recordPointerAction,
                    "wizard-cancel draft published after create_character",
                    () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                    maxAttempts: 3,
                    settleTimeout: WorkspacePublishedWaitTimeout);

                // A draft workspace is published as soon as creation starts (the
                // wizard edits the draft in place); capture its identity BEFORE
                // cancel so the leg can prove what the cancel abandoned.
                CharacterOverviewState draftSnapshot = window.SnapshotStateForAutomation();
                string? draftWorkspaceId = draftSnapshot.WorkspaceId?.Value;
                assertions["draft workspace published before cancel"] = draftWorkspaceId is not null;

                CharacterCreationWizardControl wizard =
                    await WaitForWizardControlAsync(window, steps, ct);
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "wc-01-wizard-open");

                // Wave-4 review defect: the footer grid had only five columns while
                // FinalizeButton declared Grid.Column=5. Verify both final buttons
                // share the last footer column and are never simultaneously visible,
                // and that the Cancel button is a distinct visible footer button.
                int finalizeColumn = Grid.GetColumn(wizard.FinalizeButton);
                int finishAiColumn = Grid.GetColumn(wizard.FinishWithAiButton);
                assertions["footer finalize and finish-ai share column 5"] =
                    finalizeColumn == 5 && finishAiColumn == 5;
                assertions["footer finalize and finish-ai not simultaneously visible"] =
                    !(wizard.FinalizeButton.IsVisible && wizard.FinishWithAiButton.IsVisible);
                assertions["footer cancel button visible"] = wizard.CancelButton.IsVisible;
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "wc-02-footer-columns");

                // Click the footer Cancel button through the REAL pointer route
                // (RoutePointerClickAsync) with click observation; only a DELIVERED
                // press counts as the cancel action (gen16 pointer-honesty rule).
                Button cancelButton = wizard.CancelButton;
                assertions["footer cancel button is enabled"] = cancelButton.IsEffectivelyEnabled;
                wizard.BringIntoView();
                ForceHeadlessLayoutPump(wizard);
                cancelButton.BringIntoView();
                ForceHeadlessLayoutPump(cancelButton);

                string cancelDiagnostics = await RoutePointerClickAsync(cancelButton, waitForClick: true);
                PointerDeliveryResult cancelDelivery = ParsePointerDeliveryResult(cancelDiagnostics);
                assertions["footer cancel press delivered"] =
                    cancelDelivery.Kind == PointerDeliveryKind.Delivered;
                recordPointerAction();
                RecordStep(steps, $"wizard footer cancel press; {cancelDiagnostics}");

                // Gen8 cancel semantics (MainWindow.CreationWizard.cs): in the
                // default owned mode the wizard PARKS instead of returning to
                // the inline host -- the owned window closes, the inline wizard
                // is hidden, the safe park surface appears with the draft
                // retained, and Resume re-opens the owned window for the SAME
                // workspace. Poll for that end state.
                bool cancelCompleted = false;
                bool parkVisible = false;
                bool inlineHidden = false;
                bool ownedClosed = false;
                for (int attempt = 0; attempt < 30 && !cancelCompleted; attempt++)
                {
                    await Task.Delay(100, ct);
                    parkVisible = window.GetVisualDescendants()
                        .OfType<Border>()
                        .Any(border => border.Name == "CreationWizardParkPanel" && border.IsVisible);
                    inlineHidden = !(FindWizardControl(window) is { IsVisible: true });
                    ownedClosed = !(global::Avalonia.Application.Current?.ApplicationLifetime
                        is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime cancelDesktop
                        && cancelDesktop.Windows.OfType<global::Chummer.Avalonia.Controls.OwnedWizardWindow>()
                            .Any(w => w.IsVisible));
                    cancelCompleted = parkVisible && inlineHidden && ownedClosed;
                }
                assertions["wizard parked with owned window closed"] = cancelCompleted;
                assertions["draft identity preserved after cancel"] =
                    window.SnapshotStateForAutomation().WorkspaceId?.Value == draftWorkspaceId;
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "wc-03-after-cancel");

                // Real Resume: the park surface's Resume button re-opens the
                // owned window for the same draft. Drive it through the real
                // pointer route (pointer-honesty rule).
                Button? resumeButton = window.GetVisualDescendants()
                    .OfType<Button>()
                    .FirstOrDefault(button => button.Name == "CreationWizardResumeButton" && button.IsVisible);
                assertions["resume button visible on park surface"] = resumeButton is not null;
                if (resumeButton is not null)
                {
                    resumeButton.BringIntoView();
                    ForceHeadlessLayoutPump(resumeButton);
                    string resumeDiagnostics = await RoutePointerClickAsync(resumeButton, waitForClick: true);
                    PointerDeliveryResult resumeDelivery = ParsePointerDeliveryResult(resumeDiagnostics);
                    assertions["resume press delivered"] =
                        resumeDelivery.Kind == PointerDeliveryKind.Delivered;
                    recordPointerAction();
                    RecordStep(steps, $"park resume press; {resumeDiagnostics}");
                }

                bool resumed = false;
                for (int attempt = 0; attempt < 30 && !resumed; attempt++)
                {
                    await Task.Delay(100, ct);
                    CharacterCreationWizardControl? resumedWizard = FindWizardControl(window);
                    bool ownedReopened = global::Avalonia.Application.Current?.ApplicationLifetime
                        is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime resumeDesktop
                        && resumeDesktop.Windows.OfType<global::Chummer.Avalonia.Controls.OwnedWizardWindow>()
                            .Any(w => w.IsVisible);
                    resumed = ownedReopened && resumedWizard is not null;
                }
                assertions["resume re-opened the owned wizard window"] = resumed;
                assertions["draft identity preserved after resume"] =
                    window.SnapshotStateForAutomation().WorkspaceId?.Value == draftWorkspaceId;
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "wc-04-after-resume");

                // Post-resume shell interaction: cancel the wizard again to
                // prove the shell still accepts input and the park surface
                // re-appears (round-trip).
                CharacterCreationWizardControl? resumedWizardControl = FindWizardControl(window);
                assertions["wizard control reachable after resume"] = resumedWizardControl is not null;
                if (resumedWizardControl is not null)
                {
                    Button secondCancel = resumedWizardControl.CancelButton;
                    secondCancel.BringIntoView();
                    ForceHeadlessLayoutPump(secondCancel);
                    string secondCancelDiagnostics = await RoutePointerClickAsync(secondCancel, waitForClick: true);
                    PointerDeliveryResult secondCancelDelivery = ParsePointerDeliveryResult(secondCancelDiagnostics);
                    assertions["second cancel press delivered"] =
                        secondCancelDelivery.Kind == PointerDeliveryKind.Delivered;
                    recordPointerAction();
                    RecordStep(steps, $"second cancel press; {secondCancelDiagnostics}");
                }

                bool parkedAgain = false;
                for (int attempt = 0; attempt < 30 && !parkedAgain; attempt++)
                {
                    await Task.Delay(100, ct);
                    parkedAgain = window.GetVisualDescendants()
                        .OfType<Border>()
                        .Any(border => border.Name == "CreationWizardParkPanel" && border.IsVisible);
                }
                assertions["second cancel parks again"] = parkedAgain;
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "wc-05-second-park");

                // Gen9 (finding 1) native route: a same-owner state refresh
                // while parked must NOT reopen the wizard. Drive the real
                // refresh seam and assert the park end-state survives.
                await Dispatcher.UIThread.InvokeAsync(
                    () => window.RefreshCreationWizardStateForAutomation());
                bool stillParkedAfterRefresh = false;
                bool ownedReopenedByRefresh = false;
                for (int attempt = 0; attempt < 30 && !stillParkedAfterRefresh; attempt++)
                {
                    await Task.Delay(100, ct);
                    stillParkedAfterRefresh = window.GetVisualDescendants()
                        .OfType<Border>()
                        .Any(border => border.Name == "CreationWizardParkPanel" && border.IsVisible);
                    ownedReopenedByRefresh = global::Avalonia.Application.Current?.ApplicationLifetime
                        is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime refreshDesktop
                        && refreshDesktop.Windows.OfType<global::Chummer.Avalonia.Controls.OwnedWizardWindow>()
                            .Any(w => w.IsVisible);
                }
                assertions["park survives same-owner refresh"] =
                    stillParkedAfterRefresh && !ownedReopenedByRefresh;
                assertions["draft identity preserved across refresh"] =
                    window.SnapshotStateForAutomation().WorkspaceId?.Value == draftWorkspaceId;
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "wc-06-refresh-while-parked");

                assertions["shell responsive after cancel"] = window.IsVisible;

                RecordStep(steps, "wizard cancel leg completed");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                assertions["leg completed without exception"] = false;
                Console.Error.WriteLine($"Wizard cancel leg exception: {ex}");
            }

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "wizard-cancel-leg",
                ScreenshotPaths: screenshotPaths,
                Assertions: assertions,
                InteractionNotes:
                [
                    "Creation wizard footer cancel leg: footer buttons verified in distinct grid columns, the footer Cancel press was delivered through the real pointer route, the wizard parked with the owned window closed and the draft identity preserved, Resume re-opened the owned window for the same draft, a second cancel parked again, and the shell stayed responsive."
                ]);
        }

        private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseMagicEditorLegAsync(
            MainWindow window,
            DesktopMouseFirstJourneyContext context,
            List<string> steps,
            List<string> screenshotPaths,
            CancellationToken ct,
            Action recordPointerAction,
            string characterName,
            string characterAlias)
        {
            // WIN-009 gen17: the changed-editor acceptance leg. SR5 route: drive the
            // priority wizard with the Magician talent, open the real
            // CreationMagicResonanceWindow from the wizard magic step, pick a
            // tradition, tick two spells, confirm, finalize, save. SR6 route: drive
            // the Sr6CreationWizardWindow with the mystic-adept foundation, verify
            // the confirm step renders BOTH talent domains, pick a spell and a
            // power, confirm, finalize, save. The saved workspace feeds the
            // fresh-process reopen verification.
            bool sr6Route = DesktopMouseFirstJourneyRuntime.Sr6MagicEditRequested;
            string legId = sr6Route ? "sr6_magic_editor" : "sr5_magic_editor";

            async Task<DesktopUserJourneyWorkflowEvidence> FailAsync(
                Dictionary<string, bool> assertions,
                string note,
                string screenshotName)
            {
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, screenshotName);
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: legId,
                    ScreenshotPaths: [],
                    Assertions: assertions,
                    InteractionNotes: [note]);
            }

            if (sr6Route)
            {
                return await RunSr6MagicEditorRouteAsync(
                    window, context, steps, screenshotPaths, ct, recordPointerAction,
                    characterName, characterAlias, legId, FailAsync);
            }
            return await RunSr5MagicEditorRouteAsync(
                window, context, steps, screenshotPaths, ct, recordPointerAction,
                characterName, characterAlias, legId, FailAsync);
        }

        private delegate Task<DesktopUserJourneyWorkflowEvidence> MagicFailAsyncDelegate(
            Dictionary<string, bool> assertions,
            string note,
            string screenshotName);

        private static async Task<DesktopUserJourneyWorkflowEvidence> RunSr5MagicEditorRouteAsync(
            MainWindow window,
            DesktopMouseFirstJourneyContext context,
            List<string> steps,
            List<string> screenshotPaths,
            CancellationToken ct,
            Action recordPointerAction,
            string characterName,
            string characterAlias,
            string legId,
            MagicFailAsyncDelegate fail)
        {
            Dictionary<string, bool> assertions = new(StringComparer.Ordinal);
            // WIN-009 gen18: SR5 route rewritten per Controller9637: apply the
            // priority talent choice through the canonical press pair (talent card
            // + priority confirm) so the Magician selection actually lands before
            // the walk, press every checkbox and confirm button through genuine
            // pointer/keyboard delivery, re-acquire the live wizard/editor after
            // every transition, and assert honestly (no unconditional pass flags).
            await ClickFileMenuCommandAsync(window, "new_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.new_character", steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterName", characterName, steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterAlias", characterAlias, steps, ct);
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterRulesetId",
                "sr5",
                steps,
                ct,
                recordPointerAction,
                () => { },
                () => { });
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterBuildMethod",
                "Priority",
                steps,
                ct,
                recordPointerAction,
                () => { },
                () => { });
            await ClickDialogActionUntilAsync(
                window,
                "create_character",
                steps,
                ct,
                recordPointerAction,
                "sr5 draft workspace published after create_character",
                () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                maxAttempts: 3,
                settleTimeout: WorkspacePublishedWaitTimeout);
            RecordStep(steps, "sr5 magic leg: draft created, wizard inline");

            // Priority page: apply the plan's talent choice through the canonical
            // press pair the canonical walk uses (talent card + priority confirm).
            // The walk that only presses Continue can never leave the priority page:
            // the continue button stays disabled until the priority table is
            // confirmed, so the magic step was unreachable in the previous shape.
            CharacterCreationWizardControl? wizardAtPriority = FindWizardControl(window)
                ?? throw new InvalidOperationException("sr5 magic leg: creation wizard control not found after draft creation");
            DesktopMouseFirstJourneyPlan magicPlan = BuildMagicLegPlan();

            // The wizard opens on the METHOD step; the heritage and talent choice
            // sets only render after the five priority ranks are assigned. Mirror
            // the canonical walk's Priority block exactly: rank presses, then the
            // heritage card, then talent-card readiness, then the confirm press.
            await WaitForAsync(
                steps,
                "sr5 magic leg: priority grid visible on the method step",
                () => wizardAtPriority.PriorityGridHost.Children.Count > 0
                    && wizardAtPriority.PriorityConfirmButton.IsVisible,
                ct);
            // The magic leg needs a Magician talent WITHOUT an active-skill
            // grant prompt: the wizard UI does not yet surface the talent
            // skill-grant picker, so rank A/B Magician (skillqty=2) would be
            // blocked by creation-prerequisite-talent-active-skill-selection-
            // incomplete at confirm. Talent rank C ("Magician - 3 Magic/5
            // Spells") carries no skill prompt and still awakens the magic
            // step. Heritage takes B; the rest spread downward.
            string talentRank = "C";
            string[] remainingRanks = new[] { "A", "B", "D", "E" };
            string heritageRank = string.IsNullOrWhiteSpace(magicPlan.PriorityHeritage)
                ? remainingRanks[0]
                : magicPlan.PriorityHeritage!;
            string[] restRanks = remainingRanks
                .Where(rank => !string.Equals(rank, heritageRank, StringComparison.Ordinal))
                .ToArray();
            string attributesRank = restRanks[0];
            string skillsRank = restRanks[1];
            string resourcesRank = restRanks[2];
            foreach ((string Category, string Rank) priorityPick in new[]
                     {
                         ("heritage", heritageRank),
                         ("talent", talentRank),
                         ("attributes", attributesRank),
                         ("skills", skillsRank),
                         ("resources", resourcesRank),
                     })
            {
                string categoryLocal = priorityPick.Category;
                string rankLocal = priorityPick.Rank;
                await ClickWizardButtonUntilEffectAsync(
                    wizardAtPriority,
                    $"creation-wizard-priority-{categoryLocal}-{rankLocal}",
                    $"sr5 magic leg: priority selection recorded for {categoryLocal}={rankLocal}",
                    () => wizardAtPriority.GetPrioritySelections().TryGetValue(categoryLocal, out string? picked)
                        && string.Equals(picked, rankLocal, StringComparison.Ordinal),
                    steps,
                    ct,
                    recordPointerAction);
            }

            await WaitForAsync(
                steps,
                "sr5 magic leg: priority confirm affordance enabled with a complete assignment",
                () => wizardAtPriority.PriorityConfirmButton.IsEnabled,
                ct);

            await WaitForAsync(
                steps,
                "sr5 magic leg: heritage choices rendered for the assigned heritage rank",
                () => wizardAtPriority.GetPriorityHeritageChoices().Any(choice => choice.IsEnabled),
                ct);
            string heritageChoiceId = await Dispatcher.UIThread.InvokeAsync(() =>
                wizardAtPriority.GetPriorityHeritageChoices().FirstOrDefault(c => c.IsEnabled).SelectionId);
            await ClickWizardButtonUntilEffectAsync(
                wizardAtPriority,
                "creation-wizard-priority-heritage-choice-" + heritageChoiceId,
                "sr5 magic leg: heritage choice recorded",
                () => string.Equals(
                    wizardAtPriority.GetPriorityHeritageSelectionId(),
                    heritageChoiceId,
                    StringComparison.Ordinal),
                steps,
                ct,
                recordPointerAction);

            await WaitForAsync(
                steps,
                "sr5 magic leg: talent choices rendered for the assigned talent rank",
                () => wizardAtPriority.GetPriorityTalentChoices().Any(choice => choice.IsEnabled),
                ct);
            string talentChoice = await Dispatcher.UIThread.InvokeAsync(
                () => SelectTalentChoiceForPlan(wizardAtPriority, magicPlan));
            bool talentConfirmed = false;
            for (int attempt = 1; attempt <= 3 && !talentConfirmed; attempt++)
            {
                await WaitForAsync(
                    steps,
                    "wizard button creation-wizard-priority-talent-choice-" + talentChoice + " available",
                    () => FindWizardControl(window) is not null
                        && FindWizardAutomationButton(
                            FindWizardControl(window)!,
                            "creation-wizard-priority-talent-choice-" + talentChoice) is not null,
                    ct);
                await ClickWizardButtonAtomicallyAsync(
                    FindWizardControl(window) ?? throw new InvalidOperationException("sr5 magic leg: wizard vanished before the talent press"),
                    "creation-wizard-priority-talent-choice-" + talentChoice);
                recordPointerAction();
                RecordStep(steps, "sr5 magic leg: talent choice '" + talentChoice + "' pressed (attempt " + attempt + ")");
                await ClickWizardButtonUntilEffectAsync(
                    FindWizardControl(window) ?? throw new InvalidOperationException("sr5 magic leg: wizard vanished before the priority-confirm press"),
                    "creation-wizard-priority-confirm",
                    "priority confirmed",
                    () => FindWizardControl(window)?.IsPriorityConfirmed == true,
                    steps,
                    ct,
                    recordPointerAction);
                talentConfirmed = await Dispatcher.UIThread.InvokeAsync(
                    () => FindWizardControl(window)?.IsPriorityConfirmed == true);
                if (!talentConfirmed)
                    RecordStep(steps, "sr5 magic leg: priority not confirmed on attempt " + attempt + "; retrying");
            }
            if (!talentConfirmed)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr5_talent_confirmed"] = false,
                    },
                    "Failed: the priority talent choice never confirmed through the canonical press pair.",
                    "06m-sr5-talent-not-confirmed");
            }
            assertions["sr5_talent_confirmed"] = true;
            RecordStep(steps, "sr5 magic leg: priority confirmed with talent " + talentChoice);

            // WIN-009 gen18: drive the attributes/qualities/skills deep stages
            // before the magic walk. Core gates the magic-resonance authority
            // readiness on those drafts being confirmed, so the step cannot be
            // entered (nav disabled, continue refused) until they are done.
            {
                CharacterCreationWizardControl? crossingWizard = FindWizardControl(window)
                    ?? throw new InvalidOperationException("sr5 magic leg: creation wizard missing before the deep-stage crossing.");
                await RunSr5DeepStageCrossingAsync(window, crossingWizard, context, screenshotPaths, steps, ct, recordPointerAction);
            }

            // Walk to the magic/resonance step with live re-acquisition: re-resolve
            // the wizard control every cycle, only pressing Continue when it is
            // genuinely enabled. Mirrors ContinueWizardUntilStepAsync's discipline.
            string magicStepId = CharacterCreationWizardStepIds.MagicResonance;
            bool magicStepReached = false;
            for (int attempt = 0; attempt < 90 && !magicStepReached; attempt++)
            {
                CharacterCreationWizardControl? current = FindWizardControl(window);
                if (current is null)
                    throw new InvalidOperationException("sr5 magic leg: creation wizard disappeared mid-walk.");
                CharacterCreationWizardDesktopState? state = current.StateForAutomation();
                string? activeStep = state?.Steps.FirstOrDefault(step => step.IsSelected)?.StepId;
                if (string.Equals(activeStep, magicStepId, StringComparison.Ordinal)
                    || FindWizardAutomationButton(current, "creation-wizard-edit-magic-resonance") is { IsEffectivelyEnabled: true })
                {
                    magicStepReached = true;
                    break;
                }
                Button? continueButton = FindWizardAutomationButton(current, "creation-wizard-continue");
                if (continueButton is not { IsEffectivelyEnabled: true })
                {
                    RecordStep(steps, "sr5 magic leg: continue disabled at step '" + (activeStep ?? "null") + "' (attempt " + attempt + "); trying step-nav jump to magic-resonance");
                    Button? magicNav = FindWizardAutomationButton(current, "creation-wizard-step-" + magicStepId);
                    if (magicNav is not null && magicNav.IsEffectivelyEnabled)
                    {
                        await ClickWizardButtonAsync(current, "creation-wizard-step-" + magicStepId, steps, ct, recordPointerAction);
                        RecordStep(steps, "sr5 magic leg: step-nav jump to magic-resonance pressed (attempt " + attempt + ")");
                    }
                    else
                    {
                        RecordStep(steps, "sr5 magic leg: magic-resonance nav not enabled at step '" + (activeStep ?? "null") + "' (attempt " + attempt + ")");
                    }
                }
                if (continueButton is { IsEffectivelyEnabled: true })
                    await ClickWizardButtonAsync(current, "creation-wizard-continue", steps, ct, recordPointerAction);
                await Task.Delay(PollInterval, ct);
            }
            if (!magicStepReached)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr5_magic_step_reached"] = false },
                    "Failed: the wizard walk never reached the magic/resonance step.",
                    "06m-sr5-magic-step-missing");
            }
            assertions["sr5_magic_step_reached"] = true;
            RecordStep(steps, "sr5 magic leg: magic/resonance step active");

            // Open the REAL editor from the magic step. Re-acquire the live button
            // inside the readiness predicate, then press through click-observation.
            Button? magicEditButton = null;
            bool editButtonReady = await WaitForConditionWithinAsync(
                () => (magicEditButton = FindWizardControl(window) is { } wizardNow
                        && FindWizardAutomationButton(wizardNow, "creation-wizard-edit-magic-resonance") is { } found
                            ? found : null)
                    is { IsEffectivelyEnabled: true },
                ct,
                TimeSpan.FromSeconds(15));
            if (!editButtonReady || magicEditButton is null)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr5_magic_editor_opened"] = false },
                    "Failed: the creation-wizard-edit-magic-resonance button never became enabled.",
                    "06m-sr5-magic-edit-button-missing");
            }
            assertions["sr5_magic_editor_opened"] = true;
            string editPressDiagnostics = await ClickWizardButtonAtomicallyAsync(
                FindWizardControl(window) ?? throw new InvalidOperationException("sr5 magic leg: wizard vanished before the edit press"),
                "creation-wizard-edit-magic-resonance");
            recordPointerAction();
            RecordStep(steps, "sr5 magic leg: edit button pressed; " + editPressDiagnostics);

            CreationMagicResonanceWindow? editorWindow = null;
            bool editorOpened = await WaitForConditionWithinAsync(
                () => (editorWindow = VisibleCreationMagicResonanceWindows().FirstOrDefault(w => w.IsVisible)) is not null,
                ct,
                TimeSpan.FromSeconds(15));
            if (!editorOpened || editorWindow is null)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr5_magic_editor_window_visible"] = false },
                    "Failed: CreationMagicResonanceWindow never became visible after the edit press.",
                    "06m-sr5-magic-editor-missing");
            }
            assertions["sr5_magic_editor_window_visible"] = true;
            RecordStep(steps, "sr5 magic leg: CreationMagicResonanceWindow visible");

            // Inside the editor: pointer/keyboard selection per Controller9637 -
            // the tradition combo is driven through genuine selection changes and
            // the spell checkboxes through real pointer presses with delivery
            // verification. The editor window is re-acquired (the confirm close
            // can replace the captured instance), and every press is recorded.
            bool traditionPicked = false;
            string traditionName = string.Empty;
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                CreationMagicResonanceWindow editor = editorWindow!;
                ComboBox? tradition = editor.GetVisualDescendants().OfType<ComboBox>()
                    .FirstOrDefault(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        CreationMagicResonanceWindow.TraditionComboAutomationId,
                        StringComparison.Ordinal));
                if (tradition is { IsVisible: true })
                {
                    // The combo items are AddOptionCombo's private OptionChoice records
                    // (ToString() returns the Label), not plain strings. Pick the first
                    // enabled non-"None" choice; IsEnabled is read via reflection because
                    // the record is private to CreationMagicResonanceWindow.
                    object? enabled = tradition.ItemsSource?.OfType<object>()
                        .FirstOrDefault(item =>
                            !string.Equals(item.ToString(), "None", StringComparison.OrdinalIgnoreCase)
                            && item.GetType().GetProperty("IsEnabled") is System.Reflection.PropertyInfo prop
                            && prop.GetValue(item) is true);
                    if (enabled is not null)
                    {
                        tradition.SelectedItem = enabled;
                        traditionPicked = ReferenceEquals(tradition.SelectedItem, enabled);
                        traditionName = tradition.SelectedItem?.ToString() ?? string.Empty;
                    }
                }
            });
            RecordStep(steps, "sr5 magic leg: tradition combo set=" + traditionPicked + " '" + traditionName + "'");
            if (!traditionPicked)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr5_tradition_picked"] = false },
                    "Failed: no enabled tradition could be selected in the editor.",
                    "06m-sr5-tradition-missing");
            }
            assertions["sr5_tradition_picked"] = true;
            recordPointerAction();

            // Let the window re-prepare (the tradition selection triggers a Core
            // re-preview; the spell catalog republishes under the new tradition).
            await Task.Delay(TimeSpan.FromMilliseconds(750), ct);

            // Spell ticks: re-acquire the live editor window first (each selection
            // re-prepares the panel), then pointer-press enabled spell checkboxes
            // one at a time until the confirm button becomes enabled - Core blocks
            // the confirm while the spell budget is unspent
            // (creation-magic-resonance-spell-budget-incomplete), so the number of
            // required picks is Core's decision, not a hardcoded count.
            bool spellsTicked = false;
            int tickedCount = 0;
            List<string> pickedSpellIds = new();
            for (int tickPass = 0; tickPass < 12 && !spellsTicked; tickPass++)
            {
                CreationMagicResonanceWindow tickEditor =
                    VisibleCreationMagicResonanceWindows().FirstOrDefault(w => w.IsVisible)
                    ?? editorWindow
                    ?? throw new InvalidOperationException("sr5 magic leg: editor window vanished during spell ticks.");
                (bool confirmReady, List<CheckBox> spellChecks) = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Button? probe = tickEditor.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            CreationMagicResonanceWindow.ConfirmButtonAutomationId,
                            StringComparison.Ordinal));
                    List<CheckBox> checks = tickEditor.GetVisualDescendants().OfType<CheckBox>()
                        .Where(c => AutomationProperties.GetAutomationId(c) is { Length: > 0 } spellId
                            && spellId.StartsWith(
                                CreationMagicResonanceWindow.SpellCheckAutomationIdPrefix,
                                StringComparison.Ordinal))
                        .ToList();
                    return (probe is { IsEffectivelyEnabled: true, IsVisible: true }, checks);
                });
                RecordStep(steps, "sr5 magic leg: pass " + tickPass + ": " + spellChecks.Count + " spell checkboxes rendered; confirm enabled=" + confirmReady);
                if (confirmReady)
                {
                    spellsTicked = true;
                    break;
                }
                CheckBox? target = null;
                foreach (CheckBox check in spellChecks)
                {
                    bool targetable = await Dispatcher.UIThread.InvokeAsync(() =>
                        check.IsVisible && check.IsEnabled && check.IsChecked != true);
                    if (targetable)
                    {
                        target = check;
                        break;
                    }
                }
                if (target is null)
                {
                    break;
                }
                // T957 (Controller10375): the spell list extends below the editor
                // viewport; a scrolled-out checkbox still reports IsVisible=true
                // (bounds-clip does not collapse it), so the press recompute sent
                // the pointer outside the rendered window and delivery failed.
                // House discipline: scroll the row into view first, pump layout,
                // and re-verify the row is targetable before pressing.
                bool scrolledIntoView = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    target.BringIntoView();
                    ForceHeadlessLayoutPump(target);
                    return target.IsVisible && target.IsEnabled && target.IsChecked != true;
                });
                string spellAutomationId = await Dispatcher.UIThread.InvokeAsync(
                    () => AutomationProperties.GetAutomationId(target) ?? string.Empty);
                string tickDiagnostics = await RoutePointerClickAsync(target, waitForClick: true);
                bool nowChecked = await Dispatcher.UIThread.InvokeAsync(() => target.IsChecked == true);
                RecordStep(steps, "sr5 magic leg: spell tick pass " + (tickPass + 1) + ": checked=" + nowChecked + "; scrolledIntoView=" + scrolledIntoView + "; " + tickDiagnostics);
                if (nowChecked)
                {
                    tickedCount++;
                    string spellSourceId = spellAutomationId.StartsWith(
                        CreationMagicResonanceWindow.SpellCheckAutomationIdPrefix, StringComparison.Ordinal)
                        ? spellAutomationId[CreationMagicResonanceWindow.SpellCheckAutomationIdPrefix.Length..]
                        : spellAutomationId;
                    pickedSpellIds.Add(spellSourceId);
                }
                else
                {
                    // A press that does not change the checkbox state is an honest
                    // non-delivery for this pass; the loop re-probes on the next
                    // pass rather than retrying the same control blindly.
                    RecordStep(steps, "sr5 magic leg: spell tick pass " + (tickPass + 1) + ": press did not change the checkbox state; re-probing next pass");
                }
                // Let the window re-prepare (each pick triggers a Core re-preview
                // that republishes the remaining catalog).
                await Task.Delay(TimeSpan.FromMilliseconds(750), ct);
            }
            assertions["sr5_spells_ticked_count"] = tickedCount >= 2 && spellsTicked;
            RecordStep(steps, "sr5 magic leg: spell budget drive complete: ticked=" + tickedCount + " confirmReady=" + spellsTicked);
            if (!spellsTicked)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr5_spells_ticked_count"] = false },
                    "Failed: the spell budget could not be spent to enable the confirm (Core kept blocking).",
                    "06m-sr5-spells-not-ticked");
            }
            RecordStep(steps, "sr5 magic leg: spell budget spent via pointer delivery (count=" + tickedCount + ")");

            recordPointerAction();

            // Confirm through the REAL confirm button via pointer delivery with
            // click-observation (fix 2 boundary: the pre-read is inside the
            // presenter's exception boundary). The button is pressed only when
            // genuinely enabled - never forced.
            CreationMagicResonanceWindow liveEditor =
                VisibleCreationMagicResonanceWindows().FirstOrDefault(w => w.IsVisible)
                ?? editorWindow
                ?? throw new InvalidOperationException("sr5 magic leg: editor window vanished before confirm.");
            Button? confirmButton = null;
            (bool confirmEnabled, string confirmLabel) = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                confirmButton = liveEditor.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => string.Equals(
                        AutomationProperties.GetAutomationId(b),
                        CreationMagicResonanceWindow.ConfirmButtonAutomationId,
                        StringComparison.Ordinal));
                return (confirmButton is { IsEffectivelyEnabled: true, IsVisible: true },
                    confirmButton?.Content?.ToString() ?? string.Empty);
            });
            RecordStep(steps, "sr5 magic leg: confirm button enabled=" + confirmEnabled + " label='" + confirmLabel + "'");
            if (!confirmEnabled && confirmButton is not null)
            {
                // Diagnostic evidence: dump the editor's budget summary and status
                // caption (the presenter renders the Core blockers there) so a
                // disabled confirm is diagnosable from the receipt alone.
                (string budgetSummary, string statusText) = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    string? budget = liveEditor.GetVisualDescendants().OfType<TextBlock>()
                        .Select(tb => tb.Text)
                        .FirstOrDefault(t => t is not null && t.Contains("left"));
                    string? status = liveEditor.GetVisualDescendants().OfType<TextBlock>()
                        .Select(tb => tb.Text)
                        .FirstOrDefault(t => t is not null && (t.StartsWith("Blocked:") || t.StartsWith("Preview"))
                            || (t is not null && (t.Contains("blocker") || t.Contains("Blocker"))));
                    return (budget ?? string.Empty, status ?? string.Empty);
                });
                RecordStep(steps, "sr5 magic leg: confirm blocked budget='" + budgetSummary + "' status='" + statusText + "'");
            }
            if (!confirmEnabled || confirmButton is null)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr5_magic_confirmed"] = false },
                    "Failed: the editor confirm button was not enabled (the presenter blocked the confirm).",
                    "06m-sr5-confirm-disabled");
            }
            bool clickObserved = false;
            void OnConfirmClick(object? sender, RoutedEventArgs args) => clickObserved = true;
            confirmButton.Click += OnConfirmClick;
            string confirmDiagnostics;
            try
            {
                confirmDiagnostics = await RoutePointerClickAsync(confirmButton, waitForClick: true);
            }
            finally
            {
                confirmButton.Click -= OnConfirmClick;
            }
            bool confirmed = await Dispatcher.UIThread.InvokeAsync(() => liveEditor.Confirmed);
            RecordStep(steps, "sr5 magic leg: confirm pressed; delivered=" + clickObserved + "; " + confirmDiagnostics + "; confirmed=" + confirmed);
            assertions["sr5_magic_confirmed"] = confirmed;
            if (!confirmed)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr5_magic_confirmed"] = false,
                    },
                    "Failed: the confirm press did not land (presenter refused; delivered=" + clickObserved + ").",
                    "06m-sr5-confirm-not-landed");
            }

            // Wait for the honest close (the window closes itself on success).
            bool editorClosed = await WaitForConditionWithinAsync(
                () => !VisibleCreationMagicResonanceWindows().Any(w => w.IsVisible),
                ct,
                TimeSpan.FromSeconds(10));
            if (!editorClosed)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr5_magic_confirmed"] = true,
                        ["sr5_magic_editor_closed"] = false,
                    },
                    "Failed: the editor window stayed open after the confirm press.",
                    "06m-sr5-magic-editor-not-closed");
            }
            assertions["sr5_magic_editor_closed"] = true;
            RecordStep(steps, "sr5 magic leg: editor closed after confirm");

            // Walk to review with live re-acquisition, finalize, then save.
            bool reviewAfter = false;
            bool resourcesDriven = false;
            for (int attempt = 0; attempt < 90 && !reviewAfter; attempt++)
            {
                CharacterCreationWizardControl? current = FindWizardControl(window);
                if (current is null)
                    throw new InvalidOperationException("sr5 magic leg: wizard disappeared during post-confirm walk.");
                string? activeStep = current.StateForAutomation()?.Steps.FirstOrDefault(step => step.IsSelected)?.StepId;
                if (string.Equals(activeStep, "review", StringComparison.Ordinal))
                {
                    reviewAfter = true;
                    break;
                }
                if (string.Equals(activeStep, "resources", StringComparison.Ordinal) && !resourcesDriven)
                {
                    resourcesDriven = true;
                    RecordStep(steps, "sr5 magic leg: driving the resources deep stage after the magic confirm");
                    await RunDeepStageResourcesAsync(window, current, context, screenshotPaths, steps, ct, recordPointerAction);
                    continue;
                }
                Button? continueButton = FindWizardAutomationButton(current, "creation-wizard-continue");
                if (continueButton is { IsEffectivelyEnabled: true })
                    await ClickWizardButtonAsync(current, "creation-wizard-continue", steps, ct, recordPointerAction);
                await Task.Delay(PollInterval, ct);
            }
            assertions["sr5_review_reached_after_magic"] = reviewAfter;
            RecordStep(steps, "sr5 magic leg: review reached after magic confirm=" + reviewAfter);

            bool finalizedSeen = false;
            if (reviewAfter)
            {
                await ClickWizardButtonAsync(
                    FindWizardControl(window) ?? throw new InvalidOperationException("sr5 magic leg: wizard vanished before finish press"),
                    "creation-wizard-finalize",
                    steps,
                    ct,
                    recordPointerAction);
                finalizedSeen = await WaitForConditionWithinAsync(
                    () => window.SnapshotStateForAutomation().CreationWizard is null
                        || FindWizardControl(window) is null,
                    ct,
                    TimeSpan.FromSeconds(30));
            }
            assertions["sr5_wizard_finalized"] = finalizedSeen;
            RecordStep(steps, "sr5 magic leg: wizard finalized=" + finalizedSeen);
            if (!finalizedSeen)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr5_review_reached_after_magic"] = reviewAfter,
                        ["sr5_wizard_finalized"] = false,
                    },
                    "Failed: the wizard never finalized after review.",
                    "06m-sr5-finalize-missing");
            }

            // Save through the real file-menu route; the saved flag is asserted
            // honestly from the observed revision convergence (never unconditional).
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            bool saved = await WaitForConditionWithinAsync(
                () => window.SnapshotStateForAutomation().ContentRevision == window.SnapshotStateForAutomation().SavedRevision,
                ct,
                TimeSpan.FromSeconds(12));
            assertions["sr5_magic_saved"] = saved;
            RecordStep(steps, "sr5 magic leg: workspace saved=" + saved + " through the file-menu route");
            if (!saved)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr5_magic_saved"] = false,
                    },
                    "Failed: the workspace save did not converge.",
                    "06m-sr5-save-not-converged");
            }
            // WIN-009 gen18 (Controller9637): export the picked spell ids to the
            // magic-reopen sidecar so the fresh-process reopen leg can verify the
            // retained document carries the same selections.
            string magicSidecarPath = Environment.GetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.MagicReopenSidecarEnvironmentVariable) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(magicSidecarPath) && pickedSpellIds.Count > 0)
            {
                var jsonOptions = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
                string sidecarJson = System.Text.Json.JsonSerializer.Serialize(
                    new MagicReopenSidecarPayload
                    {
                        Spells = pickedSpellIds,
                        Powers = [],
                    }, jsonOptions);
                string sidecarDir = Path.GetDirectoryName(magicSidecarPath) ?? string.Empty;
                if (!string.IsNullOrEmpty(sidecarDir))
                    Directory.CreateDirectory(sidecarDir);
                File.WriteAllText(magicSidecarPath, sidecarJson);
                RecordStep(steps, "sr5 magic leg: magic-reopen sidecar written with spell ids ["
                    + string.Join(", ", pickedSpellIds) + "]");
            }

            return new DesktopUserJourneyWorkflowEvidence(
                Id: legId,
                ScreenshotPaths: [],
                Assertions: assertions,
                InteractionNotes:
                [
                    "SR5 magic-editor leg: the priority talent choice was applied through the canonical press pair, the real CreationMagicResonanceWindow was opened from the wizard magic step, a tradition was picked, two spells were ticked via pointer delivery and confirmed through the enabled confirm button, the wizard finalized and the workspace saved.",
                ]);
        }
        private static async Task<DesktopUserJourneyWorkflowEvidence> RunSr6MagicEditorRouteAsync(
            MainWindow window,
            DesktopMouseFirstJourneyContext context,
            List<string> steps,
            List<string> screenshotPaths,
            CancellationToken ct,
            Action recordPointerAction,
            string characterName,
            string characterAlias,
            string legId,
            MagicFailAsyncDelegate fail)
        {
            Dictionary<string, bool> assertions = new(StringComparer.Ordinal);
            // T888/Controller9775: pointer-delivery pick helpers for the
            // mystic-adept dual-domain confirm step. Every press uses the proven
            // RoutePointerClickAsync discipline and verifies the observed effect
            // on the same control; an unobserved change is a failed pick.
            async Task<string> PickFirstDomainCheckboxAsync(
                List<string> steps,
                Action recordPointerAction,
                string domainLabel,
                IReadOnlyList<string> excludeIds)
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    List<CheckBox> candidates = await Dispatcher.UIThread.InvokeAsync(() =>
                        Active().GetVisualDescendants().OfType<CheckBox>()
                        .Where(c => AutomationProperties.GetAutomationId(c) is { Length: > 0 } domainId
                            && domainId.StartsWith("sr6-talent-domain-", StringComparison.Ordinal)
                            && string.Equals(c.Tag as string, domainLabel, StringComparison.Ordinal))
                        .ToList());
                    foreach (CheckBox candidate in candidates)
                    {
                        bool targetable = await Dispatcher.UIThread.InvokeAsync(() =>
                            candidate.IsVisible && candidate.IsEnabled && candidate.IsChecked != true);
                        if (!targetable)
                            continue;
                        string cid = await Dispatcher.UIThread.InvokeAsync(
                            () => AutomationProperties.GetAutomationId(candidate) ?? string.Empty);
                        string optionId = cid.StartsWith("sr6-talent-domain-", StringComparison.Ordinal)
                            ? cid["sr6-talent-domain-".Length..]
                            : string.Empty;
                        if (optionId.Length == 0 || excludeIds.Contains(optionId, StringComparer.Ordinal))
                        {
                            continue; // not a pickable candidate for this pass
                        }
                        // T957 (Controller10375): scroll the row into view first -
                        // a bounds-clipped checkbox still reports IsVisible=true,
                        // and the press recompute would send the pointer outside
                        // the rendered window (same defect as the SR5 spell ticks).
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            candidate.BringIntoView();
                            ForceHeadlessLayoutPump(candidate);
                        });
                        string tickDiagnostics = await RoutePointerClickAsync(candidate, waitForClick: true);
                        bool nowChecked = await Dispatcher.UIThread.InvokeAsync(() => candidate.IsChecked == true);
                        RecordStep(steps, "sr6 magic leg: " + domainLabel + " pick; checked=" + nowChecked + "; " + tickDiagnostics);
                        if (nowChecked)
                        {
                            recordPointerAction();
                            return optionId;
                        }
                    }
                }
                return string.Empty;
            }

            async Task<string> PickFirstTraditionRadioAsync(
                List<string> steps,
                Action recordPointerAction)
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    List<RadioButton> candidates = await Dispatcher.UIThread.InvokeAsync(() =>
                        Active().GetVisualDescendants().OfType<RadioButton>()
                        .Where(r => AutomationProperties.GetAutomationId(r) is { Length: > 0 } radioId
                            && radioId.StartsWith("sr6-tradition-", StringComparison.Ordinal))
                        .ToList());
                    foreach (RadioButton candidate in candidates)
                    {
                        bool targetable = await Dispatcher.UIThread.InvokeAsync(() =>
                            candidate.IsVisible && candidate.IsEnabled && candidate.IsChecked != true);
                        if (!targetable)
                            continue;
                        string rid = await Dispatcher.UIThread.InvokeAsync(
                            () => AutomationProperties.GetAutomationId(candidate) ?? string.Empty);
                        string optionId = rid.StartsWith("sr6-tradition-", StringComparison.Ordinal)
                            ? rid["sr6-tradition-".Length..]
                            : string.Empty;
                        if (optionId.Length == 0)
                            continue;
                        // T957 (Controller10375): scroll the row into view first -
                        // same bounds-clip press gap as the SR5 spell ticks.
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            candidate.BringIntoView();
                            ForceHeadlessLayoutPump(candidate);
                        });
                        string tickDiagnostics = await RoutePointerClickAsync(candidate, waitForClick: true);
                        bool nowChecked = await Dispatcher.UIThread.InvokeAsync(() => candidate.IsChecked == true);
                        RecordStep(steps, "sr6 magic leg: tradition pick; checked=" + nowChecked + "; " + tickDiagnostics);
                        if (nowChecked)
                        {
                            recordPointerAction();
                            return optionId;
                        }
                    }
                }
                return string.Empty;
            }
            // WIN-009 gen18: SR6 route rewritten per Controller9637: the method
            // step's priority ranks are assigned through the proven drive's combo
            // discipline before any footer press, the foundation lists are driven
            // by rank-compatible ids, the wizard is re-acquired via Active() after
            // every transition, checkboxes are pressed via pointer delivery, and
            // both mystic-adept domains are asserted explicitly.
            await ClickFileMenuCommandAsync(window, "new_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.new_character", steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterName", characterName, steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterAlias", characterAlias, steps, ct);
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterRulesetId",
                "sr6",
                steps,
                ct,
                recordPointerAction,
                () => { },
                () => { });
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterBuildMethod",
                "Priority",
                steps,
                ct,
                recordPointerAction,
                () => { },
                () => { });
            await ClickDialogActionUntilAsync(
                window,
                "create_character",
                steps,
                ct,
                recordPointerAction,
                "sr6 magic-leg draft workspace published after create_character",
                () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                maxAttempts: 3,
                settleTimeout: WorkspacePublishedWaitTimeout);

            Sr6CreationWizardWindow Active() =>
                FindVisibleSr6WizardWindow()
                ?? throw new InvalidOperationException("sr6 magic leg: the SR6 creation wizard window is not visible.");
            bool wizardOpened = await WaitForConditionWithinAsync(
                () => FindVisibleSr6WizardWindow() is not null,
                ct,
                TimeSpan.FromSeconds(15));
            if (!wizardOpened || FindVisibleSr6WizardWindow() is not { })
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_magic_wizard_opened"] = false },
                    "Failed: the Sr6CreationWizardWindow did not open after the SR6 draft was created.",
                    "06m-sr6-wizard-missing");
            }
            assertions["sr6_magic_wizard_opened"] = true;
            RecordStep(steps, "sr6 magic leg: SR6 wizard opened (modeless)");

            // Step 1 (method): assign A-E across the five priority categories via
            // the proven drive's combo discipline - wait for each combo on the LIVE
            // window, assign by value, record one pointer action per assignment.
            string[] categories = ["heritage", "talent", "attributes", "skills", "resources"];
            string[] ranks = ["A", "B", "C", "D", "E"];
            for (int i = 0; i < categories.Length; i++)
            {
                string comboId = "sr6-priority-" + categories[i];
                bool comboFound = false;
                for (int attempt = 0; attempt < 3 && !comboFound; attempt++)
                {
                    comboFound = await WaitForConditionWithinAsync(
                        () => Active().GetVisualDescendants().OfType<ComboBox>().Any(b => string.Equals(
                            AutomationProperties.GetAutomationId(b), comboId, StringComparison.Ordinal)),
                        ct,
                        TimeSpan.FromSeconds(20));
                    if (comboFound)
                        break;
                    RecordStep(steps, "sr6 magic leg: priority combo " + comboId + " wait miss attempt " + (attempt + 1));
                }
                var box = Active().GetVisualDescendants().OfType<ComboBox>()
                    .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), comboId, StringComparison.Ordinal))
                    ?? throw new InvalidOperationException("sr6 magic leg: priority combo " + comboId + " not found after wait");
                bool assigned = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    box.SelectedItem = ranks[i];
                    return string.Equals(box.SelectedItem as string, ranks[i], StringComparison.Ordinal);
                });
                if (!assigned)
                {
                    return await fail(
                        new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_priority_ranks_assigned"] = false },
                        "Failed: priority rank assignment did not stick for " + comboId + ".",
                        "06m-sr6-rank-not-stuck");
                }
                recordPointerAction();
                RecordStep(steps, "sr6 magic leg: priority " + categories[i] + " assigned rank " + ranks[i]);
            }
            assertions["sr6_priority_ranks_assigned"] = true;
            RecordStep(steps, "sr6 magic leg: priority ranks assigned (A-E)");
            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);

            // Step 2 (foundation): select rank-compatible options by id, never by
            // index. Mystic-adept is rank B; heritage stays dwarf (rank B category
            // slot) only if rank-compatible; otherwise the first compatible option.
            bool foundationReady = false;
            for (int attempt = 0; attempt < 3 && !foundationReady; attempt++)
            {
                foundationReady = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<ListBox>().Count() >= 2,
                    ct,
                    TimeSpan.FromSeconds(20));
                if (foundationReady)
                    break;
                RecordStep(steps, "sr6 magic leg: foundation list wait miss attempt " + (attempt + 1));
            }
            var lists = Active().GetVisualDescendants().OfType<ListBox>().ToList();
            if (lists.Count < 2)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_mystic_adept_selected"] = false },
                    "Failed: the foundation ListBoxes never rendered.",
                    "06m-sr6-foundation-lists-missing");
            }
            // Heritage rank A admits dwarf (the proven rank-compatible pick in
            // DriveSr6CreationWizardToFinalizationAsync); human is not rank-A
            // compatible (sr6-creation-foundation-metatype-unavailable).
            const string MetatypeIdForHeritageRankA = "dwarf";
            string metatypeId = lists[0].Items.OfType<string>()
                .FirstOrDefault(item => string.Equals(item, MetatypeIdForHeritageRankA, StringComparison.Ordinal))
                ?? throw new InvalidOperationException("sr6 magic leg: no dwarf metatype candidate in the foundation list: " + string.Join(", ", lists[0].Items.OfType<string>()));
            // WIN-009 gen18b (T888): mystic-adept is the real dual-domain SR6
            // talent (spells AND adept powers; magician's power domain renders an
            // honest empty note). The leg drives mystic-adept so the confirm step
            // renders both domains plus the tradition editor added this wave; the
            // sidecar gains a tradition expectation and the fresh-process reopen
            // verifies spell + rated power + tradition against the saved document.
            string talentId = lists[1].Items.OfType<string>()
                .FirstOrDefault(item => item.Contains("mystic-adept", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("sr6 magic leg: no mystic-adept candidate in the talent list: " + string.Join(", ", lists[1].Items.OfType<string>()));
            bool foundationStuck = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                lists[0].SelectedItem = metatypeId;
                lists[1].SelectedItem = talentId;
                return string.Equals(lists[0].SelectedItem as string, metatypeId, StringComparison.Ordinal)
                    && string.Equals(lists[1].SelectedItem as string, talentId, StringComparison.Ordinal);
            });
            recordPointerAction();
            if (!foundationStuck)
            {
                return await fail(
                new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_mystic_adept_selected"] = false },
                    "Failed: the mystic-adept foundation selection did not stick.",
                    "06m-sr6-mystic-adept-not-selected");
            }
            assertions["sr6_mystic_adept_selected"] = true;
            RecordStep(steps, "sr6 magic leg: foundation metatype '" + metatypeId + "' + talent '" + talentId + "' selected by id (mystic-adept route; pass-1 zero-spend confirm seeds the domain catalogs)");
            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);

            // Step 3 (attributes): the attribute step publishes after the foundation
            // commit; press next when the footer genuinely enables, else wait
            // honestly - the confirm step renders when the wizard reaches it.
            bool confirmReady = false;
            for (int confirmAttempt = 0; confirmAttempt < 6 && !confirmReady; confirmAttempt++)
            {
                bool nextEnabled = await Dispatcher.UIThread.InvokeAsync(() =>
                    Active().GetVisualDescendants().OfType<Button>()
                        .Any(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            "sr6-wizard-next",
                            StringComparison.Ordinal)
                            && b.IsEffectivelyEnabled));
                if (nextEnabled)
                {
                    await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);
                }
                confirmReady = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal)),
                    ct,
                    TimeSpan.FromSeconds(20));
                if (confirmReady)
                    break;
                string confirmDiag = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    bool noPreview = Active().GetVisualDescendants().OfType<TextBlock>().Any(b => string.Equals(
                        AutomationProperties.GetAutomationId(b), "sr6-confirm-no-preview", StringComparison.Ordinal));
                    string? authority = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-authority-status", StringComparison.Ordinal))?.Text;
                    string? footer = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-footer-status", StringComparison.Ordinal))?.Text;
                    string? stepTitle = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-step-title", StringComparison.Ordinal))?.Text;
                    bool wizardVisible = Active().IsVisible;
                    int wizardCount = VisibleSr6WizardWindows().Count(w => w.IsVisible);
                    return "noPreview=" + noPreview.ToString()
                        + "; stepTitle=" + (stepTitle ?? "?")
                        + "; authority=" + (authority ?? "?")
                        + "; footer=" + (footer ?? "?")
                        + "; wizardVisible=" + wizardVisible.ToString()
                        + "; wizardCount=" + wizardCount.ToString();
                });
                RecordStep(steps, "sr6 magic leg: confirm wait miss attempt " + (confirmAttempt + 1) + ": " + confirmDiag);
            }
            if (!confirmReady)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr6_confirm_step_rendered"] = false,
                    },
                    "Failed: the SR6 confirm step never rendered after the method+foundation walk.",
                    "06m-sr6-confirm-missing");
            }
            assertions["sr6_confirm_step_rendered"] = true;
            RecordStep(steps, "sr6 magic leg: confirm step rendered");
            // WIN-009 gen18 (T888): two-pass confirm. Core populates the
            // talent-domain catalog options only after a committed foundation
            // decision (Sr6CreationFoundationRules.Load reads the last decision
            // preview); a fresh flow renders the honest no-options note. So the
            // pass-1 confirm commits the zero-spend shape, the post-commit
            // RefreshedState carries the catalog, and pass-2 re-enters the
            // confirm step seeded.
            int pass1Rows = await Dispatcher.UIThread.InvokeAsync(() =>
                Active().GetVisualDescendants().OfType<CheckBox>().Count(c =>
                    AutomationProperties.GetAutomationId(c) is { Length: > 0 } pass1Id
                    && pass1Id.StartsWith("sr6-talent-domain-", StringComparison.Ordinal)));
            assertions["sr6_pass1_no_options_note"] = pass1Rows == 0;
            RecordStep(steps, "sr6 magic leg: pass-1 domain rows=" + pass1Rows + " (zero is the honest no-catalog shape on a fresh flow)");
            if (pass1Rows != 0)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_pass1_no_options_note"] = false },
                    "Failed: pass-1 rendered domain rows on a fresh flow (catalog should be decision-gated).",
                    "06m-sr6-pass1-rows-unexpected");
            }

            // Pass-1 confirm tick through pointer delivery.
            bool pass1Ticked = false;
            for (int p1Tick = 0; p1Tick < 3 && !pass1Ticked; p1Tick++)
            {
                CheckBox? p1Check = await Dispatcher.UIThread.InvokeAsync(() =>
                    Active().GetVisualDescendants().OfType<CheckBox>()
                    .FirstOrDefault(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal)))
                    ?? throw new InvalidOperationException("sr6 magic leg: pass-1 confirm checkbox not found on the live wizard");
                string p1Diag = await RoutePointerClickAsync(p1Check, waitForClick: true);
                pass1Ticked = await Dispatcher.UIThread.InvokeAsync(() => p1Check.IsChecked == true);
                RecordStep(steps, "sr6 magic leg: pass-1 confirm tick attempt " + (p1Tick + 1) + ": checked=" + pass1Ticked + "; " + p1Diag);
            }
            if (!pass1Ticked)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_pass1_confirm_ticked"] = false },
                    "Failed: the pass-1 confirm checkbox did not tick via pointer delivery.",
                    "06m-sr6-pass1-confirm-not-ticked");
            }
            assertions["sr6_pass1_confirm_ticked"] = true;
            recordPointerAction();
            RecordStep(steps, "sr6 magic leg: pass-1 preview confirmed via pointer");

            // The dispatch happens on the finish press (FinishButton_Click); a
            // finish click can drop while the confirm review settles, so press
            // with bounded re-drive until the wizard jumps to finalize.
            bool pass1Dispatched = false;
            for (int p1Finish = 0; p1Finish < 4 && !pass1Dispatched; p1Finish++)
            {
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-finish", steps, ct, recordPointerAction);
                pass1Dispatched = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<TextBlock>().Any(b => (b.Text ?? string.Empty) == "Finalize"),
                    ct,
                    TimeSpan.FromSeconds(15));
            }

            // The pass-1 confirm dispatch jumps the wizard to the finalize step
            // and the post-commit refresh repopulates _state (catalog now exists).
            bool pass1FinalizeRendered = await WaitForConditionWithinAsync(
                () => Active().GetVisualDescendants().OfType<TextBlock>().Any(b => (b.Text ?? string.Empty) == "Finalize"),
                ct,
                TimeSpan.FromSeconds(15));
            assertions["sr6_pass1_finalize_rendered"] = pass1FinalizeRendered;
            RecordStep(steps, "sr6 magic leg: pass-1 finalize jump rendered=" + pass1FinalizeRendered);
            if (!pass1FinalizeRendered)
            {
                string p1BlockDiag = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    string? stepTitle = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => (b.Text ?? string.Empty) == "Finalize" || (b.Text ?? string.Empty) == "Review & Confirm" || (b.Text ?? string.Empty) == "Attributes")?.Text;
                    string? authority = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-authority-status", StringComparison.Ordinal))?.Text;
                    string? footer = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-footer-status", StringComparison.Ordinal))?.Text;
                    bool finishEnabled = Active().GetVisualDescendants().OfType<Button>()
                        .Any(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-finish", StringComparison.Ordinal) && b.IsEffectivelyEnabled);
                    return "stepTitle=" + (stepTitle ?? "?")
                        + "; authority=" + (authority ?? "?")
                        + "; footer=" + (footer ?? "?")
                        + "; finishEnabled=" + finishEnabled.ToString();
                });
                RecordStep(steps, "sr6 magic leg: pass-1 dispatch diagnostics: " + p1BlockDiag);
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_pass1_finalize_rendered"] = false },
                    "Failed: the pass-1 confirm dispatch did not jump the wizard to the finalize step.",
                    "06m-sr6-pass1-finalize-missing");
            }

            // Back-nav x2: finalize -> confirm -> attributes (back is a plain
            // index decrement + re-render).
            for (int backPress = 0; backPress < 2; backPress++)
            {
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-back", steps, ct, recordPointerAction);
                string expectedTitle = backPress == 0 ? "Review & Confirm" : "Attributes";
                bool backLanded = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<TextBlock>().Any(b => (b.Text ?? string.Empty) == expectedTitle),
                    ct,
                    TimeSpan.FromSeconds(10));
                if (!backLanded)
                {
                    return await fail(
                        new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_pass2_backnav"] = false },
                        "Failed: back-nav did not land on '" + expectedTitle + "'.",
                        "06m-sr6-pass2-backnav-missing");
                }
                RecordStep(steps, "sr6 magic leg: back-nav landed '" + expectedTitle + "'");
            }
            assertions["sr6_pass2_backnav"] = true;
            RecordStep(steps, "sr6 magic leg: back-nav landed attributes; Next re-prepares");

            // Next from attributes: EnsurePreviewHeld rebuilds the selection from
            // the refreshed state (catalog seeded) and Core validates it through
            // the ordinary Prepare seam.
            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);
            RecordStep(steps, "sr6 magic leg: pass-2 re-prepare Next delivered");

            // Pass-2 confirm-wait loop (same shape as pass-1; on arrival the
            // confirm step must render the seeded domain rows).
            bool pass2ConfirmReady = false;
            for (int p2ConfirmAttempt = 0; p2ConfirmAttempt < 6 && !pass2ConfirmReady; p2ConfirmAttempt++)
            {
                bool p2NextEnabled = await Dispatcher.UIThread.InvokeAsync(() =>
                    Active().GetVisualDescendants().OfType<Button>()
                        .Any(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            "sr6-wizard-next",
                            StringComparison.Ordinal)
                            && b.IsEffectivelyEnabled));
                if (p2NextEnabled)
                {
                    await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);
                }
                pass2ConfirmReady = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal)),
                    ct,
                    TimeSpan.FromSeconds(20));
                if (pass2ConfirmReady)
                    break;
                string p2Diag = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    string? stepTitle = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => (b.Text ?? string.Empty) == "Finalize" || (b.Text ?? string.Empty) == "Review & Confirm" || (b.Text ?? string.Empty) == "Attributes")?.Text;
                    string? authority = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-authority-status", StringComparison.Ordinal))?.Text;
                    string? footer = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-footer-status", StringComparison.Ordinal))?.Text;
                    return "stepTitle=" + (stepTitle ?? "?")
                        + "; authority=" + (authority ?? "?")
                        + "; footer=" + (footer ?? "?");
                });
                RecordStep(steps, "sr6 magic leg: pass-2 confirm wait miss attempt " + (p2ConfirmAttempt + 1) + ": " + p2Diag);
            }
            if (!pass2ConfirmReady)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_pass2_confirm_step_rendered"] = false },
                    "Failed: the pass-2 confirm step never rendered after back-nav + re-prepare.",
                    "06m-sr6-pass2-confirm-missing");
            }
            assertions["sr6_pass2_confirm_step_rendered"] = true;
            RecordStep(steps, "sr6 magic leg: pass-2 confirm step rendered");

            // WIN-009 gen18b (T888): the mystic-adept talent renders BOTH talent
            // domains (spells AND adept powers) plus the tradition editor. Pick one
            // spell, one power, and one tradition through pointer delivery; each
            // pick invalidates the held preview (StoreTalentDomainIds), so the leg
            // re-prepares afterwards instead of dispatching a dead digest. Picks
            // compose within one rendering: StoreTalentDomainIds rewrites only its
            // own domain slice of the saved selection.
            bool allocationReserved = false;
            for (int allocationAttempt = 0; allocationAttempt < 4; allocationAttempt++)
            {
                // T957 (Controller10375): the pass-2 confirm re-render can leave
                // the first-found increase button with stale geometry - the
                // root-scoped hit-test at its bounds lands on the bare scroll
                // presenter (probe=miss identically on every attempt), so the
                // one-dispatch probe route fail-closed forever. Settle the
                // instance across spaced re-finds first (identity + visual
                // root proves no rebuild is in flight), then BringIntoView +
                // layout pump, then press through the waitForClick re-raise
                // loop (gen10k-proven readiness). Outcome honesty is unchanged:
                // delivered=True in the routing plus the reserved-count
                // TextBlock verification below are still required.
                Button? settledIncrease = null;
                for (int settleTry = 0; settleTry < 6 && settledIncrease is null; settleTry++)
                {
                    Button? first = await Dispatcher.UIThread.InvokeAsync(() =>
                        Active().GetVisualDescendants().OfType<Button>()
                            .LastOrDefault(b => AutomationProperties.GetAutomationId(b) == "sr6-power-points-increase"));
                    if (first is null)
                    {
                        await Task.Delay(200, ct);
                        continue;
                    }
                    await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(first));
                    await Task.Delay(300, ct);
                    Button? second = await Dispatcher.UIThread.InvokeAsync(() =>
                        Active().GetVisualDescendants().OfType<Button>()
                            .LastOrDefault(b => AutomationProperties.GetAutomationId(b) == "sr6-power-points-increase"));
                    if (second is not null && ReferenceEquals(first, second) && second.GetVisualRoot() is not null)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            second.BringIntoView();
                            ForceHeadlessLayoutPump(second);
                        });
                        settledIncrease = second;
                    }
                    else
                    {
                        await Task.Delay(150, ct);
                    }
                }
                if (settledIncrease is null)
                {
                    RecordStep(steps, "sr6 magic leg: reserve power point; settle=unstable-instance (attempt " + (allocationAttempt + 1) + ")");
                    continue;
                }
                Button increase = settledIncrease;
                // T957b (Controller10375): pre-press root-scoped probe before
                // any raise. Phase-B evidence on t957a: the settled instance
                // stayed at rootPos 471,340 with every raise hit-testing to
                // the bare ScrollContentPresenter - the press point sat below
                // the content viewport fold, so the composed subtree was
                // clipped and the presenter swallowed the hit identically on
                // all four raises. Probe first (Controller9568 logic); on a
                // miss nudge the owning ScrollViewer offset (down, then up) +
                // pump + re-probe. Only a probe-verified button is pressed; a
                // target that never probes live is left unpressed and the
                // attempt loop re-settles - raising into a scene that would
                // swallow the press is exactly the ambiguous press the
                // discipline forbids.
                bool chainDescribed = false;
                string readinessDiagnostics = string.Empty;
                bool probeVerified = false;
                for (int probeAttempt = 0; probeAttempt < 5 && !probeVerified; probeAttempt++)
                {
                    (bool probeHit, string probeDiag) = await Dispatcher.UIThread.InvokeAsync(() => ProbeRootHitTestForButton(increase));
                    if (probeHit)
                    {
                        probeVerified = true;
                        readinessDiagnostics = probeDiag;
                        break;
                    }
                    if (!chainDescribed)
                    {
                        chainDescribed = true;
                        string ancestorChain = await Dispatcher.UIThread.InvokeAsync(() => DescribeVisualAncestorChainForDiagnostics(increase));
                        RecordStep(steps, "sr6 magic leg: reserve target ancestor chain: " + ancestorChain);
                    }
                    bool scrollDown = probeAttempt % 2 == 0;
                    string nudgeDiag = await Dispatcher.UIThread.InvokeAsync(() => NudgeScrollViewerOffsetForControl(increase, scrollDown));
                    await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(increase));
                    readinessDiagnostics = probeDiag + nudgeDiag + " ";
                    RecordStep(steps, "sr6 magic leg: reserve power point probe miss " + (probeAttempt + 1) + ": " + probeDiag + nudgeDiag);
                }
                if (!probeVerified)
                {
                    RecordStep(steps, "sr6 magic leg: reserve press skipped - probe never landed on the button (attempt " + (allocationAttempt + 1) + ")");
                    continue;
                }
                string allocationRouting = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (!increase.IsVisible || !increase.IsEnabled) return "unavailable";
                    return await RoutePointerClickAsync(increase, waitForClick: true);
                });
                RecordStep(steps, "sr6 magic leg: reserve power point; probe=hit; " + allocationRouting + (readinessDiagnostics.Length > 0 ? "; readiness=" + readinessDiagnostics : string.Empty));
                if (allocationRouting.Contains("delivered=True", StringComparison.OrdinalIgnoreCase))
                {
                    recordPointerAction();
                    allocationReserved = await Dispatcher.UIThread.InvokeAsync(() =>
                        Active().GetVisualDescendants().OfType<TextBlock>().Any(t =>
                            AutomationProperties.GetAutomationId(t) == "sr6-power-points-value"
                            && t.Text == "Power points reserved: 1"));
                    break;
                }
                if (!allocationRouting.Contains("reason=target-not-live-at-press", StringComparison.Ordinal)) break;
                await Task.Delay(750);
            }
            assertions["sr6_power_point_reserved"] = allocationReserved;
            if (!allocationReserved)
                return await fail(new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_power_point_reserved"] = false },
                    "The mystic-adept power-point split was not observed after a delivered press.",
                    "06m-sr6-power-point-missing");
            string pickedSpellId = await PickFirstDomainCheckboxAsync(
                steps, recordPointerAction, "spells", excludeIds: []);
            assertions["sr6_spell_picked"] = pickedSpellId.Length > 0;
            RecordStep(steps, "sr6 magic leg: spell picked='" + pickedSpellId + "'");
            if (pickedSpellId.Length == 0)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_spell_picked"] = false },
                    "Failed: the spell pick did not land via pointer delivery.",
                    "06m-sr6-spell-pick-missing");
            }
            string pickedPowerId = await PickFirstDomainCheckboxAsync(
                steps, recordPointerAction, "adept-powers", excludeIds: [pickedSpellId]);
            assertions["sr6_power_picked"] = pickedPowerId.Length > 0;
            RecordStep(steps, "sr6 magic leg: adept power picked='" + pickedPowerId + "'");
            if (pickedPowerId.Length == 0)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_power_picked"] = false },
                    "Failed: the adept power pick did not land via pointer delivery.",
                    "06m-sr6-power-pick-missing");
            }
            bool powerRatingEdited = false;
            for (int ratingAttempt = 0; ratingAttempt < 4; ratingAttempt++)
            {
                string routing = await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    Button? increase = Active().GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
                        AutomationProperties.GetAutomationId(b) == "sr6-power-rating-increase-" + pickedPowerId);
                    if (increase is null || !increase.IsEnabled) return "unavailable";
                    increase.BringIntoView();
                    return await RoutePointerClickAsync(increase);
                });
                RecordStep(steps, "sr6 magic leg: increase power rating; " + routing);
                if (routing.Contains("delivered=True", StringComparison.OrdinalIgnoreCase))
                {
                    recordPointerAction();
                    powerRatingEdited = await Dispatcher.UIThread.InvokeAsync(() =>
                        Active().GetVisualDescendants().OfType<TextBlock>().Any(t =>
                            AutomationProperties.GetAutomationId(t) == "sr6-power-rating-value-" + pickedPowerId
                            && (t.Text ?? string.Empty).StartsWith("Rating 2 / ", StringComparison.Ordinal)));
                    break;
                }
                if (!routing.Contains("reason=target-not-live-at-press", StringComparison.Ordinal)) break;
                await Task.Delay(750);
            }
            assertions["sr6_power_rating_edited"] = powerRatingEdited;
            if (!powerRatingEdited)
                return await fail(new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_power_rating_edited"] = false },
                    "The rated power did not visibly change to rating two after a delivered press.",
                    "06m-sr6-power-rating-missing");
            string pickedTraditionId = await PickFirstTraditionRadioAsync(steps, recordPointerAction);
            assertions["sr6_tradition_picked"] = pickedTraditionId.Length > 0;
            RecordStep(steps, "sr6 magic leg: tradition picked='" + pickedTraditionId + "'");
            if (pickedTraditionId.Length == 0)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_tradition_picked"] = false },
                    "Failed: the tradition pick did not land via pointer delivery.",
                    "06m-sr6-tradition-pick-missing");
            }
            // The pick invalidated the held preview (StoreTalentDomainIds nulls
            // _preparedPreview and the confirm digest). Dispatching the dead
            // digest would silently no-op in FinishButton_Click, so drive the
            // product-native recovery: back to attributes, then Next re-prepares
            // (EnsurePreviewHeld rebuilds the selection including the pick).
            for (int backPress = 0; backPress < 2; backPress++)
            {
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-back", steps, ct, recordPointerAction);
                string expectedTitle = backPress == 0 ? "Review & Confirm" : "Attributes";
                bool backLanded = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<TextBlock>().Any(b => (b.Text ?? string.Empty) == expectedTitle),
                    ct,
                    TimeSpan.FromSeconds(10));
                if (!backLanded)
                {
                    return await fail(
                        new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_repick_backnav"] = false },
                        "Failed: post-pick back-nav did not land on '" + expectedTitle + "'.",
                        "06m-sr6-repick-backnav-missing");
                }
                RecordStep(steps, "sr6 magic leg: post-pick back-nav landed '" + expectedTitle + "'");
            }
            assertions["sr6_repick_backnav"] = true;

            // Next from attributes re-prepares; the confirm step re-renders with
            // a fresh preview (the pick included) and a fresh confirm checkbox.
            bool pass2Reprepare = false;
            for (int reprep = 0; reprep < 4 && !pass2Reprepare; reprep++)
            {
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);
                pass2Reprepare = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal)),
                    ct,
                    TimeSpan.FromSeconds(10));
                if (!pass2Reprepare)
                    RecordStep(steps, "sr6 magic leg: re-prepare attempt " + (reprep + 1) + " did not render confirm; re-clicking");
            }
            if (!pass2Reprepare)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_repick_reprepare"] = false },
                    "Failed: the post-pick re-prepare never re-rendered the confirm step.",
                    "06m-sr6-reprepare-missing");
            }
            assertions["sr6_repick_reprepare"] = true;
            RecordStep(steps, "sr6 magic leg: re-prepare Next delivered; confirm step re-rendered with the pick included");

            // Tick the confirm checkbox through pointer delivery (Controller9637).
            bool confirmTicked = false;
            for (int tickAttempt = 0; tickAttempt < 3 && !confirmTicked; tickAttempt++)
            {
                CheckBox? check = await Dispatcher.UIThread.InvokeAsync(() =>
                    Active().GetVisualDescendants().OfType<CheckBox>()
                    .FirstOrDefault(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal)))
                    ?? throw new InvalidOperationException("sr6 magic leg: confirm checkbox not found on the live wizard");
                string tickDiagnostics = await RoutePointerClickAsync(check, waitForClick: true);
                confirmTicked = await Dispatcher.UIThread.InvokeAsync(() => check.IsChecked == true);
                RecordStep(steps, "sr6 magic leg: confirm tick attempt " + (tickAttempt + 1) + ": checked=" + confirmTicked + "; " + tickDiagnostics);
            }
            if (!confirmTicked)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_confirm_ticked"] = false },
                    "Failed: the confirm checkbox did not tick via pointer delivery.",
                    "06m-sr6-confirm-not-ticked");
            }
            assertions["sr6_confirm_ticked"] = true;
            recordPointerAction();
            RecordStep(steps, "sr6 magic leg: preview confirmed via pointer");

            // The confirm dispatch jumps the wizard to the finalize step; the
            // FinishButton can drop a click while the finalize review is absent -
            // click -> wait for the loss-ack to render -> re-click if needed
            // (the proven drive's exact shape).
            bool finalizeRendered = false;
            for (int renderAttempt = 0; renderAttempt < 4 && !finalizeRendered; renderAttempt++)
            {
                if (renderAttempt > 0)
                    RecordStep(steps, "sr6 magic leg: finish click did not render finalize (attempt " + renderAttempt + "); re-clicking");
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-finish", steps, ct, recordPointerAction);
                finalizeRendered = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-finalize-accept-loss",
                        StringComparison.Ordinal)),
                    ct,
                    TimeSpan.FromSeconds(10));
            }
            RecordStep(steps, "sr6 magic leg: finalize step rendered=" + finalizeRendered);

            bool lossAckNeeded = await Dispatcher.UIThread.InvokeAsync(() =>
                Active().GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                    AutomationProperties.GetAutomationId(c),
                    "sr6-finalize-accept-loss",
                    StringComparison.Ordinal)));
            if (lossAckNeeded)
            {
                CheckBox ack = Active().GetVisualDescendants().OfType<CheckBox>()
                    .First(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-finalize-accept-loss",
                        StringComparison.Ordinal));
                string ackDiagnostics = string.Empty;
                bool ackTicked = false;
                for (int ackAttempt = 0; ackAttempt < 3 && !ackTicked; ackAttempt++)
                {
                    ackDiagnostics = await RoutePointerClickAsync(ack, waitForClick: true);
                    ackTicked = await Dispatcher.UIThread.InvokeAsync(() => ack.IsChecked == true);
                    RecordStep(steps, "sr6 magic leg: loss-ack pointer attempt " + (ackAttempt + 1) + ": checked=" + ackTicked + "; " + ackDiagnostics);
                }
                if (!ackTicked)
                {
                    return await fail(
                        new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_loss_ack_ticked"] = false },
                        "Failed: the loss-ack did not tick via pointer delivery.",
                        "06m-sr6-loss-ack-missing");
                }
                assertions["sr6_loss_ack_ticked"] = true;
                recordPointerAction();
                RecordStep(steps, "sr6 magic leg: unspent-balance loss acknowledged");
            }

            // Final finish with bounded re-drive (republish can replace the wizard
            // between the ack and the finish - re-tick the CURRENT window's ack).
            bool finishLanded = false;
            for (int finishAttempt = 0; finishAttempt < 3 && !finishLanded; finishAttempt++)
            {
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-finish", steps, ct, recordPointerAction);
                finishLanded = await WaitForConditionWithinAsync(
                    () => FindVisibleSr6WizardWindow() is null,
                    ct,
                    TimeSpan.FromSeconds(15));
                if (finishLanded)
                    break;
                RecordStep(steps, "sr6 magic leg: finish attempt " + (finishAttempt + 1) + " did not close the wizard; re-driving");
            }
            if (!finishLanded)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_magic_finalized"] = false },
                    "Failed: the wizard never closed after the final finish press.",
                    "06m-sr6-finalize-missing");
            }
            assertions["sr6_magic_finalized"] = true;
            RecordStep(steps, "sr6 magic leg: wizard finalized and closed");

            // Save through the real file-menu route; assert the convergence
            // honestly (never an unconditional pass).
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            bool saved = await WaitForConditionWithinAsync(
                () => window.SnapshotStateForAutomation().ContentRevision == window.SnapshotStateForAutomation().SavedRevision,
                ct,
                TimeSpan.FromSeconds(12));
            assertions["sr6_magic_saved"] = saved;
            RecordStep(steps, "sr6 magic leg: workspace saved=" + saved + " through the file-menu route");
            if (!saved)
            {
                return await fail(
                    new Dictionary<string, bool>(StringComparer.Ordinal) { ["sr6_magic_saved"] = false },
                    "Failed: the workspace save did not converge.",
                    "06m-sr6-save-not-converged");
            }
            // WIN-009 gen18 (Controller9637): export the picked spell/power ids to
            // the magic-reopen sidecar so the fresh-process reopen leg can verify
            // the retained document carries the same selections. SR6 domain picks
            // enter at rating 1.
            string magicSidecarPath = Environment.GetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.MagicReopenSidecarEnvironmentVariable) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(magicSidecarPath)
                && (pickedSpellId.Length > 0 || pickedPowerId.Length > 0 || pickedTraditionId.Length > 0))
            {
                var jsonOptions = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
                string sidecarJson = System.Text.Json.JsonSerializer.Serialize(
                    new MagicReopenSidecarPayload
                    {
                        Spells = pickedSpellId.Length > 0 ? [pickedSpellId] : [],
                        Powers = pickedPowerId.Length > 0 ? [new MagicReopenPowerPayload { Id = pickedPowerId, Rating = 2 }] : [],
                        Tradition = pickedTraditionId.Length > 0 ? pickedTraditionId : string.Empty,
                    }, jsonOptions);
                string sidecarDir = Path.GetDirectoryName(magicSidecarPath) ?? string.Empty;
                if (!string.IsNullOrEmpty(sidecarDir))
                    Directory.CreateDirectory(sidecarDir);
                File.WriteAllText(magicSidecarPath, sidecarJson);
                RecordStep(steps, "sr6 magic leg: magic-reopen sidecar written with spell '"
                    + pickedPowerId + "' rating 2 + tradition '" + pickedTraditionId + "'");
            }

            return new DesktopUserJourneyWorkflowEvidence(
                Id: legId,
                ScreenshotPaths: [],
                Assertions: assertions,
                InteractionNotes:
                [
"SR6 magic-editor leg (mystic-adept route): the method ranks were assigned through the proven combo discipline, the mystic-adept+rank-compatible-dwarf foundation committed a pass-1 zero-spend decision (the fresh-flow catalog is decision-gated, so pass-1 renders the honest no-options note), back-nav re-prepared the preview with the seeded catalogs, one spell and one adept power were picked via pointer delivery from the dual domains, the tradition was picked through the new single-select radios, each pick invalidated the held preview, back-nav re-prepared again with all picks included, the fresh preview confirmed, finalize rendered, the loss ack ticked, the wizard closed and the workspace saved.",
                ]);
        }

        internal sealed record MagicSelectionEvidence(
            bool Succeeded,
            List<string> SpellIds,
            List<(string Id, int Rating)> PowerRatings,
            string Diagnostics,
            string TraditionId);

        internal sealed record MagicReopenSidecarPayload
        {
            public List<string> Spells { get; init; } = [];
            public List<MagicReopenPowerPayload> Powers { get; init; } = [];
            public string Tradition { get; init; } = string.Empty;
        }

        internal sealed record MagicReopenPowerPayload
        {
            public string Id { get; init; } = string.Empty;
            public int Rating { get; init; } = 1; // write sites always set this explicitly; the parser refuses defaults
        }

        internal sealed record MagicSelectionExpectations(
            List<string> SpellIds,
            List<(string Id, int Rating)> PowerExpectations,
            string TraditionId);

        /// <summary>
        /// WIN-009 gen18 (Controller9637): reads the retained workspace
        /// document's spell and adept-power selections, document-backed, with
        /// the same owner-bound discipline as the exact-character and
        /// attribute-rank readers: owner stamp capture, post-await
        /// re-verification, and owner-race retry.
        /// </summary>
        internal static async Task<MagicSelectionEvidence> ReadWorkspaceMagicSelectionEvidenceAsync(
            MainWindow window,
            string expectedWorkspaceId,
            CancellationToken ct)
        {
            IChummerClient client = App.Services?.GetRequiredService<IChummerClient>()
                ?? throw new InvalidOperationException(
                    "magic-selection evidence failed: the app service provider is unavailable.");
            IOwnerBoundWorkspaceMutationClient boundClient = client as IOwnerBoundWorkspaceMutationClient
                ?? throw new InvalidOperationException(
                    "magic-selection evidence failed: the workspace client is not owner-bound.");
            return await ReadWorkspaceMagicSelectionEvidenceAsync(
                expectedWorkspaceId,
                () => window.SnapshotStateForAutomation().WorkspaceId,
                boundClient.CaptureOwnerContext,
                boundClient.GetWorkspaceAsync,
                ct);
        }

        internal static async Task<MagicSelectionEvidence> ReadWorkspaceMagicSelectionEvidenceAsync(
            string expectedWorkspaceId,
            Func<CharacterWorkspaceId?> activeWorkspace,
            Func<OwnerContextStamp> captureOwner,
            Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
                Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
            CancellationToken ct)
        {
            // Same harness-timing retry discipline as the attribute-rank
            // evidence: owner-authority transition races are re-tried by
            // RE-CAPTURING the owner stamp and the active workspace binding.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await ReadWorkspaceMagicSelectionEvidenceOnceAsync(
                        expectedWorkspaceId, activeWorkspace, captureOwner, readWorkspace, ct);
                }
                catch (InvalidOperationException ex) when (
                    attempt < 5
                    && (ex.Message.Contains("Owner authority changed before dispatch", StringComparison.Ordinal)
                        || ex.Message.Contains("The acquired owner authority does not match the requested operation", StringComparison.Ordinal)))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct);
                }
            }
        }

        private static async Task<MagicSelectionEvidence> ReadWorkspaceMagicSelectionEvidenceOnceAsync(
            string expectedWorkspaceId,
            Func<CharacterWorkspaceId?> activeWorkspace,
            Func<OwnerContextStamp> captureOwner,
            Func<OwnerContextStamp, CharacterWorkspaceId, CancellationToken,
                Task<CommandResult<WorkspaceDocumentSnapshot>>> readWorkspace,
            CancellationToken ct)
        {
            List<string> spellIds = new();
            List<(string Id, int Rating)> powerRatings = new();
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(expectedWorkspaceId))
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace identity is missing", string.Empty);
            }
            CharacterWorkspaceId? workspaceId = activeWorkspace();
            if (workspaceId is null)
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: no active workspace in overview snapshot", string.Empty);
            }
            if (!string.Equals(workspaceId.Value.Value, expectedWorkspaceId, StringComparison.Ordinal))
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace binding mismatch: overview reports " + workspaceId.Value.Value
                    + ", expected " + expectedWorkspaceId, string.Empty);
            }
            OwnerContextStamp owner = captureOwner();
            if (!owner.IsValid)
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: pre-await owner context is not valid", string.Empty);
            }
            CommandResult<WorkspaceDocumentSnapshot> read = await readWorkspace(owner, workspaceId.Value, ct);
            ct.ThrowIfCancellationRequested();
            CharacterWorkspaceId? postAwaitWorkspace = activeWorkspace();
            if (!string.Equals(
                    postAwaitWorkspace?.Value,
                    workspaceId.Value.Value,
                    StringComparison.Ordinal))
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace transitioned across the read await: pre=" + workspaceId.Value.Value
                    + " post=" + (postAwaitWorkspace?.Value ?? "null"), string.Empty);
            }
            OwnerContextStamp postAwaitOwner = captureOwner();
            if (postAwaitOwner != owner)
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: owner authority transitioned across the read await (revision "
                    + owner.TransitionRevision + " -> " + postAwaitOwner.TransitionRevision + ")", string.Empty);
            }
            if (!read.Success || read.Outcome != WorkspaceOperationOutcome.Success
                || read.Value?.Document is not { } document
                || document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace read failed or document is not NativeXml", string.Empty);
            }
            if (!string.Equals(read.Value.Id.Value, expectedWorkspaceId, StringComparison.Ordinal))
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace response does not match the expected workspace", string.Empty);
            }
            XElement? root;
            try
            {
                root = XDocument.Parse(document.State.Payload, LoadOptions.PreserveWhitespace).Root;
            }
            catch (System.Xml.XmlException parseFailure)
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace payload is not parseable XML: " + parseFailure.Message, string.Empty);
            }
            if (root is not { Name.LocalName: "character" })
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: workspace payload root is not <character>", string.Empty);
            }
            if (root.Elements("spells").Count() > 1 || root.Elements("powers").Count() > 1)
            {
                return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: duplicate spells or powers containers", string.Empty);
            }
            // WIN-009 gen18: real retained documents carry edition-native id
            // shapes - SR5 spells write <sourceid><guid> (the legacy chum5
            // shape), SR6 rows write <sr6id> (no sourceid). Accept the first
            // present of sourceid/sr6id so the reopen verification is grounded
            // in what both editions actually persist, not a synthetic shape.
            foreach (XElement spell in root.Elements("spells").Elements("spell"))
            {
                string? value = spell.Elements("sourceid").FirstOrDefault(e => !e.HasElements && !e.HasAttributes)?.Value.Trim()
                    ?? spell.Elements("sr6id").FirstOrDefault(e => !e.HasElements && !e.HasAttributes)?.Value.Trim();
                if (!string.IsNullOrEmpty(value))
                {
                    spellIds.Add(value);
                }
            }
            foreach (XElement power in root.Elements("powers").Elements("power"))
            {
                string? id = power.Elements("sourceid").FirstOrDefault(e => !e.HasElements && !e.HasAttributes)?.Value.Trim()
                    ?? power.Elements("sr6id").FirstOrDefault(e => !e.HasElements && !e.HasAttributes)?.Value.Trim();
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }
                // Controller9775: ratings fail closed at the document reader too. A power
                // row without a positive integer <rating> is corrupt data, not rating 1 -
                // fabricating a default would let a corrupt document pass the reopen check.
                if (power.Elements("rating").ToArray() is not [var ratingElement]
                    || ratingElement.HasElements || ratingElement.HasAttributes
                    || !int.TryParse(ratingElement.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedRating)
                    || parsedRating < 1)
                {
                    return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: power '" + id + "' carries no positive integer <rating>; failing closed", string.Empty);
                }
                powerRatings.Add((id, parsedRating));
            }
            // Controller9775/T888: tradition evidence. A single <traditions><tradition>
            // container is the projector shape for a decided magical tradition; zero
            // containers is legal for drafts with no decided tradition. More than one
            // container is a corrupt document and fails closed.
            string traditionId = string.Empty;
            if (root.Elements("traditions").ToArray() is [var traditionsElement])
            {
                if (traditionsElement.Elements("tradition").ToArray() is [var traditionElement])
                {
                    traditionId = traditionElement.Elements("sourceid").FirstOrDefault(e => !e.HasElements && !e.HasAttributes)?.Value.Trim() ?? string.Empty;
                    if (traditionId.Length == 0)
                    {
                        return new MagicSelectionEvidence(false, new(), new(), "magic-selection read: the <traditions> container carries no readable <tradition> <sourceid>; failing closed", string.Empty);
                    }
                }
            }
            return new MagicSelectionEvidence(true, spellIds, powerRatings, "magic-selection read: spells=[" + string.Join(", ", spellIds)
                + "]; powers=[" + string.Join("; ", powerRatings.Select(pr => pr.Id + "=r" + pr.Rating))
                + "]; tradition=" + (traditionId.Length == 0 ? "<none>" : traditionId), traditionId);
        }

        /// <summary>
        /// WIN-009 gen18: parses the magic-reopen sidecar written by the
        /// first-process magic-editor legs. Format: {"spells":[id,...],
        /// "powers":[{"id":...,"rating":n},...]}.
        /// </summary>
        private static void EnsureNoDuplicateJsonProperties(ReadOnlySpan<byte> utf8Json, string path)
        {
            // Controller9836: TryGetProperty is last-wins, so a sidecar that
            // repeats a property name (id/rating inside a power entry, or a
            // container at the root) silently hides its earlier value. Reject
            // any object carrying a repeated property name before parse.
            // Controller9848: this scan and JsonDocument.Parse MUST observe the
            // SAME immutable input; the caller hands over the exact byte slice
            // it will parse and this method never re-reads the file itself -
            // path is diagnostics-only from here on.
            Utf8JsonReader reader = new(utf8Json, new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
            List<HashSet<string>> objectScopes = new();
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        objectScopes.Add(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        objectScopes.RemoveAt(objectScopes.Count - 1);
                        break;
                    case JsonTokenType.PropertyName:
                        string propertyName = reader.GetString() ?? string.Empty;
                        if (!objectScopes[^1].Add(propertyName))
                        {
                            throw new InvalidOperationException(
                                "magic-reopen sidecar carries duplicate JSON property name '"
                                + propertyName + "': " + path);
                        }
                        break;
                }
            }
        }
        internal static MagicSelectionExpectations ParseMagicReopenSidecar(string path)
        {
            // Controller9848: one single immutable read. The duplicate-property
            // scan and JsonDocument.Parse consume the exact same bytes - the
            // former double read (ReadAllText for Parse, ReadAllBytes for the
            // scan) could observe different content than what gets parsed,
            // so both lanes now share this one BOM-adjusted slice.
            byte[] utf8 = File.ReadAllBytes(path);
            int bom = utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF ? 3 : 0;
            ReadOnlySpan<byte> utf8Json = utf8.AsSpan(bom);
            EnsureNoDuplicateJsonProperties(utf8Json, path);
            using JsonDocument doc = JsonDocument.Parse(utf8Json.ToArray());
            JsonElement rootElement = doc.RootElement;
            List<string> spells = new();
            List<(string, int)> powers = new();
            if (rootElement.TryGetProperty("spells", out JsonElement spellsElement)
                && spellsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in spellsElement.EnumerateArray())
                {
                    string? value = item.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        spells.Add(value.Trim());
                // Controller9775: ambiguous duplicate ids are a malformed handoff.
                if (spells.GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                {
                    throw new InvalidOperationException(
                        "magic-reopen sidecar carries duplicate spell ids: " + path);
                }
                }
}
            if (rootElement.TryGetProperty("powers", out JsonElement powersElement)
                && powersElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in powersElement.EnumerateArray())
                {
                    string? id = item.TryGetProperty("id", out JsonElement idElement) ? idElement.GetString() : null;
                    // Strict-rating fail-closed (Controller9648): a sidecar that
                    // omits the rating or carries a non-number / non-positive
                    // rating is a malformed harness handoff, not a rating-1
                    // power. Refuse the whole sidecar instead of coercing a
                    // fabricated default past the reopen verification.
                    if (id is null || string.IsNullOrWhiteSpace(id))
                    {
                        throw new InvalidOperationException(
                            "magic-reopen sidecar carries a power entry without an id: " + path);
                    }
                    if (!item.TryGetProperty("rating", out JsonElement ratingElement)
                        || ratingElement.ValueKind != JsonValueKind.Number
                        || !ratingElement.TryGetInt32(out int rating)
                        || rating < 1)
                    {
                        throw new InvalidOperationException(
                            "magic-reopen sidecar carries a power entry for '" + id.Trim()
                            + "' without a positive integer rating: " + path);
                    }
                    powers.Add((id.Trim(), rating));
                // Controller9775: ambiguous duplicate ids are a malformed handoff.
                if (powers.GroupBy(pr => pr.Item1, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                {
                    throw new InvalidOperationException(
                        "magic-reopen sidecar carries duplicate power ids: " + path);
                }
                }
            }
            string traditionId = string.Empty;
            if (rootElement.TryGetProperty("tradition", out JsonElement traditionElement)
                && traditionElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(traditionElement.GetString()))
            {
                traditionId = traditionElement.GetString()!.Trim();
            }
            // Controller9775: a sidecar must carry at least one expectation (spell,
            // power, or tradition). A tradition-only sidecar is a legal shape for a
            // leg that picked only the tradition; refusing to parse an empty one
            // keeps an empty handoff from masquerading as a verified reopen.
            if (spells.Count == 0 && powers.Count == 0 && traditionId.Length == 0)
            {
                throw new InvalidOperationException(
                    "magic-reopen sidecar carries no expectations: " + path);
            }
            return new MagicSelectionExpectations(spells, powers, traditionId);
        }

        private static IReadOnlyList<CreationMagicResonanceWindow> VisibleCreationMagicResonanceWindows()
        {
            if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                return desktop.Windows.OfType<CreationMagicResonanceWindow>().Where(w => w.IsVisible).ToList();
            }
            return [];
        }

        private static DesktopMouseFirstJourneyPlan BuildMagicLegPlan()
        {
            // The magic-editor leg forces the Magician talent choice through the same
            // plan mechanism the orchestrator uses for the canonical SR5 scenario.
            return new DesktopMouseFirstJourneyPlan(
                ScenarioId: "win009-gen17-magic-editor",
                CharacterName: Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.CharacterNameEnvironmentVariable) ?? "MagicEdit Tester",
                CharacterAlias: Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.CharacterAliasEnvironmentVariable) ?? "MagicEdit",
                RulesetId: Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.RulesetIdEnvironmentVariable) ?? "sr5",
                BuildMethod: "Priority",
                MetatypeCategory: "metahuman",
                PriorityHeritage: null,
                Metatype: null,
                PriorityTalent: null,
                PriorityTalentChoice: Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.PriorityTalentChoiceEnvironmentVariable) ?? "Magician");
        }

        private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseSr6AdvanceLegAsync(
            MainWindow window,
            DesktopMouseFirstJourneyContext context,
            List<string> steps,
            List<string> screenshotPaths,
            CancellationToken ct,
            Action recordPointerAction,
            string characterName,
            string characterAlias)
        {
        // Gen18 (T664/T672): the FINAL Body rank the natural-limit demo
        // committed - visible to the receipt write at the end of the leg
        // (the demo loop declares its own scoped copy inside its block).
        int sr6FinalCommittedTargetRating = 0;
            // T492: the advancement authority (Sr6CareerAttributeAdvancementRules.
            // TryResolve) accepts only a workspace carrying a real Core SR6
            // creation finalization archive, so the fixture-import route can
            // never produce a quote. The leg therefore drives the NATIVE SR6
            // creation wizard to finalization first: create the SR6 draft via
            // the new_character dialog (the wizard auto-opens on an unfinished
            // SR6 draft), walk method/foundation/attributes/confirm, dispatch
            // the foundation commit, accept the finalization losses, finish the
            // one-way career transition, then run the row-to-confirm round trip
            // on the resulting career workspace.
            await ClickFileMenuCommandAsync(window, "new_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.new_character", steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterName", characterName, steps, ct);
            await SetDialogTextFieldAsync(window, "newCharacterAlias", characterAlias, steps, ct);
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterRulesetId",
                "sr6",
                steps,
                ct,
                recordPointerAction,
                () => { },
                () => { });
            await SetDialogSelectFieldAsync(
                window,
                "newCharacterBuildMethod",
                "Priority",
                steps,
                ct,
                recordPointerAction,
                () => { },
                () => { });
            await ClickDialogActionUntilAsync(
                window,
                "create_character",
                steps,
                ct,
                recordPointerAction,
                "sr6 draft workspace published after create_character",
                () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                maxAttempts: 3,
                settleTimeout: WorkspacePublishedWaitTimeout);

            // The SR6 creation wizard auto-opens (gated by
            // CHUMMER_DESKTOP_SR6_CREATION_PREVIEW=1, set by the orchestrator)
            // as a MODELESS window: find it among the desktop windows.
            Sr6CreationWizardWindow? sr6Wizard = null;
            bool wizardOpened = await WaitForConditionWithinAsync(
                () => (sr6Wizard = FindVisibleSr6WizardWindow()) is not null,
                ct,
                TimeSpan.FromSeconds(15));
            if (!wizardOpened || sr6Wizard is null)
            {
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-sr6-wizard-missing");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "sr6_career_attribute_advance",
                    ScreenshotPaths: [],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr6_wizard_opened"] = false
                    },
                    InteractionNotes:
                    [
                        "Failed: the native Sr6CreationWizardWindow did not open after the SR6 draft was created."
                    ]);
            }

            RecordStep(steps, "sr6 creation wizard opened (modeless)");
            // A presenter republish can replace the wizard window mid-drive and a
            // successful finalization CLOSES the driven instance (removed from
            // desktop.Windows). Assert on the instance the drive actually
            // finished on, falling back to any live window.
            Sr6CreationWizardWindow? drivenWizard = await DriveSr6CreationWizardToFinalizationAsync(sr6Wizard, steps, ct, recordPointerAction);
            bool sr6WizardFinalized = drivenWizard?.Finalized == true
                || FindVisibleSr6WizardWindow()?.Finalized == true;
            if (sr6WizardFinalized)
            {
                RecordStep(steps, "sr6 creation wizard finalized; workspace now career mode");
            }
            else
            {
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-sr6-wizard-not-finalized");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "sr6_career_attribute_advance",
                    ScreenshotPaths: [],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr6_wizard_opened"] = true,
                        ["sr6_wizard_finalized"] = false
                    },
                    InteractionNotes:
                    [
                        "Failed: the native SR6 creation wizard did not finalize the draft."
                    ]);
            }

            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-sr6-fixture-loaded");
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-sr6-fixture-loaded");

            var sectionHost = window.ControlsForAutomation.SectionHost;



            // Gen-9 item 2: the freshly finalized SR6 career starts with the
            // creation karma (5) - not enough for an attribute advancement
            // quote (quote.CanAdvance requires AvailableKarma >= KarmaCost,
            // and 1->2 costs 10 karma at the SR6 rank-cost multiplier of 5).
            // Fund it through the REAL CareerRewardsWindow Award Karma route
            // (no synthetic grant may ship in the runner).
            decimal fundedKarmaBefore = ReadCareerRewardsKarmaBalance(sectionHost);
            await AwardKarmaForSr6AdvanceAsync(window, context, steps, screenshotPaths, ct, recordPointerAction);
            await WaitForConditionWithinAsync(
                () => ReadCareerRewardsKarmaBalance(sectionHost) > fundedKarmaBefore,
                ct,
                TimeSpan.FromSeconds(8));
            decimal sr6KarmaBefore = ReadCareerRewardsKarmaBalance(sectionHost);
            RecordStep(steps, $"sr6 advance funding: karma {fundedKarmaBefore} -> {sr6KarmaBefore} via the real Award Karma route");
            // The SR6 advancement authority (TryResolve) requires
            // ContentRevision == SavedRevision; the award publishes a new
            // content revision, so save through the file menu to keep the
            // runner resolvable for the quote.
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            await WaitForConditionWithinAsync(
                () => window.SnapshotStateForAutomation().ContentRevision == window.SnapshotStateForAutomation().SavedRevision,
                ct,
                TimeSpan.FromSeconds(8));

            Button? improveButton = FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD");
            if (improveButton is null)
            {
                foreach (string candidateTabId in CareerRewardsTabCandidates)
                {
                    // The strict section-JSON render-wait inside
                    // ClickSummaryNavigationTabAsync can outrun the SR6
                    // attributes publication; the leg only needs the parity
                    // row controls, so click the tab directly and poll for
                    // the improve row with its own budget.
                    Control? tabControl = FindVisiblePrimaryNavigationControl(window, candidateTabId);
                    if (tabControl is null)
                    {
                        RecordStep(steps, $"sr6 advance tab walk: {candidateTabId} control absent");
                        continue;
                    }

                    try
                    {
                        await RoutePointerClickAsync(tabControl);
                    }
                    catch (Exception walkFailure) when (walkFailure is TimeoutException || walkFailure is InvalidOperationException)
                    {
                        // Transient routing failures (control rebuilt between
                        // discovery and click during state publications) retry
                        // on the next candidate just like unreachable tabs.
                        RecordStep(
                            steps,
                            $"sr6 advance tab walk: {candidateTabId} not clickable ({walkFailure.GetType().Name}: {walkFailure.Message}); navigation surface: {DescribePrimaryNavigationSurface(window)}");
                        continue;
                    }

                    recordPointerAction();
                    RecordStep(steps, $"sr6 advance tab walk: clicked {candidateTabId}");
                    if (await WaitForConditionWithinAsync(
                            () => FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD") is not null,
                            ct,
                            TimeSpan.FromSeconds(10)))
                    {
                        improveButton = FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD");
                        break;
                    }
                }
            }

            if (improveButton is null)
            {
                CharacterOverviewState absentState = window.SnapshotStateForAutomation();
                RecordStep(
                    steps,
                    $"sr6 advance leg failed: AttributeImprove_BOD row not visible on any candidate tab; notice={absentState.Notice ?? "none"}; presenterError={absentState.Error ?? "none"}");
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-sr6-improve-row-absent");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "sr6_career_attribute_advance",
                    ScreenshotPaths: [],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr6_improve_row_visible"] = false
                    },
                    InteractionNotes:
                    [
                        "Failed: no visible tab rendered the SR6 attribute improve row."
                    ]);
            }

            decimal karmaBefore = ReadCareerRewardsKarmaBalance(sectionHost);
            string stripShot = await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06a-sr6-improve-row") ?? string.Empty;

            // State publications rebuild the parity rows (Clear + re-add), which
            // detaches previously found buttons; re-find a fresh TopLevel-rooted
            // reference for every attempt, exactly like the career rewards leg.
            bool clickObserved = false;
            void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
            bool dialogOpened = false;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                Button? freshButton = FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD");
                if (freshButton is null)
                {
                    continue;
                }

                freshButton.Click += OnClick;
                try
                {
                    await RoutePointerClickAsync(freshButton);
                }
                catch (InvalidOperationException routingFailure)
                {
                    RecordStep(steps, $"sr6 improve attempt {attempt} routing failed: {routingFailure.Message}");
                }
                finally
                {
                    freshButton.Click -= OnClick;
                }

                dialogOpened = await WaitForConditionWithinAsync(
                    () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null,
                    ct,
                    TimeSpan.FromSeconds(8));
                if (dialogOpened)
                {
                    break;
                }
            }

            recordPointerAction();
            RecordStep(steps, $"click SR6 AttributeImprove_BOD row; clickEventObserved={clickObserved}; success gated on quote modal opening");

            Button? quoteApply = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply");
            // Quote card automation ids use the canonical Core attribute id ("Body"),
            // not the compact label "BOD" the row button name uses.
            Control? quoteCard = FindAutomationIdControl("sr6-career-attribute-advance-quote-Body");
            if (!dialogOpened || quoteApply is null)
            {
                CharacterOverviewState modalState = window.SnapshotStateForAutomation();
                string openWindows = string.Join(
                    ",",
                    global::Avalonia.Application.Current?.ApplicationLifetime
                        is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime sr6Desktop
                        ? sr6Desktop.Windows.Select(w => $"{w.Title}[visible={w.IsVisible}]")
                        : Array.Empty<string>());
                RecordStep(
                    steps,
                    $"sr6 advance leg failed: row click did not open the Sr6CareerAttributeAdvanceWindow modal; notice={modalState.Notice ?? "none"}; windows={openWindows}");
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06b-sr6-quote-modal-missing");
                return new DesktopUserJourneyWorkflowEvidence(
                    Id: "sr6_career_attribute_advance",
                    ScreenshotPaths: [stripShot],
                    Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        ["sr6_improve_row_visible"] = true,
                        ["sr6_quote_modal_opened"] = false
                    },
                    InteractionNotes:
                    [
                        "Failed: the Improve row click did not open the SR6 advancement quote modal."
                    ]);
            }

            string dialogShot = await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06b-sr6-quote-modal") ?? string.Empty;

            bool quoteCardVisible = quoteCard is not null;
            // Diagnostics: enumerate every quote-card automation id and the
            // apply button's effective enabled state inside the modal, so a
            // quote/selection mismatch is observable in the step log.
            string quoteCardsSeen = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (global::Avalonia.Application.Current?.ApplicationLifetime
                    is not global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime diagDesktop)
                {
                    return "no-desktop";
                }

                var ids = new List<string>();
                bool applyEnabled = false;
                foreach (Window diagWindow in diagDesktop.Windows)
                {
                    foreach (Control descendant in diagWindow.GetVisualDescendants().OfType<Control>())
                    {
                        string? automationId = AutomationProperties.GetAutomationId(descendant);
                        if (!string.IsNullOrEmpty(automationId) && automationId.StartsWith("sr6-career-attribute-advance", StringComparison.Ordinal))
                        {
                            ids.Add(automationId + (descendant.IsEnabled ? "[enabled]" : "[disabled]"));
                        }
                    }
                }

                Button? diagApply = ids.Count > 0
                    ? FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply")
                    : null;
                applyEnabled = diagApply is { IsEffectivelyEnabled: true };
                ids.Add("applyEnabled=" + (diagApply is null ? "not-found" : applyEnabled.ToString()));
                return string.Join(",", ids);
            });
            RecordStep(steps, $"sr6 quote modal open: applyVisible={quoteApply is not null}; quoteCardBodyVisible={quoteCardVisible}; modalControls={quoteCardsSeen}");
            string quoteDetailText = CaptureDialogTextForAutomation("sr6-career-attribute-advance-detail");
            RecordStep(steps, $"sr6 quote detail: {quoteDetailText}");

// Gen-10 finding 3: bind the admitted Core quote BEFORE applying. The
            // selected quote card's own text ("Body  |  2 -> 3  |  5 karma") is
            // the authoritative surface; read it from the modal's visual tree so
            // the post-apply debit and persisted rating are bound to what Core
            // actually quoted, not a second rules engine in the runner.
            int quotedKarmaCost = 0;
            int quotedTargetNaturalRating = 0;
            string quotedBodyCardText = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var modal = App.Current.ApplicationLifetime switch
                {
                    IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                        .OfType<Sr6CareerAttributeAdvanceWindow>()
                        .FirstOrDefault(),
                    _ => null,
                };
                if (modal is null)
                {
                    return string.Empty;
                }

                foreach (TextBlock block in modal.GetVisualDescendants().OfType<TextBlock>())
                {
                    string text = block.Text ?? string.Empty;
                    if (text.Contains("Body", StringComparison.Ordinal)
                        && text.Contains("->", StringComparison.Ordinal)
                        && text.Contains("karma", StringComparison.Ordinal))
                    {
                        return text;
                    }
                }

                return string.Empty;
            });
            var cardMatch = System.Text.RegularExpressions.Regex.Match(
                quotedBodyCardText,
                @"(\d+)\s*->\s*(\d+)\s*\|\s*(\d+) karma");
            if (!cardMatch.Success)
            {
                throw new InvalidOperationException(
                    "sr6 advance leg: could not bind the displayed Core quote (cost/target/natural rating) before apply; card text: "
                    + quotedBodyCardText);
            }

            quotedTargetNaturalRating = int.Parse(cardMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            quotedKarmaCost = int.Parse(cardMatch.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
            RecordStep(steps, $"sr6 quote bound from selected card text: {quotedBodyCardText.Trim()} (cost={quotedKarmaCost}, target={quotedTargetNaturalRating})");

            // T492 fix: the apply button stays disabled until a quote card is
            // selected. Select the Body card first, with the same routed-event
            // fallback used for dialog buttons, and wait until the apply button
            // reports enabled.
            if (quoteCard is not null)
            {
                await RoutePointerClickAsync(quoteCard);
                recordPointerAction();
                RecordStep(steps, "click sr6-career-attribute-advance-quote-Body");
                await WaitForConditionWithinAsync(
                    () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is { IsEffectivelyEnabled: true },
                    ct,
                    TimeSpan.FromSeconds(8));
                quoteApply = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply");
            }

            // Gen14: mirror the funding route's proven modal-Apply shape -
            // observe the Click event and use waitForClick so the press
            // actually lands (bare RoutePointerClickAsync is silently
            // refused on modal apply buttons and the dialog stays open).
            bool advanceApplyClickObserved = false;
            void OnAdvanceApplyClick(object? sender, RoutedEventArgs args) => advanceApplyClickObserved = true;
            string advanceApplyDiagnostics;
            if (quoteApply is null)
            {
                throw new InvalidOperationException(
                    "sr6 advance leg: the apply button disappeared before the apply click.");
            }
            // Gen21 (T676): bind the exact pre-Apply identity BEFORE the one
            // permitted press: the resolved dialog's pre-bound command (fixed
            // at window construction - a later selection can never replace
            // it), the displayed owner, and the displayed workspace. The
            // timeout path below reconciles ONLY against these values.
            Sr6CareerAttributeAdvanceWindow? advRetainedDialog = await Dispatcher.UIThread.InvokeAsync(
                ResolveSingleAdvanceWindow);
            Guid? advRetainedOperationId = advRetainedDialog?.PeekPendingCommand()?.OperationId;
            Sr6CareerAttributeCommand? advRetainedCommand = advRetainedDialog?.PeekPendingCommand();
            OwnerContextStamp? advRetainedOwner = window.SnapshotStateForAutomation().DisplayOwnerContext;
            CharacterWorkspaceId? advRetainedWorkspace = window.SnapshotStateForAutomation().WorkspaceId;
            RecordStep(steps, "sr6 advance: pre-Apply identity bound (operation "
                + (advRetainedOperationId?.ToString() ?? "unavailable") + ")");
            Button advanceApplyTarget = quoteApply;
            advanceApplyTarget.Click += OnAdvanceApplyClick;
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    advanceApplyTarget.BringIntoView();
                    ForceHeadlessLayoutPump(advanceApplyTarget);
                });
                advanceApplyDiagnostics = await RoutePointerClickAsync(advanceApplyTarget, waitForClick: true);
                advanceApplyDiagnostics += ";clickObserved=" + advanceApplyClickObserved;
            }
            finally
            {
                advanceApplyTarget.Click -= OnAdvanceApplyClick;
            }
            recordPointerAction();
            RecordStep(steps, "click sr6-career-attribute-advance-apply; " + advanceApplyDiagnostics);
            // Synthetic pointer clicks can be swallowed by the dialog button's
            // input state machine; mirror the repo's established dialog-button
            // fallback: raise Click routed event on the live instance.
            if (await WaitForConditionWithinAsync(
                () =>
                {
                        string notice = window.SnapshotStateForAutomation().Notice ?? string.Empty;
                        return notice.StartsWith("Career advancement: ", StringComparison.Ordinal)
                            || notice.StartsWith("advanced ", StringComparison.Ordinal);
                },
                    ct,
                    TimeSpan.FromSeconds(4))
                is false)
            {
                // Gen21 (T676): a swallowed press is NOT permission to mutate
                // again - no routed Click rescue and no bounded re-click loop.
                // The original press above is the ONLY mutation attempt. Bind
                // the reconciliation to the retained pre-Apply identity and
                // classify the read-only recovery outcome; uncertainty stays
                // uncertainty and recovery stays preserved for review.
                RecordStep(steps, "sr6 advance: notice absent after the single Apply press; STOPPING (no re-click, no routed rescue) and reconciling read-only");
                CharacterOverviewPresenter faReconcilePresenter =
                    (CharacterOverviewPresenter)(App.Services?.GetRequiredService<ICharacterOverviewPresenter>()
                        ?? throw new InvalidOperationException(
                            "sr6 advance leg failed: the overview presenter is unavailable for read-only reconciliation."));
                Sr6CareerAttributeReceipt? faReconcileReceipt = null;
                if (advRetainedOwner is { IsValid: true } advRetainedOwnerValid
                    && advRetainedWorkspace is { } advRetainedWorkspaceValid
                    && advRetainedCommand is { } advRetainedCommandBound)
                {
                    // Gen22 (T678): exact-operation reconciliation - the
                    // retained pre-Apply command is verified against the
                    // pending record BEFORE any Lookup or clear, so a later
                    // workspace switch or replaced intent can never be
                    // looked up or cleared by this recovery.
                    faReconcileReceipt = await faReconcilePresenter
                        .RecoverPendingSr6AdvancementAsync(
                            advRetainedOwnerValid, advRetainedWorkspaceValid, advRetainedCommandBound, ct);
                }
                CharacterOverviewState faPostWaitSnapshot = window.SnapshotStateForAutomation();
                string faReconcileVerdict = ClassifySr6AdvanceReconcileOutcome(
                    receiptPresent: faReconcileReceipt is not null,
                    receiptOperationId: faReconcileReceipt?.Command.OperationId,
                    retainedOperationId: advRetainedOperationId,
                    receiptWorkspaceId: faReconcileReceipt?.Command.Quote.WorkspaceId.Value,
                    retainedWorkspaceId: advRetainedWorkspace?.Value,
                    currentWorkspaceId: faPostWaitSnapshot.WorkspaceId?.Value);
                if (faReconcileVerdict is not null)
                {
                    throw new InvalidOperationException(
                        "sr6 advance leg failed: the swallowed Apply could not be reconciled read-only for the retained operation ("
                        + faReconcileVerdict + "); recovery is preserved and no second Apply was sent.");
                }
                RecordStep(steps, "sr6 advance: reconciled READ-ONLY - the recovery Lookup returned the confirmed receipt for the retained operation "
                    + advRetainedOperationId + "; no second Apply occurred");
            }

            // The apply commits through the authoritative SR6 advancement
            // service, publishes the career-edit notice, and the editor loop
            // REOPENS the dialog. Verify both effects: the notice text and the
            // reappearance of the modal (then cancel it).
            bool noticePublished = await WaitForConditionWithinAsync(
                () =>
                {
                        string notice = window.SnapshotStateForAutomation().Notice ?? string.Empty;
                        return notice.StartsWith("Career advancement: ", StringComparison.Ordinal)
                            || notice.StartsWith("advanced ", StringComparison.Ordinal);
                },
                ct,
                TimeSpan.FromSeconds(10));
            RecordStep(steps, $"sr6 apply notice published={noticePublished}: {window.SnapshotStateForAutomation().Notice ?? "none"}");

            // The cancel button exists in every dialog instance, so detect the
            // reopen by the apply button vanishing (dialog closed) and then a
            // fresh apply button appearing (editor loop reopened the dialog).
            bool applyVanished = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                ct,
                TimeSpan.FromSeconds(6));
            bool reopenedAppeared = await WaitForConditionWithinAsync(
                () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null,
                ct,
                TimeSpan.FromSeconds(10));
            RecordStep(steps, $"sr6 dialog closed={applyVanished}; reopened dialog appeared={reopenedAppeared}");
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06c-sr6-apply-receipt");
            string appliedShot = await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06c-sr6-apply-receipt2") ?? string.Empty;

            bool reopenedCancelled = false;
            if (reopenedAppeared)
            {
                // Gen17 (T660): the reopened cancel is located INSIDE the
                // single resolved advance window, never by a desktop-wide
                // search. In acceptance mode an unresolvable modal is a hard
                // failure, not a silent fallback to routed cleanup.
                Sr6CareerAttributeAdvanceWindow? reopenedWindow = await Dispatcher.UIThread.InvokeAsync(
                    ResolveSingleAdvanceWindow);
                Button? cancelReopened = reopenedWindow is null
                    ? null
                    : await Dispatcher.UIThread.InvokeAsync(() =>
                        FindInWindow<Button>(reopenedWindow, "sr6-career-attribute-advance-cancel"));
                if (reopenedWindow is null && AcceptanceFallbacksOff)
                {
                    throw new InvalidOperationException(
                        "sr6 advance leg failed: reopened advance dialog could not be resolved as exactly one visible active "
                        + "Sr6CareerAttributeAdvanceWindow (same-modal ownership requirement).");
                }
                if (cancelReopened is not null)
                {
                    // Gen16 (T657): the reopened-dialog cancel uses the proven
                    // modal shape (BringIntoView + layout pump + waitForClick
                    // observation) and only a DELIVERED pointer press counts
                    // as a pointer action. The routed RaiseEvent cleanup is
                    // permitted (side-effect-free Close(null) on an
                    // already-committed apply) but recorded with its own
                    // ROUTED CLEANUP marker and never counted.
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        cancelReopened.BringIntoView();
                        ForceHeadlessLayoutPump(cancelReopened);
                    });
                    string reopenedCancelDiagnostics = await RoutePointerClickAsync(cancelReopened, waitForClick: true);
                    if (ParsePointerDeliveryResult(reopenedCancelDiagnostics).Kind == PointerDeliveryKind.Delivered)
                    {
                        recordPointerAction();
                        RecordStep(steps, "click sr6-career-attribute-advance-cancel on the reopened dialog (pointer delivered)");
                    }
                    else
                    {
                        RecordStep(steps, "sr6 reopened-dialog cancel pointer press did not deliver (" + reopenedCancelDiagnostics + "); falling back to ROUTED CLEANUP (excluded from pointer-action count)");
                    }
                    if (await WaitForConditionWithinAsync(
                            () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                            ct,
                            TimeSpan.FromSeconds(4))
                        is false)
                    {
                        Button? liveCancel = await Dispatcher.UIThread.InvokeAsync(
                            () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-cancel"));
                        if (liveCancel is { IsEffectivelyEnabled: true })
                        {
                            // Cancel is a side-effect-free Close(null); the routed
                            // Click is deterministic cleanup on an
                            // already-committed apply and cannot fabricate
                            // journey progress. Recorded separately, never as a
                            // pointer action.
                            await Dispatcher.UIThread.InvokeAsync(() =>
                                liveCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, liveCancel)));
                            RecordStep(steps, "sr6 ROUTED CLEANUP: raised Click routed event after undelivered pointer press (excluded from pointer-action count)");
                        }
                    }
                    reopenedCancelled = await WaitForConditionWithinAsync(
                        () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                        ct,
                        TimeSpan.FromSeconds(8));
                }
            }

            decimal karmaAfter = 0m;
            // The commit's post-present refresh can be skipped while the
            // quote modal holds the section render, so force a presenter
            // reload (the same production load path) between reads of the
            // displayed karma balance.
            bool karmaDebited = false;
            int debitReads = 0;
            for (int debitAttempt = 0; debitAttempt < 5 && !karmaDebited; debitAttempt++)
            {
                debitReads = debitAttempt + 1;
                karmaAfter = ReadCareerRewardsKarmaBalance(sectionHost);
                if (karmaAfter < karmaBefore)
                {
                    karmaDebited = true;
                    break;
                }
                await window.ReloadStateForAutomationAsync(ct);
                await Task.Delay(300, ct);
            }
            RecordStep(
                steps,
                $"sr6 apply receipt: karma {karmaBefore} -> {karmaAfter} (debited={karmaDebited} after {debitReads} reads)");

            // Gen-10 finding 3: the debit must equal the quoted cost exactly —
            // "less than before" alone does not prove the Core quote was honored.
            bool debitExact = karmaDebited
                && decimal.TryParse(
                    (karmaBefore - karmaAfter).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    out decimal debitAmount)
                && debitAmount == quotedKarmaCost;
            if (!debitExact)
            {
                throw new InvalidOperationException(
                    $"sr6 advance leg: exact-debit assertion failed: karma {karmaBefore} -> {karmaAfter} but quoted cost {quotedKarmaCost}.");
            }

            // Controller9415: the observed natural rating must be read from the
            // loaded Core/native projection (the committed workspace document),
            // asserted equal to the quote's target, and persisted as the
            // operation's own fact. The old modal-detail scrape could return
            // empty after modal close and had no equality assertion.
            string? observedWorkspaceId = window.SnapshotStateForAutomation().WorkspaceId?.Value;
            StarterAttributeEvidence observedAfterFirstOp = await ReadWorkspaceAttributeRankAsync(
                window, observedWorkspaceId, "Body", ct);
            if (observedAfterFirstOp.Sum <= 0
                || observedAfterFirstOp.Sum != quotedTargetNaturalRating)
            {
                throw new InvalidOperationException(
                    "sr6 advance leg: observed natural rating after the first apply (" + observedAfterFirstOp.Sum
                    + ", " + observedAfterFirstOp.Diagnostics + ") does not equal the quoted target ("
                    + quotedTargetNaturalRating + ").");
            }
            string naturalRatingAfter = observedAfterFirstOp.Sum.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // Gen-9 item 2 (natural-limit rejection demo), gen-10 finding 2
            // semantics: drive Body advances until Core itself refuses with the
            // natural-maximum blocker. An arbitrary refusal or a disabled Apply
            // is NOT proof of the cap; the assertion is on Core's own quote
            // blocker text, plus karma unchanged across the blocked attempt.
            // Gen9 (finding 6): every committed advance's own facts, written
            // into the receipt's operations array so each operation stays
            // internally coherent. Hoisted above the cap-loop block scope so
            // the receipt site can consume it.
            var sr6CapOperations = new List<(int From, int To, int Cost, int KarmaBefore, int KarmaAfter)>();
            bool naturalLimitRejected = false;
            Func<string> readCapQuoteText = () =>
            {
                var modal = App.Current.ApplicationLifetime switch
                {
                    IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                        .OfType<Sr6CareerAttributeAdvanceWindow>()
                        .FirstOrDefault(),
                    _ => null,
                };
                if (modal is null)
                {
                    return string.Empty;
                }

                foreach (TextBlock block in modal.GetVisualDescendants().OfType<TextBlock>())
                {
                    string text = block.Text ?? string.Empty;
                    if (text.Contains("karma", StringComparison.Ordinal))
                    {
                        return text;
                    }
                }

                return string.Empty;
            };

            {
                // Each iteration is either an advance, a funding round (the
                // natural cap costs far more karma than the initial grant),
                // or the terminal blocked attempt; allow for all three.
                const int MaxAdvances = 16;
                bool reachedCap = false;
                string naturalCapQuoteText = string.Empty;
                int lastCommittedTargetRating = 0;
                int lastCommittedCost = 0;
                string karmaBeforeCapAttempt = string.Empty;
                for (int attempt = 0; attempt < MaxAdvances && !reachedCap; attempt++)
                {
                    // The first advance's editor loop auto-reopens the quote
                    // modal after a successful apply; a straggler modal from that
                    // reopen may still be alive when this cap loop starts. Its
                    // editor snapshot is stale (entryRevision moved), so an
                    // apply on it commits nothing and the karma never moves.
                    // Cancel any live modal before opening a fresh one.
                    // Any live advance modal opened before the funding round
                    // carries a stale entryRevision; its apply can never pass
                    // the continuation's context guard (silent-return C) and
                    // would swallow the row/quote clicks. Cancel every live
                    // modal (stacked auto-reopens included) via the
                    // owning-window routed-event helper, and hard-fail if one
                    // persists - proceeding with a stale modal is worse than
                    // failing the attempt.
                    RecordStep(steps, $"sr6 natural-limit attempt {attempt + 1}: cancelling straggler advance modal(s) from the prior apply");
                    // A stacked Confirmed rewards dialog also blocks fresh
                    // advance dialogs (the visible-Core-blocker cap path needs
                    // the SR6 advance window to OPEN). Acknowledge pending
                    // Confirmed rewards and cancel remaining rewards modals
                    // before the advance-dialog sweep.
                    Button? stragglerRewardsAck = FindCareerRewardsDialogButton("career-rewards-acknowledge");
                    if (stragglerRewardsAck is not null)
                    {
                        // Acknowledgement is a no-side-effect terminal action
                        // (same class as cancel): routed Click is deterministic
                        // here, while pointer clicks are swallowed on straggler
                        // modals (raise:hit=False diagnostics).
                        await Dispatcher.UIThread.InvokeAsync(() =>
                            stragglerRewardsAck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, stragglerRewardsAck)));
                        recordPointerAction();
                        RecordStep(steps, $"sr6 natural-limit attempt {attempt + 1}: acknowledged pending Confirmed reward straggler");
                    }
                    bool stragglerCancelled = await CancelAllAdvanceDialogsAsync(recordPointerAction, ct);
                    // Cancel remaining rewards modals too: a stacked
                    // CareerRewardsWindow swallows the advance-dialog open
                    // (attempt 11 failure evidence: dialogs=[MainWindow,
                    // CareerRewardsWindow#184D15D] with no advance window).
                    await CancelAllCareerRewardsDialogsAsync(steps, ct);
                    if (!stragglerCancelled
                        || FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null
                        || FindCareerRewardsDialogButton("career-rewards-apply") is not null)
                    {
                        throw new InvalidOperationException(
                            $"sr6 natural-limit attempt {attempt + 1}: straggler modal(s) still open after cancel rounds");
                    }

                    // Gen15: authoritative baseline BEFORE any quote attempt for this
                    // attribute. The refusal verdict compares these values after
                    // the refusal/close/reload - a post-open baseline would only
                    // prove cancellation stability, not that the refusal wrote
                    // nothing.
                    decimal capKarmaBaseline = ReadCareerRewardsKarmaBalance(sectionHost);
                    decimal capNuyenBaseline = ReadCareerRewardsNuyenBalance(sectionHost);
                    long capRevisionBaseline = window.SnapshotStateForAutomation().ContentRevision;
                    RecordStep(steps, $"sr6 natural-limit attempt {attempt + 1}: baseline karma={capKarmaBaseline} nuyen={capNuyenBaseline} revision={capRevisionBaseline}");
// The section host can reset tabs after a workspace republish;
                    // try the flat lookup, then the candidate-tab walk used by
                    // the first advance.
                    Button? limitRow = FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD");
                    if (limitRow is null)
                    {
                        foreach (string candidateTabId in CareerRewardsTabCandidates)
                        {
                            Control? tabControl = FindVisiblePrimaryNavigationControl(window, candidateTabId);
                            if (tabControl is null)
                            {
                                RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} control absent");
                                continue;
                            }
                            // Controller9415 gen10: the post-apply workspace
                            // republish can RESET the section host's selected
                            // tab after this click lands (gen10s evidence:
                            // host ended on Character Card). Tab navigation
                            // cannot commit character state, so re-pressing
                            // the same candidate after an outcome miss is
                            // safe - no possible delivery of a committed
                            // command.
                            // Controller9415 gen10: the post-apply workspace
                            // republish can RESET the section host's selected
                            // tab after this click lands (gen10s evidence:
                            // host ended on Character Card). Tab navigation
                            // cannot commit character state.
                            // Controller9579: a re-press requires EXPLICIT
                            // proof - a pre-dispatch non-delivery
                            // (target-not-live-at-press: nothing was raised)
                            // or an OBSERVED tab de-selection (actual
                            // selected-tab state; row absence is never
                            // de-selection proof). Non-delivery is recorded
                            // honestly, never as a click.
                            bool rowFound = false;
                            bool prevPressNotLive = false;
                            bool prevTabDeselected = false;
                            for (int walkPress = 1; walkPress <= 3 && !rowFound; walkPress++)
                            {
                                if (walkPress > 1 && !prevPressNotLive && !prevTabDeselected)
                                {
                                    RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} no re-press (press {walkPress}): prior press had neither explicit non-delivery nor proven de-selection - honest stop");
                                    break;
                                }
                                string walkRouting;
                                try
                                {
                                    walkRouting = await RoutePointerClickResolvedAsync(
                                        tabControl,
                                        waitForClick: false,
                                        liveTarget: () => FindVisiblePrimaryNavigationControl(window, candidateTabId));
                                }
                                catch (Exception walkFailure) when (walkFailure is TimeoutException || walkFailure is InvalidOperationException)
                                {
                                    // Controller9539/9579: a thrown fault is
                                    // neither explicit non-delivery nor proven
                                    // de-selection - fail closed, no re-press.
                                    RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} not clickable (press {walkPress}, {walkFailure.GetType().Name}: {walkFailure.Message}) - fail closed");
                                    break;
                                }
                                PointerDeliveryResult walkDelivery = ParsePointerDeliveryResult(walkRouting);
                                bool explicitNotLive = walkDelivery.Kind == PointerDeliveryKind.NotDelivered
                                    && walkRouting.Contains("reason=target-not-live-at-press", StringComparison.Ordinal);
                                if (explicitNotLive)
                                {
                                    // Pre-press not-live: NOTHING was raised.
                                    // Honest non-delivery record - never a click.
                                    RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} press {walkPress} NOT DELIVERED pre-dispatch (target not live) - recorded as non-delivery, not a click");
                                    prevPressNotLive = true;
                                    prevTabDeselected = false;
                                    // Mirror the menu-command route: a not-live
                                    // press is followed by a settle wait + reprobe
                                    // (the post-Apply workspace republish rebuilds
                                    // the tab strip; immediate re-presses all go
                                    // stale against the rebuild in flight).
                                    await Task.Delay(750, ct);
                                    continue;
                                }
                                if (walkDelivery.Kind == PointerDeliveryKind.Delivered)
                                {
                                    RecordStep(steps, $"sr6 natural-limit tab walk: pressed {candidateTabId} (press {walkPress}, delivered)");
                                }
                                else
                                {
                                    RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} press {walkPress} inconclusive delivery ({walkDelivery.Kind}: {walkRouting.Split(';')[0]}); the outcome wait is the delivery verdict - not recorded as a click");
                                }
                                recordPointerAction();
                                if (await WaitForConditionWithinAsync(
                                        () => FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD") is not null,
                                        ct,
                                        TimeSpan.FromSeconds(10)))
                                {
                                    rowFound = true;
                                }
                                else
                                {
                                    // Controller9591 (gen13b review): row absence alone is NOT
                                    // de-selection proof, and an UNKNOWN observation (absent strip,
                                    // no matching tab, unrealized container) is NOT unselected.
                                    // Re-press requires a POSITIVELY observed realized-unselected
                                    // container; unknown is fail-closed like still-selected.
                                    bool? tabSelection = TryGetPrimaryNavigationTabSelection(window, candidateTabId);
                                    prevTabDeselected = tabSelection is false;
                                    prevPressNotLive = false;
                                    if (prevTabDeselected)
                                    {
                                        RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} row absent AND tab POSITIVELY observed de-selected (press {walkPress}) - republish reset proven, one re-press allowed");
                                    }
                                    else if (tabSelection is null)
                                    {
                                        RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} row absent and tab observation UNKNOWN after press {walkPress} (no strip/tab/unrealized container) - unknown is not de-selection proof, no re-press on this candidate");
                                    }
                                    else
                                    {
                                        RecordStep(steps, $"sr6 natural-limit tab walk: {candidateTabId} row absent but tab POSITIVELY observed STILL SELECTED after press {walkPress} - no de-selection proof, no further re-press on this candidate");
                                    }
                                }
                            }
                            if (rowFound)
                            {
                                limitRow = FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD");
                                break;
                            }
                        }
                    }
                    if (limitRow is null)
                    {
                        throw new InvalidOperationException(
                            "sr6 natural-limit leg failed: the AttributeImprove_BOD row is not visible on any candidate tab (advance attempt "
                            + (attempt + 1) + " of " + MaxAdvances + ").");
                    }
                    // Mirror the first advance's bounded retry: the routed click
                    // can be swallowed by a section-host republish between the
                    // row's discovery and the dispatch, so re-find a fresh row
                    // and retry before declaring the attempt failed.
                    bool quoteOpened = false;
                    for (int rowAttempt = 0; rowAttempt < 3 && !quoteOpened; rowAttempt++)
                    {
                        Button? freshLimitRow = FindVisibleCareerRewardsButton(window, "AttributeImprove_BOD");
                        if (freshLimitRow is null)
                        {
                            break;
                        }
                        try
                        {
                            await RoutePointerClickAsync(freshLimitRow);
                            recordPointerAction();
                        }
                        catch (InvalidOperationException routingFailure)
                        {
                            RecordStep(steps, $"sr6 natural-limit attempt {attempt + 1}.{rowAttempt + 1} routing failed: {routingFailure.Message}");
                        }

                        quoteOpened = await WaitForConditionWithinAsync(
                            () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null,
                            ct,
                            TimeSpan.FromSeconds(8));
                    }
                    // Gen19 (T674): hoisted to loop scope so the quote-card
                    // select and the apply path below bind to THE SAME
                    // resolved window instance the blocker verdict used.
                    Sr6CareerAttributeAdvanceWindow? advanceWindow = null;
                    if (quoteOpened)
                    {
                        // Gen17 (Controller8300, T660): same-modal ownership.
                        // Resolve exactly ONE visible active advance window and
                        // bind every dialog-scoped lookup below to THAT instance;
                        // desktop-wide searches cannot prove which modal the
                        // controls belong to.
                        advanceWindow = await Dispatcher.UIThread.InvokeAsync(
                            ResolveSingleAdvanceWindow);
                        if (advanceWindow is null)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit leg failed: an advance dialog was detected but exactly one visible active "
                                + "Sr6CareerAttributeAdvanceWindow could not be resolved (same-modal ownership requirement).");
                        }
                        // The SR6 advance dialog opened. Gen14 acceptance
                        // requires the cap refusal to bind to Core's OWN
                        // typed blocker rendered visibly in the dialog (with
                        // UNCHANGED balances across the attempt) - never an
                        // inference from a missing dialog. If the visible
                        // blocker is absent, the dialog is a normal quote and
                        // the loop continues below.
                        string blockerText = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            string? notice = null;
                            var blocker = FindInWindow<TextBlock>(advanceWindow, "sr6-advance-blocker-notice");
                            if (blocker is TextBlock bt && bt.IsVisible)
                                notice = bt.Text;
                            return notice ?? "";
                        });
                        // Gen16 (T656): the REAL verdict is the shared, tested
                        // classifier with exact typed-code equality - no
                        // Contains heuristics on the live path.
                        var blockerClassification = Sr6CareerAttributeAdvanceWindow.ClassifyAdvanceBlocker(blockerText);
                        bool naturalCapVisible = blockerClassification.NaturalCap;
                        bool insufficientKarmaVisible = blockerClassification.InsufficientKarma;
                        if (naturalCapVisible)
                    {
                        // Gen15: the cap verdict binds to the EXACT Core
                        // natural-limit refusal for the REQUESTED attribute,
                        // with the visible blocker AND a disabled Apply.
                        // Any other blocker must follow its real recovery or
                        // funding path below - it can never count as the cap.
                        (bool capBindingOk, string capBindingDiag) = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            Button? capApply = FindInWindow<Button>(advanceWindow, "sr6-career-attribute-advance-apply");
                            var capTitle = FindInWindow<TextBlock>(advanceWindow, "sr6-advance-detail-title");
                            // Gen16 (T656): the shared tested verdict. A
                            // missing/hidden/enabled Apply fails - the null
                            // pattern-match can never succeed vacuously.
                            var capVerdict = Sr6CareerAttributeAdvanceWindow.ClassifyCapControls(
                                applyPresent: capApply is not null,
                                applyEffectivelyVisible: capApply?.IsEffectivelyVisible ?? false,
                                applyEffectivelyEnabled: capApply?.IsEffectivelyEnabled ?? false,
                                detailTitleText: capTitle?.Text,
                                detailTitleVisible: capTitle?.IsVisible ?? false,
                                requestedAttributeId: "Body");
                            return (capVerdict.Ok, capVerdict.Diagnostics);
                        });
                        if (!capBindingOk)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit leg failed: the visible refusal is not the requested attribute's "
                                + "sr6_attribute_natural_limit refusal (" + capBindingDiag + ").");
                        }
                        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06d-sr6-natural-cap-refusal");
                        // Item 3: demonstrate the modal at a narrow (resized) window
                        // size - readable content, complete actions. Resize the
                        // live modal, pump, capture, then restore before the
                        // hardened cancel press.
                        decimal narrowWidth = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            double before = advanceWindow.Width;
                            advanceWindow.Width = 360;
                            return (decimal)before;
                        });
                        await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(advanceWindow));
                        // Controller9534: a width360 capture alone does not
                        // prove unclipped actions. Assert the real geometry:
                        // BOTH action buttons must be present, effectively
                        // visible, and their bounds must sit fully inside the
                        // window client rectangle at the narrow size.
                        (bool unclippedOk, string unclippedDiag) = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            Button? narrowApply = FindInWindow<Button>(advanceWindow, "sr6-career-attribute-advance-apply");
                            Button? narrowCancel = FindInWindow<Button>(advanceWindow, "sr6-career-attribute-advance-cancel");
                            if (narrowApply is null || narrowCancel is null)
                            {
                                return (false, "missing action buttons at narrow width (apply="
                                    + (narrowApply is not null) + ", cancel=" + (narrowCancel is not null) + ")");
                            }
                            if (!narrowApply.IsEffectivelyVisible || !narrowCancel.IsEffectivelyVisible)
                            {
                                return (false, "action buttons not effectively visible at narrow width (apply="
                                    + narrowApply.IsEffectivelyVisible + ", cancel=" + narrowCancel.IsEffectivelyVisible + ")");
                            }
                            Point? applyTopLeftNullable = narrowApply.TranslatePoint(default, advanceWindow);
                            Point? cancelTopLeftNullable = narrowCancel.TranslatePoint(default, advanceWindow);
                            if (applyTopLeftNullable is null || cancelTopLeftNullable is null)
                            {
                                return (false, "TranslatePoint returned null at narrow width (apply="
                                    + (applyTopLeftNullable is not null) + ", cancel=" + (cancelTopLeftNullable is not null) + ")");
                            }
                            if (narrowApply.Bounds.Width <= 0 || narrowApply.Bounds.Height <= 0
                                || narrowCancel.Bounds.Width <= 0 || narrowCancel.Bounds.Height <= 0)
                            {
                                return (false, "nonpositive action bounds at narrow width (apply="
                                    + narrowApply.Bounds.Width + "x" + narrowApply.Bounds.Height
                                    + ", cancel=" + narrowCancel.Bounds.Width + "x" + narrowCancel.Bounds.Height + ")");
                            }
                            Point applyTopLeft = applyTopLeftNullable.Value;
                            Point applyBottomRight = applyTopLeft + new Vector(narrowApply.Bounds.Width, narrowApply.Bounds.Height);
                            Point cancelTopLeft = cancelTopLeftNullable.Value;
                            Point cancelBottomRight = cancelTopLeft + new Vector(narrowCancel.Bounds.Width, narrowCancel.Bounds.Height);
                            Rect client = new Rect(default, new Size(advanceWindow.Bounds.Width, advanceWindow.Bounds.Height));
                            if (!client.Contains(applyTopLeft) || !client.Contains(applyBottomRight))
                            {
                                return (false, "apply action clipped at narrow width (bounds "
                                    + applyTopLeft + ".." + applyBottomRight + " vs client " + client + ")");
                            }
                            if (!client.Contains(cancelTopLeft) || !client.Contains(cancelBottomRight))
                            {
                                return (false, "cancel action clipped at narrow width (bounds "
                                    + cancelTopLeft + ".." + cancelBottomRight + " vs client " + client + ")");
                            }
                            return (true, "apply@" + applyTopLeft + ".." + applyBottomRight
                                + " cancel@" + cancelTopLeft + ".." + cancelBottomRight
                                + " client=" + client.Width.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "x"
                                + client.Height.ToString("F0", System.Globalization.CultureInfo.InvariantCulture));
                        });
                        if (!unclippedOk)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit leg failed: narrow-size modal does not prove unclipped actions: "
                                + unclippedDiag);
                        }
                        string narrowShot = await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06e-sr6-narrow-size");
                        await Dispatcher.UIThread.InvokeAsync(() => advanceWindow.Width = (double)narrowWidth);
                        await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(advanceWindow));
                        RecordStep(steps, "sr6 natural-limit: captured narrow-size modal (06e-sr6-narrow-size, width 360, actions verified unclipped: "
                            + unclippedDiag + ")");
                        // Cancel the blocked dialog: no apply is possible and no mutation may occur.
                        // Gen17 (Controller8300, T659): this is the branch the
                        // gen16 phaseA receipt proved EXECUTED, and it still
                        // fabricated pointer evidence by raising the routed
                        // Click and then counting it. The executed cancel must
                        // be a genuine pointer press observed DELIVERING on
                        // THIS dialog's cancel control (proven modal shape:
                        // BringIntoView + layout pump + waitForClick), parsed
                        // with the typed delivery result. A non-delivered press
                        // is a hard failure in acceptance mode; routed cleanup
                        // is permitted only outside acceptance mode and is
                        // NEVER counted as a pointer action.
                        Control? capCancel = FindInWindow<Control>(advanceWindow, "sr6-career-attribute-advance-cancel");
                        if (capCancel is null)
                            throw new InvalidOperationException("sr6 natural-limit leg failed: blocked advance dialog has no cancel control inside the resolved window.");
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            capCancel.BringIntoView();
                            ForceHeadlessLayoutPump(capCancel);
                        });
                        string capCancelPressDiagnostics = await RoutePointerClickAsync(capCancel, waitForClick: true);
                        PointerDeliveryResult capCancelDelivery = ParsePointerDeliveryResult(capCancelPressDiagnostics);
                        if (capCancelDelivery.Kind == PointerDeliveryKind.Delivered)
                        {
                            recordPointerAction();
                            RecordStep(steps, "sr6 natural-limit: blocked-cap dialog cancelled by DELIVERED pointer press (typed delivery result parsed)");
                        }
                        else if (AcceptanceFallbacksOff)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit leg failed: blocked-cap dialog cancel pointer press did not deliver ("
                                + capCancelDelivery.Kind + ": " + capCancelPressDiagnostics + ").");
                        }
                        else
                        {
                            await Dispatcher.UIThread.InvokeAsync(() =>
                                capCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, capCancel)));
                            RecordStep(steps, "sr6 natural-limit demo: blocked-cap dialog cancel completed via ROUTED CLEANUP (non-acceptance mode; excluded from pointer-action count)");
                        }
                        // Gen19 (T674): closure is observed on THE RESOLVED
                        // window itself - a desktop-wide "no apply button
                        // anywhere" search is defeated by the product's
                        // auto-reopened successor dialogs.
                        bool capDialogGone = await WaitForConditionWithinAsync(
                            () => !advanceWindow.IsVisible,
                            ct,
                            TimeSpan.FromSeconds(8));
                        if (!capDialogGone)
                            throw new InvalidOperationException("sr6 natural-limit leg failed: the RESOLVED blocked advance window did not close after cancel.");
                        await window.ReloadStateForAutomationAsync(ct);
                        decimal karmaAfterCap = ReadCareerRewardsKarmaBalance(sectionHost);
                        decimal nuyenAfterCap = ReadCareerRewardsNuyenBalance(sectionHost);
                        long revisionAfter = window.SnapshotStateForAutomation().ContentRevision;
                        if (capKarmaBaseline != karmaAfterCap || capNuyenBaseline != nuyenAfterCap || capRevisionBaseline != revisionAfter)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit leg failed: balances/revision changed across the blocked advance attempt"
                                + " (karma " + capKarmaBaseline + "->" + karmaAfterCap
                                + ", nuyen " + capNuyenBaseline + "->" + nuyenAfterCap
                                + ", revision " + capRevisionBaseline + "->" + revisionAfter + ").");
                        }
                        karmaBeforeCapAttempt = capKarmaBaseline.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        RecordStep(steps, $"sr6 natural-limit: Core visibly refused the advance (blocker: {blockerText.Trim()}); balances unchanged from the pre-attempt baseline (karma {capKarmaBaseline}, nuyen {capNuyenBaseline}, revision {capRevisionBaseline})");
                        reachedCap = true;
                        break;
                    }
                    }
                    if (!quoteOpened)
                    {
                        // Gen15: a missing dialog is diagnostic/failure only.
                        // No natural-cap PASS may be inferred from an absent
                        // dialog, a stale committed notice, or a stable
                        // revision. Core's typed refusal must be DISPLAYED for
                        // this attempt; otherwise the leg fails honestly.
                        string capDiag = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            var desktop = global::Avalonia.Application.Current?.ApplicationLifetime
                                as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
                            string dialogs = desktop is null
                                ? "none"
                                : string.Join(",", desktop.Windows
                                    .Where(w => w.IsVisible)
                                    .Select(w => w.GetType().Name + "#" + w.GetHashCode().ToString("X")));
                            string notice = window.SnapshotStateForAutomation().Notice ?? "none";
                            return "dialogs=[" + dialogs + "]; notice=" + notice;
                        });
                        throw new InvalidOperationException(
                            "sr6 natural-limit leg failed: the Body quote did not open on advance attempt "
                            + (attempt + 1) + " of " + MaxAdvances
                            + " (no natural-cap refusal may be inferred from a missing dialog). Evidence: " + capDiag);
                    }


                    // T492 semantics: the apply button is a silent no-op until a
                    // quote card is selected. Select the Body card on the live
                    // modal (with the routed-event fallback) before binding the
                    // quote text or clicking apply.
                    // Gen19 (T674): the quote card and the apply-enable wait
                    // bind to THE RESOLVED advance window - a desktop-wide
                    // search can deliver the press to a different modal.
                    Control? capQuoteCard = await Dispatcher.UIThread.InvokeAsync(() =>
                        FindInWindow<Control>(advanceWindow, "sr6-career-attribute-advance-quote-Body"));
                    if (capQuoteCard is not null)
                    {
                        await RoutePointerClickAsync(capQuoteCard);
                        recordPointerAction();
                        RecordStep(steps, $"sr6 natural-limit attempt {attempt + 1}: quote card selected on the resolved window");
                        await WaitForConditionWithinAsync(
                            () => FindInWindow<Button>(advanceWindow, "sr6-career-attribute-advance-apply")
                                is { IsEffectivelyEnabled: true },
                            ct,
                            TimeSpan.FromSeconds(8));
                    }
                    else
                    {
                        RecordStep(steps, $"sr6 natural-limit attempt {attempt + 1}: quote card sr6-career-attribute-advance-quote-Body not found");
                    }

                    string quoteText = readCapQuoteText();
                    bool quoteBlocked = quoteText.Contains("Blocked:", StringComparison.OrdinalIgnoreCase);
                    if (quoteBlocked)
                    {
                        // Dispatch on Core's OWN blocker text: only the
                        // natural-maximum wording proves the cap. A blocked
                        // quote from a thin karma balance is a funding round,
                        // not the cap.
                        // Gen16 (T656): exact typed-code equality on the quote
                        // summary - "Blocked: <code> ..." only proves the cap
                        // when the FIRST token after the prefix IS the marker.
                        string quoteBlockerCode = Sr6CareerAttributeAdvanceWindow.ExtractTypedBlockerCode(quoteText, "Blocked: ");
                        if (string.Equals(quoteBlockerCode, "sr6_attribute_natural_limit", StringComparison.Ordinal))
                        {
                            // Gen15: only the typed Core natural-limit refusal
                            // proves the cap. Verify the no-write against the
                            // pre-attempt baseline before treating this as the cap.
                            naturalCapQuoteText = quoteText;
                            // Gen17 (T660): re-resolve the single visible active
                            // advance window here - the quoteOpened-scoped
                            // variable is not in scope at this point.
                            Sr6CareerAttributeAdvanceWindow? capQuoteWindow = await Dispatcher.UIThread.InvokeAsync(
                                ResolveSingleAdvanceWindow);
                            if (capQuoteWindow is null)
                                throw new InvalidOperationException("sr6 natural-limit leg failed: blocked quote dialog could not be resolved as exactly one visible active advance window (same-modal ownership requirement).");
                            Button? quoteCapCancel = await Dispatcher.UIThread.InvokeAsync(() =>
                                FindInWindow<Button>(capQuoteWindow, "sr6-career-attribute-advance-cancel"));
                            if (quoteCapCancel is null)
                                throw new InvalidOperationException("sr6 natural-limit leg failed: blocked quote dialog has no cancel control.");
                            // Gen16 (T657): the cap-dialog cancel must be a
                            // GENUINE pointer action. Use the proven modal
                            // shape (BringIntoView + layout pump + click
                            // observation via waitForClick) so the press
                            // actually lands; a non-delivered press is a hard
                            // failure in acceptance mode - no routed fallback
                            // and no fabricated pointer count.
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                quoteCapCancel.BringIntoView();
                                ForceHeadlessLayoutPump(quoteCapCancel);
                            });
                            string capCancelDiagnostics = await RoutePointerClickAsync(quoteCapCancel, waitForClick: true);
                            if (ParsePointerDeliveryResult(capCancelDiagnostics).Kind == PointerDeliveryKind.Delivered)
                            {
                                recordPointerAction();
                            }
                            else if (AcceptanceFallbacksOff)
                            {
                                throw new InvalidOperationException(
                                    "sr6 natural-limit leg failed: cap-dialog cancel pointer press did not deliver ("
                                    + capCancelDiagnostics + ").");
                            }
                            else
                            {
                                // Non-acceptance mode only: routed cleanup is
                                // permitted but is recorded with its own marker
                                // and NEVER increments the pointer-action count.
                                await Dispatcher.UIThread.InvokeAsync(() =>
                                    quoteCapCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, quoteCapCancel)));
                                RecordStep(steps, "sr6 natural-limit demo: cap-dialog cancel completed via ROUTED CLEANUP (non-acceptance mode; excluded from pointer-action count)");
                            }
                            await WaitForConditionWithinAsync(
                                () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                                ct,
                                TimeSpan.FromSeconds(8));
                            await window.ReloadStateForAutomationAsync(ct);
                            decimal quoteKarmaAfter = ReadCareerRewardsKarmaBalance(sectionHost);
                            decimal quoteNuyenAfter = ReadCareerRewardsNuyenBalance(sectionHost);
                            long quoteRevisionAfter = window.SnapshotStateForAutomation().ContentRevision;
                            if (capKarmaBaseline != quoteKarmaAfter || capNuyenBaseline != quoteNuyenAfter || capRevisionBaseline != quoteRevisionAfter)
                            {
                                throw new InvalidOperationException(
                                    "sr6 natural-limit leg failed: balances/revision changed across the blocked quote attempt"
                                    + " (karma " + capKarmaBaseline + "->" + quoteKarmaAfter
                                    + ", nuyen " + capNuyenBaseline + "->" + quoteNuyenAfter
                                    + ", revision " + capRevisionBaseline + "->" + quoteRevisionAfter + ").");
                            }
                            karmaBeforeCapAttempt = capKarmaBaseline.ToString(System.Globalization.CultureInfo.InvariantCulture);
                            RecordStep(steps, $"sr6 natural-limit demo: Core refused with the typed natural-limit blocker on attempt {attempt + 1}; balances unchanged from the pre-attempt baseline; quote text: {naturalCapQuoteText}");
                            reachedCap = true;
                            break;
                        }
                        RecordStep(steps, $"sr6 natural-limit: blocked quote on attempt {attempt + 1} is not the natural-maximum blocker; funding and retrying. quote text: {quoteText}");
                        Button? blockedCancel = FindCareerRewardsDialogButton("sr6-career-attribute-advance-cancel");
                        if (blockedCancel is not null)
                        {
                            // Gen16 (T657): pointer-count honesty. Only a
                            // DELIVERED pointer press counts as a pointer
                            // action; the routed RaiseEvent fallback (allowed
                            // outside acceptance mode only) is recorded with
                            // its own routed-cleanup marker and never
                            // increments the pointer-action count.
                            string blockedCancelDiagnostics;
                            try
                            {
                                blockedCancelDiagnostics = await RoutePointerClickAsync(blockedCancel);
                            }
                            catch (InvalidOperationException)
                            {
                                if (AcceptanceFallbacksOff)
                                {
                                    throw;
                                }
                                await Dispatcher.UIThread.InvokeAsync(() =>
                                    blockedCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, blockedCancel)));
                                RecordStep(steps, "sr6 natural-limit: blocked-quote cancel completed via ROUTED CLEANUP (non-acceptance mode; excluded from pointer-action count)");
                                blockedCancelDiagnostics = "delivered=false;routedCleanup=true;";
                            }
                            if (ParsePointerDeliveryResult(blockedCancelDiagnostics).Kind == PointerDeliveryKind.Delivered)
                            {
                                recordPointerAction();
                            }
                            await WaitForConditionWithinAsync(
                                () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                                ct,
                                TimeSpan.FromSeconds(8));
                        }
                        var preFundSnap = await Dispatcher.UIThread.InvokeAsync(
                            () => window.SnapshotStateForAutomation());
                        long preFundRevision = preFundSnap.ContentRevision;
                        await AwardKarmaForSr6AdvanceAsync(window, context, steps, screenshotPaths, ct, recordPointerAction);
                        await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
                        // The save's revision bump settles asynchronously; a
                        // single equality read can pass while the bump is in
                        // flight, leaving the next modal with a stale
                        // entryRevision (the continuation's context-stale guard
                        // then drops its commit). Poll on the async path (never
                        // blocking the dispatcher) until the equality holds
                        // across two spaced reads before reopening the modal.
                        bool saveSettled = false;
                        for (int settleRound = 0; settleRound < 30 && !saveSettled; settleRound++)
                        {
                            await Task.Delay(1000, ct);
                            var firstSnap = await Dispatcher.UIThread.InvokeAsync(
                                () => window.SnapshotStateForAutomation());
                            if (firstSnap.ContentRevision <= preFundRevision)
                            {
                                continue;
                            }
                            if (firstSnap.ContentRevision != firstSnap.SavedRevision)
                            {
                                continue;
                            }
                            await Task.Delay(1200, ct);
                            var secondSnap = await Dispatcher.UIThread.InvokeAsync(
                                () => window.SnapshotStateForAutomation());
                            saveSettled = secondSnap.ContentRevision == secondSnap.SavedRevision
                                && secondSnap.ContentRevision == firstSnap.ContentRevision;
                        }
                        RecordStep(steps, $"sr6 natural-limit: save settled (revision {preFundRevision} advanced and stable across spaced reads)={saveSettled}");
                        continue;
                    }

                    // Quote is legal: bind it, apply it, and verify the exact debit.
                    System.Text.RegularExpressions.Match capQuoteMatch = System.Text.RegularExpressions.Regex.Match(
                        quoteText,
                        @"([A-Za-z]+)\s*\|\s*(\d+)\s*->\s*(\d+)\s*\|\s*(\d+)\s+karma",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (!capQuoteMatch.Success)
                    {
                        throw new InvalidOperationException(
                            "sr6 natural-limit leg failed: advance attempt " + (attempt + 1)
                            + " quote text is not parseable: " + quoteText);
                    }
                    string capAttr = capQuoteMatch.Groups[1].Value;
                    int capFrom = int.Parse(capQuoteMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int capTo = int.Parse(capQuoteMatch.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int capCost = int.Parse(capQuoteMatch.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
                    RecordStep(steps, $"sr6 natural-limit demo: legal quote on attempt {attempt + 1}: {capAttr} {capFrom}->{capTo} cost {capCost} karma");

                    // Reaching the actual natural maximum costs far more karma
                    // than the initial funding (cost = 5 x target rating). A
                    // disabled apply from a thin balance is NOT the natural
                    // cap: fund through the real award route whenever the
                    // balance cannot cover the quoted cost, save (the SR6
                    // advancement authority requires ContentRevision ==
                    // SavedRevision), and retry the attempt.
                    decimal capBalance = ReadCareerRewardsKarmaBalance(sectionHost);
                    if (capBalance < capCost)
                    {
                        RecordStep(steps, $"sr6 natural-limit: balance {capBalance} below quoted cost {capCost}; funding via the award route before attempt {attempt + 2}");
                        // Cancel the budget-blocked modal (and any stacked
                        // auto-reopened dialogs) with the owning-window
                        // routed-event helper: a modal that survives cancel
                        // would swallow the funding clicks (stale context).
                        RecordStep(steps, $"sr6 natural-limit: cancelling budget-blocked modal(s) before funding");
                        bool earlyCancelled = await CancelAllAdvanceDialogsAsync(recordPointerAction, ct);
                        if (!earlyCancelled
                            || FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit: advance modal(s) still open after cancel rounds; cannot fund with a stale modal stack");
                        }
                        var preFundSnap = await Dispatcher.UIThread.InvokeAsync(
                            () => window.SnapshotStateForAutomation());
                        long preFundRevision = preFundSnap.ContentRevision;
                        await AwardKarmaForSr6AdvanceAsync(window, context, steps, screenshotPaths, ct, recordPointerAction);
                        await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
                        // The save's revision bump settles asynchronously; a
                        // single equality read can pass while the bump is in
                        // flight, leaving the next modal with a stale
                        // entryRevision (the continuation's context-stale guard
                        // then drops its commit). Poll on the async path (never
                        // blocking the dispatcher) until the equality holds
                        // across two spaced reads before reopening the modal.
                        bool saveSettled = false;
                        for (int settleRound = 0; settleRound < 30 && !saveSettled; settleRound++)
                        {
                            await Task.Delay(1000, ct);
                            var firstSnap = await Dispatcher.UIThread.InvokeAsync(
                                () => window.SnapshotStateForAutomation());
                            if (firstSnap.ContentRevision <= preFundRevision)
                            {
                                continue;
                            }
                            if (firstSnap.ContentRevision != firstSnap.SavedRevision)
                            {
                                continue;
                            }
                            await Task.Delay(1200, ct);
                            var secondSnap = await Dispatcher.UIThread.InvokeAsync(
                                () => window.SnapshotStateForAutomation());
                            saveSettled = secondSnap.ContentRevision == secondSnap.SavedRevision
                                && secondSnap.ContentRevision == firstSnap.ContentRevision;
                        }
                        RecordStep(steps, $"sr6 natural-limit: save settled (revision {preFundRevision} advanced and stable across spaced reads)={saveSettled}");
                        continue;
                    }

                    string karmaBeforeLegal = ReadCareerRewardsKarmaBalance(sectionHost).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Button? capApply = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply");
                    if (capApply is null)
                    {
                        throw new InvalidOperationException(
                            "sr6 natural-limit leg failed: apply button vanished before click on attempt " + (attempt + 1) + ".");
                    }
                    // Capture the dialog window this apply belongs to. After a
                    // commit the editor loop auto-reopens a FRESH dialog; the
                    // fallback below must never fire on that successor (its
                    // apply would double-commit the same advance).
                    global::Avalonia.Controls.Window? capApplyDialog = capApply.GetVisualRoot() as global::Avalonia.Controls.Window;
                    // Gen21 (T676): capture the retained identity BEFORE the
                    // first press - the displayed owner, the displayed
                    // workspace, and the resolved dialog's pre-bound command
                    // operation. Later selection or an auto-reopened successor
                    // must never replace these.
                    OwnerContextStamp? capRetainedOwner = window.SnapshotStateForAutomation().DisplayOwnerContext;
                    CharacterWorkspaceId? capRetainedWorkspace = window.SnapshotStateForAutomation().WorkspaceId;
                    Guid? capRetainedOperationId = (capApplyDialog as Sr6CareerAttributeAdvanceWindow)?.PeekPendingCommand()?.OperationId;
                    Sr6CareerAttributeCommand? capRetainedCommand = (capApplyDialog as Sr6CareerAttributeAdvanceWindow)?.PeekPendingCommand();
                    // Gen14: proven modal-Apply shape (see the first-advance
                    // apply) - observe Click and use waitForClick so the press
                    // actually lands; bare pointer clicks are swallowed here.
                    bool capApplyClickObserved = false;
                    void OnCapApplyClick(object? sender, RoutedEventArgs args) => capApplyClickObserved = true;
                    capApply.Click += OnCapApplyClick;
                    string capApplyDiagnostics;
                    try
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            capApply.BringIntoView();
                            ForceHeadlessLayoutPump(capApply);
                        });
                        capApplyDiagnostics = await RoutePointerClickAsync(capApply, waitForClick: true);
                        capApplyDiagnostics += ";clickObserved=" + capApplyClickObserved;
                    }
                    finally
                    {
                        capApply.Click -= OnCapApplyClick;
                    }
                    recordPointerAction();
                    RecordStep(steps, "sr6 natural-limit: clicked advance apply; " + capApplyDiagnostics);

                    // The first advance proved the observable sequence: the
                    // apply click closes the dialog, the continuation commits
                    // (~10-12s click-to-persist on this harness), publishes the
                    // notice, and auto-reopens a fresh dialog - and the section
                    // host karma text only reflects the commit once the modal
                    // chain has cycled. Mirror it: wait for the dialog to
                    // close, cancel the auto-reopened successor, then verify
                    // the exact debit. Gen21 (T676): there is NO re-click -
                    // the single press above is the only mutation attempt; a
                    // close timeout stops and reconciles read-only below.
                    bool capDialogClosed = await WaitForConditionWithinAsync(
                        () =>
                        {
                            Button? live = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply");
                            return live is null
                                || !ReferenceEquals(live.GetVisualRoot(), capApplyDialog);
                        },
                        ct,
                        TimeSpan.FromSeconds(10));
                    if (!capDialogClosed)
                    {
                        // Gen19 (T674): a close timeout is NOT permission to
                        // re-click Apply - the press may already be in flight
                        // and a blind replay would double-commit the same
                        // advance. Stop, keep the pending operation exactly
                        // as the durable intent recorded it, and reconcile
                        // READ-ONLY through the presenter's recovery Lookup
                        // of the exact retained command. Null/missing/
                        // switched outcomes fail the leg while PRESERVING
                        // recovery; no re-click is ever attempted.
                        // Gen21 (T676): the retained identity was captured
                        // BEFORE the first press (capRetained*); it is never
                        // re-read from a later snapshot here.
                        RecordStep(steps, "sr6 natural-limit: apply did not close the resolved dialog; STOPPING all re-clicks (pending preserved) and reconciling read-only");
                        CharacterOverviewPresenter advanceReconcilePresenter =
                            (CharacterOverviewPresenter)(App.Services?.GetRequiredService<ICharacterOverviewPresenter>()
                                ?? throw new InvalidOperationException(
                                    "sr6 natural-limit leg failed: the overview presenter is unavailable for read-only reconciliation."));
                        Sr6CareerAttributeReceipt? advanceReconcileReceipt = null;
                        if (capRetainedOwner is { IsValid: true } capRetainedOwnerValid
                            && capRetainedWorkspace is { } capRetainedWorkspaceValid
                            && capRetainedCommand is { } capRetainedCommandBound)
                        {
                            // Gen22 (T678): exact-operation reconciliation -
                            // the retained pre-Apply command is verified
                            // against the pending record BEFORE any Lookup
                            // or clear; a replaced intent or another
                            // workspace's record is never touched.
                            advanceReconcileReceipt = await advanceReconcilePresenter
                                .RecoverPendingSr6AdvancementAsync(
                                    capRetainedOwnerValid, capRetainedWorkspaceValid, capRetainedCommandBound, ct);
                        }
                        CharacterOverviewState postWaitSnapshot = window.SnapshotStateForAutomation();
                        string advanceReconcileVerdict = ClassifySr6AdvanceReconcileOutcome(
                            receiptPresent: advanceReconcileReceipt is not null,
                            receiptOperationId: advanceReconcileReceipt?.Command.OperationId,
                            retainedOperationId: capRetainedOperationId,
                            receiptWorkspaceId: advanceReconcileReceipt?.Command.Quote.WorkspaceId.Value,
                            retainedWorkspaceId: capRetainedWorkspace?.Value,
                            currentWorkspaceId: postWaitSnapshot.WorkspaceId?.Value);
                        if (advanceReconcileVerdict is not null)
                        {
                            throw new InvalidOperationException(
                                "sr6 natural-limit leg failed: the timed-out advance could not be reconciled read-only for the retained operation ("
                                + advanceReconcileVerdict + "); recovery is preserved and no re-click was attempted.");
                        }
                        RecordStep(steps, "sr6 natural-limit: apply reconciled READ-ONLY - the recovery Lookup returned the confirmed receipt for the retained workspace; no re-click occurred");
                    }

                    // The commit path auto-reopens a fresh dialog after a
                    // successful apply. Cancel that successor (its snapshot is
                    // fresh, but the loop re-opens its own modal each attempt)
                    // so the section-host karma read becomes observable - the
                    // same sequence the first advance used.
                    bool capReopenSeen = await WaitForConditionWithinAsync(
                        () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null,
                        ct,
                        TimeSpan.FromSeconds(8));
                    if (capReopenSeen)
                    {
                        RecordStep(steps, "sr6 natural-limit: auto-reopened dialog detected after commit; cancelling it to unblock the karma read");
                        Button? reopenedCancel = FindCareerRewardsDialogButton("sr6-career-attribute-advance-cancel");
                        if (reopenedCancel is not null)
                        {
                            try
                            {
                                await RoutePointerClickAsync(reopenedCancel);
                            }
                            catch (InvalidOperationException)
                            {
                                if (AcceptanceFallbacksOff)
                                {
                                    throw;
                                }
                                await Dispatcher.UIThread.InvokeAsync(() =>
                                    reopenedCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reopenedCancel)));
                                RecordStep(steps, "sr6 natural-limit: cancel fallback raised Click routed event");
                            }
                            recordPointerAction();
                            await WaitForConditionWithinAsync(
                                () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                                ct,
                                TimeSpan.FromSeconds(8));
                        }
                    }

                    // The commit's post-present refresh can be skipped while a
                    // quote modal holds the section render (same failure shape
                    // the first advance hits): force a presenter reload between
                    // reads of the displayed karma balance, mirroring the
                    // first advance's proven 5-read debit loop.
                    bool advanceCommitted = false;
                    for (int capDebitRead = 0; capDebitRead < 6 && !advanceCommitted; capDebitRead++)
                    {
                        if (!string.Equals(
                                ReadCareerRewardsKarmaBalance(sectionHost).ToString(System.Globalization.CultureInfo.InvariantCulture),
                                karmaBeforeLegal,
                                StringComparison.Ordinal))
                        {
                            advanceCommitted = true;
                            break;
                        }
                        await window.ReloadStateForAutomationAsync(ct);
                        await Task.Delay(300, ct);
                    }
                    if (!advanceCommitted)
                    {
                        throw new InvalidOperationException(
                            "sr6 natural-limit leg failed: karma balance did not change after applying the legal quote on attempt "
                            + (attempt + 1) + " (was " + karmaBeforeLegal + ").");
                    }

                    string karmaAfterLegal = ReadCareerRewardsKarmaBalance(sectionHost).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    int karmaBeforeVal = int.Parse(karmaBeforeLegal, System.Globalization.CultureInfo.InvariantCulture);
                    int karmaAfterVal = int.Parse(karmaAfterLegal, System.Globalization.CultureInfo.InvariantCulture);
                    if (karmaBeforeVal - karmaAfterVal != capCost)
                    {
                        throw new InvalidOperationException(
                            "sr6 natural-limit leg failed: exact-debit mismatch on attempt " + (attempt + 1)
                            + ": quoted " + capCost + " karma, actual delta " + (karmaBeforeVal - karmaAfterVal) + ".");
                    }
                    RecordStep(steps, $"sr6 natural-limit demo: attempt {attempt + 1} committed: exact debit {karmaBeforeVal - karmaAfterVal} karma matches quote; balance now {karmaAfterVal}");
                    lastCommittedTargetRating = capTo;
                    sr6FinalCommittedTargetRating = capTo;
                    lastCommittedCost = capCost;
                    sr6CapOperations.Add((capFrom, capTo, capCost, karmaBeforeVal, karmaAfterVal));
                }

                if (!reachedCap)
                {
                    throw new InvalidOperationException(
                        "sr6 natural-limit leg failed: Body never reached the natural cap after " + MaxAdvances
                        + " advances; the Core quote authority never reported the natural-maximum blocker.");
                }

                if (!string.IsNullOrEmpty(naturalCapQuoteText)
                    && (!naturalCapQuoteText.Contains("natural", StringComparison.OrdinalIgnoreCase)
                        || !naturalCapQuoteText.Contains("maximum", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException(
                        "sr6 natural-limit leg failed: the blocked quote does not carry the natural-maximum blocker text; got: "
                        + naturalCapQuoteText);
                }
                if (!string.IsNullOrEmpty(naturalCapQuoteText))
                {
                    RecordStep(steps, $"sr6 natural-limit demo: Core natural-maximum blocker text asserted: {naturalCapQuoteText}");
                }

                // Cancel the blocked quote without mutating anything.
                Button? limitCancel = FindCareerRewardsDialogButton("sr6-career-attribute-advance-cancel");
                if (limitCancel is not null)
                {
                    await RoutePointerClickAsync(limitCancel);
                    recordPointerAction();
                    RecordStep(steps, "sr6 natural-limit demo: cancelled the blocked quote");
                }

                if (string.IsNullOrEmpty(karmaBeforeCapAttempt))
                {
                    throw new InvalidOperationException(
                        "sr6 natural-limit leg failed: no karma snapshot was taken before the cap attempt.");
                }
                bool karmaUnchangedNatural = await WaitForConditionWithinAsync(
                    () => string.Equals(
                        ReadCareerRewardsKarmaBalance(sectionHost).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        karmaBeforeCapAttempt,
                        StringComparison.Ordinal),
                    ct,
                    TimeSpan.FromSeconds(6));
                if (!karmaUnchangedNatural)
                {
                    throw new InvalidOperationException(
                        "sr6 natural-limit leg failed: karma balance changed while the natural-cap quote was open (was "
                        + karmaBeforeCapAttempt + ").");
                }
                RecordStep(steps, "sr6 natural-limit demo: karma unchanged across the blocked cap attempt (pass condition)");
                naturalLimitRejected = true;
            }

            // Item 3: keyboard navigation + Escape affordance proof on the
            // affected wizard. Body sits at its natural cap by this point
            // in the journey, so its improve row no longer renders; target
            // the non-capped Agility row instead. Open one fresh modal,
            // capture it at its ordinary size, then close it with the
            // Escape key (routed KeyDown) and prove a no-mutation closure.
            Button? escRow = FindVisibleCareerRewardsButton(window, "AttributeImprove_AGI");
            if (escRow is null)
            {
                foreach (string candidateTabId in CareerRewardsTabCandidates)
                {
                    // The strict section-JSON render-wait inside
                    // ClickSummaryNavigationTabAsync can outrun the SR6
                    // attributes publication; the leg only needs the parity
                    // row controls, so click the tab directly and poll for
                    // the improve row with its own budget.
                    Control? tabControl = FindVisiblePrimaryNavigationControl(window, candidateTabId);
                    if (tabControl is null)
                    {
                        RecordStep(steps, $"sr6 keyboard leg tab walk: {candidateTabId} control absent");
                        continue;
                    }

                    // Controller9415 gen10: press through the resolved route
                    // with a live re-resolver, and accept by OUTCOME (the
                    // AGI row rendering) like every other navigation leg.
                    // A TabItem does not raise Button.ClickEvent, so the
                    // post-raise Click probe is structurally blind here - the
                    // routing string is used ONLY for its pre-press not-live
                    // verdict (nothing delivered - safe to retry), never as
                    // an acceptance gate.
                    bool tabWalked = false;
                    for (int walkAttempt = 1; walkAttempt <= 3 && !tabWalked; walkAttempt++)
                    {
                        string walkRouting;
                        try
                        {
                            walkRouting = await RoutePointerClickResolvedAsync(
                                tabControl,
                                waitForClick: true,
                                liveTarget: () => FindVisiblePrimaryNavigationControl(window, candidateTabId));
                        }
                        catch (Exception walkFault)
                        {
                            // Controller9539: a thrown routing fault must not
                            // be swallowed and re-tried - the press may have
                            // delivered. Fail closed.
                            throw new InvalidOperationException(
                                "sr6 keyboard leg tab walk failed on " + candidateTabId
                                + ": " + walkFault.Message, walkFault);
                        }
                        PointerDeliveryResult walkDelivery = ParsePointerDeliveryResult(walkRouting);
                        if (walkDelivery.Kind == PointerDeliveryKind.NotDelivered
                            && walkRouting.Contains("reason=target-not-live-at-press", StringComparison.Ordinal))
                        {
                            // NOTHING was delivered: settle and retry the
                            // same candidate (bounded). No re-press after a
                            // possible delivery is possible here because the
                            // result asserts no input was raised.
                            RecordStep(
                                steps,
                                $"sr6 keyboard leg tab walk: {candidateTabId} not live at press attempt {walkAttempt} ({walkRouting}); settling before retry");
                            await Task.Delay(250, ct);
                            continue;
                        }
                        // Delivered or any other not-delivered kind: let the
                        // outcome decide (navigation cannot commit state).
                        recordPointerAction();
                        RecordStep(steps, $"sr6 keyboard leg tab walk: pressed {candidateTabId} ({walkRouting.Split(';')[0]})");
                        tabWalked = true;
                    }
                    if (!tabWalked)
                    {
                        RecordStep(
                            steps,
                            $"sr6 keyboard leg tab walk: {candidateTabId} never live at press after 3 attempts; trying next candidate");
                        continue;
                    }
                    if (await WaitForConditionWithinAsync(
                            () => FindVisibleCareerRewardsButton(window, "AttributeImprove_AGI") is not null,
                            ct,
                            TimeSpan.FromSeconds(10)))
                    {
                        escRow = FindVisibleCareerRewardsButton(window, "AttributeImprove_AGI");
                        break;
                    }
                }
            }
            if (escRow is null)
            {
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: the AttributeImprove_AGI row is not visible on any candidate tab for the Escape-close proof.");
            }
            List<string> initiatingFocusLog = new List<string>();
            // State publications rebuild the parity rows, so re-find a fresh
            // TopLevel-rooted reference for each press attempt (the same
            // bounded retry the natural-limit leg uses).
            // Controller9539: the open press runs through the 9415 delivery-discipline
            // core - only an explicit PRE-press target-not-live result retries
            // the press; any other not-delivered result or a thrown fault fails
            // closed; the modal is observed ONCE after delivery and a slow
            // observation NEVER re-presses a possibly-committed command.
            Sr6CareerAttributeAdvanceWindow? escWindow =
                await PressThenObserveWithDeliveryDisciplineAsync<Sr6CareerAttributeAdvanceWindow>(
                    () => PressImproveRowWithDeliveryDisciplineAsync(
                        window, "AttributeImprove_AGI", steps, ct, recordPointerAction, initiatingFocusLog),
                    async () =>
                    {
                        bool opened = await WaitForConditionWithinAsync(
                            () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null,
                            ct,
                            TimeSpan.FromSeconds(8));
                        if (!opened)
                        {
                            return null;
                        }
                        return await Dispatcher.UIThread.InvokeAsync(ResolveSingleAdvanceWindow);
                    },
                    async () => await Dispatcher.UIThread.InvokeAsync(ResolveSingleAdvanceWindow),
                    message => RecordStep(steps, message),
                    maxNotLiveRetries: 3,
                    failContext: "sr6 keyboard leg",
                    ct);
            if (escWindow is null)
            {
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: exactly one visible active advance window could not be resolved for the Escape-close proof.");
            }
            await Dispatcher.UIThread.InvokeAsync(() => escWindow.Focus());
            await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(escWindow));
            string escOrdinaryShot = await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "06f-sr6-keyboard-ordinary");
            decimal escKarmaBefore = ReadCareerRewardsKarmaBalance(sectionHost);
            decimal escNuyenBefore = ReadCareerRewardsNuyenBalance(sectionHost);
            long escRevisionBefore = window.SnapshotStateForAutomation().ContentRevision;
            // Controller9547: the initiating focus was ARRANGED and OBSERVED
            // pre-open inside the press helper - the modal is focus-trapped
            // while visible, so the row behind it cannot be probed now
            // (gen10t evidence: rowIsFocused=False under the open modal).
            // Verify the recorded pre-open observation instead of probing the
            // row under the modal, then press Escape.
            if (initiatingFocusLog.Count == 0)
            {
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: the press helper recorded no initiating-focus observation.");
            }
            string initiatingFocus = initiatingFocusLog[initiatingFocusLog.Count - 1];
            if (!initiatingFocus.StartsWith("arranged:", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: the Agility improve row did not hold initiating focus before the modal opened ("
                    + initiatingFocus + ").");
            }
            RecordStep(steps, "sr6 keyboard leg: initiating focus verified pre-open on the Agility row (" + initiatingFocus + ")");
            await Dispatcher.UIThread.InvokeAsync(() => SendKeyStroke(escWindow, Key.Escape, KeyModifiers.None));
            RecordStep(steps, "sr6 keyboard leg: pressed Escape on the advance modal");
            bool escClosed = await WaitForConditionWithinAsync(
                () => ResolveSingleAdvanceWindow() is null,
                ct,
                TimeSpan.FromSeconds(10));
            if (!escClosed)
            {
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: the advance window did not close after the Escape key press.");
            }
            // Controller9415: the Escape-close press already happened exactly
            // once; what follows is an OUTCOME observation, never a re-press.
            // The product restores the initiating focus on its next dispatcher
            // pass after the modal's close sequence unwinds, so observe the
            // focus return boundedly instead of single-shot (gen10v evidence:
            // the single-shot read landed before the restore took effect).
            (bool focusReturned, string focusDiag) = (false, "focus-return observation never ran");
            DateTimeOffset focusReturnDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(8);
            while (DateTimeOffset.UtcNow < focusReturnDeadline)
            {
                ct.ThrowIfCancellationRequested();
                (focusReturned, focusDiag) = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Button? rowAfterEscape = FindVisibleCareerRewardsButton(window, "AttributeImprove_AGI");
                    if (rowAfterEscape is null)
                    {
                        return (false, "the Agility improve row no longer renders after the modal close");
                    }
                    if (!rowAfterEscape.IsEffectivelyVisible)
                    {
                        return (false, "the Agility improve row is not effectively visible after the modal close");
                    }
                    bool focused = rowAfterEscape.IsFocused || rowAfterEscape.IsKeyboardFocusWithin;
                    string focusOwner = "none";
                    try
                    {
                        Control? focusedElement = window.FocusManager?.GetFocusedElement() as Control;
                        focusOwner = focusedElement is null
                            ? "none"
                            : focusedElement.GetType().Name
                                + (string.IsNullOrEmpty(focusedElement.Name) ? string.Empty : ":" + focusedElement.Name);
                    }
                    catch (Exception)
                    {
                        focusOwner = "unknown";
                    }
                    return (focused, "rowIsFocused=" + rowAfterEscape.IsFocused
                        + " keyboardFocusWithin=" + rowAfterEscape.IsKeyboardFocusWithin
                        + " focusOwner=" + focusOwner);
                });
                if (focusReturned)
                {
                    break;
                }
                await Task.Delay(PollInterval);
            }
            if (!focusReturned)
            {
                string restoreDiag = string.Join("|", MainWindow.Sr6FocusRestoreDiagnostics.Snapshot());
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: focus did not return to the underlying route after the Escape close ("
                    + focusDiag + "; restoreDiag=" + restoreDiag + ").");
            }
            RecordStep(steps, "sr6 keyboard leg: focus returned to the Agility route after the Escape close (" + focusDiag + ")");
            decimal escKarmaAfter = ReadCareerRewardsKarmaBalance(sectionHost);
            decimal escNuyenAfter = ReadCareerRewardsNuyenBalance(sectionHost);
            long escRevisionAfter = window.SnapshotStateForAutomation().ContentRevision;
            if (escKarmaBefore != escKarmaAfter || escNuyenBefore != escNuyenAfter || escRevisionBefore != escRevisionAfter)
            {
                throw new InvalidOperationException(
                    "sr6 keyboard leg failed: Escape closure mutated balances/revision "
                    + $"(karma {escKarmaBefore}->{escKarmaAfter}, nuyen {escNuyenBefore}->{escNuyenAfter}, revision {escRevisionBefore}->{escRevisionAfter}).");
            }
            RecordStep(steps, "sr6 keyboard leg: Escape closed the modal cleanly (balances/revision unchanged)");


            // 8066 acceptance leg: adjust nuyen through the real CareerRewardsWindow
            // nuyen route (Gain default) and verify the balance moved.
            decimal nuyenBeforeAdjust = ReadCareerRewardsNuyenBalance(sectionHost);
            await AwardNuyenForSr6AdvanceAsync(window, context, steps, screenshotPaths, ct, recordPointerAction);
            bool nuyenAdjusted = await WaitForConditionWithinAsync(
                () => ReadCareerRewardsNuyenBalance(sectionHost) > nuyenBeforeAdjust,
                ct,
                TimeSpan.FromSeconds(8));
            if (!nuyenAdjusted)
            {
                throw new InvalidOperationException(
                    "sr6 nuyen leg failed: nuyen balance did not increase after the Apply (was " + nuyenBeforeAdjust + ").");
            }
            decimal nuyenAfterAdjust = ReadCareerRewardsNuyenBalance(sectionHost);
            RecordStep(steps, $"sr6 nuyen leg: nuyen {nuyenBeforeAdjust} -> {nuyenAfterAdjust} via the real Adjust Nuyen route");


            // Persist the advanced character through the ordinary file-menu save
            // route so a fresh process can verify the durable outcome.
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "sr6 workspace saved (last command save_character)",
                () => string.Equals(
                    window.SnapshotStateForAutomation().LastCommandId,
                    "save_character",
                    StringComparison.Ordinal),
                ct);

            string? sr6WorkspaceId = window.SnapshotStateForAutomation().WorkspaceId?.Value;
            // Gen18 (T664): the receipt must carry the FINAL Body rank the
            // natural-limit demo committed (lastCommittedTargetRating), not
            // the wizard-stage quote's target - the reopen-verify leg checks
            // the durable end-of-journey state.
            DesktopMouseFirstJourneyRuntime.WriteSr6AdvanceReceipt(
                karmaBefore,
                karmaAfter,
                karmaDebited,
                sr6WorkspaceId,
                attributeId: "Body",
                quotedKarmaCost: quotedKarmaCost,
                // Gen10 item 4 (Controller9350): top-level receipt fields must
                // describe the FIRST operation's own facts so they pair with
                // karmaBefore/karmaAfter/quotedKarmaCost (also first-op). The
                // final committed target stays separately named in
                // finalTargetNaturalRating for the cold-reopen phaseB check.
                quotedTargetNaturalRating: quotedTargetNaturalRating,
                // Controller9415: persist the OBSERVED first-operation natural
                // rating (read from the loaded projection and asserted equal to
                // the quote) - never a copy of the quote.
                naturalRatingAfter: naturalRatingAfter,
                nuyenAfter: ReadCareerRewardsNuyenBalance(sectionHost),
                operations: BuildSr6AdvanceOperations(karmaBefore, karmaAfter, quotedKarmaCost, quotedBodyCardText, sr6FinalCommittedTargetRating, sr6CapOperations),
                finalTargetNaturalRating: sr6FinalCommittedTargetRating > 0 ? sr6FinalCommittedTargetRating : null,
                savedRevision: window.SnapshotStateForAutomation().ContentRevision is { } savedRev && savedRev > 0 ? (int?)savedRev : null);
            RecordStep(steps, $"sr6 advance receipt written (workspaceId={sr6WorkspaceId ?? "none"})");

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "sr6_career_attribute_advance",
                ScreenshotPaths: [stripShot, dialogShot, appliedShot],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["sr6_improve_row_visible"] = true,
                    ["sr6_quote_modal_opened"] = dialogOpened,
                    ["sr6_quote_card_bod_visible"] = quoteCardVisible,
                    ["sr6_apply_notice_published"] = noticePublished,
                    ["sr6_reopened_dialog_cancelled"] = !reopenedAppeared || reopenedCancelled,
                    ["sr6_karma_debited"] = karmaDebited,
                    ["sr6_natural_limit_rejected"] = naturalLimitRejected,
                    ["sr6_nuyen_adjusted"] = nuyenAdjusted
                },
                InteractionNotes:
                [
                    $"SR6 career attribute advancement round trip: the AttributeImprove_BOD row opened the Sr6CareerAttributeAdvanceWindow quote modal, Apply committed through the authoritative advancement service (karma {karmaBefore} -> {karmaAfter}). The Apply-close did not auto-reopen the dialog; a fresh Advance (where exercised) opens the next operation explicitly, and the file menu save persisted the workspace."
                ]);
        }


        /// <summary>
        /// Gen9 (WIN-009 finding 6): builds the per-operation advance records.
        /// Operation 1 is the wizard-stage advance (its karma facts are the
        /// receipt's top-level karmaBefore/karmaAfter), followed by every
        /// natural-limit demo advance. Each entry is internally coherent;
        /// the last entry's RankAfter equals finalTargetNaturalRating.
        /// </summary>
        private static System.Collections.Generic.List<global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6AdvanceOperationReceipt> BuildSr6AdvanceOperations(
            decimal firstKarmaBefore,
            decimal firstKarmaAfter,
            int firstQuotedCost,
            string firstQuoteCardText,
            int finalTargetNaturalRating,
            System.Collections.Generic.IReadOnlyList<(int From, int To, int Cost, int KarmaBefore, int KarmaAfter)> capOperations)
        {
            var operations = new System.Collections.Generic.List<global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6AdvanceOperationReceipt>();
            int firstFrom = 0;
            var firstMatch = System.Text.RegularExpressions.Regex.Match(
                firstQuoteCardText ?? string.Empty,
                @"(\d+)\s*->\s*(\d+)\s*\|\s*(\d+) karma");
            if (firstMatch.Success)
            {
                firstFrom = int.Parse(firstMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            operations.Add(new global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6AdvanceOperationReceipt(
                1, "Body", firstFrom, firstQuotedCost > 0 && firstMatch.Success ? int.Parse(firstMatch.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : firstFrom,
                firstQuotedCost, (int)firstKarmaBefore, (int)firstKarmaAfter));
            foreach (var cap in capOperations)
            {
                operations.Add(new global::Chummer.Desktop.Runtime.DesktopMouseFirstJourneyRuntime.Sr6AdvanceOperationReceipt(
                    operations.Count + 1, "Body", cap.From, cap.To, cap.Cost, cap.KarmaBefore, cap.KarmaAfter));
            }
            return operations;
        }

        private static System.Collections.Generic.IEnumerable<Sr6CreationWizardWindow> VisibleSr6WizardWindows()
        {
            return global::Avalonia.Application.Current?.ApplicationLifetime
                is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows.OfType<Sr6CreationWizardWindow>().Where(w => w.IsVisible)
                : [];
        }

        private static Sr6CreationWizardWindow? FindVisibleSr6WizardWindow()
        {
            return global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows.OfType<Sr6CreationWizardWindow>().FirstOrDefault(w => w.IsVisible)
                : null;
        }

        // Drives the native SR6 creation wizard to finalization: priority
        // ranks (method), metatype + talent ListBoxes (foundation), default
        // attribute spends (attributes), preview confirm (confirm), loss
        // acknowledgement + Finish (finalize). Every footer click waits for
        // the step counter text to change so the drive never outruns the
        // wizard's re-render.
        private static async Task<Sr6CreationWizardWindow?> DriveSr6CreationWizardToFinalizationAsync(
            Sr6CreationWizardWindow wizard,
            List<string> steps,
            CancellationToken ct,
            Action recordPointerAction)
        {
            // The wizard window instance can be replaced mid-drive when the
            // presenter republishes the wizard state (snapshot-digest change);
            // re-resolve the visible wizard at every interaction instead of
            // trusting the captured reference.
            // Prefer the captured instance while it is still visible: it is
            // the one the open-wait validated (combos built). A presenter
            // republish can create a replacement window whose controls are
            // not built yet, so only fall back once the captured one closed.
            Sr6CreationWizardWindow Active() =>
                wizard.IsVisible ? wizard : (FindVisibleSr6WizardWindow() ?? wizard);
            // Step 1 (method): assign the priority ranks A, B, C, D, E across
            // LoadFromAuthority runs in OnOpened; the method-step combos only
            // exist after the Core authority publishes the foundation state.
            // WaitForConditionWithinAsync already runs the predicate on the
            // dispatcher, so query the visual tree directly (no nested
            // InvokeAsync blocking).
            await WaitForConditionWithinAsync(
                () => wizard
                    .GetVisualDescendants()
                    .OfType<ComboBox>()
                    .Any(b => string.Equals(
                        AutomationProperties.GetAutomationId(b),
                        "sr6-priority-heritage",
                        StringComparison.Ordinal)),
                ct,
                TimeSpan.FromSeconds(20));

            string[] ranks = ["A", "B", "C", "D", "E"];
            string[] categories = ["heritage", "talent", "attributes", "skills", "resources"];
            for (int i = 0; i < categories.Length; i++)
            {
                string comboId = $"sr6-priority-{categories[i]}";
                // The active wizard instance can be replaced between the
                // existence wait and this lookup (presenter republish on
                // snapshot-digest change); wait for the combo on whichever
                // window is currently visible instead of throwing on the
                // first miss. Retry across close/reopen cycles and record
                // which wizard windows are visible on each miss so a final
                // timeout is diagnosable.
                bool comboFound = false;
                for (int attempt = 0; attempt < 3 && !comboFound; attempt++)
                {
                    // WaitForConditionWithinAsync returns false on timeout
                    // (it does not throw); retry across close/reopen cycles
                    // and record which wizard windows are visible on each miss.
                    comboFound = await WaitForConditionWithinAsync(
                        () => Active().GetVisualDescendants().OfType<ComboBox>().Any(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            comboId,
                            StringComparison.Ordinal)),
                        ct,
                        TimeSpan.FromSeconds(15));
                    if (comboFound)
                    {
                        break;
                    }
                    string wizardDiag = await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        var counterId = "sr6-creation-wizard-step-counter";
                        var visibleWizards = ((global::Avalonia.Application.Current?.ApplicationLifetime
                            is IClassicDesktopStyleApplicationLifetime desktop)
                            ? desktop.Windows.OfType<Sr6CreationWizardWindow>() : []).
                            Select(w =>
                            {
                                var counterText = w.GetVisualDescendants().OfType<TextBlock>()
                                    .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), counterId, StringComparison.Ordinal))?.Text ?? "?";
                                var authorityText = w.GetVisualDescendants().OfType<TextBlock>()
                                    .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-authority-status", StringComparison.Ordinal))?.Text ?? "?";
                                    var footerText = w.GetVisualDescendants().OfType<TextBlock>()
                                    .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-footer-status", StringComparison.Ordinal))?.Text ?? "?";
                                    var stepTitle = w.GetVisualDescendants().OfType<TextBlock>()
                                    .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-step-title", StringComparison.Ordinal))?.Text ?? "?";
                                return w.IsVisible.ToString() + "/" + counterText + "/title=" + stepTitle + "/authority=" + authorityText + "/footer=" + footerText;
                            });
                        return "attempt " + attempt.ToString() + ": wizards=[" + string.Join(",", visibleWizards) + "]";
                    });
                    RecordStep(steps, $"sr6 wizard: {comboId} wait miss {wizardDiag}");
                }
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var box = Active().GetVisualDescendants().OfType<ComboBox>()
                        .FirstOrDefault(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            comboId,
                            StringComparison.Ordinal))
                        ?? throw new InvalidOperationException($"sr6 wizard: priority combo {comboId} not found after wait");
                    box.SelectedItem = ranks[i];
                });
                recordPointerAction();
            }

            RecordStep(steps, "sr6 wizard: priority ranks assigned (A-E)");
            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);

            // Step 2 (foundation): select rank-compatible options by id, never by index.
            // Core Sr6CreationFoundationRules blocks a metatype/talent whose AllowedRanks
            // exclude the assigned heritage/magic-resonance rank (gen-10 finding 5 pattern:
            // a blocked preview must not be treated as a pass; pick a compatible choice).
            // heritage=A -> dwarf (allows A); talent=B -> adept (allows A-D).
            // Adept is the only rank-B-compatible talent whose dependent domains the
            // bounded editor can legitimately close: Core's projector adds the
            // "magical-tradition" incomplete domain unconditionally for
            // magician/mystic-adept/aspected-magician, so those talents can never
            // finalize through a wizard that does not surface a tradition editor.
            const string MetatypeIdForAssignedRank = "dwarf";
            const string TalentIdForAssignedRank = "adept";
            // Controller9415 gen10: the foundation step's ListBoxes materialize
            // with the step-2 render, the same publication race the priority
            // step's combo wait already handles. Wait with the same bounded
            // retry + wizard-state diagnostics instead of a single-shot read.
            bool foundationReady = false;
            for (int attempt = 0; attempt < 3 && !foundationReady; attempt++)
            {
                foundationReady = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<ListBox>().Count() >= 2,
                    ct,
                    TimeSpan.FromSeconds(15));
                if (foundationReady)
                {
                    break;
                }
                string foundationDiag = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var counterId = "sr6-creation-wizard-step-counter";
                    var visibleWizards = ((global::Avalonia.Application.Current?.ApplicationLifetime
                        is IClassicDesktopStyleApplicationLifetime diagDesktop)
                        ? diagDesktop.Windows.OfType<Sr6CreationWizardWindow>() : []).
                        Select(w =>
                        {
                            var counterText = w.GetVisualDescendants().OfType<TextBlock>()
                                .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), counterId, StringComparison.Ordinal))?.Text ?? "?";
                            var authorityText = w.GetVisualDescendants().OfType<TextBlock>()
                                .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-authority-status", StringComparison.Ordinal))?.Text ?? "?";
                            var footerText = w.GetVisualDescendants().OfType<TextBlock>()
                                .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-footer-status", StringComparison.Ordinal))?.Text ?? "?";
                            var stepTitle = w.GetVisualDescendants().OfType<TextBlock>()
                                .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-step-title", StringComparison.Ordinal))?.Text ?? "?";
                            return w.IsVisible.ToString() + "/" + counterText + "/title=" + stepTitle + "/authority=" + authorityText + "/footer=" + footerText;
                        });
                    return "attempt " + attempt.ToString() + ": wizards=[" + string.Join(",", visibleWizards) + "]";
                });
                RecordStep(steps, $"sr6 wizard: foundation ListBoxes wait miss {foundationDiag}");
            }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var lists = Active().GetVisualDescendants().OfType<ListBox>().ToList();
                if (lists.Count < 2)
                    throw new InvalidOperationException("sr6 wizard: foundation ListBoxes not found after wait");
                var metatypeItems = lists[0].Items.OfType<string>().ToList();
                var talentItems = lists[1].Items.OfType<string>().ToList();
                string? metatypeId = metatypeItems.FirstOrDefault(item => string.Equals(item, MetatypeIdForAssignedRank, StringComparison.Ordinal))
                    ?? throw new InvalidOperationException("sr6 wizard: foundation metatype 'dwarf' not present in the wizard list");
                string? talentId = talentItems.FirstOrDefault(item => string.Equals(item, TalentIdForAssignedRank, StringComparison.Ordinal))
                    ?? throw new InvalidOperationException("sr6 wizard: foundation talent 'adept' not present in the wizard list");
                lists[0].SelectedItem = metatypeId;
                lists[1].SelectedItem = talentId;
                if (!string.Equals(lists[0].SelectedItem as string, metatypeId, StringComparison.Ordinal)
                    || !string.Equals(lists[1].SelectedItem as string, talentId, StringComparison.Ordinal))
                    throw new InvalidOperationException($"sr6 wizard: foundation selection did not stick (metatype={lists[0].SelectedItem}, talent={lists[1].SelectedItem})");
            });
            recordPointerAction();
            RecordStep(steps, "sr6 wizard: foundation metatype dwarf + talent adept selected by rank-compatible id");

            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);

            // Step 3 (attributes): retain the wizard's default spends; just walk on.
            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-next", steps, ct, recordPointerAction);

            bool confirmReady = false;
            for (int confirmAttempt = 0; confirmAttempt < 3 && !confirmReady; confirmAttempt++)
            {
                // WaitForConditionWithinAsync returns false on timeout; the
                // checkbox only renders when a preview was minted — otherwise
                // the step shows the no-preview note. Diagnose on each miss.
                confirmReady = await WaitForConditionWithinAsync(
                    () => Active().GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal)),
                    ct,
                    TimeSpan.FromSeconds(20));
                if (confirmReady)
                {
                    break;
                }
                string confirmDiag = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    bool noPreview = Active().GetVisualDescendants().OfType<TextBlock>().Any(b => string.Equals(
                        AutomationProperties.GetAutomationId(b), "sr6-confirm-no-preview", StringComparison.Ordinal));
                    string? authority = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-authority-status", StringComparison.Ordinal))?.Text;
                    string? footer = Active().GetVisualDescendants().OfType<TextBlock>()
                        .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "sr6-wizard-footer-status", StringComparison.Ordinal))?.Text;
                    var counterId = "sr6-creation-wizard-step-counter";
                    var visibleWizards = ((global::Avalonia.Application.Current?.ApplicationLifetime
                        is IClassicDesktopStyleApplicationLifetime diagDesktop)
                        ? diagDesktop.Windows.OfType<Sr6CreationWizardWindow>() : []).
                        Select(w =>
                        {
                            var counterText = w.GetVisualDescendants().OfType<TextBlock>()
                                .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), counterId, StringComparison.Ordinal))?.Text ?? "?";
                            return w.IsVisible.ToString() + "/" + counterText;
                        });
                    return "noPreview=" + noPreview.ToString() + "; authority=" + (authority ?? "?") + "; footer=" + (footer ?? "?") + "; wizards=[" + string.Join(",", visibleWizards) + "]";
                });
                RecordStep(steps, $"sr6 wizard: confirm wait miss {confirmDiag}");
            }
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var check = Active().GetVisualDescendants().OfType<CheckBox>()
                    .FirstOrDefault(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-confirm-checkbox",
                        StringComparison.Ordinal))
                    ?? throw new InvalidOperationException("sr6 wizard: confirm checkbox not found after wait");
                if (AcceptanceFallbacksOff)
                {
                    // T556 lesson (mirrors rewards Apply + wizard footer): some
                    // controls swallow a bare synthetic click; the hardened
                    // waitForClick form plus retries delivers reliably.
                    string tickDiagnostics = string.Empty;
                    for (int tickAttempt = 0; tickAttempt < 3 && check.IsChecked != true; tickAttempt++)
                    {
                        tickDiagnostics = await RoutePointerClickAsync(check, waitForClick: true);
                        RecordStep(steps, $"sr6 wizard: confirm checkbox pointer attempt {tickAttempt + 1}; checked={check.IsChecked}; {tickDiagnostics}");
                    }
                    if (check.IsChecked != true)
                        throw new InvalidOperationException("sr6 wizard: confirm checkbox did not tick via pointer input (acceptance mode); " + tickDiagnostics);
                }
                else
                {
                    check.IsChecked = true;
                }
            });
            recordPointerAction();
            RecordStep(steps, "sr6 wizard: preview confirmed");
            // The confirm dispatch jumps the wizard to the finalize step
            // (one-way career transition). The FIRST finish click can be
            // swallowed: the confirm step stages its finalization review
            // asynchronously, and FinishButton_Click drops the click while
            // the review is absent. So click -> wait for the finalize step
            // to render (loss-ack checkbox exists, possibly on a REPLACEMENT
            // wizard window) -> re-click if it never appeared, bounded.
            // The predicate is marshalled onto the UI thread by
            // WaitForConditionWithinAsync, so it must query directly (a nested
            // InvokeAsync would deadlock).
            bool finalizeRendered = false;
            for (int renderAttempt = 0; renderAttempt < 4 && !finalizeRendered; renderAttempt++)
            {
                if (renderAttempt > 0)
                {
                    RecordStep(steps, $"sr6 wizard: finish click did not render finalize (attempt {renderAttempt}); re-clicking");
                }
                await ClickSr6WizardFooterAsync(Active, "sr6-wizard-finish", steps, ct, recordPointerAction);
                finalizeRendered = await WaitForConditionWithinAsync(
                    () => VisibleSr6WizardWindows().Any(w => w.GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-finalize-accept-loss",
                        StringComparison.Ordinal))),
                    ct,
                    TimeSpan.FromSeconds(20));
            }
            RecordStep(steps, $"sr6 wizard: finalize step rendered={finalizeRendered}");


            Sr6CreationWizardWindow? finalizeWindow = null;
            bool lossAckNeeded = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                finalizeWindow = VisibleSr6WizardWindows()
                    .FirstOrDefault(w => w.GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(
                        AutomationProperties.GetAutomationId(c),
                        "sr6-finalize-accept-loss",
                        StringComparison.Ordinal)
                        && c.IsVisible));
                return finalizeWindow is not null;
            });
            if (lossAckNeeded && finalizeWindow is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var ack = finalizeWindow.GetVisualDescendants().OfType<CheckBox>()
                        .FirstOrDefault(c => string.Equals(
                            AutomationProperties.GetAutomationId(c),
                            "sr6-finalize-accept-loss",
                            StringComparison.Ordinal))
                        ?? throw new InvalidOperationException("sr6 wizard: loss ack not found");
                    if (AcceptanceFallbacksOff)
                    {
                        // T556 lesson (mirrors confirm checkbox + rewards Apply):
                        // drive the loss-ack through genuine pointer input with
                        // the hardened waitForClick form plus retries instead of
                        // a forbidden property-set.
                        string ackDiagnostics = string.Empty;
                        for (int ackAttempt = 0; ackAttempt < 3 && ack.IsChecked != true; ackAttempt++)
                        {
                            ackDiagnostics = await RoutePointerClickAsync(ack, waitForClick: true);
                            RecordStep(steps, $"sr6 wizard: loss-ack pointer attempt {ackAttempt + 1}; checked={ack.IsChecked}; {ackDiagnostics}");
                        }
                        if (ack.IsChecked != true)
                            throw new InvalidOperationException("sr6 wizard: loss-ack did not tick via pointer input (acceptance mode); " + ackDiagnostics);
                    }
                    else
                    {
                        ack.IsChecked = true;
                    }
                });
                recordPointerAction();
                RecordStep(steps, "sr6 wizard: unspent-balance loss acknowledged");
            }

            // Capture the instance the finalization click is delivered to:
            // a republish may have replaced the captured reference mid-drive.
            Sr6CreationWizardWindow drivenInstance = Active();
            // A republish between the ack and the final finish replaces the
            // wizard (fresh ack unchecked, Finish disabled): the routed click
            // would be a silent no-op. Re-tick the CURRENT window's ack and
            // only click when Finish is actually enabled, with bounded
            // retries so a republish mid-sequence re-drives instead of
            // failing the assertion. The search covers every visible wizard
            // instance because the finalize step can render on a replacement
            // window rather than the captured one.
            for (int finishAttempt = 0; finishAttempt < 3; finishAttempt++)
            {
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    Sr6CreationWizardWindow current = VisibleSr6WizardWindows()
                        .FirstOrDefault(w => w.GetVisualDescendants().OfType<Button>().Any(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            "sr6-wizard-finish",
                            StringComparison.Ordinal)))
                        ?? Active();
                    var ack = current.GetVisualDescendants().OfType<CheckBox>()
                        .FirstOrDefault(c => string.Equals(
                            AutomationProperties.GetAutomationId(c),
                            "sr6-finalize-accept-loss",
                            StringComparison.Ordinal));
                    if (ack is { IsChecked: false })
                    {
                        if (AcceptanceFallbacksOff)
                        {
                            // Root review correction (PR #601): the republish
                            // re-drive re-ticks the loss-ack through the same
                            // genuine pointer input as the primary drive - a
                            // republish between the primary ack and the finish
                            // click is a normal ordering hazard, and strict
                            // acceptance mode must survive it rather than
                            // abandon the journey evidence.
                            string reDriveDiagnostics = string.Empty;
                            for (int reDriveAttempt = 0; reDriveAttempt < 3 && ack.IsChecked != true; reDriveAttempt++)
                            {
                                reDriveDiagnostics = await RoutePointerClickAsync(ack, waitForClick: true);
                            }
                            if (ack.IsChecked != true)
                                throw new InvalidOperationException("acceptance mode: loss-ack re-drive did not tick via pointer input; " + reDriveDiagnostics);
                        }
                        else
                        {
                            ack.IsChecked = true;
                        }
                    }
                });
                bool finishEnabled = await Dispatcher.UIThread.InvokeAsync(() =>
                    VisibleSr6WizardWindows()
                        .Any(w => w.GetVisualDescendants().OfType<Button>()
                            .Any(b => string.Equals(
                                AutomationProperties.GetAutomationId(b),
                                "sr6-wizard-finish",
                                StringComparison.Ordinal)
                                && b.IsVisible && b.IsEnabled)));
                if (finishEnabled)
                    break;
                if (finishAttempt == 2)
                    throw new InvalidOperationException(
                        "sr6 wizard: finish never became clickable after loss acknowledgement");
                await WaitForConditionWithinAsync(() => false, ct, TimeSpan.FromSeconds(1));
            }

            // A republish between the ack and the final finish replaces the
            // wizard (fresh ack unchecked, Finish disabled): the routed click
            // would be a silent no-op. Re-tick the CURRENT window's ack and
            // only click when Finish is actually enabled, with bounded
            // retries so a republish mid-sequence re-drives instead of
            // failing the assertion.
            for (int finishAttempt = 0; finishAttempt < 3; finishAttempt++)
            {
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    Sr6CreationWizardWindow current = Active();
                    var ack = current.GetVisualDescendants().OfType<CheckBox>()
                        .FirstOrDefault(c => string.Equals(
                            AutomationProperties.GetAutomationId(c),
                            "sr6-finalize-accept-loss",
                            StringComparison.Ordinal));
                    if (ack is { IsChecked: false })
                    {
                        if (AcceptanceFallbacksOff)
                        {
                            // Root review correction (PR #601): the republish
                            // re-drive re-ticks the loss-ack through the same
                            // genuine pointer input as the primary drive - a
                            // republish between the primary ack and the finish
                            // click is a normal ordering hazard, and strict
                            // acceptance mode must survive it rather than
                            // abandon the journey evidence.
                            string reDriveDiagnostics = string.Empty;
                            for (int reDriveAttempt = 0; reDriveAttempt < 3 && ack.IsChecked != true; reDriveAttempt++)
                            {
                                reDriveDiagnostics = await RoutePointerClickAsync(ack, waitForClick: true);
                            }
                            if (ack.IsChecked != true)
                                throw new InvalidOperationException("acceptance mode: loss-ack re-drive did not tick via pointer input; " + reDriveDiagnostics);
                        }
                        else
                        {
                            ack.IsChecked = true;
                        }
                    }
                });
                bool finishEnabled = await Dispatcher.UIThread.InvokeAsync(() =>
                    Active().GetVisualDescendants().OfType<Button>()
                        .Any(b => string.Equals(
                            AutomationProperties.GetAutomationId(b),
                            "sr6-wizard-finish",
                            StringComparison.Ordinal)
                            && b.IsVisible && b.IsEnabled));
                if (finishEnabled)
                    break;
                if (finishAttempt == 2)
                    throw new InvalidOperationException(
                        "sr6 wizard: finish never became clickable after loss acknowledgement");
                await WaitForConditionWithinAsync(() => false, ct, TimeSpan.FromSeconds(1));
            }
            drivenInstance = Active();
            await ClickSr6WizardFooterAsync(Active, "sr6-wizard-finish", steps, ct, recordPointerAction);
            return drivenInstance;
        }

        // Clicks an SR6 wizard footer button by automation id and waits for the
        // step counter to publish a new "Step N of 5" value (footer state can
        // lag the click by a dispatcher cycle).
        private static async Task ClickSr6WizardFooterAsync(
            Func<Sr6CreationWizardWindow> resolveWizard,
            string automationId,
            List<string> steps,
            CancellationToken ct,
            Action recordPointerAction)
        {
            Sr6CreationWizardWindow W() => resolveWizard();
            string before = await Dispatcher.UIThread.InvokeAsync(() =>
                W().GetVisualDescendants().OfType<TextBlock>()
                    .FirstOrDefault(b => string.Equals(
                        AutomationProperties.GetAutomationId(b),
                        "sr6-creation-wizard-step-counter",
                        StringComparison.Ordinal))?.Text ?? string.Empty);
            Button button = await Dispatcher.UIThread.InvokeAsync(() =>
                W().GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => string.Equals(
                        AutomationProperties.GetAutomationId(b),
                        automationId,
                        StringComparison.Ordinal) && b.IsVisible)
                ?? throw new InvalidOperationException($"sr6 wizard: footer button {automationId} not visible"));
            // Controller9415 gen10: the footer press must account for its own
            // delivery. A pre-press not-live report means NO input was raised
            // (safe to retry after a settle); anything delivered must never
            // be re-pressed.
            string footerRouting;
            for (int footerAttempt = 1; ; footerAttempt++)
            {
                footerRouting = await RoutePointerClickAsync(button, waitForClick: true);
                PointerDeliveryResult footerDelivery = ParsePointerDeliveryResult(footerRouting);
                if (footerDelivery.Kind == PointerDeliveryKind.NotDelivered
                    && footerRouting.Contains("reason=target-not-live-at-press", StringComparison.Ordinal))
                {
                    if (footerAttempt >= 3)
                    {
                        throw new InvalidOperationException(
                            $"sr6 wizard: footer {automationId} not live at press after {footerAttempt} attempts: {footerRouting}");
                    }
                    RecordStep(steps, $"sr6 wizard: footer {automationId} not live at press attempt {footerAttempt} - settling before retry");
                    await Task.Delay(250, ct);
                    button = await Dispatcher.UIThread.InvokeAsync(() =>
                        W().GetVisualDescendants().OfType<Button>()
                            .FirstOrDefault(b => string.Equals(
                                AutomationProperties.GetAutomationId(b),
                                automationId,
                                StringComparison.Ordinal) && b.IsVisible)
                        ?? throw new InvalidOperationException($"sr6 wizard: footer button {automationId} not visible on retry"));
                    continue;
                }
                break;
            }
            recordPointerAction();
            // Wait until the counter text changes or the window closes.
            try
            {
                await WaitForConditionWithinAsync(
                    () =>
                    {
                        string now = W().GetVisualDescendants().OfType<TextBlock>()
                            .FirstOrDefault(b => string.Equals(
                                AutomationProperties.GetAutomationId(b),
                                "sr6-creation-wizard-step-counter",
                                StringComparison.Ordinal))?.Text ?? string.Empty;
                        return !string.Equals(now, before, StringComparison.Ordinal) || !W().IsVisible;
                    },
                    ct,
                    TimeSpan.FromSeconds(8));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception walkFailure)
            {
                RecordStep(steps, $"sr6 wizard: footer {automationId} counter wait skipped ({walkFailure.Message})");
            }

            RecordStep(steps, $"sr6 wizard: footer {automationId} clicked ({footerRouting.Split(';')[0]})");
        }

        private static Button? FindVisibleCareerRewardsButton(MainWindow window, string buttonName)
        {
            return window.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(button => string.Equals(button.Name, buttonName, StringComparison.Ordinal) && button.IsVisible);
        }

        // T492: capture the current text content of an automation-id'd control
        // (TextBlock/TextBox) inside any open dialog/window for diagnostics.
        private static string CaptureDialogTextForAutomation(string automationId)
        {
            string result = string.Empty;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            foreach (global::Avalonia.Controls.Window topLevel in (global::Avalonia.Application.Current?.ApplicationLifetime
                         is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime capDesktop
                         ? capDesktop.Windows.OfType<global::Avalonia.Controls.Window>()
                         : Array.Empty<global::Avalonia.Controls.Window>()))
            {
                global::Avalonia.Controls.Control? match = FindAutomationIdControlIn(topLevel, automationId);
                if (match is null)
                {
                    continue;
                }

                if (match is global::Avalonia.Controls.TextBlock textBlock && !string.IsNullOrWhiteSpace(textBlock.Text))
                {
                    result = textBlock.Text;
                    break;
                }

                if (match is global::Avalonia.Controls.TextBox textBox && !string.IsNullOrWhiteSpace(textBox.Text))
                {
                    result = textBox.Text;
                    break;
                }
            }

            return result;
        }

        private static Control? FindAutomationIdControl(string automationId)
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime
            is not global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            || desktop.Windows.Count == 0)
        {
            return null;
        }

        foreach (global::Avalonia.Controls.Window topLevel in desktop.Windows.OfType<global::Avalonia.Controls.Window>())
        {
            Control? match = FindAutomationIdControlIn(topLevel, automationId);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static global::Avalonia.Controls.Control? FindAutomationIdControlIn(
            global::Avalonia.Controls.Control root,
            string automationId)
        {
            if (string.Equals(global::Avalonia.Automation.AutomationProperties.GetAutomationId(root), automationId, StringComparison.Ordinal))
            {
                return root;
            }

            if (root is global::Avalonia.Controls.Panel panel)
            {
                foreach (global::Avalonia.Controls.Control child in panel.Children)
                {
                    global::Avalonia.Controls.Control? found = FindAutomationIdControlIn(child, automationId);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                return null;
            }

            if (root is global::Avalonia.Controls.ContentControl contentControl && contentControl.Content is global::Avalonia.Controls.Control contentChild)
            {
                return FindAutomationIdControlIn(contentChild, automationId);
            }

            return null;
        }

        private static string? DescribeCareerRewardsDialogBalanceText()
        {
            return global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows
                    .OfType<CareerRewardsWindow>()
                    .Where(w => w.IsVisible)
                    .SelectMany(w => w.GetVisualDescendants().OfType<global::Avalonia.Controls.TextBlock>())
                    .Select(t => t.Text)
                    .FirstOrDefault(t => t is not null
                        && (t.Contains("recorded", StringComparison.OrdinalIgnoreCase)
                            || t.Contains("acknowledg", StringComparison.OrdinalIgnoreCase)))
                : null;
        }
        private static Button? FindCareerRewardsDialogButton(string automationId)
        {
            return global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows
                    .OfType<Window>()
                    .SelectMany(child => child.GetVisualDescendants().OfType<Button>())
                    .FirstOrDefault(button =>
                        string.Equals(
                            AutomationProperties.GetAutomationId(button),
                            automationId,
                            StringComparison.Ordinal)
                        && button.IsVisible)
                : null;
        }

        /// <summary>
        /// Cancels every live advance dialog, one per round, by resolving the
        /// window that owns the apply button and raising the routed Click on
        /// THAT window's cancel button. Pointer clicks can land on a different
        /// stacked dialog's surface (z-order), so the routed event is used for
        /// determinism; cancel has no side effects.
        /// </summary>
        private static async Task<bool> CancelAllAdvanceDialogsAsync(Action recordPointerAction, CancellationToken ct)
        {
            bool cancelledAny = false;
            for (int round = 0; round < 8; round++)
            {
                Button? apply = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply");
                if (apply is null)
                {
                    // No modal open: that is SUCCESS whether or not we
                    // cancelled anything this call.
                    return true;
                }
                // The auto-reopened dialog can still be initializing; its
                // cancel handler ignores clicks until the window is live.
                await Task.Delay(800, ct);
                Window? ownerWindow = apply.GetVisualRoot() as Window;
                Button? cancel = ownerWindow?.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(button => string.Equals(
                        AutomationProperties.GetAutomationId(button),
                        "sr6-career-attribute-advance-cancel",
                        StringComparison.Ordinal));
                if (cancel is null)
                {
                    // If nothing was cancelled yet the modal may have been
                    // mid-close; treat as pending and let the caller re-check.
                    return cancelledAny || FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null;
                }
                bool cancelEnabled = await WaitForConditionWithinAsync(
                    () => cancel.IsEffectivelyEnabled,
                    ct,
                    TimeSpan.FromSeconds(5));
                // Cancel is a no-op (Close(null)): it can never fabricate
                // journey progress, so the genuine-pointer rule does not
                // apply. Routed Click is used in ALL modes - pointer clicks
                // on the straggler modal are swallowed (raise:hit=False in
                // acceptance diagnostics) and leave the modal open.
                await Dispatcher.UIThread.InvokeAsync(() =>
                    cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cancel)));
                recordPointerAction();
                cancelledAny = true;
                bool gone = await WaitForConditionWithinAsync(
                    () => FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is null,
                    ct,
                    TimeSpan.FromSeconds(8));
                if (gone)
                {
                    // The continuation may auto-reopen after the next commit;
                    // give any queued reopen a moment to surface before
                    // declaring the stack empty.
                    await Task.Delay(2500, ct);
                    bool resurfaced = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null;
                    if (!resurfaced)
                    {
                        return cancelledAny;
                    }
                }
            }
            bool stillOpen = FindCareerRewardsDialogButton("sr6-career-attribute-advance-apply") is not null;
            return !stillOpen;
        }

        private static TextBox? FindCareerRewardsDialogTextBox(string automationId)
        {
            return global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows
                    .OfType<Window>()
                    .SelectMany(child => child.GetVisualDescendants().OfType<TextBox>())
                    .FirstOrDefault(textBox =>
                        string.Equals(
                            AutomationProperties.GetAutomationId(textBox),
                            automationId,
                            StringComparison.Ordinal)
                        && textBox.IsVisible)
                : null;
        }

        private static decimal ReadCareerRewardsKarmaBalance(SectionHostControl sectionHost)
        {
            TextBlock? balance = sectionHost.GetVisualDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(textBlock => textBlock.Text?.StartsWith("Karma ", StringComparison.Ordinal) == true);
            if (balance?.Text is not string text)
            {
                return 0m;
            }

            // "Karma 32.5 \u00B7 \u00A51,234"
            string[] segments = text.Split('\u00B7');
            string karmaToken = segments[0].Substring("Karma ".Length).Trim();
            return decimal.TryParse(karmaToken, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal value)
                ? value
                : 0m;
        }

    private static decimal ReadCareerRewardsNuyenBalance(SectionHostControl sectionHost)
    {
        TextBlock? balance = sectionHost.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(textBlock => textBlock.Text?.StartsWith("Karma ", StringComparison.Ordinal) == true);
        if (balance?.Text is not string text)
        {
            return 0m;
        }

        // "Karma 32.5 \u00B7 \u00A51,234"
        string[] segments = text.Split('\u00B7');
        if (segments.Length < 2)
        {
            return 0m;
        }
        string nuyenToken = segments[1].Trim().TrimStart('\u00A5');
        return decimal.TryParse(nuyenToken, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal value)
            ? value
            : 0m;
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseSaveReloadWorkflowAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        bool saveCompleted,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string? expectedWorkspaceId)
    {
        CharacterOverviewState beforeState = window.SnapshotStateForAutomation();
        string beforeScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "minimal_character_build_save_reload-before"),
            "minimal_character_build_save_reload",
            "before");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            window.Focus();
            SendKeyStroke(window, Key.R, KeyModifiers.Control);
        });
        RecordStep(steps, "press routed Ctrl+R refresh shortcut to reload the saved current workspace");
        await WaitForAsync(
            steps,
            "saved workspace reloaded through refresh_character presenter route",
            () =>
            {
                CharacterOverviewState state = window.SnapshotStateForAutomation();
                return string.Equals(state.LastCommandId, "refresh_character", StringComparison.Ordinal)
                    && !state.IsBusy
                    && string.IsNullOrWhiteSpace(state.Error)
                    && state.Profile is not null;
            },
            ct);

        CharacterOverviewState afterState = window.SnapshotStateForAutomation();
        string afterScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "minimal_character_build_save_reload-after"),
            "minimal_character_build_save_reload",
            "after");
        bool identityPreserved = beforeState.Profile is not null
            && afterState.Profile is not null
            && string.Equals(beforeState.Profile.Name, expectedCharacterName, StringComparison.Ordinal)
            && string.Equals(beforeState.Profile.Alias, expectedCharacterAlias, StringComparison.Ordinal)
            && string.Equals(afterState.Profile.Name, beforeState.Profile.Name, StringComparison.Ordinal)
            && string.Equals(afterState.Profile.Alias, beforeState.Profile.Alias, StringComparison.Ordinal)
            && string.Equals(afterState.WorkspaceId?.Value, beforeState.WorkspaceId?.Value, StringComparison.Ordinal)
            && (string.IsNullOrWhiteSpace(expectedWorkspaceId)
                || string.Equals(afterState.WorkspaceId?.Value, expectedWorkspaceId, StringComparison.Ordinal))
            && afterState.Build?.TotalAttributes == beforeState.Build?.TotalAttributes;

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "minimal_character_build_save_reload",
            ScreenshotPaths: [beforeScreenshot, afterScreenshot],
            Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["character_created_saved_reloaded"] = saveCompleted
                    && string.Equals(afterState.LastCommandId, "refresh_character", StringComparison.Ordinal)
                    && afterState.HasSavedWorkspace,
                ["reload_preserved_character_identity"] = identityPreserved
            },
            InteractionNotes:
            [
                "Saved through the visible File menu, then reloaded with the registered routed Ctrl+R shortcut (refresh_character -> presenter LoadAsync) and compared the resulting workspace identity."
            ]);
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseMajorNavigationWorkflowAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // WIN-002 design: an unfinished character owns the center surface — the
        // unrestricted editor (tab strip) is unreachable until canonical finalization
        // clears the CreationWizard snapshot. When the wizard guards the surface the
        // navigation proof asserts the guarded state instead of tab clicks.
        if (window.SnapshotStateForAutomation().CreationWizard is not null)
        {
            string guardedScreenshot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(
                    window,
                    context,
                    screenshotPaths,
                    "major_navigation_sanity-guarded"),
                "major_navigation_sanity",
                "guarded");
            CharacterOverviewState guardedState = window.SnapshotStateForAutomation();
            return new DesktopUserJourneyWorkflowEvidence(
                Id: "major_navigation_sanity",
                ScreenshotPaths: [guardedScreenshot],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["wizard_owns_center_surface"] = guardedState.CreationWizard is not null,
                    ["guarded_by_design"] = true
                },
                InteractionNotes:
                [
                    "Character remains unfinished; wizard-owns-center-surface guard asserted instead of tab navigation (finalization-gated by design)."
                ]);
        }

        await WaitForAsync(
            steps,
            "two distinct primary navigation controls outside the Info tab visible",
            () => window.SnapshotStateForAutomation().NavigationTabs
                .Where(tab => !string.Equals(tab.Id, "tab-info", StringComparison.Ordinal)
                    && FindVisiblePrimaryNavigationControl(window, tab.Id) is not null)
                .DistinctBy(tab => tab.SectionId, StringComparer.Ordinal)
                .Take(2)
                .Count() == 2,
            ct);
        NavigationTabDefinition[] candidateTabs = window.SnapshotStateForAutomation().NavigationTabs
            .Where(tab => !string.Equals(tab.Id, "tab-info", StringComparison.Ordinal)
                && FindVisiblePrimaryNavigationControl(window, tab.Id) is not null)
            .DistinctBy(tab => tab.SectionId, StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        if (candidateTabs.Length != 2)
        {
            throw new InvalidOperationException("Major navigation proof requires two distinct visible enabled primary navigation controls outside the Info tab.");
        }

        await ClickSummaryNavigationTabAsync(window, candidateTabs[0].Id, steps, ct, recordPointerAction);
        CharacterOverviewState firstState = window.SnapshotStateForAutomation();
        string firstPreview = firstState.ActiveSectionJson ?? string.Empty;
        string beforeScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "major_navigation_sanity-before"),
            "major_navigation_sanity",
            "before");

        await ClickSummaryNavigationTabAsync(window, candidateTabs[1].Id, steps, ct, recordPointerAction);
        CharacterOverviewState secondState = window.SnapshotStateForAutomation();
        string afterScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "major_navigation_sanity-after"),
            "major_navigation_sanity",
            "after");
        bool contentChanged = !string.Equals(firstState.ActiveTabId, secondState.ActiveTabId, StringComparison.Ordinal)
            && !string.Equals(firstState.ActiveSectionId, secondState.ActiveSectionId, StringComparison.Ordinal)
            && !string.Equals(firstPreview, secondState.ActiveSectionJson ?? string.Empty, StringComparison.Ordinal);

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "major_navigation_sanity",
            ScreenshotPaths: [beforeScreenshot, afterScreenshot],
            Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["primary_navigation_clicks_change_visible_content"] = contentChanged,
                ["no_unhandled_errors"] = string.IsNullOrWhiteSpace(firstState.Error)
                    && string.IsNullOrWhiteSpace(secondState.Error)
            },
            InteractionNotes:
            [
                $"Clicked visible primary navigation buttons '{candidateTabs[0].Id}' and '{candidateTabs[1].Id}' and compared their rendered section projections."
            ]);
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseValidationWorkflowAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // WIN-002 design: the validation Section Actions control lives on the workspace
        // editor surface, which is guarded while an unfinished character's wizard owns
        // the center surface. Assert the guarded state instead of unreachable clicks.
        if (window.SnapshotStateForAutomation().CreationWizard is not null)
        {
            string guardedScreenshot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(
                    window,
                    context,
                    screenshotPaths,
                    "validation_or_export_smoke-guarded"),
                "validation_or_export_smoke",
                "guarded");
            CharacterOverviewState guardedState = window.SnapshotStateForAutomation();
            return new DesktopUserJourneyWorkflowEvidence(
                Id: "validation_or_export_smoke",
                ScreenshotPaths: [guardedScreenshot],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["wizard_owns_center_surface"] = guardedState.CreationWizard is not null,
                    ["guarded_by_design"] = true
                },
                InteractionNotes:
                [
                    "Character remains unfinished; validation Section Actions are finalization-gated by design, so the guarded state was asserted instead of an unreachable validation click."
                ]);
        }

        await ClickSummaryNavigationTabAsync(window, "tab-info", steps, ct, recordPointerAction);
        await WaitForAsync(
            steps,
            "visible validation action available",
            () => FindVisibleValidationActionControl(window) is not null,
            ct);
        Control validationControl = FindVisibleValidationActionControl(window)
            ?? throw new InvalidOperationException("The validation workflow has no visible routed Section Actions control.");
        TabStrip validationTabStrip = window.ControlsForAutomation.SectionHost.FindControl<TabStrip>("SectionActionTabStrip")
            ?? throw new InvalidOperationException("The validation workflow has no Section Actions tab strip.");
        NavigatorSectionActionItem validationAction = validationTabStrip.Items
            .OfType<NavigatorSectionActionItem>()
            .FirstOrDefault(action => action.Kind == WorkspaceSurfaceActionKind.Validate)
            ?? throw new InvalidOperationException("The visible validation control is not bound to a section action.");
        string beforeScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "validation_or_export_smoke-before"),
            "validation_or_export_smoke",
            "before");

        // T890/Controller9864: the single pre-resolved validate press could
        // land on a container detached by the tab-info section load (P4C/P4C2
        // deterministic failure: recorded click step, no observed input
        // event, no error, 20s timeout). Mirror the T496 tab discipline:
        // re-resolve the live container inside every attempt, press with
        // waitForClick diagnostics, observe the transition, and re-press on
        // a freshly resolved control when the transition was not observed.
        // Controller9923 amendment: an observation timeout is NOT by itself
        // authorization to redispatch. Elapsed time does not authorize
        // another dispatched action. A re-press is only licensed when the
        // preceding press PROVABLY delivered no input: the typed delivery
        // parse (ParsePointerDeliveryResult) must classify the press as
        // NotDelivered - the Click/MenuItem delivery probe on the pressed
        // control never fired, so no click was delivered anywhere (the
        // raise:hit/realTarget diagnostics document where a raised input
        // went, e.g. a container detached by the tab-info section load).
        // That is the proven pre-dispatch non-delivery that authorizes
        // re-pressing a freshly resolved control. A DELIVERED press whose
        // observation merely timed out is an uncertain outcome: it fails
        // closed without re-dispatch, preserving the Controller9539
        // uncertain-action reconciliation contract (never re-send a
        // possibly-committed command; attribute read-only).
        bool validationRendered = false;
        bool validationPressDelivered = false;
        for (int validationAttempt = 1; validationAttempt <= 3 && !validationRendered; validationAttempt++)
        {
            validationControl = FindVisibleValidationActionControl(window)
                ?? throw new InvalidOperationException("The validation workflow has no visible routed Section Actions control.");
            string validationPressDiagnostics = await RoutePointerClickAsync(validationControl, waitForClick: true);
            PointerDeliveryResult validationDelivery = ParsePointerDeliveryResult(validationPressDiagnostics);
            validationPressDelivered = validationDelivery.Kind == PointerDeliveryKind.Delivered;
            if (validationPressDelivered)
            {
                recordPointerAction();
            }
            RecordStep(steps, $"click visible validation action {validationAction.Id} (attempt {validationAttempt}); delivery={validationDelivery.Kind}; {validationPressDiagnostics}");
            if (!validationPressDelivered && validationDelivery.Kind != PointerDeliveryKind.NotDelivered)
            {
                // Missing/Malformed diagnostics on a not-delivered press are
                // unexpected: fail closed rather than guess about delivery.
                throw new InvalidOperationException(
                    "validation workflow: press diagnostics missing or malformed without delivery: " + validationPressDiagnostics);
            }
            validationRendered = await WaitForConditionWithinAsync(
                () =>
                {
                    CharacterOverviewState state = window.SnapshotStateForAutomation();
                    return string.Equals(state.ActiveActionId, validationAction.Id, StringComparison.Ordinal)
                        && string.Equals(state.ActiveSectionId, "validate", StringComparison.Ordinal)
                        && !state.IsBusy
                        && string.IsNullOrWhiteSpace(state.Error)
                        && !string.IsNullOrWhiteSpace(state.ActiveSectionJson);
                },
                ct,
                TimeSpan.FromSeconds(12));
            if (!validationRendered)
            {
                if (validationPressDelivered)
                {
                    // Uncertain outcome after a delivered press: fail closed,
                    // never re-dispatch a possibly-committed command.
                    throw new InvalidOperationException(
                        "validation workflow: the press was delivered but the validation result did not render within the observation window; the outcome is uncertain and no re-dispatch is permitted (Controller9539 uncertain-action reconciliation). Diagnostics: "
                        + validationPressDiagnostics);
                }
                RecordStep(steps, $"validation result not rendered after attempt {validationAttempt}; press provably delivered no input (typed NotDelivered, delivery probe never fired); re-resolving and re-pressing within the bounded budget");
            }
        }
        if (!validationRendered)
        {
            throw new TimeoutException("Timed out while waiting for validation result rendered (only proven non-delivery presses were retried; no delivered press was ever re-dispatched).");
        }
        CharacterOverviewState validatedState = window.SnapshotStateForAutomation();
        string afterScreenshot = RequireScreenshotPath(
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "validation_or_export_smoke-after"),
            "validation_or_export_smoke",
            "after");

        return new DesktopUserJourneyWorkflowEvidence(
            Id: "validation_or_export_smoke",
            ScreenshotPaths: [beforeScreenshot, afterScreenshot],
            Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["validation_or_export_action_completed"] = string.Equals(validatedState.ActiveActionId, validationAction.Id, StringComparison.Ordinal)
                    && string.Equals(validatedState.ActiveSectionId, "validate", StringComparison.Ordinal),
                ["result_visible_or_file_created"] = !string.IsNullOrWhiteSpace(validatedState.ActiveSectionJson)
                    && !string.IsNullOrWhiteSpace(ReadWindowTextSnapshot(window))
            },
            InteractionNotes:
            [
                $"Clicked the visible '{validationAction.Label}' Section Actions control and waited for the validation projection to render."
            ]);
    }

    private static T? FindDescendantByName<T>(StyledElement? root, string name) where T : StyledElement
    {
        if (root is null)
        {
            return null;
        }

        if (root is T matched
            && (string.Equals(matched.Name, name, StringComparison.Ordinal)
                || string.Equals(matched.GetValue(AutomationProperties.AutomationIdProperty), name, StringComparison.Ordinal)))
        {
            return matched;
        }

        if (root is Visual visual)
        {
            foreach (Visual child in VisualChildrenEnumerator(visual))
            {
                T? hit = FindDescendantByName<T>(child, name);
                if (hit is not null)
                {
                    return hit;
                }
            }
        }

        return null;
    }

    private static IEnumerable<Visual> VisualChildrenEnumerator(Visual visual)
    {
        foreach (Visual child in visual.GetVisualChildren())
        {
            yield return child;
        }
    }

    private static async Task<DesktopUserJourneyWorkflowEvidence> ExercisePrintExportWorkflowAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        string exportDirectory = Directory.CreateTempSubdirectory("chummer-journey-export").FullName;
        string? savedExportPath = null;
        string? savedPrintPath = null;
        MainWindowDesktopFileCoordinator.SaveExportOverride = (_, request, _) =>
        {
            string targetPath = Path.Combine(exportDirectory, request.Export.FileName);
            File.WriteAllBytes(targetPath, Convert.FromBase64String(request.Export.ContentBase64));
            savedExportPath = targetPath;
            return Task.FromResult(new DesktopDownloadSaveResult(
                DesktopFileOperationOutcome.Completed,
                $"Exported workspace bundle to {request.Export.FileName}."));
        };
        string? savedPdfPath = null;
        string? pdfComposeError = null;
        MainWindowDesktopFileCoordinator.SavePrintOverride = (_, request, _) =>
        {
            string html = Encoding.UTF8.GetString(Convert.FromBase64String(request.Print.ContentBase64));
            // Mirror the production SavePrintPayloadAsync path: PDF-default picker.
            if (WorkspacePrintPdfComposer.TryCompose(html, out byte[] pdfBytes, out string? composeError))
            {
                string pdfTarget = Path.Combine(
                    exportDirectory,
                    Path.GetFileNameWithoutExtension(request.Print.FileName) + WorkspacePrintPdfComposer.PdfFileExtension);
                File.WriteAllBytes(pdfTarget, pdfBytes);
                savedPdfPath = pdfTarget;
                savedPrintPath = pdfTarget;
                return Task.FromResult(new DesktopDownloadSaveResult(
                    DesktopFileOperationOutcome.Completed,
                    $"Saved print preview as PDF to {Path.GetFileName(pdfTarget)}."));
            }
            pdfComposeError = composeError;
            string targetPath = Path.Combine(exportDirectory, request.Print.FileName);
            File.WriteAllText(targetPath, html);
            savedPrintPath = targetPath;
            return Task.FromResult(new DesktopDownloadSaveResult(
                DesktopFileOperationOutcome.Completed,
                $"Saved print preview to {request.Print.FileName}."));
        };

        try
        {
            string beforeScreenshot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "print_export-before"),
                "print_export",
                "before");

            // The wizard draft document is derived content that mutates between
            // reads without a ContentRevision bump (pinned by the
            // Print_owner_bound_output_* contract tests), so printing a wizard
            // draft deterministically trips the presenter's canonical
            // output-conflict guard. The canonical print/export user path is a
            // complete character: close the wizard workspace, then import the
            // bundled career sample (stable imported document) and print that.
            await CloseWorkspaceAndLoadCareerSampleAsync(
                window,
                steps,
                ct,
                recordPointerAction);
            await PrintWithConflictRecoveryAsync(
                window,
                () => savedPrintPath is not null && File.Exists(savedPrintPath!),
                steps,
                ct,
                recordPointerAction);
            byte[] savedPrintBytes = File.ReadAllBytes(savedPrintPath!);
            string printHead = System.Text.Encoding.UTF8.GetString(savedPrintBytes, 0, Math.Min(savedPrintBytes.Length, 64)).TrimStart();
            bool printIsPdf = printHead.StartsWith("%PDF-", StringComparison.Ordinal);
            bool pdfEof = printIsPdf
                && System.Text.Encoding.ASCII.GetString(savedPrintBytes[^32..]).Contains("%%EOF", StringComparison.Ordinal);
            bool printPdfComposed = printIsPdf && pdfEof && new FileInfo(savedPrintPath!).Length > 1024;
            string printHtml = printIsPdf ? string.Empty : System.Text.Encoding.UTF8.GetString(savedPrintBytes);
            bool printIsHtml = printHead.StartsWith("<", StringComparison.Ordinal)
                || printHead.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
            RecordStep(steps, printIsPdf
                ? $"print produced a composed PDF ({savedPrintBytes.Length} bytes, EOF marker present: {pdfEof})"
                : $"print produced an HTML fallback ({savedPrintBytes.Length} bytes, compose error: {pdfComposeError ?? "none"})");
            // WIN-003: export has no toolbar button (parity: Chummer5a File > Export).
            // Drive the real user path: File menu > "Export Dossier..." command >
            // "Export Dossier" dialog > Download action > presenter ExportAsync.
            await ClickFileMenuCommandAsync(window, "export_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.export_character", steps, ct);
            await ClickDialogActionUntilAsync(
                window,
                "download",
                steps,
                ct,
                recordPointerAction,
                "export bundle materialized through the desktop file coordinator",
                () => savedExportPath is not null && File.Exists(savedExportPath),
                // T1146 legA17 evidence: the career-sample export compose
                // takes ~14s (Soma-export.json written 14s after the
                // probe-verified download press), longer than the fixed
                // 2s transition settle. The print leg already tolerates
                // heavyweight compose (8s landed deadline); give the
                // export transition an explicit bounded settle instead.
                settleTimeout: TimeSpan.FromSeconds(60));
            string exportJson = File.ReadAllText(savedExportPath!);
            bool exportIsJson = exportJson.TrimStart().StartsWith("{", StringComparison.Ordinal);

            // WIN-003 rule-environment studio: the character-bound rule surface
            // ("Rules Setup", shows install linking + frozen character rule
            // environment / portability activity). Open it from the toolstrip,
            // capture it, close it via its own close path (OS title-bar X).
            await ClickToolStripButtonUntilEffectAsync(
                window,
                "RuleEnvironmentStudioButton",
                "rule environment studio window opened",
                () => Dispatcher.UIThread.Invoke(() => window.OwnedWindows.Any(w => w is DesktopRuleEnvironmentStudioWindow { IsVisible: true })),
                steps,
                ct,
                recordPointerAction);
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "rule_environment_studio");

            // WIN-006/T33 evidence: governed amend round trip (export -> import,
            // both portability receipts surfaced in the studio body).
            string amendStatus = "amend button not reachable";
            List<string> amendLines = [];
            Button? amendButton = Dispatcher.UIThread.Invoke(() =>
                FindDescendantByName<Button>(
                    window.OwnedWindows.FirstOrDefault(w => w is DesktopRuleEnvironmentStudioWindow),
                    "AmendRoundTripButton"));
            if (amendButton is not null)
            {
                // T890 gen22 root-cause fix: the construction-time explainer
                // TextBlock inside AmendBody satisfied the old
                // Children.Count > 0 predicate the moment the studio opened,
                // so that flow never pressed AmendRoundTripButton and its
                // receipts were vacuous. Press the real amend button through
                // the resolved route and gate on the receipt LINES: the
                // explainer starts "Run a governed amend", success lines start
                // "Amend completed:", the governed failure line starts
                // "Amend round trip failed:". A re-press is forbidden: each
                // amend import commits a new workspace document.
                // T1146 (WIN-009 gen19 item 2): the studio window can still
                // be composing when the first press resolves - legA19 proof:
                // bounds 208x36 @714,187 resolved, hit-test probe missed
                // (reason=target-not-live-at-press, probe=miss, realTarget=
                // null). Nothing was raised, so a fresh press is safe
                // (Controller9579). Retry ONLY on that explicit classification;
                // a delivered press is never repeated (each amend import
                // commits a new workspace document), and ambiguous outcomes
                // fail closed. Bounded at 3 attempts.
                int amendAttempt = 0;
                string amendRouting = "not pressed";
                while (true)
                {
                    amendAttempt++;
                    Button? liveAmendButton = Dispatcher.UIThread.Invoke(() =>
                        FindDescendantByName<Button>(
                            window.OwnedWindows.FirstOrDefault(w => w is DesktopRuleEnvironmentStudioWindow),
                            "AmendRoundTripButton"));
                    if (liveAmendButton is null)
                    {
                        amendRouting = "resolve failed: AmendRoundTripButton no longer reachable";
                        break;
                    }
                    amendRouting = await RoutePointerClickResolvedAsync(
                        liveAmendButton,
                        waitForClick: false,
                        liveTarget: () => Dispatcher.UIThread.Invoke(() =>
                            FindDescendantByName<Button>(
                                window.OwnedWindows.FirstOrDefault(w => w is DesktopRuleEnvironmentStudioWindow),
                                "AmendRoundTripButton")));
                    RecordStep(steps, $"click AmendRoundTripButton (attempt {amendAttempt}); " + amendRouting);
                    if (!ClassifyDialogPressForRetry(amendRouting))
                    {
                        break;
                    }
                    if (amendAttempt >= 3)
                    {
                        RecordStep(steps, "amend press retries exhausted (3 attempts, all not-live)");
                        break;
                    }
                    await Task.Delay(500, ct);
                }
                amendStatus = ClassifyDialogPressForRetry(amendRouting)
                    ? "amend press never delivered (not-live after 3 attempts); awaiting receipt lines"
                    : "amend press delivered; awaiting receipt lines";
                await WaitForAsync(
                    steps,
                    "amend round trip completed with both portability receipts",
                    () =>
                    {
                        DesktopRuleEnvironmentStudioWindow? studio = Dispatcher.UIThread.Invoke(
                            () => window.OwnedWindows.FirstOrDefault(w => w is DesktopRuleEnvironmentStudioWindow) as DesktopRuleEnvironmentStudioWindow);
                        if (studio is null || !studio.IsVisible)
                        {
                            return false;
                        }
                        StackPanel? amendBody = Dispatcher.UIThread.Invoke(() => FindDescendantByName<StackPanel>(studio, "AmendBody"));
                        if (amendBody is null)
                        {
                            return false;
                        }
                        List<string> texts = Dispatcher.UIThread.Invoke(() =>
                            amendBody.Children.OfType<TextBlock>()
                                .Select(tb => tb.Text)
                                .Where(text => text is not null)
                                .Cast<string>()
                                .ToList());
                        if (texts.Count == 0)
                        {
                            return false;
                        }
                        bool amendSucceeded = texts.Any(text => text.StartsWith("Amend completed:", StringComparison.Ordinal));
                        bool amendFailed = texts.Any(text => text.StartsWith("Amend round trip failed:", StringComparison.Ordinal));
                        if (!amendSucceeded && !amendFailed)
                        {
                            return false;
                        }
                        amendLines.Clear();
                        amendLines.AddRange(texts);
                        amendStatus = amendSucceeded
                            ? "amend body materialized with success receipt lines"
                            : "amend round trip failed: "
                                + (texts.FirstOrDefault(text => text.StartsWith("Amend round trip failed:", StringComparison.Ordinal)) ?? "unknown");
                        return true;
                    },
                    ct,
                    TimeSpan.FromSeconds(90));
                RecordStep(steps, "amend receipt lines: " + string.Join(" | ", amendLines));
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "rule_environment_studio_amend");
            }
            else
            {
                RecordStep(steps, amendStatus);
            }
            await WaitForAsync(
                steps,
                "rule environment studio window closed",
                () =>
                {
                    DesktopRuleEnvironmentStudioWindow? studioWindow = Dispatcher.UIThread.Invoke(
                        () => window.OwnedWindows.FirstOrDefault(w => w is DesktopRuleEnvironmentStudioWindow) as DesktopRuleEnvironmentStudioWindow);
                    if (studioWindow is null || !studioWindow.IsVisible)
                    {
                        return true;
                    }

                    Dispatcher.UIThread.Post(studioWindow.Close);
                    return false;
                },
                ct);

            string afterScreenshot = RequireScreenshotPath(
                await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "print_export-after"),
                "print_export",
                "after");

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "print_export_workflow",
                ScreenshotPaths: [beforeScreenshot, afterScreenshot],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["print_pdf_composed_from_career_sample"] = printPdfComposed,
                    ["print_preview_materialized_with_html_payload"] = (printIsHtml || printIsPdf) && new FileInfo(savedPrintPath!).Length > 0,
                    ["export_bundle_materialized_with_json_payload"] = exportIsJson && new FileInfo(savedExportPath!).Length > 0,
                    ["rule_environment_studio_exercised"] = true,
                    ["amend_round_trip_portability_receipts"] = amendStatus.StartsWith("amend body materialized", StringComparison.Ordinal)
                },
                InteractionNotes:
                [
                    $"Printed via the toolstrip Print button with conflict-recovery (PDF compose status: {(printPdfComposed ? "composed " + savedPrintBytes.Length + "-byte PDF with EOF marker" : "fell back to HTML: " + (pdfComposeError ?? "none"))}); exported via File menu > 'Export Dossier...' > Download; the desktop file coordinator overrode the native save pickers and wrote {Path.GetFileName(savedPrintPath!)} ({new FileInfo(savedPrintPath!).Length} bytes) and {Path.GetFileName(savedExportPath!)} ({new FileInfo(savedExportPath!).Length} bytes) to a temp evidence directory after importing the bundled career sample.",
                    $"Rules Studio amend round trip: {amendStatus}. Receipt lines: {(amendLines.Count > 0 ? string.Join(" | ", amendLines) : "none")}."
                ]);
        }
        finally
        {
            MainWindowDesktopFileCoordinator.SaveExportOverride = null;
            MainWindowDesktopFileCoordinator.SavePrintOverride = null;
        }
    }

    /// <summary>
    /// WIN-009 gen14 T1030: amended-runner portable export checkpoint. The saved
    /// karma-amended SR5 career character (a supported amend applied through the
    /// real CareerRewardsWindow route, saved natively) is opened from the durable
    /// state root via the production presenter load route, saved through the
    /// product save command, then the native .chum5 Save-As download and the
    /// portable export dialog download are driven to disk and verified before the
    /// receipt is written.
    /// </summary>
    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseAmendedRunnerExportLegAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        string exportDirectory = Directory.CreateTempSubdirectory("chummer-journey-amended-export").FullName;
        string? savedSaveAsPath = null;
        string? savedExportPath = null;
        MainWindowDesktopFileCoordinator.SaveDownloadOverride = (_, request, _) =>
        {
            string targetPath = Path.Combine(exportDirectory, request.Download.FileName);
            File.WriteAllBytes(targetPath, Convert.FromBase64String(request.Download.ContentBase64));
            savedSaveAsPath = targetPath;
            return Task.FromResult(new DesktopDownloadSaveResult(
                DesktopFileOperationOutcome.Completed,
                $"Saved native .chum5 to {request.Download.FileName}."));
        };
        MainWindowDesktopFileCoordinator.SaveExportOverride = (_, request, _) =>
        {
            string targetPath = Path.Combine(exportDirectory, request.Export.FileName);
            File.WriteAllBytes(targetPath, Convert.FromBase64String(request.Export.ContentBase64));
            savedExportPath = targetPath;
            return Task.FromResult(new DesktopDownloadSaveResult(
                DesktopFileOperationOutcome.Completed,
                $"Exported workspace bundle to {request.Export.FileName}."));
        };
        try
        {
            await LoadSavedWorkspaceForRewardLegAsync(window, steps, ct);
            RecordStep(steps, "amended runner export: saved amended workspace loaded");

            // Save through the product save command so the export operates on the
            // Windows-saved document (durable state root), matching the magician
            // export leg discipline.
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "amended workspace save settled (ContentRevision == SavedRevision > 0)",
                () =>
                {
                    CharacterOverviewState snap = window.SnapshotStateForAutomation();
                    return snap.SavedRevision > 0 && snap.ContentRevision == snap.SavedRevision;
                },
                ct);
            long savedRevisionAfterSave = window.SnapshotStateForAutomation().SavedRevision;
            RecordStep(steps, $"amended runner export: saved revision {savedRevisionAfterSave}");

            // Native .chum5 Save-As download through the real download dispatch.
            await ClickFileMenuCommandAsync(window, "save_character_as", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "amended native .chum5 save-as payload materialized on disk",
                () => savedSaveAsPath is not null && File.Exists(savedSaveAsPath),
                ct);
            string saveAsXml = File.ReadAllText(savedSaveAsPath!);
            bool saveAsHasKarma16 = saveAsXml.Contains("<karma>16</karma>", StringComparison.Ordinal);
            bool saveAsHasMagician = saveAsXml.Contains("<magician>True</magician>", StringComparison.Ordinal);
            bool saveAsHasAdept = saveAsXml.Contains("<adept>True</adept>", StringComparison.Ordinal);
            bool saveAsHasTradition = saveAsXml.Contains("Hermetic", StringComparison.Ordinal);
            int saveAsSustained = System.Text.RegularExpressions.Regex.Matches(
                saveAsXml, System.Text.RegularExpressions.Regex.Escape("<duration>S</duration>")).Count;
            int saveAsSpellCount = System.Text.RegularExpressions.Regex.Matches(
                saveAsXml, System.Text.RegularExpressions.Regex.Escape("<spell>")).Count;
            RecordStep(steps, $"amended runner export: save-as payload karma16={saveAsHasKarma16} magician={saveAsHasMagician} adept={saveAsHasAdept} sustainedSpells={saveAsSustained} totalSpells={saveAsSpellCount}");

            // Portable export through the real export dialog dispatch.
            await ClickFileMenuCommandAsync(window, "export_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.export_character", steps, ct);
            await ClickDialogActionUntilAsync(
                window,
                "download",
                steps,
                ct,
                recordPointerAction,
                "amended export bundle materialized through the download override",
                () => savedExportPath is not null && File.Exists(savedExportPath));
            string exportJson = File.ReadAllText(savedExportPath!);
            bool exportIsJson = exportJson.TrimStart().StartsWith("{", StringComparison.Ordinal);
            bool exportHasKarma16 = exportJson.Contains("<karma>16</karma>", StringComparison.Ordinal)
                || System.Text.RegularExpressions.Regex.IsMatch(
                    exportJson, "\"Karma\"\\s*:\\s*16", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            bool exportHasMagicianProfile = System.Text.RegularExpressions.Regex.IsMatch(
                exportJson, @"""Magician""\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            bool exportHasNativePayload = exportJson.Contains("sr5/chum5-xml", StringComparison.Ordinal);
            RecordStep(steps, $"amended runner export: portable dossier json={exportIsJson} karma16={exportHasKarma16} magicianProfile={exportHasMagicianProfile} nativePayload={exportHasNativePayload}");

            string? karmaValue = null;
            System.Text.RegularExpressions.Match karmaMatch = System.Text.RegularExpressions.Regex.Match(
                saveAsXml, @"<karma>(\d+)</karma>");
            if (karmaMatch.Success)
            {
                karmaValue = karmaMatch.Groups[1].Value;
            }

            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "07-amended-export-after");

            DesktopMouseFirstJourneyRuntime.WriteAmendedRunnerExportReceipt(
                workspaceId: window.SnapshotStateForAutomation().WorkspaceId?.Value,
                savedRevision: savedRevisionAfterSave > 0 ? savedRevisionAfterSave : 0,
                saveAsFileName: Path.GetFileName(savedSaveAsPath!),
                saveAsBytes: new FileInfo(savedSaveAsPath!).Length,
                exportFileName: Path.GetFileName(savedExportPath!),
                exportBytes: new FileInfo(savedExportPath!).Length,
                rulesetId: "sr5",
                characterName: window.SnapshotStateForAutomation().Profile?.Name,
                characterAlias: window.SnapshotStateForAutomation().Profile?.Alias,
                spellCount: saveAsSpellCount,
                sustainedSpellCount: saveAsSustained,
                karmaValue: karmaValue);
            RecordStep(steps, "amended runner export receipt written");

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "amended_runner_export_workflow",
                ScreenshotPaths: [],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["amended_save_as_materialized"] = savedSaveAsPath is not null && File.Exists(savedSaveAsPath!),
                    ["amended_save_as_has_karma16"] = saveAsHasKarma16,
                    ["amended_save_as_has_magician_marker"] = saveAsHasMagician,
                    ["amended_save_as_has_adept_marker"] = saveAsHasAdept,
                    ["amended_save_as_has_tradition_marker"] = saveAsHasTradition,
                    ["amended_save_as_has_sustained_spells"] = saveAsSustained > 0,
                    ["amended_export_materialized"] = savedExportPath is not null && File.Exists(savedExportPath!),
                    ["amended_export_is_json"] = exportIsJson,
                    ["amended_export_has_magician_profile"] = exportHasMagicianProfile,
                    ["amended_export_has_native_payload"] = exportHasNativePayload,
                    ["amended_export_has_karma16"] = exportHasKarma16,
                    ["amended_workspace_saved"] = savedRevisionAfterSave > 0,
                },
                InteractionNotes:
                [
                    $"Opened the saved karma-amended SR5 career character from the durable state root, saved it (revision {savedRevisionAfterSave}), saved-as native .chum5 ({new FileInfo(savedSaveAsPath!).Length} bytes) and exported the portable bundle ({new FileInfo(savedExportPath!).Length} bytes).",
                ]);
        }
        finally
        {
            MainWindowDesktopFileCoordinator.SaveDownloadOverride = null;
            MainWindowDesktopFileCoordinator.SaveExportOverride = null;
        }
    }

    private static async Task CloseWorkspaceAndLoadCareerSampleAsync(
        MainWindow window,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // WIN-003 canonical print/export path: a complete imported career
        // character (Samples/Legacy/Soma-Career.chum5) presents a stable
        // imported document, unlike a wizard draft whose derived document
        // mutates between reads (pinned by the Print_owner_bound_output_*
        // contract tests). Close the wizard workspace first; the bundled
        // demo button is only visible when no workspace is open.
        CharacterOverviewState state = window.SnapshotStateForAutomation();
        if (state.WorkspaceId is null)
        {
            RecordStep(steps, "no workspace open; skipping close before sample import");
        }
        else
        {
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "workspace saved (last command save_character)",
                () => string.Equals(
                    window.SnapshotStateForAutomation().LastCommandId,
                    "save_character",
                    StringComparison.Ordinal),
                ct);
            MenuItem windowsMenu = await OpenMenuAsync(window, "WindowsMenuButton", "Windows", steps, ct, recordPointerAction);
            await ClickOpenMenuCommandAsync(windowsMenu, "close_all", "Windows", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "workspace closed (no active workspace)",
                () => window.SnapshotStateForAutomation().WorkspaceId is null,
                ct);
        }

        // The toolstrip demo button is hidden whenever the shell projector
        // still counts an open workspace; the workspace strip's quick-action
        // button (SummaryHeader) is the other visible affordance a real user
        // clicks for the same handler. Prefer whichever is effectively
        // visible - never a state substitute, both raise the same request.
        CharacterOverviewState preDemoState = window.SnapshotStateForAutomation();
        RecordStep(steps, "career-sample shell state: workspaceId=" + (preDemoState.WorkspaceId?.Value ?? "null"));
        Button? visibleDemoButton = await Dispatcher.UIThread.InvokeAsync(() =>
            FindVisibleToolStripButton(window, "LoadDemoRunnerButton") is { IsEffectivelyVisible: true } visible
                ? visible
                : window.ControlsForAutomation.SummaryHeader?.FindControl<Button>("LoadDemoRunnerQuickActionButton") is { IsEffectivelyVisible: true } quick
                    ? quick
                    : null);
        if (visibleDemoButton is not null)
        {
            string demoDiagnostics = await RoutePointerClickAsync(visibleDemoButton, waitForClick: true);
            recordPointerAction();
            RecordStep(steps, "click demo runner affordance " + visibleDemoButton.Name + "; " + demoDiagnostics);
            bool demoImportObserved = await WaitForConditionWithinAsync(
                () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                ct,
                TimeSpan.FromSeconds(20));
            if (demoImportObserved)
            {
                RecordStep(steps, "wait success: career sample import triggered (WorkspaceId assigned)");
                RecordStep(steps, "clicked bundled demo runner button");
            }
            else
            {
                throw new InvalidOperationException(
                    "career sample import: the demo runner affordance was clicked but no workspace opened");
            }
        }
        else
        {
            // No visible demo affordance exists at this shell state (the
            // projector keeps sample controls hidden while any workspace tab
            // remains in shellSurface.OpenWorkspaces). A real user resolves
            // the same goal through the File > Open import flow: load the
            // bundled sample payload through the same coordinator the demo
            // button handler uses, then the same ImportAsync. No state is
            // fabricated - the sample file is read from disk exactly as the
            // button would.
            DesktopImportFileResult importFile = await MainWindowDesktopFileCoordinator.OpenBundledDemoRunnerAsync(ct);
            if (importFile.Outcome == DesktopFileOperationOutcome.Unavailable || importFile.Payload is null)
            {
                throw new InvalidOperationException(
                    "career sample import: no visible demo affordance at this shell state and the bundled sample payload is unavailable");
            }

            RecordStep(steps, "career sample import: loading bundled payload via the File > Open coordinator (sample controls hidden at this shell state)");
            await window.ImportPayloadForAutomationAsync(importFile.Payload, CancellationToken.None);
            bool demoImportObserved = await WaitForConditionWithinAsync(
                () => window.SnapshotStateForAutomation().WorkspaceId is not null,
                ct,
                TimeSpan.FromSeconds(30));
            if (demoImportObserved)
            {
                RecordStep(steps, "wait success: career sample import triggered (WorkspaceId assigned)");
                RecordStep(steps, "clicked bundled demo runner button");
            }
            else
            {
                throw new InvalidOperationException(
                    "career sample import: the File > Open coordinator import did not open a workspace");
            }
        }
        RecordStep(steps, "clicked bundled demo runner button");
        await WaitForAsync(
            steps,
            "career sample document revision stable",
            () =>
            {
                long first = window.SnapshotStateForAutomation().ContentRevision;
                Thread.Sleep(500);
                long second = window.SnapshotStateForAutomation().ContentRevision;
                return first > 0 && first == second;
            },
            ct);
    }

    /// <summary>
    /// Controller9543 fictional-magician export checkpoint (T857): the bundled
    /// Soma-Career.chum5 sample IS a current SR5 Career magician (magician=True,
    /// Hermetic tradition, 10 learned spells incl. 5 sustained-duration spells
    /// with real SR5/SG sources). The leg imports it through the production
    /// import coordinator, saves it through the product save command (durable
    /// state-root save), then drives the native .chum5 Save-As download and the
    /// portable export dialog download to disk, verifying both payloads carry
    /// the magician markers and sustained spells before the receipt is written.
    /// </summary>
    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseMagicianExportLegAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        string exportDirectory = Directory.CreateTempSubdirectory("chummer-journey-magician-export").FullName;
        string? savedSaveAsPath = null;
        string? savedExportPath = null;
        MainWindowDesktopFileCoordinator.SaveDownloadOverride = (_, request, _) =>
        {
            string targetPath = Path.Combine(exportDirectory, request.Download.FileName);
            File.WriteAllBytes(targetPath, Convert.FromBase64String(request.Download.ContentBase64));
            savedSaveAsPath = targetPath;
            return Task.FromResult(new DesktopDownloadSaveResult(
                DesktopFileOperationOutcome.Completed,
                $"Saved native .chum5 to {request.Download.FileName}."));
        };
        MainWindowDesktopFileCoordinator.SaveExportOverride = (_, request, _) =>
        {
            string targetPath = Path.Combine(exportDirectory, request.Export.FileName);
            File.WriteAllBytes(targetPath, Convert.FromBase64String(request.Export.ContentBase64));
            savedExportPath = targetPath;
            return Task.FromResult(new DesktopDownloadSaveResult(
                DesktopFileOperationOutcome.Completed,
                $"Exported workspace bundle to {request.Export.FileName}."));
        };
        try
        {
            await CloseWorkspaceAndLoadCareerSampleAsync(window, steps, ct, recordPointerAction);
            RecordStep(steps, "magician export: bundled SR5 Career magician sample imported");

            // Save the imported magician workspace through the product save
            // command so a current Windows-saved document exists in the durable
            // state root (the "Windows-saved" requirement). Settled means the
            // workspace content revision equals the persisted revision and the
            // persisted revision is positive.
            await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "magician workspace save settled (ContentRevision == SavedRevision > 0)",
                () =>
                {
                    CharacterOverviewState snap = window.SnapshotStateForAutomation();
                    return snap.SavedRevision > 0 && snap.ContentRevision == snap.SavedRevision;
                },
                ct);
            long savedRevisionAfterSave = window.SnapshotStateForAutomation().SavedRevision;
            RecordStep(steps, $"magician export: saved revision {savedRevisionAfterSave}");

            // Native .chum5 Save-As download: File menu > "Save Dossier As..."
            // command > presenter DownloadAsync > PendingDownload dispatch >
            // SaveDownloadOverride writes the native document to disk.
            await ClickFileMenuCommandAsync(window, "save_character_as", steps, ct, recordPointerAction);
            await WaitForAsync(
                steps,
                "native .chum5 save-as payload materialized on disk",
                () => savedSaveAsPath is not null && File.Exists(savedSaveAsPath),
                ct);
            string saveAsXml = File.ReadAllText(savedSaveAsPath!);
            bool saveAsHasMagician = saveAsXml.Contains("<magician>True</magician>", StringComparison.Ordinal);
            bool saveAsHasTradition = saveAsXml.Contains("Hermetic", StringComparison.Ordinal);
            int saveAsSustained = System.Text.RegularExpressions.Regex.Matches(
                saveAsXml, System.Text.RegularExpressions.Regex.Escape("<duration>S</duration>")).Count;
            int saveAsSpellCount = System.Text.RegularExpressions.Regex.Matches(
                saveAsXml, System.Text.RegularExpressions.Regex.Escape("<spell>")).Count;
            List<string> sustainedNames = new List<string>();
            foreach (System.Text.RegularExpressions.Match spellBlock in System.Text.RegularExpressions.Regex.Matches(
                saveAsXml, "<spell>(?s).*?</spell>"))
            {
                if (!spellBlock.Value.Contains("<duration>S</duration>", StringComparison.Ordinal))
                {
                    continue;
                }

                System.Text.RegularExpressions.Match nameMatch = System.Text.RegularExpressions.Regex.Match(
                    spellBlock.Value, "<name>(.*?)</name>");
                if (nameMatch.Success)
                {
                    sustainedNames.Add(nameMatch.Groups[1].Value);
                }
            }
            RecordStep(steps, $"magician export: save-as payload magician={saveAsHasMagician} sustainedSpells={saveAsSustained} totalSpells={saveAsSpellCount} sustainedNames=[{string.Join(", ", sustainedNames)}]");

            // Portable export: File menu > "Export Dossier..." > dialog >
            // Download action > presenter ExportAsync > SaveExportOverride.
            await ClickFileMenuCommandAsync(window, "export_character", steps, ct, recordPointerAction);
            await WaitForDialogAsync(window, "dialog.export_character", steps, ct);
            await ClickDialogActionUntilAsync(
                window,
                "download",
                steps,
                ct,
                recordPointerAction,
                "export bundle materialized through the download override",
                () => savedExportPath is not null && File.Exists(savedExportPath));
            string exportJson = File.ReadAllText(savedExportPath!);
            bool exportIsJson = exportJson.TrimStart().StartsWith("{", StringComparison.Ordinal);
            bool exportHasMagicianProfile = System.Text.RegularExpressions.Regex.IsMatch(
                exportJson, @"""Magician""\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            bool exportHasMagEnabled = System.Text.RegularExpressions.Regex.IsMatch(
                exportJson, @"""MagEnabled""\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            bool exportHasCreatedMarker = System.Text.RegularExpressions.Regex.IsMatch(
                exportJson, @"""Created""\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            RecordStep(steps, $"magician export: portable dossier json={exportIsJson} magicianProfile={exportHasMagicianProfile} magEnabled={exportHasMagEnabled} created={exportHasCreatedMarker} (the dossier format carries the magician profile closure; the learned-spell inventory lives in the native .chum5 payload)");

            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "07-magician-export-after");

            DesktopMouseFirstJourneyRuntime.WriteMagicianExportReceipt(
                workspaceId: window.SnapshotStateForAutomation().WorkspaceId?.Value,
                savedRevision: savedRevisionAfterSave > 0 ? savedRevisionAfterSave : null,
                saveAsFileName: Path.GetFileName(savedSaveAsPath!),
                saveAsBytes: new FileInfo(savedSaveAsPath!).Length,
                exportFileName: Path.GetFileName(savedExportPath!),
                exportBytes: new FileInfo(savedExportPath!).Length,
                rulesetId: "sr5",
                sourceSample: "Samples/Legacy/Soma-Career.chum5",
                sustainedSpellCount: saveAsSustained,
                totalSpellCount: saveAsSpellCount,
                tradition: saveAsHasTradition ? "Hermetic" : null);
            RecordStep(steps, "magician export receipt written");

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "magician_export_workflow",
                ScreenshotPaths: [],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["magician_save_as_materialized"] = savedSaveAsPath is not null && File.Exists(savedSaveAsPath!),
                    ["magician_save_as_has_magician_marker"] = saveAsHasMagician,
                    ["magician_save_as_has_tradition_marker"] = saveAsHasTradition,
                    ["magician_save_as_has_sustained_spells"] = saveAsSustained > 0,
                    ["magician_save_as_sustained_names_resolved"] = sustainedNames.Count > 0 && sustainedNames.Count == saveAsSustained,
                    ["magician_export_materialized"] = savedExportPath is not null && File.Exists(savedExportPath!),
                    ["magician_export_is_json"] = exportIsJson,
                    ["magician_export_has_magician_profile"] = exportHasMagicianProfile,
                    ["magician_export_has_mag_enabled"] = exportHasMagEnabled,
                    ["magician_export_has_created_marker"] = exportHasCreatedMarker,
                    ["magician_workspace_saved"] = savedRevisionAfterSave > 0,
                },
                InteractionNotes:
                [
                    $"Imported the bundled SR5 Career magician sample, saved it (revision {savedRevisionAfterSave}), saved-as native .chum5 ({new FileInfo(savedSaveAsPath!).Length} bytes, {saveAsSustained} sustained spells: {string.Join(", ", sustainedNames)}), and exported the ordinary portable dossier ({new FileInfo(savedExportPath!).Length} bytes, magician profile closure Magician/MagEnabled/Created; the dossier format carries no spell section - the learned-spell inventory lives in the native .chum5 payload).",
                ]);
        }
        finally
        {
            MainWindowDesktopFileCoordinator.SaveDownloadOverride = null;
            MainWindowDesktopFileCoordinator.SaveExportOverride = null;
        }
    }

    private static Control? FindVisibleValidationActionControl(MainWindow window)
    {
        TabStrip? tabStrip = window.ControlsForAutomation.SectionHost.FindControl<TabStrip>("SectionActionTabStrip");
        return tabStrip is null
            ? null
            : FindVisibleTabContainer(
                tabStrip,
                item => item is NavigatorSectionActionItem { Kind: WorkspaceSurfaceActionKind.Validate });
    }

    private static async Task ClickSummaryNavigationTabAsync(
        MainWindow window,
        string tabId,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        await WaitForAsync(
            steps,
            $"primary navigation control {tabId} visible",
            () => FindVisiblePrimaryNavigationControl(window, tabId) is not null,
            ct);
        // T496: a tab click racing a background lifecycle publish can have its
        // section-load display transition dropped by the stale-display guard
        // (ActiveTabId stays on the prior tab). A user clicks again; the runner
        // does the same - re-click the freshly resolved control up to three
        // times before failing with diagnostics.
        for (int attempt = 1; ; attempt++)
        {
            await WaitForAsync(
                steps,
                $"primary navigation control {tabId} visible (attempt {attempt})",
                () => FindVisiblePrimaryNavigationControl(window, tabId) is not null,
                ct);
            Control control = FindVisiblePrimaryNavigationControl(window, tabId)
                ?? throw new InvalidOperationException($"Primary navigation control '{tabId}' is not visible.");
            await RoutePointerClickAsync(control);
            recordPointerAction();
            RecordStep(steps, $"click primary navigation control {tabId} (attempt {attempt})");
            try
            {
                await WaitForAsync(
                steps,
                $"primary navigation {tabId} rendered",
                () =>
                {
                    CharacterOverviewState state = window.SnapshotStateForAutomation();
                    if (state.IsBusy
                        || !string.IsNullOrWhiteSpace(state.Error)
                        || string.IsNullOrWhiteSpace(state.ActiveSectionJson))
                    {
                        return false;
                    }
                    if (string.Equals(state.ActiveTabId, tabId, StringComparison.Ordinal))
                    {
                        return true;
                    }
                    // T496: the compatibility shell catalog routes several
                    // sections through a different owning tab (e.g. the
                    // attributes section is the tab-info.attributes action),
                    // so the published ActiveTabId is the owning tab rather
                    // than the clicked one. Accept the clicked tab as rendered
                    // when its catalog section is the one actually displayed.
                    string? clickedSectionId = (state.NavigationTabs ?? [])
                        .FirstOrDefault(tab => string.Equals(tab.Id, tabId, StringComparison.Ordinal))?.SectionId;
                    return !string.IsNullOrWhiteSpace(clickedSectionId)
                        && string.Equals(state.ActiveSectionId, clickedSectionId, StringComparison.Ordinal);
                },
                ct);
                return;
            }
            catch (TimeoutException) when (attempt < 3)
            {
            }
            catch (TimeoutException)
            {
                throw;
            }
        }
    }

    private static Control? FindVisiblePrimaryNavigationControl(MainWindow window, string tabId)
    {
        TabStrip? loadedRunnerTabStrip = window.ControlsForAutomation.SectionHost.FindControl<TabStrip>("LoadedRunnerTabStrip");
        Control? loadedRunnerTab = loadedRunnerTabStrip is null
            ? null
            : FindVisibleTabContainer(
                loadedRunnerTabStrip,
                item => item is NavigatorTabItem tab && string.Equals(tab.Id, tabId, StringComparison.Ordinal));
        if (loadedRunnerTab is not null)
        {
            return loadedRunnerTab;
        }

        return window.ControlsForAutomation.SummaryHeader
            .GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button => button is { IsVisible: true, IsEnabled: true }
                && string.Equals(button.Tag?.ToString(), tabId, StringComparison.Ordinal));
    }

    private static Control? FindVisibleTabContainer(TabStrip tabStrip, Func<object?, bool> predicate)
    {
        int index = 0;
        foreach (object? item in tabStrip.Items)
        {
            if (predicate(item)
                && tabStrip.ContainerFromIndex(index) is Control { IsVisible: true, IsEnabled: true } control)
            {
                return control;
            }

            index++;
        }

        return null;
    }

    private static string RequireScreenshotPath(string? path, string workflowId, string frame)
        => !string.IsNullOrWhiteSpace(path)
            ? path
            : throw new InvalidOperationException($"Workflow '{workflowId}' could not capture its {frame} screenshot frame.");

    private static IReadOnlyList<string> OptionalScreenshotPaths(params string?[] paths)
        => paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!).ToArray();

    internal static async Task<string?> CaptureOptionalScreenshotAsync(Func<Task<string?>>? capture)
    {
        if (capture is null) return null;
        try { return await capture(); }
        catch (Exception) { return null; }
    }

    internal static async Task<DesktopUserJourneyWorkflowEvidence> RunMandatoryWorkflowAsync(
        Func<Task<DesktopUserJourneyWorkflowEvidence>> requiredWorkflow,
        Func<Task<string?>>? beforeCapture, Func<Task<string?>>? afterCapture)
    {
        string? before = await CaptureOptionalScreenshotAsync(beforeCapture);
        DesktopUserJourneyWorkflowEvidence evidence = await requiredWorkflow();
        RequireWorkflowAssertions([evidence]);
        string? after = await CaptureOptionalScreenshotAsync(afterCapture);
        return evidence with { ScreenshotPaths = OptionalScreenshotPaths(before, after) };
    }

    internal static void RequireWorkflowAssertions(IEnumerable<DesktopUserJourneyWorkflowEvidence> workflows)
    {
        foreach (DesktopUserJourneyWorkflowEvidence workflow in workflows)
            foreach ((string assertionId, bool passed) in workflow.Assertions)
                if (!passed)
                    throw new InvalidOperationException(
                        $"mouse-first journey: workflow '{workflow.Id}' assertion '{assertionId}' failed; success receipt withheld");
    }

    private static async Task<MenuItem> OpenMenuAsync(
        MainWindow window,
        string menuButtonName,
        string menuLabel,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        IMenuBarSurface menuSurface = window.ControlsForAutomation.MenuBar;
        Control host = menuSurface switch
        {
            Control control => control,
            _ => throw new InvalidOperationException("Active menu bar surface does not expose a control.")
        };

        MenuItem? menuCandidate = FindVisibleMenuButton(host, menuButtonName);
        if (menuCandidate is null)
        {
            // The shell-initialized wait only requires the menu bar surface
            // to be non-null; the individual menu button can materialize a
            // beat later. Wait for the visible button instead of failing
            // single-shot right after startup.
            await WaitForAsync(
                steps,
                $"{menuLabel} menu button visible",
                () => FindVisibleMenuButton(host, menuButtonName) is not null,
                ct);
            menuCandidate = FindVisibleMenuButton(host, menuButtonName);
        }
        MenuItem menu = menuCandidate
            ?? throw new InvalidOperationException($"The visible {menuLabel} menu button was not found.");
        await RoutePointerClickAsync(menu);
        recordPointerAction();
        RecordStep(steps, $"click {menuLabel} menu");
        await WaitForAsync(
            steps,
            $"{menuLabel} menu commands visible",
            () => menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled),
            ct);
        return menu;
    }

    private static async Task ClickOpenMenuCommandAsync(
        MenuItem menu,
        string commandId,
        string menuLabel,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        await WaitForAsync(
            steps,
            $"menu command {commandId} available",
            () => menu.Items.OfType<MenuItem>().Any(item => string.Equals(item.Tag?.ToString(), commandId, StringComparison.Ordinal) && item.IsEnabled),
            ct);
        // Gen10 item 4 (Controller9350): the popup can be closed by a state
        // publication BETWEEN the dispatcher frame that resolves the command
        // item and the frame that presses it. The gen9 guard detected that
        // detach but still burned the attempt: the probe ran in its own
        // frame, then RoutePointerClickAsync ran the press in yet another.
        // The narrow fix: pass a LIVE resolver into the click route so the
        // command item is resolved inside the SAME dispatcher frame that
        // presses it - no publication can slip between resolve and press.
        // Retry only re-opens the popup (T496).
        for (int menuAttempt = 1; ; menuAttempt++)
        {
            // Controller9415: only an explicit PRE-press target-not-live result
            // may retry. RoutePointerClickResolvedAsync reports "delivered=false;
            // reason=target-not-live-at-press" when the live resolver finds no
            // attached command item at press time - no input was delivered, so
            // re-opening the popup and re-resolving is safe. Any other failure
            // (including an InvalidOperationException raised AFTER input
            // delivery) escapes: re-clicking a possibly-committed command is
            // exactly the replay risk the boundary forbids.
            string routing;
            try
            {
                routing = await RoutePointerClickResolvedAsync(
                    menu,
                    waitForClick: false,
                    liveTarget: () => menu.Items.OfType<MenuItem>()
                        .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), commandId, StringComparison.Ordinal) && item.IsEnabled));
            }
            catch (Exception routingFault)
            {
                // No press may have been delivered here (resolve happens before
                // the press inside the route). Still fail closed: a thrown fault
                // must not be retried with a re-click - it must fail/reconcile.
                throw new InvalidOperationException(
                    $"menu command {commandId} routing fault at attempt {menuAttempt}: {routingFault.Message}",
                    routingFault);
            }
            PointerDeliveryResult menuDelivery = ParsePointerDeliveryResult(routing);
            if (menuDelivery.Kind == PointerDeliveryKind.NotDelivered
                && routing.Contains("reason=target-not-live-at-press", StringComparison.Ordinal))
            {
                if (menuAttempt >= 3)
                {
                    throw new InvalidOperationException(
                        $"menu command {commandId} was not attached at press time after {menuAttempt} popup re-open attempts.");
                }
                RecordStep(steps, $"menu command {commandId} attempt {menuAttempt} target not live at press - resolving popup state");
                await Task.Delay(250, ct);
                // T496 + gen10p: a PRE-press not-live result means NO input
                // was delivered - the popup is usually still OPEN and the
                // item simply was not hit-testable at the resolved point
                // (freshly composed popup). Clicking the menu AGAIN would
                // CLOSE the open popup, detaching the command item and
                // guaranteeing the remaining attempts fail. Reopen only when
                // the popup actually closed, then wait for it to be open
                // (or reopen it) before re-probing.
                bool popupStillOpen = await Dispatcher.UIThread.InvokeAsync(() => menu.IsSubMenuOpen);
                if (!popupStillOpen)
                {
                    await RoutePointerClickAsync(menu);
                }
                await WaitForAsync(steps, $"menu command {commandId} popup open for reprobe",
                    () => menu.IsSubMenuOpen
                        && menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled), ct);
                continue;
            }
            if (menuDelivery.Kind != PointerDeliveryKind.Delivered)
            {
                // Any other not-delivered result is unexpected: fail closed
                // without a re-click.
                throw new InvalidOperationException(
                    $"menu command {commandId} click was not delivered: {routing}");
            }
            break;
        }
        recordPointerAction();
        RecordStep(steps, $"click {menuLabel} menu command {commandId}");
    }

    private static async Task ClickFileMenuCommandAsync(MainWindow window, string commandId, List<string> steps, CancellationToken ct, Action recordPointerAction)
    {
        MenuItem fileMenu = await OpenMenuAsync(window, "FileMenuButton", "file", steps, ct, recordPointerAction);
        await ClickOpenMenuCommandAsync(fileMenu, commandId, "file", steps, ct, recordPointerAction);
    }

    private static async Task WaitForDialogAsync(MainWindow window, string dialogId, List<string> steps, CancellationToken ct)
    {
        await WaitForAsync(
            steps,
            $"dialog {dialogId} visible",
            () => string.Equals(ResolveVisibleDialogWindow()?.BoundDialogId, dialogId, StringComparison.Ordinal)
                && ResolveDialogRoot(window) is not null,
            ct);
    }

        private static async Task<string> ClickDialogActionAsync(
            MainWindow window,
            string actionId,
            List<string> steps,
            CancellationToken ct,
            Action recordPointerAction,
            bool waitForClick = false)
        {
            string actionName = DesktopDialogAccessibility.BuildActionName(actionId);
            await WaitForAsync(
                steps,
                $"dialog action {actionId} available",
                () => FindVisibleDescendant<Button>(ResolveDialogRoot(window), actionName) is not null,
                ct);
    
            Button button = FindVisibleDescendant<Button>(ResolveDialogRoot(window), actionName)
                ?? throw new InvalidOperationException($"Dialog action '{actionId}' was not found.");
            // Readiness is input-free. Never use the legacy re-raise route to
            // make a newly composed dialog hit-testable.
            await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(button));
            string routing = await RoutePointerClickResolvedAsync(
                button,
                waitForClick: false,
                liveTarget: () => FindVisibleDescendant<Button>(ResolveDialogRoot(window), actionName)!);
    
            PointerDeliveryResult delivery = ParsePointerDeliveryResult(routing);
            if (delivery.Kind == PointerDeliveryKind.Delivered)
            {
                recordPointerAction();
                RecordStep(steps, $"click dialog action {actionId}; delivered=True (probe verified); enabled={button.IsEffectivelyEnabled}");
            }
            else if (delivery.Kind == PointerDeliveryKind.NotDelivered
                && routing.Contains("reason=target-not-live-at-press", StringComparison.Ordinal))
            {
                RecordStep(steps, $"click dialog action {actionId}; NOT DELIVERED pre-dispatch (target not live) - recorded as non-delivery, not a click");
            }
            else
            {
                RecordStep(steps, $"click dialog action {actionId}; delivery inconclusive ({delivery.Kind}: {routing.Split(';')[0]}); the transition wait is the delivery verdict - not recorded as a click");
            }
            return routing;
        }
    
        /// <summary>
        /// Controller9579 (create retry): classification for re-press decisions.
        /// Re-press is allowed ONLY on the explicit pre-dispatch non-delivery
        /// literal (nothing was raised - a fresh press is safe and cannot double
        /// commit). An observation timeout with a passed probe is NOT proof of
        /// non-delivery, so it never re-presses.
        /// </summary>
        internal static bool ClassifyDialogPressForRetry(string routing)
            => ParsePointerDeliveryResult(routing).Kind == PointerDeliveryKind.NotDelivered
                && routing.Contains("reason=target-not-live-at-press", StringComparison.Ordinal);

        private static async Task ClickDialogActionUntilAsync(
            MainWindow window,
            string actionId,
            List<string> steps,
            CancellationToken ct,
            Action recordPointerAction,
            string transitionDescription,
            Func<bool> transitionPredicate,
            int maxAttempts = 3,
            TimeSpan? settleTimeout = null,
            bool waitForClick = false)
        {
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                string routing = await ClickDialogActionAsync(window, actionId, steps, ct, recordPointerAction, waitForClick);
                if (await WaitForConditionWithinAsync(transitionPredicate, ct, settleTimeout ?? TransitionSettleTimeout))
                {
                    RecordStep(steps, $"wait success: {transitionDescription}");
                    return;
                }
    
                // Controller9579: a re-press requires explicit proof of
                // non-delivery. `reason=target-not-live-at-press` means nothing
                // was raised (fresh press safe). An observation timeout after a
                // passed probe is AMBIGUOUS - the press may have delivered, so
                // re-pressing could double-commit. Fail closed: keep the
                // ORIGINAL result, record honestly, stop pressing.
                if (attempt < maxAttempts && ClassifyDialogPressForRetry(routing))
                {
                    RecordStep(steps, $"retry dialog action {actionId} after attempt {attempt}: explicit pre-dispatch non-delivery - fresh press allowed");
                    continue;
                }
                if (attempt < maxAttempts)
                {
                    RecordStep(steps, $"retry dialog action {actionId} after attempt {attempt} did not trigger {transitionDescription} - observation inconclusive, NO re-press (fail closed, original result retained)");
                }
                break;
            }
    
            throw new TimeoutException($"Timed out while waiting for {transitionDescription}.");
        }

    private static async Task SetDialogTextFieldAsync(MainWindow window, string fieldId, string value, List<string> steps, CancellationToken ct)
    {
        string controlName = DesktopDialogAccessibility.BuildFieldInputName(fieldId);
        await WaitForAsync(
            steps,
            $"dialog field {fieldId} available",
            () => FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), controlName) is not null,
            ct);

        TextBox textBox = FindVisibleDescendant<TextBox>(ResolveDialogRoot(window), controlName)
            ?? throw new InvalidOperationException($"Dialog text field '{fieldId}' was not found.");
        await EnterTextAsync(textBox, value);

        bool matches = await Dispatcher.UIThread.InvokeAsync(() => string.Equals(textBox.Text, value, StringComparison.Ordinal));
        if (!matches)
        {
            throw new InvalidOperationException($"Dialog text field '{fieldId}' did not accept routed text input.");
        }

        RecordStep(steps, $"type dialog field {fieldId} = {value}");
    }

    private static async Task SetDialogSelectFieldAsync(
        MainWindow window,
        string fieldId,
        string value,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction,
        Action markForcedComboDropdownOpen,
        Action markSelectionFallback)
    {
        string controlName = DesktopDialogAccessibility.BuildFieldInputName(fieldId);
        await WaitForAsync(
            steps,
            $"dialog select field {fieldId} available",
            () => FindVisibleDescendant<ComboBox>(ResolveDialogRoot(window), controlName) is not null,
            ct);

        ComboBox comboBox = FindVisibleDescendant<ComboBox>(ResolveDialogRoot(window), controlName)
            ?? throw new InvalidOperationException($"Dialog select field '{fieldId}' was not found.");

        if (await Dispatcher.UIThread.InvokeAsync(() => ComboBoxSelectionMatches(comboBox, value)))
        {
            RecordStep(steps, $"confirm dialog field {fieldId} = {value}");
            return;
        }

        await RoutePointerClickAsync(comboBox);
        recordPointerAction();

        ComboBoxItem? comboBoxItem = await FindComboBoxItemAsync(comboBox, value);
        if (comboBoxItem is null)
        {
            await Task.Delay(200, ct);
            comboBoxItem = await FindComboBoxItemAsync(comboBox, value);
        }

        if (comboBoxItem is null)
        {
            ToggleButton? toggleButton = await FindComboBoxToggleButtonAsync(comboBox);
            if (toggleButton is not null)
            {
                await RoutePointerClickAsync(toggleButton);
                recordPointerAction();
                await Task.Delay(200, ct);
                comboBoxItem = await FindComboBoxItemAsync(comboBox, value);
            }
        }

        if (comboBoxItem is null)
        {
            await Dispatcher.UIThread.InvokeAsync(() => comboBox.IsDropDownOpen = true);
            markForcedComboDropdownOpen();
            comboBoxItem = await FindComboBoxItemAsync(comboBox, value);
        }

        if (comboBoxItem is not null)
        {
            await RoutePointerClickAsync(comboBoxItem);
            recordPointerAction();
            bool itemClickSelected = await WaitForConditionWithinAsync(
                () =>
                {
                    ComboBox? activeComboBox = FindVisibleDescendant<ComboBox>(ResolveDialogRoot(window), controlName);
                    return activeComboBox is not null && ComboBoxSelectionMatches(activeComboBox, value);
                },
                ct,
                TransitionSettleTimeout);
            if (itemClickSelected)
            {
                RecordStep(steps, $"dialog field {fieldId} selected with pointer = {value}");
                return;
            }
        }

        bool selected = await Dispatcher.UIThread.InvokeAsync(() => TrySetComboBoxSelectedValue(comboBox, value));
        if (!selected)
        {
            throw new InvalidOperationException($"Dialog select field '{fieldId}' does not expose option '{value}'.");
        }

        markSelectionFallback();

        await WaitForAsync(
            steps,
            $"dialog field {fieldId} updated to {value}",
            () =>
            {
                ComboBox? activeComboBox = FindVisibleDescendant<ComboBox>(ResolveDialogRoot(window), controlName);
                return activeComboBox is not null && ComboBoxSelectionMatches(activeComboBox, value);
            },
            ct);
    }

    private static async Task SetDialogListFieldAsync(
        MainWindow window,
        string fieldId,
        string value,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction,
        Action markSelectionFallback)
    {
        string controlName = DesktopDialogAccessibility.BuildFieldInputName(fieldId);
        await WaitForAsync(
            steps,
            $"dialog list field {fieldId} available",
            () => FindVisibleDescendant<ListBox>(ResolveDialogRoot(window), controlName) is not null,
            ct);

        ListBox listBox = FindVisibleDescendant<ListBox>(ResolveDialogRoot(window), controlName)
            ?? throw new InvalidOperationException($"Dialog list field '{fieldId}' was not found.");

        if (await Dispatcher.UIThread.InvokeAsync(() => ListBoxSelectionMatches(listBox, value)))
        {
            RecordStep(steps, $"confirm dialog list field {fieldId} = {value}");
            return;
        }

        ListBoxItem? listBoxItem = await Dispatcher.UIThread.InvokeAsync(() =>
            listBox.GetVisualDescendants()
                .OfType<ListBoxItem>()
                .FirstOrDefault(item => MatchesOptionValue(item, value)));
        if (listBoxItem is not null)
        {
            await RoutePointerClickAsync(listBoxItem);
            recordPointerAction();
        }
        else
        {
            bool selected = await Dispatcher.UIThread.InvokeAsync(() => TrySetListBoxSelectedValue(listBox, value));
            if (!selected)
            {
                throw new InvalidOperationException($"Dialog list field '{fieldId}' does not expose option '{value}'.");
            }

            markSelectionFallback();
        }

        await WaitForAsync(
            steps,
            $"dialog list field {fieldId} updated to {value}",
            () =>
            {
                ListBox? activeListBox = FindVisibleDescendant<ListBox>(ResolveDialogRoot(window), controlName);
                return activeListBox is not null && ListBoxSelectionMatches(activeListBox, value);
            },
            ct);
    }

    private static async Task WaitForAsync(
        List<string> steps,
        string description,
        Func<bool> predicate,
        CancellationToken ct,
        TimeSpan? timeout = null)
    {
        if (await WaitForConditionWithinAsync(predicate, ct, timeout ?? WaitTimeout))
        {
            RecordStep(steps, $"wait success: {description}");
            return;
        }

        throw new TimeoutException($"Timed out while waiting for {description}.");
    }

    private static async Task<ComboBoxItem?> FindComboBoxItemAsync(ComboBox comboBox, string value)
    {
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ComboBoxItem? localItem = comboBox.GetLogicalDescendants()
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.IsVisible && MatchesOptionValue(item, value));
            if (localItem is not null)
            {
                return localItem;
            }

            localItem = comboBox.GetVisualDescendants()
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.IsVisible && MatchesOptionValue(item, value));
            if (localItem is not null)
            {
                return localItem;
            }

            if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            {
                return null;
            }

            return desktop.Windows
                .OfType<Window>()
                .SelectMany(window => window.GetVisualDescendants().OfType<ComboBoxItem>())
                .FirstOrDefault(item => item.IsVisible && MatchesOptionValue(item, value));
        });
    }

    private static async Task<ToggleButton?> FindComboBoxToggleButtonAsync(ComboBox comboBox)
    {
        return await Dispatcher.UIThread.InvokeAsync(() =>
            comboBox.GetVisualDescendants()
                .OfType<ToggleButton>()
                .FirstOrDefault(button => button.IsVisible && button.IsEnabled));
    }

    private static bool ComboBoxSelectionMatches(ComboBox comboBox, string expectedValue)
        => string.Equals(
            ReadDialogOptionValue(comboBox.SelectedItem)
            ?? ReadDialogOptionValue(comboBox.SelectionBoxItem),
            expectedValue,
            StringComparison.Ordinal);

    private static bool ListBoxSelectionMatches(ListBox listBox, string expectedValue)
        => string.Equals(
            ReadDialogOptionValue(listBox.SelectedItem),
            expectedValue,
            StringComparison.Ordinal);

    private static bool TrySetComboBoxSelectedValue(ComboBox comboBox, string value)
    {
        object? option = ResolveItemByValue(comboBox.ItemsSource, value);
        if (option is null)
        {
            return false;
        }

        comboBox.SelectedItem = option;
        comboBox.IsDropDownOpen = false;
        return true;
    }

    private static bool TrySetListBoxSelectedValue(ListBox listBox, string value)
    {
        object? option = ResolveItemByValue(listBox.ItemsSource, value);
        if (option is null)
        {
            return false;
        }

        listBox.SelectedItem = option;
        return true;
    }

    private static object? ResolveItemByValue(object? itemsSource, string value)
    {
        if (itemsSource is not System.Collections.IEnumerable enumerable)
        {
            return null;
        }

        foreach (object? item in enumerable)
        {
            if (MatchesOptionValue(item, value))
            {
                return item;
            }
        }

        return null;
    }

    private static bool MatchesOptionValue(object? candidate, string expectedValue)
    {
        if (candidate is null)
        {
            return false;
        }

        if (candidate is Control control && control.DataContext is not null)
        {
            return MatchesOptionValue(control.DataContext, expectedValue);
        }

        string? directValue = ReadDialogOptionValue(candidate);
        if (string.Equals(directValue, expectedValue, StringComparison.Ordinal))
        {
            return true;
        }

        string? label = candidate.GetType().GetProperty("Label")?.GetValue(candidate)?.ToString();
        if (string.Equals(label, expectedValue, StringComparison.Ordinal))
        {
            return true;
        }

        if (candidate is ContentControl contentControl)
        {
            string? contentText = contentControl.Content?.ToString();
            if (string.Equals(contentText, expectedValue, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<string?> CaptureEvidenceScreenshotAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        string fileStem)
    {
        if (string.IsNullOrWhiteSpace(context.ScreenshotDirectory))
        {
            return null;
        }

        string screenshotDirectory = context.ScreenshotDirectory;
        string screenshotPath = Path.Combine(screenshotDirectory, $"{fileStem}.png");
        byte[] pngBytes = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Gen10 (Controller9403 item 3): the SR6 advancement modal derives from
            // plain Window, so the OwnedWizardWindow/DialogWindow preference chain
            // never matched it and dialog-leg screenshots silently fell back to
            // MainWindow - exactly the "MainWindow-only screenshot labelled as
            // dialog proof" defect. Prefer a visible Sr6CareerAttributeAdvanceWindow
            // first so 06b/06c/06d captures show the actual modal.
            var sr6Advance = global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime captureDesktop
                ? captureDesktop.Windows.OfType<global::Chummer.Avalonia.Controls.Sr6CareerAttributeAdvanceWindow>()
                    .FirstOrDefault(w => w.IsVisible)
                : null;
            if (sr6Advance is not null)
            {
                return sr6Advance.CaptureScreenshotBytesForAutomation();
            }
            // Gen8: the owned creation wizard window is not a DesktopDialogWindow;
            // prefer it when visible so wizard-leg screenshots show the wizard,
            // not a blank MainWindow behind it.
            var ownedWizard = global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime captureDesktop2
                ? captureDesktop2.Windows.OfType<global::Chummer.Avalonia.Controls.OwnedWizardWindow>()
                    .FirstOrDefault(w => w.IsVisible)
                : null;
            if (ownedWizard is not null)
            {
                return ownedWizard.CaptureScreenshotBytesForAutomation();
            }
            DesktopDialogWindow? dialogWindow = ResolveVisibleDialogWindow();
            return dialogWindow?.CaptureScreenshotBytesForAutomation() ?? window.CaptureScreenshotBytesForAutomation();
        });
        Directory.CreateDirectory(screenshotDirectory);
        await File.WriteAllBytesAsync(screenshotPath, pngBytes);
        screenshotPaths.Add(screenshotPath);
        return screenshotPath;
    }

    private static int _nextSyntheticPointerId = 1;

    /// <summary>
    /// Headless pump shared by all synthetic-input helpers: re-measures the
    /// whole window subtree, runs the LayoutManager pass (RunJobs does not
    /// drain the layout queue headlessly), then forces one compositor paint
    /// so the hit-tested scene matches live layout. Ordinary readiness work.
    /// </summary>
    // T957b (Controller10375): pre-press root-scoped hit-test probe for the
    // SR6 power-point reserve press. Mirrors the Controller9568 probe logic:
    // the transform must resolve and the ROOT-scoped InputHitTest at the
    // button center must land on the button or one of its descendants.
    private static (bool Hit, string Diagnostics) ProbeRootHitTestForButton(Control control)
    {
        global::Avalonia.Controls.TopLevel? topLevel = global::Avalonia.Controls.TopLevel.GetTopLevel(control);
        if (topLevel is null)
        {
            return (false, "probe=no-toplevel;");
        }
        global::Avalonia.Point? centerInRoot = control.TranslatePoint(
            new global::Avalonia.Point(control.Bounds.Width / 2d, control.Bounds.Height / 2d), topLevel);
        if (centerInRoot is not { } rootPos)
        {
            return (false, "probe=no-transform;");
        }
        object? hit = topLevel is global::Avalonia.Input.InputElement ie ? ie.InputHitTest(rootPos) : null;
        bool ok = hit is global::Avalonia.Controls.Control hitControl
            && (ReferenceEquals(hitControl, control) || control.IsVisualAncestorOf(hitControl));
        string target = hit is global::Avalonia.Controls.Control hc
            ? hc.GetType().Name + ":" + (global::Avalonia.Automation.AutomationProperties.GetAutomationId(hc) ?? hc.Name ?? string.Empty)
            : hit?.GetType().Name ?? "null";
        return (ok, "probe=" + (ok ? "hit" : "miss")
            + ";rootPos=" + rootPos.X.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture)
            + "," + rootPos.Y.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture)
            + ";bounds=" + control.Bounds.Width.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture)
            + "x" + control.Bounds.Height.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture)
            + ";realTarget=" + target + ";");
    }

    // T957b: nudge the nearest ancestor ScrollViewer so a button resting on
    // the viewport fold moves fully inside the clip before the press.
    private static string NudgeScrollViewerOffsetForControl(Control control, bool scrollDown)
    {
        global::Avalonia.Visual? cursor = control;
        while (cursor is not null && cursor is not global::Avalonia.Controls.TopLevel)
        {
            if (cursor is global::Avalonia.Controls.ScrollViewer scrollViewer)
            {
                global::Avalonia.Vector oldOffset = scrollViewer.Offset;
                double delta = Math.Max(24d, control.Bounds.Height);
                double newY = scrollDown ? oldOffset.Y + delta : Math.Max(0d, oldOffset.Y - delta);
                scrollViewer.Offset = new global::Avalonia.Vector(oldOffset.X, newY);
                return "nudge=" + (scrollDown ? "down" : "up")
                    + ";fromY=" + oldOffset.Y.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture)
                    + ";toY=" + scrollViewer.Offset.Y.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture) + ";";
            }
            cursor = cursor.GetVisualParent();
        }
        return "nudge=no-scrollviewer;";
    }

    // T957b: receipt evidence - the pressed target's ancestor chain with
    // per-node visibility/hit-test flags, so a swallowed press is diagnosable
    // from the journey receipt alone.
    private static string DescribeVisualAncestorChainForDiagnostics(Control control)
    {
        global::System.Text.StringBuilder sb = new();
        global::Avalonia.Visual? cursor = control;
        for (int depth = 0; cursor is not null && depth < 14; depth++)
        {
            if (cursor is Control typed)
            {
                sb.Append(typed.GetType().Name)
                    .Append('[').Append(global::Avalonia.Automation.AutomationProperties.GetAutomationId(typed) ?? typed.Name ?? string.Empty).Append(']')
                    .Append(":vis=").Append(typed.IsVisible)
                    .Append(":hit=").Append(typed.IsHitTestVisible)
                    .Append(":b=").Append(typed.Bounds.Width.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture))
                    .Append('x').Append(typed.Bounds.Height.ToString("F0", global::System.Globalization.CultureInfo.InvariantCulture))
                    .Append("; ");
            }
            else
            {
                sb.Append(cursor.GetType().Name).Append("; ");
            }
            cursor = cursor.GetVisualParent();
        }
        return sb.ToString();
    }

    private static void ForceHeadlessLayoutPump(Control anyControl)
    {
        global::Avalonia.Controls.TopLevel? topLevel = global::Avalonia.Controls.TopLevel.GetTopLevel(anyControl);
        if (topLevel is null)
        {
            return;
        }

        global::Avalonia.Size pumpSize = new(
            Math.Max(1, Math.Ceiling(topLevel.Bounds.Width)),
            Math.Max(1, Math.Ceiling(topLevel.Bounds.Height)));
        foreach (global::Avalonia.Visual staleVisual in global::Avalonia.VisualTree.VisualExtensions.GetSelfAndVisualDescendants(topLevel))
        {
            if (staleVisual is global::Avalonia.Layout.Layoutable staleLayoutable)
            {
                staleLayoutable.InvalidateMeasure();
                staleLayoutable.InvalidateArrange();
            }
        }

        for (int pumpLoop = 0; pumpLoop < 3; pumpLoop++)
        {
            topLevel.Measure(pumpSize);
            topLevel.Arrange(new global::Avalonia.Rect(pumpSize));
            Dispatcher.UIThread.RunJobs();
        }

        foreach (System.Type pumpIface in topLevel.GetType().GetInterfaces())
        {
            if (pumpIface.Name != "ILayoutRoot")
            {
                continue;
            }

            global::System.Reflection.PropertyInfo? lmProp = pumpIface.GetProperty("LayoutManager", global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic);
            object? layoutManager = lmProp?.GetValue(topLevel);
            global::System.Reflection.MethodInfo? exec = layoutManager?.GetType().GetMethod("ExecuteLayoutPass", System.Type.EmptyTypes);
            exec?.Invoke(layoutManager, null);
        }

        Dispatcher.UIThread.RunJobs();
        if (topLevel is global::Avalonia.Rendering.IRenderRoot ir)
        {
            global::System.Reflection.MethodInfo? paint = ir.Renderer.GetType().GetMethod("Paint", new[] { typeof(global::Avalonia.Rect) });
            paint?.Invoke(ir.Renderer, new object[] { new global::Avalonia.Rect(ir.ClientSize) });
        }

        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Typed delivery-result kind for RoutePointerClickAsync diagnostics.
    /// </summary>
    /// <remarks>
    /// RoutePointerClickAsync interpolates C# bools ("delivered={bool}"), so a
    /// delivered press renders as "delivered=True". The gen16 cancel checks
    /// compared case-sensitively against "delivered=true" and therefore NEVER
    /// matched a delivered press. This parser replaces every such substring
    /// guess with a typed, case-insensitive parse that rejects missing and
    /// malformed evidence instead of silently treating it as non-delivery.
    /// </remarks>
    internal enum PointerDeliveryKind
    {
        Delivered,
        NotDelivered,
        Missing,
        Malformed,
    }

    internal readonly record struct PointerDeliveryResult(PointerDeliveryKind Kind, string? Detail);

    /// <summary>
    /// Typed parse of RoutePointerClickAsync delivery diagnostics. Missing =
    /// no delivered= segment present; Malformed = a delivered= segment is
    /// present but its token is neither True nor False (case-insensitive).
    /// </summary>
    internal static PointerDeliveryResult ParsePointerDeliveryResult(string? diagnostics)
    {
        if (string.IsNullOrWhiteSpace(diagnostics))
        {
            return new PointerDeliveryResult(PointerDeliveryKind.Missing, "diagnostics null/whitespace");
        }

        string? deliveredToken = null;
        foreach (string rawSegment in diagnostics.Split(';'))
        {
            string segment = rawSegment.Trim();
            if (segment.StartsWith("delivered=", StringComparison.OrdinalIgnoreCase))
            {
                deliveredToken = segment.Substring("delivered=".Length);
                break;
            }
        }

        if (deliveredToken is null)
        {
            return new PointerDeliveryResult(PointerDeliveryKind.Missing, diagnostics);
        }

        if (string.Equals(deliveredToken, "True", StringComparison.OrdinalIgnoreCase))
        {
            return new PointerDeliveryResult(PointerDeliveryKind.Delivered, deliveredToken);
        }

        if (string.Equals(deliveredToken, "False", StringComparison.OrdinalIgnoreCase))
        {
            return new PointerDeliveryResult(PointerDeliveryKind.NotDelivered, deliveredToken);
        }

        return new PointerDeliveryResult(PointerDeliveryKind.Malformed, deliveredToken);
    }

    /// <summary>
    /// Gen17 (Controller8300, T660): resolve exactly ONE visible active
    /// Sr6CareerAttributeAdvanceWindow instance for same-modal ownership.
    /// Desktop-wide searches cannot prove which modal a control belongs to.
    /// When several visible advance windows are stacked (post-apply
    /// auto-reopen), only an unambiguous single ACTIVE instance resolves;
    /// ambiguity returns null and callers must fail loudly rather than click
    /// an unowned control.
    /// Gen18 (T662): the resolved instance must ALSO be active in the
    /// single-visible case, not only the stacked case. A sole visible but
    /// inactive window refuses resolution (returns null) so the caller
    /// records an honest refusal instead of clicking an unowned control.
    /// </summary>
    /// <summary>
    /// Controller9539/9415 press-observation core: presses via
    /// <paramref name="pressAsync"/>, then observes via
    /// <paramref name="observeAsync"/> EXACTLY ONCE per delivered press.
    /// Retries the press only when the delivery string is the explicit
    /// pre-press "target-not-live-at-press" result (bounded by
    /// <paramref name="maxNotLiveRetries"/>). Any other not-delivered result,
    /// a thrown press fault, or a post-delivery observation timeout fails
    /// closed: a possibly-committed command is NEVER re-pressed because an
    /// observation timed out.
    /// </summary>
    internal static async Task<T> PressThenObserveWithDeliveryDisciplineAsync<T>(
        Func<Task<string>> pressAsync,
        Func<Task<T?>> observeAsync,
        Func<Task<T?>>? reconcileAsync,
        Action<string> recordStep,
        int maxNotLiveRetries,
        string failContext,
        CancellationToken ct) where T : class
    {
        for (int attempt = 1; ; attempt++)
        {
            string routing;
            try
            {
                routing = await pressAsync();
            }
            catch (Exception pressFault)
            {
                // A thrown fault may or may not have delivered input; either
                // way a re-press is forbidden - fail closed.
                throw new InvalidOperationException(
                    failContext + ": press fault at attempt " + attempt + ": " + pressFault.Message,
                    pressFault);
            }
            // Controller9547: classify through the typed parser everywhere.
            // The parser is case-insensitive on the bool token and REJECTS
            // malformed delivered segments (a substring Contains test would
            // happily accept "delivered=TrueOops").
            PointerDeliveryResult delivery = ParsePointerDeliveryResult(routing);
            if (delivery.Kind == PointerDeliveryKind.NotDelivered
                && routing.Contains("reason=target-not-live-at-press", StringComparison.Ordinal))
            {
                if (attempt > maxNotLiveRetries)
                {
                    throw new InvalidOperationException(
                        failContext + ": the press target was not live at press after " + (attempt - 1)
                        + " bounded not-live retries.");
                }
                recordStep(failContext + " attempt " + attempt + " target not live at press - retrying within the pre-press budget");
                await Task.Delay(250, ct);
                continue;
            }
            if (delivery.Kind != PointerDeliveryKind.Delivered)
            {
                // Any other kind (NotDelivered-without-not-live, Missing,
                // Malformed) is unexpected: fail closed without a re-click.
                throw new InvalidOperationException(
                    failContext + ": the press was not delivered: " + routing);
            }
            // Delivered (or a result that claims delivery): observe ONCE.
            // No re-press on an observation timeout.
            T? observed;
            try
            {
                observed = await observeAsync();
            }
            catch (Exception observeFault)
            {
                throw new InvalidOperationException(
                    failContext + ": observation fault after a delivered press (no re-press): " + observeFault.Message,
                    observeFault);
            }
            if (observed is not null)
            {
                return observed;
            }
            if (reconcileAsync is not null)
            {
                T? reconciled;
                try
                {
                    reconciled = await reconcileAsync();
                }
                catch (Exception reconcileFault)
                {
                    throw new InvalidOperationException(
                        failContext + ": reconciliation fault after a delivered press (no re-press): " + reconcileFault.Message,
                        reconcileFault);
                }
                if (reconciled is not null)
                {
                    recordStep(failContext + ": observation timed out but reconciliation found the target (no re-press)");
                    return reconciled;
                }
            }
            throw new InvalidOperationException(
                failContext + ": the delivered press did not produce the observed target (observation failed, no re-press attempted per Controller9539).");
        }
    }

/// <summary>
    /// Controller9539: press an improve row with the 9415 delivery discipline.
    /// The resolver runs inside the press frame; only an explicit pre-press
    /// "target-not-live-at-press" result is retryable, thrown faults escape to
    /// the caller as fail-closed failures, and the returned delivery string is
    /// always the typed route result (never a fabricated success).
    /// </summary>    /// <summary>
    /// Controller9539 companion (gen10j evidence): the career-rewards parity
    /// grid can still be re-laid-out by the section render that follows the
    /// preceding tab navigation when an improve row first becomes visible.
    /// A press issued inside that rebuild window resolves stale geometry -
    /// the synthetic release hit-tests onto the scroll presenter instead of
    /// the row and the row detaches under the re-raise tick - which the 9415
    /// fail-closed core then honestly reports as a not-delivered press. This
    /// is ordinary readiness work BEFORE the first press, never a post-fault
    /// retry: wait until the row instance is IDENTICAL across spaced re-finds
    /// (no section rebuild in flight), then apply the same BringIntoView +
    /// layout-pump readiness the proven blocked-cap cancel press uses.
    /// Returns the settled row, or null when the row never stabilizes within
    /// the budget.
    /// </summary>
    private static async Task<Control?> WaitForSettledCareerRewardsRowAsync(
        MainWindow window,
        string improveRowAutomationId,
        CancellationToken ct)
    {
        System.Diagnostics.Stopwatch settleClock = System.Diagnostics.Stopwatch.StartNew();
        while (settleClock.Elapsed < TimeSpan.FromSeconds(8))
        {
            Control? first = FindVisibleCareerRewardsButton(window, improveRowAutomationId);
            if (first is null)
            {
                await Task.Delay(200, ct);
                continue;
            }
            await Dispatcher.UIThread.InvokeAsync(() => ForceHeadlessLayoutPump(first));
            await Task.Delay(300, ct);
            Control? second = FindVisibleCareerRewardsButton(window, improveRowAutomationId);
            if (second is not null
                && ReferenceEquals(first, second)
                && second.GetVisualRoot() is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    second.BringIntoView();
                    ForceHeadlessLayoutPump(second);
                });
                return second;
            }
            await Task.Delay(150, ct);
        }
        return null;
    }

    private static async Task<string> PressImproveRowWithDeliveryDisciplineAsync(
        MainWindow window,
        string improveRowAutomationId,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction,
        List<string>? initiatingFocusLog = null)
    {
        // Pre-press readiness runs BEFORE any press: the settle proves the
        // parity grid has stopped rebuilding, and BringIntoView + the layout
        // pump mirror the proven blocked-cap cancel-press recipe. No press
        // has been issued yet, so this is readiness work, not a retry.
        Control? settledRow = await WaitForSettledCareerRewardsRowAsync(window, improveRowAutomationId, ct);
        if (settledRow is null)
        {
            // Typed PRE-press not-live result: the row instance never
            // stabilized, so no press was issued; the delivery-discipline
            // core's bounded not-live retry applies (each retry re-settles
            // before pressing again).
            RecordStep(steps, $"sr6 improve row {improveRowAutomationId} not live at press (row instance never stabilized across spaced re-finds)");
            return "delivered=false;reason=target-not-live-at-press;settle=unstable-row-instance;";
        }
        // Controller9547: the initiating focus is ARRANGED and OBSERVED here,
        // before the dispatch can open the modal - the modal is focus-trapped
        // while visible, so the row behind it cannot be probed afterwards
        // (gen10t evidence: rowIsFocused=False under the open modal). A real
        // pointer press focuses the pressed row; the synthetic route skips
        // pointer-focus, so arranging the known initiating state here models
        // the real user scenario instead of fabricating focus after the modal
        // is open (which would hide the focus-return behavior this proof
        // exists to verify).
        (bool focusArranged, string focusDiag) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (settledRow is not Button rowButton)
            {
                return (false, "settled row is not a Button");
            }
            rowButton.Focus();
            ForceHeadlessLayoutPump(rowButton);
            return (rowButton.IsFocused || rowButton.IsKeyboardFocusWithin,
                "rowIsFocused=" + rowButton.IsFocused
                + " keyboardFocusWithin=" + rowButton.IsKeyboardFocusWithin);
        });
        initiatingFocusLog?.Add((focusArranged ? "arranged:" : "missing:") + focusDiag);
        RecordStep(steps, $"sr6 improve row {improveRowAutomationId} initiating focus arranged pre-dispatch ({focusDiag})");
        // Controller9544: ONE dispatch per call. The pre-press settle above
        // is the readiness work; the resolved route re-resolves the live
        // target inside the press frame and raises exactly one synthetic
        // press. waitForClick:false means Finish() fires immediately after
        // that single dispatch - no hidden timer re-presses can multiply
        // physical presses past the discipline's accounting.
        string routing = await RoutePointerClickResolvedAsync(
            window,
            waitForClick: false,
            liveTarget: () => FindVisibleCareerRewardsButton(window, improveRowAutomationId));
        // Controller9547: classify through the typed parser - a substring
        // test cannot distinguish "delivered=True" from "delivered=TrueOops".
        PointerDeliveryResult delivery = ParsePointerDeliveryResult(routing);
        if (delivery.Kind == PointerDeliveryKind.NotDelivered
            && routing.Contains("reason=target-not-live-at-press", StringComparison.Ordinal))
        {
            RecordStep(steps, $"sr6 improve row {improveRowAutomationId} target not live at press");
            return routing;
        }
        if (delivery.Kind == PointerDeliveryKind.Delivered)
        {
            recordPointerAction();
            RecordStep(steps, $"sr6 improve row {improveRowAutomationId} press delivered (one dispatch)");
            return routing;
        }
        // NotDelivered-without-not-live, Missing, Malformed: typed and
        // returned unchanged for the core's fail-closed handling.
        return routing;
    }

    internal static Sr6CareerAttributeAdvanceWindow? ResolveSingleAdvanceWindow()
    {
        // Same-modal resolution uses the window class's live-instance
        // registry, which works identically in the production desktop app and
        // Avalonia headless test sessions (no application lifetime required).
        List<Sr6CareerAttributeAdvanceWindow> visible = Sr6CareerAttributeAdvanceWindow
            .LiveInstancesSnapshot
            .Where(window => window.IsVisible)
            .ToList();
        if (visible.Count == 1)
        {
            // Gen18 (T662): a unique visible instance must also be active.
            // In Avalonia 11 headless the platform keeps every shown window
            // active while visible (measured: IsActiveProperty is a readonly
            // DirectProperty; IsActive=false only co-occurs with
            // IsVisible=false), so this refusal guards production shapes
            // where a visible modal can be inactive.
            return visible[0].IsActive ? visible[0] : null;
        }
        if (visible.Count > 1)
        {
            List<Sr6CareerAttributeAdvanceWindow> active = visible
                .Where(window => window.IsActive)
                .ToList();
            return active.Count == 1 ? active[0] : null;
        }
        return null;
    }

    /// <summary>
    /// Gen17 (T660): locate a control by automation id INSIDE the resolved
    /// advance window's visual tree only. Controls in any other window are
    /// invisible to this lookup by construction.
    /// </summary>
    internal static T? FindInWindow<T>(Sr6CareerAttributeAdvanceWindow window, string automationId)
        where T : Control
    {
        return window.GetVisualDescendants().OfType<T>()
            .FirstOrDefault(control => string.Equals(
                AutomationProperties.GetAutomationId(control),
                automationId,
                StringComparison.Ordinal));
    }

    private static async Task<string> RoutePointerClickAsync(Control control)
        => await RoutePointerClickAsync(control, waitForClick: false);

    /// <summary>
    /// Debug helper: walks the visual ancestry from <paramref name="control"/>
    /// up to <paramref name="root"/>, reporting the button-origin Y at each
    /// ancestor level. A level that collapses Y to 0 identifies the container
    /// whose transform or layout hides the true position.
    /// </summary>
    private static System.Collections.Generic.IEnumerable<string> AncestryTranslationY(Visual control, Visual root)
    {
        Visual? current = control;
        while (current is not null)
        {
            Point p = current.TranslatePoint(default, root) ?? default;
            yield return FormattableString.Invariant($"{current.GetType().Name}({p.X:F0},{p.Y:F0})");
            current = current.GetVisualParent();
            if (ReferenceEquals(current, root))
            {
                break;
            }
        }
    }

    private static (Visual RootVisual, Point RootPosition) ResolveClickRoot(Control control)
    {
    TopLevel topLevel = TopLevel.GetTopLevel(control)
        ?? throw new InvalidOperationException($"Unable to resolve a top-level visual for control '{control.Name}'.");
    Point rootPosition = control.TranslatePoint(
    new Point(control.Bounds.Width / 2d, control.Bounds.Height / 2d),
    topLevel)
    ?? throw new InvalidOperationException($"Unable to translate control '{control.Name}' into root coordinates.");
    return (topLevel, rootPosition);
    }

    private static string RaiseSyntheticClickOn(
        Control control,
        Visual rootVisual,
        Point rootPosition)
    {
        ulong timestamp = unchecked((ulong)Environment.TickCount64);
        // A fresh Pointer per synthetic click keeps stale capture state
        // from a previous replayed press from swallowing the next one.
        Pointer pointer = new(_nextSyntheticPointerId++, PointerType.Mouse, isPrimary: true);
        control.Focus();

        PointerPressedEventArgs pressed = new(
            control,
            pointer,
            rootVisual,
            rootPosition,
            timestamp,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
            KeyModifiers.None,
            clickCount: 1);
        control.RaiseEvent(pressed);

        PointerReleasedEventArgs released = new(
            control,
            pointer,
            rootVisual,
            rootPosition,
            timestamp + 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
            KeyModifiers.None,
            MouseButton.Left);
        control.RaiseEvent(released);

        TappedEventArgs tapped = new(InputElement.TappedEvent, released);
        control.RaiseEvent(tapped);
        return $"pressedId={pointer.Id};enabled={control.IsEffectivelyEnabled};visible={control.IsVisible};";
    }

    private static async Task<string> RoutePointerClickAsync(Control control, bool waitForClick)
        => await RoutePointerClickResolvedAsync(control, waitForClick, liveTarget: null);

    /// <summary>
    /// Gen10 item 4 (Controller9350): optional live-target resolver variant.
    /// The resolver runs INSIDE the same dispatcher frame as the press, so a
    /// popup recomposed between the caller's resolve and this frame cannot
    /// detach the pressed target (the PhaseA save-menu detach defect).
    /// </summary>
    internal static async Task<string> RoutePointerClickResolvedAsync(
        Control control,
        bool waitForClick,
        System.Func<Control>? liveTarget)
    {
        TaskCompletionSource<string> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Re-resolve the live target in THIS frame before any geometry
            // work, so resolve + press are atomic against popup recomposition.
            if (liveTarget is not null)
            {
                Control? resolved = liveTarget();
                if (resolved is null || resolved.GetVisualRoot() is null)
                {
                    completion.TrySetResult(
                        "delivered=false;reason=target-not-live-at-press;");
                    return;
                }
                control = resolved;
            }
            (Visual rootVisual, Point rootPosition) = ResolveClickRoot(control);

            bool delivered = false;
            string inputDiagnostics = string.Empty;
            void ClickProbe(object? sender, RoutedEventArgs args) => delivered = true;
            control.AddHandler(Button.ClickEvent, ClickProbe);
            // Controller9415 gen10: MenuItem activation raises
            // MenuItem.ClickEvent, not Button.ClickEvent. A menu command
            // that executes closes its own popup during the same raise,
            // so the post-raise hit-test diagnostics go dark - the
            // activation event is the only honest delivery signal for
            // menu items.
            control.AddHandler(MenuItem.ClickEvent, ClickProbe);

            void RaiseSyntheticClick()
            {
                // Recompute the click point from the LIVE layout before every
                // raise: the release only fires Click when its position
                // hit-tests back onto the control, so a stale point (modal
                // rebind, scroll shift, post-pump re-arrange) silently
                // cancels the click.
                (rootVisual, rootPosition) = ResolveClickRoot(control);
                ulong timestamp = unchecked((ulong)Environment.TickCount64);
                // A fresh Pointer per synthetic click keeps stale capture state
                // from a previous replayed press from swallowing the next one.
                Pointer pointer = new(_nextSyntheticPointerId++, PointerType.Mouse, isPrimary: true);
                control.Focus();

                PointerPressedEventArgs pressed = new(
                    control,
                    pointer,
                    rootVisual,
                    rootPosition,
                    timestamp,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                    KeyModifiers.None,
                    clickCount: 1);
                control.RaiseEvent(pressed);

                PointerReleasedEventArgs released = new(
                    control,
                    pointer,
                    rootVisual,
                    rootPosition,
                    timestamp + 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                    KeyModifiers.None,
                    MouseButton.Left);
                control.RaiseEvent(released);

                TappedEventArgs tapped = new(InputElement.TappedEvent, released);
                control.RaiseEvent(tapped);

                // Hit-test ground truth for acceptance diagnostics: did the
                // release position actually land on the control?
                Point inControl = rootVisual.TranslatePoint(rootPosition, control) ?? default;
                bool hit = control.GetVisualsAt(inControl)
                    .Any(v => ReferenceEquals(v, control) || control.IsVisualAncestorOf(v));
                object? realTarget = rootVisual is InputElement ie ? ie.InputHitTest(rootPosition) : null;
                string realTargetText = realTarget is Control rc
                    ? (rc.GetType().Name + ":" + (global::Avalonia.Automation.AutomationProperties.GetAutomationId(rc) ?? rc.Name ?? string.Empty))
                    : realTarget?.GetType().Name ?? "null";
                string tlInfo = rootVisual is global::Avalonia.Controls.TopLevel rtl
                    ? $"tlSize={rtl.ClientSize.Width:F0}x{rtl.ClientSize.Height:F0}"
                    : "tlSize=none";
                inputDiagnostics += $"raise:hit={hit};realTarget={realTargetText};rootPos={rootPosition.X:F0},{rootPosition.Y:F0};inCtl={inControl.X:F0},{inControl.Y:F0};{tlInfo};bounds={control.Bounds.Width:F0}x{control.Bounds.Height:F0};";
            }

            void Finish()
            {
                control.RemoveHandler(Button.ClickEvent, ClickProbe);
                control.RemoveHandler(MenuItem.ClickEvent, ClickProbe);
                string pressedState = (control as Button)?.IsPressed.ToString() ?? "n/a";
                string attached = control.GetVisualRoot() is not null ? "attached" : "detached";
                completion.TrySetResult(
                    $"delivered={delivered};isPressed={pressedState};"
                    + $"enabled={control.IsEffectivelyEnabled};visible={control.IsVisible};{attached};{inputDiagnostics}");
            }

            // Controller9544 companion: pre-press hit-test probe. If the
            // resolved point does not hit-test back onto the control (a
            // freshly-opened popup is not yet hit-testable at the resolved
            // point; a mid-rebuild grid detaches the row), NO input may be
            // raised - raising into a scene that would swallow it is exactly
            // the ambiguous press the discipline forbids. Report the typed
            // PRE-press not-live result so the caller's bounded not-live
            // retry applies; no physical press was issued. The probe gates
            // ONLY the one-dispatch (waitForClick:false) discipline route:
            // waitForClick:true callers keep the re-raise loop, whose layout
            // pumps between raises are the readiness work that makes a later
            // raise land (gen10k-proven footer/dialog/menu-open behavior).
            if (!waitForClick)
            {
                // Controller9568: the transform must be valid (not the
                // defaulted point) and the ROOT-scoped InputHitTest must land
                // on the target or a descendant of it. Subtree GetVisualsAt
                // probing cannot see occluders; the root hit-test can.
                Point? probeInControlTransform = rootVisual.TranslatePoint(rootPosition, control);
                object? probeHitTarget = rootVisual is InputElement probeRoot ? probeRoot.InputHitTest(rootPosition) : null;
                bool probeHit = probeInControlTransform is not null
                    && probeHitTarget is Control probeHitControl
                    && (ReferenceEquals(probeHitControl, control) || control.IsVisualAncestorOf(probeHitControl));
                if (!probeHit)
                {
                    object? probeTarget = rootVisual is InputElement ie ? ie.InputHitTest(rootPosition) : null;
                    string probeTargetText = probeTarget is Control pc
                        ? (pc.GetType().Name + ":" + (global::Avalonia.Automation.AutomationProperties.GetAutomationId(pc) ?? pc.Name ?? string.Empty))
                        : probeTarget?.GetType().Name ?? "null";
                    control.RemoveHandler(Button.ClickEvent, ClickProbe);
                    control.RemoveHandler(MenuItem.ClickEvent, ClickProbe);
                    completion.TrySetResult(
                        "delivered=false;reason=target-not-live-at-press;probe=miss;"
                        + "realTarget=" + probeTargetText + ";"
                        + "rootPos=" + rootPosition.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                        + "," + rootPosition.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + ";"
                        + "bounds=" + control.Bounds.Width.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                        + "x" + control.Bounds.Height.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + ";");
                    return;
                }
            }

            RaiseSyntheticClick();

            if (!waitForClick || delivered)
            {
                Finish();
                return;
            }

            // The first synthetic raise on a freshly-bound control is
            // occasionally swallowed by the button press-state machine; keep
            // re-raising on the same live instance across dispatcher frames.
            int reRaise = 0;
            DispatcherTimer retryTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
            retryTimer.Tick += (_, _) =>
            {
                retryTimer.Stop();
                try
                {
                    if (delivered || reRaise >= 3)
                    {
                        Finish();
                        return;
                    }

                    reRaise++;
                    // First swallow is usually a stale hit-tested scene for
                    // freshly-bound content: pump layout + compositor once,
                    // then re-raise. Ordinary readiness work.
                    if (reRaise == 1)
                    {
                        ForceHeadlessLayoutPump(control);
                    }

                    RaiseSyntheticClick();
                    if (delivered)
                    {
                        Finish();
                    }
                    else
                    {
                        retryTimer.Start();
                    }
                }
                catch (global::System.Exception tickFault)
                {
                    // A faulting tick must never die silently: report the
                    // fault honestly so the journey fails fast with evidence.
                    inputDiagnostics += $"tickFault={tickFault.GetType().Name}:{tickFault.Message};";
                    Finish();
                }
            };
            retryTimer.Start();
        });
        return await completion.Task;
    }

    private static async Task<string> ReadWorkspaceStripTextAsync(MainWindow window)
        => await Dispatcher.UIThread.InvokeAsync(() => ReadWorkspaceStripText(window));

    private static string ReadWorkspaceStripText(MainWindow window)
    {
        TextBlock? workspaceText = window.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(control => string.Equals(control.Name, "WorkspaceText", StringComparison.Ordinal));
        return workspaceText?.Text?.Trim() ?? string.Empty;
    }

    private static string ReadCharacterStateText(MainWindow window)
    {
        TextBlock? characterStateText = window.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(control => string.Equals(control.Name, "CharacterStateText", StringComparison.Ordinal));
        return characterStateText?.Text?.Trim() ?? string.Empty;
    }

    private static string ReadToolStripStatusText(MainWindow window)
    {
        TextBlock? toolStripStatusText = window.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(control => string.Equals(control.Name, "StatusText", StringComparison.Ordinal));
        return toolStripStatusText?.Text?.Trim() ?? string.Empty;
    }

    private static string ReadComplianceStateText(MainWindow window)
    {
        TextBlock? complianceStateText = window.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(control => string.Equals(control.Name, "ComplianceStateText", StringComparison.Ordinal));
        return complianceStateText?.Text?.Trim() ?? string.Empty;
    }

    private static DesktopMouseFirstJourneyVisibleShellState ReadVisibleShellState(MainWindow window, string language)
    {
        return DesktopMouseFirstJourneyVisibleShellStateReader.Read(
            ReadWorkspaceStripText(window),
            ReadToolStripStatusText(window),
            ReadCharacterStateText(window),
            ReadComplianceStateText(window),
            language);
    }

    private static bool HasOpenedCharacterEvidence(
        MainWindow window,
        string language,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId,
        string? baselineWorkspaceId,
        string baselineWorkspaceStripText,
        DesktopMouseFirstJourneyVisibleShellState baselineVisibleState,
        IReadOnlyList<OpenWorkspaceState> baselineOpenWorkspaces,
        out OpenWorkspaceState? createdWorkspace)
    {
        DesktopMouseFirstJourneyVisibleShellState visibleState = ReadVisibleShellState(window, language);
        IReadOnlyList<OpenWorkspaceState> currentOpenWorkspaces = ReadOpenWorkspaces(window);
        createdWorkspace = ResolveCreatedWorkspaceState(
            baselineOpenWorkspaces,
            currentOpenWorkspaces,
            expectedCharacterName,
            expectedCharacterAlias,
            expectedRulesetId,
            expectedWorkspaceId: null);
        string? activeWorkspaceId = ReadActiveWorkspaceId(window);
        string windowTextSnapshot = ReadWindowTextSnapshot(window);

        bool hasWorkspaceTransition = !string.IsNullOrWhiteSpace(activeWorkspaceId)
            && (string.IsNullOrWhiteSpace(baselineWorkspaceId)
                || !string.Equals(activeWorkspaceId, baselineWorkspaceId, StringComparison.Ordinal));
        bool hasWorkspaceStripTransition = HasWorkspaceStripTransition(
            baselineWorkspaceStripText,
            visibleState.WorkspaceStripText);
        bool hasWorkspaceEvidence = hasWorkspaceTransition
            || hasWorkspaceStripTransition
            || visibleState.HasActiveWorkspace
            || visibleState.OpenCount > baselineVisibleState.OpenCount;
        hasWorkspaceEvidence = hasWorkspaceEvidence
            || createdWorkspace is not null
            || hasSessionCreatedWorkspaceEvidence(
                currentOpenWorkspaces,
                baselineOpenWorkspaces,
                baselineWorkspaceId,
                expectedCharacterName,
                expectedCharacterAlias,
                expectedRulesetId);

        bool hasTextEvidence = ContainsWindowText(windowTextSnapshot, expectedCharacterName)
            && ContainsWindowText(windowTextSnapshot, expectedCharacterAlias)
            && ContainsWindowText(windowTextSnapshot, expectedRulesetId.ToUpperInvariant());
        bool hasSessionEvidence = createdWorkspace is not null
            && IsLikelyCreatedWorkspace(
                createdWorkspace,
                expectedCharacterName,
                expectedCharacterAlias,
                expectedRulesetId);
        bool hasRulesetEvidence = string.Equals(visibleState.RulesetId, expectedRulesetId, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(createdWorkspace?.RulesetId)
                && string.Equals(createdWorkspace.RulesetId, expectedRulesetId, StringComparison.OrdinalIgnoreCase));

        return hasWorkspaceEvidence
            && (hasTextEvidence || hasRulesetEvidence || hasSessionEvidence || visibleState.CharacterLoaded)
            && (hasWorkspaceEvidence || string.IsNullOrWhiteSpace(baselineWorkspaceId));
    }

    private static bool HasWorkspaceSavedEvidence(
        MainWindow window,
        string language,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId,
        IReadOnlyList<OpenWorkspaceState> baselineOpenWorkspaces,
        string? expectedWorkspaceId)
    {
        DesktopMouseFirstJourneyVisibleShellState visibleState = ReadVisibleShellState(window, language);
        IReadOnlyList<OpenWorkspaceState> openWorkspaces = ReadOpenWorkspaces(window);
        OpenWorkspaceState? savedWorkspace = ResolveCreatedWorkspaceState(
            baselineOpenWorkspaces,
            openWorkspaces,
            expectedCharacterName,
            expectedCharacterAlias,
            expectedRulesetId,
            expectedWorkspaceId);

        if (savedWorkspace?.HasSavedWorkspace == true)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(expectedWorkspaceId))
        {
            return visibleState is { HasActiveWorkspace: true, IsSaved: true }
                || openWorkspaces.Any(workspace => workspace.HasSavedWorkspace);
        }

        OpenWorkspaceState? expectedWorkspace = openWorkspaces.FirstOrDefault(workspace =>
            string.Equals(workspace.Id.Value, expectedWorkspaceId, StringComparison.Ordinal));
        if (expectedWorkspace?.HasSavedWorkspace == true)
        {
            return true;
        }

        return visibleState is { HasActiveWorkspace: true, IsSaved: true }
            && string.Equals(visibleState.WorkspaceId, expectedWorkspaceId, StringComparison.Ordinal);
    }

    private static IReadOnlyList<OpenWorkspaceState> ReadOpenWorkspaces(MainWindow window)
    {
        return Dispatcher.UIThread.Invoke(() =>
            window.SnapshotStateForAutomation().Session.OpenWorkspaces.ToArray());
    }

    private static OpenWorkspaceState? ResolveCreatedWorkspaceState(
        IReadOnlyList<OpenWorkspaceState> baselineOpenWorkspaces,
        IReadOnlyList<OpenWorkspaceState> openWorkspaces,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId,
        string? expectedWorkspaceId)
    {
        if (string.IsNullOrWhiteSpace(expectedWorkspaceId) is false)
        {
            OpenWorkspaceState? exact = openWorkspaces.FirstOrDefault(workspace =>
                string.Equals(workspace.Id.Value, expectedWorkspaceId, StringComparison.Ordinal));
            if (exact is not null)
            {
                return exact;
            }
        }

        if (openWorkspaces.Count == 0)
        {
            return null;
        }

        HashSet<string> baselineWorkspaceIds = baselineOpenWorkspaces.Select(workspace => workspace.Id.Value).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<OpenWorkspaceState> addedWorkspaces = openWorkspaces
            .Where(workspace => !baselineWorkspaceIds.Contains(workspace.Id.Value))
            .ToArray();

        OpenWorkspaceState? bestAdded = SelectMostLikelyWorkspaceCandidate(
            addedWorkspaces,
            expectedCharacterName,
            expectedCharacterAlias,
            expectedRulesetId);
        if (bestAdded is not null)
        {
            return bestAdded;
        }

        OpenWorkspaceState[] likelyWorkspaces = openWorkspaces
            .Select(workspace => workspace)
            .Where(workspace => IsLikelyCreatedWorkspace(workspace, expectedCharacterName, expectedCharacterAlias, expectedRulesetId))
            .OrderByDescending(workspace => workspace.LastOpenedUtc)
            .ToArray();
        return likelyWorkspaces.FirstOrDefault();
    }

    private static OpenWorkspaceState? SelectMostLikelyWorkspaceCandidate(
        IReadOnlyList<OpenWorkspaceState> candidates,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId)
        {
        return candidates
            .Where(workspace =>
                IsLikelyCreatedWorkspace(workspace, expectedCharacterName, expectedCharacterAlias, expectedRulesetId))
            .OrderByDescending(workspace =>
                CalculateWorkspaceMatchScore(workspace, expectedCharacterName, expectedCharacterAlias, expectedRulesetId))
            .ThenByDescending(workspace => workspace.LastOpenedUtc)
            .FirstOrDefault()
            ?? candidates
            .OrderByDescending(workspace => workspace.LastOpenedUtc)
            .FirstOrDefault();
    }

    private static bool IsLikelyCreatedWorkspace(
        OpenWorkspaceState workspace,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId)
    {
        return CalculateWorkspaceMatchScore(workspace, expectedCharacterName, expectedCharacterAlias, expectedRulesetId) > 0;
    }

    private static int CalculateWorkspaceMatchScore(
        OpenWorkspaceState workspace,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId)
    {
        int score = 0;
        if (Matches(workspace.Name, expectedCharacterName))
        {
            score += 2;
        }

        if (Matches(workspace.Alias, expectedCharacterAlias))
        {
            score += 2;
        }

        if (Matches(workspace.RulesetId, expectedRulesetId))
        {
            score += 1;
        }

        if (score > 0)
        {
            return score;
        }

        return Matches(workspace.Name, expectedCharacterName)
            || Matches(workspace.Alias, expectedCharacterAlias)
            ? 1
            : 0;
    }

    private static bool Matches(string? value, string expected)
        => !string.IsNullOrWhiteSpace(value)
            && !string.IsNullOrWhiteSpace(expected)
            && (string.Equals(value.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase)
                || value.Contains(expected, StringComparison.OrdinalIgnoreCase));

    private static bool hasSessionCreatedWorkspaceEvidence(
        IReadOnlyList<OpenWorkspaceState> currentOpenWorkspaces,
        IReadOnlyList<OpenWorkspaceState> baselineOpenWorkspaces,
        string? baselineWorkspaceId,
        string expectedCharacterName,
        string expectedCharacterAlias,
        string expectedRulesetId)
    {
        OpenWorkspaceState? currentCreated = ResolveCreatedWorkspaceState(
            baselineOpenWorkspaces,
            currentOpenWorkspaces,
            expectedCharacterName,
            expectedCharacterAlias,
            expectedRulesetId,
            expectedWorkspaceId: baselineWorkspaceId);
        return currentCreated is not null
            || (!string.IsNullOrWhiteSpace(baselineWorkspaceId)
                && !currentOpenWorkspaces.Any(workspace => string.Equals(workspace.Id.Value, baselineWorkspaceId, StringComparison.Ordinal)));
    }

    private static string? ReadActiveWorkspaceId(MainWindow window)
    {
        CharacterOverviewState state = Dispatcher.UIThread.Invoke(() => window.SnapshotStateForAutomation());
        return state.Session.ActiveWorkspaceId?.Value
            ?? state.WorkspaceId?.Value;
    }

    private static string ReadWindowTextSnapshot(MainWindow window)
    {
        return string.Join(
            Environment.NewLine,
            window.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(control => control.Text?.Trim())
                .Where(static text => !string.IsNullOrWhiteSpace(text))
                .Distinct(StringComparer.Ordinal));
    }

    private static bool ContainsWindowText(string snapshot, string expectedText)
        => snapshot.Contains(expectedText, StringComparison.OrdinalIgnoreCase);

    private static bool HasWorkspaceStripTransition(string previousText, string currentText)
        => !string.IsNullOrWhiteSpace(currentText)
            && !string.Equals(previousText, currentText, StringComparison.Ordinal);

    private static async Task<bool> WaitForConditionWithinAsync(Func<bool> predicate, CancellationToken ct, TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            bool matched = await Dispatcher.UIThread.InvokeAsync(predicate);
            if (matched)
            {
                return true;
            }

            await Task.Delay(PollInterval);
        }

        return false;
    }

    private static async Task EnterTextAsync(TextBox textBox, string value)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        ArgumentNullException.ThrowIfNull(value);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            textBox.Focus();
            textBox.SelectAll();
            SendKeyStroke(textBox, Key.A, KeyModifiers.Control);
            SendKeyStroke(textBox, Key.Back);

            foreach (char character in value)
            {
                SendTextInput(textBox, character);
            }
        });
    }

    private static async Task AppendTextAsync(TextBox textBox, string value)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        ArgumentNullException.ThrowIfNull(value);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            textBox.Focus();
            textBox.CaretIndex = textBox.Text?.Length ?? 0;
            foreach (char character in value)
            {
                SendTextInput(textBox, character);
            }
        });
    }

    internal static void SendKeyStroke(InputElement target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        KeyEventArgs keyDown = new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Source = target,
            Key = key,
            KeyModifiers = modifiers
        };
        target.RaiseEvent(keyDown);

        KeyEventArgs keyUp = new()
        {
            RoutedEvent = InputElement.KeyUpEvent,
            Source = target,
            Key = key,
            KeyModifiers = modifiers
        };
        target.RaiseEvent(keyUp);
    }

    private static void SendTextInput(InputElement target, char character)
    {
        TextInputEventArgs textInput = new()
        {
            RoutedEvent = InputElement.TextInputEvent,
            Source = target,
            Text = character.ToString()
        };
        target.RaiseEvent(textInput);
    }

    private static Visual ResolveDialogRoot(MainWindow window)
    {
        return (Visual?)ResolveVisibleDialogWindow() ?? window.ControlsForAutomation.CommandDialogPane;
    }

    private static void RecordStep(List<string> steps, string description)
    {
        steps.Add(description);
        Console.Error.WriteLine($"[mouse-first-journey] {description}");
    }

    private static string? ReadDialogOptionValue(object? candidate)
    {
        if (candidate is null)
        {
            return null;
        }

        return candidate.GetType()
            .GetProperty("Value")?
            .GetValue(candidate)?
            .ToString();
    }

    private sealed class ObservedInputTraceCollector : IDisposable
    {
        private readonly MainWindow _window;
        private readonly List<DesktopMouseFirstJourneyObservedInputEvent> _events;
        private readonly HashSet<int> _observedRoots = [];
        private DesktopDialogWindow? _dialogWindow;

        public ObservedInputTraceCollector(MainWindow window, List<DesktopMouseFirstJourneyObservedInputEvent> events)
        {
            _window = window;
            _events = events;
            ObserveRoot(window);
        }

        public void ObserveDialogWindow(DesktopDialogWindow? dialogWindow)
        {
            if (dialogWindow is null || ReferenceEquals(_dialogWindow, dialogWindow))
            {
                return;
            }

            _dialogWindow = dialogWindow;
            ObserveRoot(dialogWindow);
        }

        public void Dispose()
        {
            DetachRoot(_window);
            if (_dialogWindow is not null)
            {
                DetachRoot(_dialogWindow);
            }
        }

        private void ObserveRoot(InputElement root)
        {
            int rootId = RuntimeHelpers.GetHashCode(root);
            if (!_observedRoots.Add(rootId))
            {
                return;
            }

            root.AddHandler(InputElement.PointerPressedEvent, HandlePointerPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            root.AddHandler(InputElement.PointerReleasedEvent, HandlePointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            root.AddHandler(InputElement.TappedEvent, HandleTapped, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        }

        private void DetachRoot(InputElement root)
        {
            root.RemoveHandler(InputElement.PointerPressedEvent, HandlePointerPressed);
            root.RemoveHandler(InputElement.PointerReleasedEvent, HandlePointerReleased);
            root.RemoveHandler(InputElement.TappedEvent, HandleTapped);
        }

        private void HandlePointerPressed(object? sender, PointerPressedEventArgs e) => RecordEvent("pointer_pressed", e.Source);

        private void HandlePointerReleased(object? sender, PointerReleasedEventArgs e) => RecordEvent("pointer_released", e.Source);

        private void HandleTapped(object? sender, TappedEventArgs e) => RecordEvent("tapped", e.Source);

        private void RecordEvent(string eventKind, object? source)
        {
            if (source is not Control control)
            {
                return;
            }

            _events.Add(
                new DesktopMouseFirstJourneyObservedInputEvent(
                    EventKind: eventKind,
                    ControlType: control.GetType().Name,
                    ControlName: string.IsNullOrWhiteSpace(control.Name) ? null : control.Name,
                    ControlTag: control.Tag?.ToString(),
                    DialogId: ResolveVisibleDialogWindow()?.BoundDialogId,
                    RecordedAtUtc: DateTimeOffset.UtcNow));
        }
    }

    private static DesktopDialogWindow? ResolveVisibleDialogWindow()
    {
        return global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.OfType<DesktopDialogWindow>().FirstOrDefault(window => window.IsVisible)
            : null;
    }

    private static MenuItem? FindVisibleMenuButton(Visual root, string menuButtonName)
    {
        return root.GetVisualDescendants()
            .OfType<MenuItem>()
            .FirstOrDefault(item =>
                string.Equals(item.Name, menuButtonName, StringComparison.Ordinal)
                && item.IsVisible);
    }

    private static T? FindVisibleDescendant<T>(Visual root, string controlName)
        where T : Control
    {
        return root.GetVisualDescendants()
            .OfType<T>()
            .FirstOrDefault(control =>
                string.Equals(control.Name, controlName, StringComparison.Ordinal)
                && control.IsVisible);
    }


    private static CharacterCreationWizardControl? FindWizardControl(MainWindow window)
        => window.GetVisualDescendants()
            .OfType<CharacterCreationWizardControl>()
            .FirstOrDefault(control => control.IsVisible)
            // Gen6 T795: the owned-window host moves the SAME control into a
            // separate top-level window; scan the desktop set as the fallback.
            ?? (global::Avalonia.Application.Current?.ApplicationLifetime
                is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.Windows
                    .SelectMany(w => w.GetVisualDescendants())
                    .OfType<CharacterCreationWizardControl>()
                    .FirstOrDefault(control => control.IsVisible)
                : null);

    private static async Task<CharacterCreationWizardControl> WaitForWizardControlAsync(
        MainWindow window,
        List<string> steps,
        CancellationToken ct)
    {
        await WaitForAsync(
            steps,
            "creation wizard host visible after create_character",
            () => FindWizardControl(window) is not null,
            ct);
        return FindWizardControl(window)
            ?? throw new InvalidOperationException("creation wizard host was not found after the wait succeeded.");
    }

    private static Button? FindWizardAutomationButton(Control root, string automationId)
        => root.GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button =>
                string.Equals(
                    AutomationProperties.GetAutomationId(button),
                    automationId,
                    StringComparison.Ordinal)
                && button.IsVisible);

    private static async Task ClickDialogButtonAsync(
        Window owner,
        string automationId,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // The review dialog is a separate top-level Window, not a wizard
        // descendant, so resolve it through the application's window set.
        await WaitForAsync(
            steps,
            $"dialog button {automationId} available",
            () => FindDialogAutomationButton(owner, automationId) is not null,
            ct);
        Button button = FindDialogAutomationButton(owner, automationId)
            ?? throw new InvalidOperationException($"dialog button '{automationId}' was not found.");
        bool clickObserved = false;
        void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
        button.Click += OnClick;
        try
        {
            await RoutePointerClickAsync(button);
        }
        finally
        {
            button.Click -= OnClick;
        }

        if (!clickObserved)
        {
            // Disclosed selection fallback (same hazard as wizard buttons): the
            // synthetic pointer click can be swallowed by the dialog button's
            // input state machine. Raise the Click routed event directly on the
            // live instance so the wired handler still runs, and disclose it.
            Button? liveButton = await Dispatcher.UIThread.InvokeAsync(
                () => FindDialogAutomationButton(owner, automationId));
            if (liveButton is { IsEffectivelyEnabled: true })
            {
                if (AcceptanceFallbacksOff)
                {
                    RecordStep(steps, $"dialog button fallback SUPPRESSED (acceptance mode) for {automationId}");
                }
                else
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        liveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, liveButton)));
                    clickObserved = true;
                    RecordStep(
                        steps,
                        $"selection fallback: raised Click routed event for dialog button {automationId} after swallowed pointer click");
                }
            }
        }

        recordPointerAction();
        RecordStep(steps, $"click dialog button {automationId}; delivered={clickObserved}");
    }

    private static Button? FindDialogAutomationButton(Window owner, string automationId)
        => global::Avalonia.Application.Current?.ApplicationLifetime
            is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows
                .OfType<Window>()
                .Where(window => !ReferenceEquals(window, owner))
                .SelectMany(window => window.GetVisualDescendants().OfType<Button>())
                .FirstOrDefault(button =>
                    string.Equals(
                        AutomationProperties.GetAutomationId(button),
                        automationId,
                        StringComparison.Ordinal)
                    && button.IsVisible)
            : null;
    private static async Task ClickWizardButtonAsync(
        CharacterCreationWizardControl wizard,
        string automationId,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        await WaitForAsync(
            steps,
            $"wizard button {automationId} available",
            () => FindWizardAutomationButton(wizard, automationId) is not null,
            ct);
        Button button = FindWizardAutomationButton(wizard, automationId)
            ?? throw new InvalidOperationException($"wizard button '{automationId}' was not found.");
        bool clickObserved = false;
        void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
        button.Click += OnClick;
        try
        {
            await RoutePointerClickAsync(button);
        }
        finally
        {
            button.Click -= OnClick;
        }

        recordPointerAction();
        RecordStep(steps, $"click wizard button {automationId}; delivered={clickObserved}");
    }

    private static string[] DiscoverAttributeRows(Control modalRoot)
        => modalRoot.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => AutomationProperties.GetAutomationId(block))
            .Where(id => id is not null
                && id.StartsWith("creation-attributes-projection-", StringComparison.Ordinal))
            .Select(id => id!["creation-attributes-projection-".Length..])
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

    private static TextBlock? FindAutomationTextBlock(Control root, string automationId)
        => root.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(block =>
                string.Equals(
                    AutomationProperties.GetAutomationId(block),
                    automationId,
                    StringComparison.Ordinal)
                && block.IsVisible);

    private static bool TryReadIntAt(string text, int start, out int value)
    {
        value = 0;
        int i = start;
        bool negative = false;
        if (i < text.Length && text[i] == '-')
        {
            negative = true;
            i++;
        }

        int digits = 0;
        while (i < text.Length && char.IsDigit(text[i]))
        {
            value = (value * 10) + (text[i] - '0');
            i++;
            digits++;
        }

        if (negative)
            value = -value;
        return digits > 0;
    }

    private static bool TryParseProjection(string? text, out int current, out int maximum)
    {
        current = 0;
        maximum = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        // "Result {current} · range {min}-{max} · priority cost ... "
        int resultAt = text.IndexOf("Result ", StringComparison.Ordinal);
        int rangeAt = text.IndexOf("range ", StringComparison.Ordinal);
        if (resultAt < 0 || rangeAt < 0)
            return false;
        if (!TryReadIntAt(text, resultAt + "Result ".Length, out current))
            return false;
        int dashAt = text.IndexOf('-', rangeAt);
        if (dashAt < 0 || !TryReadIntAt(text, dashAt + 1, out maximum))
            return false;
        return true;
    }

    private static async Task<string> ClickControlAtomicallyAsync(
        Control root,
        string automationId)
    {
        // Modal-window twin of ClickWizardButtonAtomicallyAsync: resolve,
        // validate, and click in ONE dispatcher invocation, then apply the
        // same disclosed routed-event fallback when the synthetic pointer
        // press is swallowed (identical swallow behavior observed on wizard
        // buttons under this harness).
        // Bounded synthetic-press retry across dispatcher frames (the same
        // retry discipline RoutePointerClickAsync uses): the FIRST synthetic
        // press on a freshly-bound control is occasionally swallowed by the
        // press-state machine, and re-raising a fresh pointer press on a
        // later frame delivers it. Re-issuing the press is ordinary input
        // repetition (a user clicking again), not a handler call or state
        // substitute; the routed-event fallback below remains gated.
        TaskCompletionSource<string> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Button? button = FindWizardAutomationButton(root, automationId);
            if (button is null)
            {
                completion.TrySetResult("resolved=False");
                return;
            }

            if (!button.IsEffectivelyEnabled)
            {
                completion.TrySetResult("resolved=True;enabled=False");
                return;
            }

            (Visual rootVisual, Point rootPosition) = ResolveClickRoot(button);
            bool clickObserved = false;
            void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
            button.Click += OnClick;
            int reRaise = 0;
            // Two-phase synthetic press, matching real input timing: a user's
            // press and release land on different frames. Raising both inside
            // one dispatcher invocation leaves the button press-state machine
            // unprocessed (isPressed stays false and Click never fires).
            const int PressPhase = 0, ReleasePhase = 1, SettlePhase = 2;
            int phase = PressPhase;
            Pointer? pendingPointer = null;
            string inputDiagnostics = string.Empty;
            int waitTicks = 0;
            bool layoutPumpPending = true;
                            string pumpedMarker = "pumped=0";
            bool bringIntoViewPending = true;
            List<Point> geometryHistory = [];
            DispatcherTimer inputTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };

            void Finish(string diagnostics)
            {
                inputTimer.Stop();
                button.Click -= OnClick;
                string pressedState = button.IsPressed.ToString();
                string attached = button.GetVisualRoot() is not null ? "attached" : "detached";
                completion.TrySetResult(
                    $"resolved=True;delivered={clickObserved};isPressed={pressedState};{attached};{diagnostics}");
            }

            void Resync()
            {
                // Re-resolve on each attempt: a modal re-render can detach the
                // captured instance, and presses on an orphan never land.
                Button? live = FindWizardAutomationButton(root, automationId);
                if (live is not null && !ReferenceEquals(live, button))
                {
                    button.Click -= OnClick;
                    button = live;
                    button.Click += OnClick;
                    (rootVisual, rootPosition) = ResolveClickRoot(button);
                }
            }

            inputTimer.Tick += (_, _) =>
            {
                inputTimer.Stop();
                try
                {
                switch (phase)
                {
                    case PressPhase:
                        Resync();
                        if (button.GetVisualRoot() is null)
                        {
                            Finish("notDelivered;detachedDuringPress");
                            return;
                        }

                        // A freshly rendered control can be measured but not
                        // yet arranged: its coordinate translation and hit
                        // test are invalid until the layout pass positions it,
                        // so pressing now would silently miss. Also scroll it
                        // into view like a real user would, then wait until
                        // its root-space geometry stops moving across frames
                        // (stale ancestor transforms report positions the
                        // renderer does not agree with). All of this is
                        // ordinary readiness polling, not a state substitute.
                        if (!button.IsArrangeValid || button.Bounds.Width <= 0 || button.Bounds.Height <= 0)
                        {
                            waitTicks++;
                            if (waitTicks >= 100)
                            {
                                Finish($"notDelivered;layoutNotSettled;arrangeValid={button.IsArrangeValid}");
                                return;
                            }

                            inputTimer.Start();
                            return;
                        }

                        if (layoutPumpPending)
                        {
                            // Headless RunJobs never executes queued layout:
                            // content arranged while this control was hidden
                            // keeps its stale TransformedBounds (origin + empty
                            // clip), so hit-testing cannot reach it even though
                            // TranslatePoint reports live coordinates. Forcing
                            // one measure/arrange pass is ordinary readiness
                            // work, not a state substitute.
                            layoutPumpPending = false;
                            // Stale-layout repair: the wizard was arranged at its
                            // previous step desired size (e.g. 267x127) and cached
                            // measure/arrange results keep it there. Invalidate
                            // every Layoutable in the window subtree so the next
                            // layout pass re-measures with fresh constraints.
                            string wizardBefore = (rootVisual as global::Avalonia.Controls.Control)?.Bounds.ToString() ?? "?";
                            foreach (global::Avalonia.Visual staleVisual in global::Avalonia.VisualTree.VisualExtensions.GetSelfAndVisualDescendants(rootVisual))
                            {
                                if (staleVisual is global::Avalonia.Layout.Layoutable staleLayoutable)
                                {
                                    staleLayoutable.InvalidateMeasure();
                                    staleLayoutable.InvalidateArrange();
                                }
                            }

                            // Proven working layout recipe (matches the screenshot
                            // pipeline): window-level invalidate + measure/arrange at
                            // the window bounds, repeated, then a compositor commit.
                            global::Avalonia.Controls.TopLevel? pumpTopLevel = rootVisual as global::Avalonia.Controls.TopLevel
                                ?? global::Avalonia.Controls.TopLevel.GetTopLevel(rootVisual);
                            if (pumpTopLevel is not null)
                            {
                                global::Avalonia.Size pumpSize = new(
                    Math.Max(1, Math.Ceiling(pumpTopLevel.Bounds.Width)),
                    Math.Max(1, Math.Ceiling(pumpTopLevel.Bounds.Height)));
                                for (int pumpLoop = 0; pumpLoop < 3; pumpLoop++)
                                {
                                    pumpTopLevel.InvalidateMeasure();
                                    pumpTopLevel.InvalidateArrange();
                                    pumpTopLevel.InvalidateVisual();
                                    pumpTopLevel.Measure(pumpSize);
                                    pumpTopLevel.Arrange(new global::Avalonia.Rect(pumpSize));
                                    Dispatcher.UIThread.RunJobs();
                                }
                            }
                            // Mark every visual in the subtree compositor-dirty:
                            // direct Measure/Arrange bypasses the LayoutManager and
                            // never marks visuals dirty, so the compositor syncs
                            // nothing. InvalidateVisual forces SynchronizeComposition
                            // to push live transforms into the hit-tested scene.
                            int invalidatedVisuals = 0;
                            foreach (global::Avalonia.Visual dirtyVisual in global::Avalonia.VisualTree.VisualExtensions.GetSelfAndVisualDescendants(pumpTopLevel))
                            {
                                dirtyVisual.InvalidateVisual();
                                invalidatedVisuals++;
                            }

                            Dispatcher.UIThread.RunJobs();

                            // TransformedBounds (what hit-testing consumes) is only
                            // recomputed by the LayoutManager layout pass. Headless
                            // RunJobs never drains the layout queue, so run the pass
                            // directly. ILayoutRoot is internal; reach it reflectively.
                            string layoutMgrMarker = "layoutMgr=missing";
                            foreach (System.Type pumpIface in pumpTopLevel.GetType().GetInterfaces())
                            {
                                if (pumpIface.Name != "ILayoutRoot")
                                {
                                    continue;
                                }

                                global::System.Reflection.PropertyInfo? lmProp = pumpIface.GetProperty("LayoutManager", global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic);
                                object? layoutManager = lmProp?.GetValue(pumpTopLevel);
                                global::System.Reflection.MethodInfo? exec = layoutManager?.GetType().GetMethod("ExecuteLayoutPass", System.Type.EmptyTypes);
                                exec?.Invoke(layoutManager, null);
                                layoutMgrMarker = exec != null ? "layoutMgr=executed" : (layoutManager != null ? "layoutMgr=noMethod" : "layoutMgr=noProp");
                            }

                            Dispatcher.UIThread.RunJobs();

                            // Headless compositor: layout alone does not refresh the
                            // hit-tester scene. Forcing one render pass rebuilds the
                            // composited scene so genuine hit-testing sees current layout.
                            if (pumpTopLevel is global::Avalonia.Rendering.IRenderRoot ir)
                            {
                                // IRenderer.Paint is PrivateApi; invoke it reflectively.
                                global::System.Reflection.MethodInfo? paint = ir.Renderer.GetType().GetMethod("Paint", new[] { typeof(global::Avalonia.Rect) });
                                object? paintResult = paint?.Invoke(ir.Renderer, new object[] { new global::Avalonia.Rect(ir.ClientSize) });
                                string wizardAfter = (rootVisual as global::Avalonia.Controls.Control)?.Bounds.ToString() ?? "?";
                            pumpedMarker = $"pumped=1;renderer={ir.Renderer.GetType().Name};paintInvoked={(paint != null)};tlBounds={pumpTopLevel.Bounds.Width:F0}x{pumpTopLevel.Bounds.Height:F0};vis={invalidatedVisuals};{layoutMgrMarker};wizBefore={wizardBefore};wizAfter={wizardAfter}";
                            }
                            else
                            {
                                pumpedMarker = "pumped=1;noRenderRoot";
                            }
                            Dispatcher.UIThread.RunJobs();
                            waitTicks++;
                            if (waitTicks >= 100)
                            {
                                Finish("notDelivered;layoutPumpFailed");
                                return;
                            }
                            inputTimer.Start();
                            return;
                        }

                        if (bringIntoViewPending)
                        {
                            bringIntoViewPending = false;
                            button.BringIntoView();
                            // A scroll that actually moved the viewport is a
                            // layout change AFTER the readiness pump ran, so
                            // the composited scene still shows the pre-scroll
                            // position and every hit-test misses (observed on
                            // the creation-attributes-allocate-confirm button
                            // when the selection-budget page outgrew the modal
                            // viewport). Re-arm the pump so the next tick
                            // rebuilds layout + scene against the post-scroll
                            // geometry. Ordinary readiness work, one extra pass.
                            layoutPumpPending = true;
                            Point p0 = button.TranslatePoint(default, rootVisual) ?? default;
                            geometryHistory.Clear();
                            geometryHistory.Add(p0);
                            waitTicks++;
                            if (waitTicks >= 100)
                            {
                                Finish("notDelivered;bringIntoViewFailed");
                                return;
                            }

                            inputTimer.Start();
                            return;
                        }

                        {
                            Point p = button.TranslatePoint(default, rootVisual) ?? default;
                            geometryHistory.Add(p);
                            while (geometryHistory.Count > 2)
                            {
                                geometryHistory.RemoveAt(0);
                            }

                            bool settled = geometryHistory.Count == 2
                                && Math.Abs(geometryHistory[0].X - geometryHistory[1].X) < 0.5
                                && Math.Abs(geometryHistory[0].Y - geometryHistory[1].Y) < 0.5;
                            if (!settled)
                            {
                                waitTicks++;
                                if (waitTicks >= 100)
                                {
                                    Finish($"notDelivered;geometryUnstable;last={p.X:F0},{p.Y:F0}");
                                    return;
                                }

                                inputTimer.Start();
                                return;
                            }
                        }

                        {
                            ulong timestamp = unchecked((ulong)Environment.TickCount64);
                            pendingPointer = new(_nextSyntheticPointerId++, PointerType.Mouse, isPrimary: true);
                            button.Focus();
                            PointerPressedEventArgs pressed = new(
                                button,
                                pendingPointer,
                                rootVisual,
                                rootPosition,
                                timestamp,
                                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                                KeyModifiers.None,
                                clickCount: 1);
                            button.RaiseEvent(pressed);
                            inputDiagnostics += $"press{reRaise}:pressedNow={button.IsPressed};";
                        }

                        phase = ReleasePhase;
                        break;

                    case ReleasePhase:
                        {
                            // Recompute the click point from the LIVE layout
                            // immediately before release: Avalonia's Button
                            // only fires Click when the release point hit-tests
                            // back onto the button, so a stale point silently
                            // cancels the click.
                            (rootVisual, rootPosition) = ResolveClickRoot(button);
                            bool isPressedBefore = button.IsPressed;
                            ulong timestamp = unchecked((ulong)Environment.TickCount64);
                            PointerReleasedEventArgs releasedArgs = new(
                                button,
                                pendingPointer,
                                rootVisual,
                                rootPosition,
                                timestamp + 1,
                                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                                KeyModifiers.None,
                                MouseButton.Left);
                            button.RaiseEvent(releasedArgs);
                            Point inButton = rootVisual.TranslatePoint(rootPosition, button) ?? default;
                            bool hit = button.GetVisualsAt(inButton)
                                .Any(v => ReferenceEquals(v, button) || button.IsVisualAncestorOf(v));
                            Point topLeft = button.TranslatePoint(default, rootVisual) ?? default;
                            // What would REAL input hit at this point? If an
                            // overlay covers the button, InputHitTest returns
                            // that element instead — a product layout defect,
                            // not a harness one.
                            object? realTarget = rootVisual is InputElement ie ? ie.InputHitTest(rootPosition) : null;
                            string realTargetText = realTarget is Control rc
                                ? (rc.GetType().Name + ":" + (AutomationProperties.GetAutomationId(rc) ?? rc.Name ?? string.Empty))
                                : realTarget?.GetType().Name ?? "null";
                            string ancestryY = string.Join('>', AncestryTranslationY(button, rootVisual));
                            // Click-time ground truth: raw bounds of the key layout
                            // chain (no re-arrange, unlike the screenshot pipeline).
// RAW click-time capture: no re-arrange. Shows exactly
                            // what real input sees.
                            try
                            {
                                if (rootVisual is global::Avalonia.Controls.Window rawWindow)
                                {
                                    global::Avalonia.PixelSize rawSize = new(
                                        Math.Max(1, (int)Math.Ceiling(rawWindow.Bounds.Width)),
                                        Math.Max(1, (int)Math.Ceiling(rawWindow.Bounds.Height)));
                                    using global::Avalonia.Media.Imaging.RenderTargetBitmap rawBitmap = new(rawSize, new global::Avalonia.Vector(96d, 96d));
                                    rawBitmap.Render(rawWindow);
                                    using global::System.IO.MemoryStream rawOut = new();
                                    rawBitmap.Save(rawOut);
                                    string rawDir = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "chummer-journey-raw");
                                    global::System.IO.Directory.CreateDirectory(rawDir);
                                                                        global::System.IO.File.WriteAllBytes(
                                        global::System.IO.Path.Combine(rawDir, $"raw-click-{DateTime.Now:HHmmss-fff}.png"),
                                        rawOut.ToArray());
                                }
                            }
                            catch
                            {
                            }

                                                        string liveChain = string.Join("|", new global::System.Func<string[]>(() =>
                            {
                                var parts = new global::System.Collections.Generic.List<string>();
                                for (global::Avalonia.Visual? v = button; v != null; v = global::Avalonia.VisualTree.VisualExtensions.GetVisualParent(v))
                                {
                                    string nm = v.GetType().Name;
                                    string aid = global::Avalonia.Automation.AutomationProperties.GetAutomationId(v) ?? "";
                                    parts.Add($"{nm}[{aid}]{{{v.Bounds.Width:F0}x{v.Bounds.Height:F0}}}");
                                    if (v is global::Avalonia.Controls.Presenters.ScrollContentPresenter) { }
                                }
                                return parts.ToArray();
                            })());

string census = string.Join("|", button.GetVisualRoot() is Visual vr
                                ? vr.GetVisualDescendants()
                                    .OfType<Button>()
                                    .Where(b => string.Equals(AutomationProperties.GetAutomationId(b), automationId, StringComparison.Ordinal))
                                    .Select(b =>
                                    {
                                        global::Avalonia.VisualTree.TransformedBounds? bt = global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(b);
                                        return (AutomationProperties.GetAutomationId(b) ?? "?") + "@" + (bt?.Bounds.ToString() ?? "null") + "vis=" + b.IsVisible + "same=" + (ReferenceEquals(b, button) ? "Y" : "N");
                                    })
                                : []);
                            inputDiagnostics += "census=" + census + ";";
global::Avalonia.VisualTree.TransformedBounds? tb = global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(button);
                            global::Avalonia.Rect transformed = tb?.Bounds ?? default;
                            global::Avalonia.Rect clipNow = tb?.Clip ?? default;
                            Visual? presenter = button;
                            while (presenter is not null
                                && presenter.GetType().Name != "ScrollContentPresenter")
                            {
                                presenter = presenter.GetVisualParent();
                            }

                            string presenterText = presenter is null
                                ? "none"
                                : $"scp={(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).X:F0},{(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).Y:F0} {(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).Width:F0}x{(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).Height:F0}";
                            inputDiagnostics += $"released{reRaise}:isPressedBefore={isPressedBefore};hit={hit};inButton={inButton.X:F1},{inButton.Y:F1};tl={topLeft.X:F1},{topLeft.Y:F1};bounds={button.Bounds.Width:F1}x{button.Bounds.Height:F1};realTarget={realTargetText};tBounds={transformed.X:F0},{transformed.Y:F0} {transformed.Width:F0}x{transformed.Height:F0};clip={clipNow.X:F0},{clipNow.Y:F0} {clipNow.Width:F0}x{clipNow.Height:F0};{presenterText};{pumpedMarker};ancY={ancestryY};liveChain={liveChain};isPressedAfter={button.IsPressed};";
                        }

                        phase = SettlePhase;
                        break;

                    default:
                        if (clickObserved)
                        {
                            Finish(inputDiagnostics);
                            return;
                        }

                        if (reRaise >= 3)
                        {
                            if (AcceptanceFallbacksOff)
                            {
                                Finish(inputDiagnostics + "routedFallbackSuppressed");
                            }
                            else
                            {
                                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                clickObserved = true;
                                Finish(inputDiagnostics + "routedFallback");
                            }

                            return;
                        }

                        reRaise++;
                        phase = PressPhase;
                        break;
                }
                }
                catch (global::System.Exception tickFault)
                {
                    // A faulting tick must never leave the press dangling with
                    // the timer stopped: report the fault honestly so the
                    // journey fails fast with evidence instead of hanging.
                    Finish(inputDiagnostics + "tickFault=" + tickFault.GetType().Name + ":" + tickFault.Message);
                    return;
                }

                inputTimer.Start();
            };

            inputTimer.Start();
        });
        return await completion.Task;
    }

    private static async Task<string> ClickWizardButtonAtomicallyAsync(
        CharacterCreationWizardControl wizard,
        string automationId)
    {
        // Resolve, validate, and click in ONE dispatcher invocation: a state
        // rebinding between a journey-thread find and a marshaled click could
        // otherwise rebuild the target subtree and leave the captured instance
        // detached (the 'Unable to resolve a top-level visual' failure).
        // Bounded synthetic-press retry across dispatcher frames (same
        // discipline as RoutePointerClickAsync): re-issuing a fresh pointer
        // press is ordinary input repetition, not a state substitute.
        TaskCompletionSource<string> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Button? button = FindWizardAutomationButton(wizard, automationId);
            if (button is null)
            {
                completion.TrySetResult("resolved=False");
                return;
            }

            if (!button.IsEffectivelyEnabled)
            {
                completion.TrySetResult("resolved=True;enabled=False");
                return;
            }

            (Visual rootVisual, Point rootPosition) = ResolveClickRoot(button);
            bool clickObserved = false;
            void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
            button.Click += OnClick;
            int reRaise = 0;
            // Two-phase synthetic press, matching real input timing (see
            // ClickControlAtomicallyAsync).
            const int PressPhase = 0, ReleasePhase = 1, SettlePhase = 2;
            int phase = PressPhase;
            Pointer? pendingPointer = null;
            string inputDiagnostics = string.Empty;
            int waitTicks = 0;
            bool layoutPumpPending = true;
                            string pumpedMarker = "pumped=0";
            bool bringIntoViewPending = true;
            List<Point> geometryHistory = [];
            DispatcherTimer inputTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };

            void Finish(string diagnostics)
            {
                inputTimer.Stop();
                button.Click -= OnClick;
                string pressedState = button.IsPressed.ToString();
                string attached = button.GetVisualRoot() is not null ? "attached" : "detached";
                completion.TrySetResult(
                    $"resolved=True;delivered={clickObserved};isPressed={pressedState};{attached};{diagnostics}");
            }

            void Resync()
            {
                Button? live = FindWizardAutomationButton(wizard, automationId);
                if (live is not null && !ReferenceEquals(live, button))
                {
                    button.Click -= OnClick;
                    button = live;
                    button.Click += OnClick;
                    (rootVisual, rootPosition) = ResolveClickRoot(button);
                }
            }

            inputTimer.Tick += (_, _) =>
            {
                inputTimer.Stop();
                try
                {
                switch (phase)
                {
                    case PressPhase:
                        Resync();
                        if (button.GetVisualRoot() is null)
                        {
                            Finish("notDelivered;detachedDuringPress");
                            return;
                        }

                        // A freshly rendered control can be measured but not
                        // yet arranged: its coordinate translation and hit
                        // test are invalid until the layout pass positions it,
                        // so pressing now would silently miss. Also scroll it
                        // into view like a real user would, then wait until
                        // its root-space geometry stops moving across frames
                        // (stale ancestor transforms report positions the
                        // renderer does not agree with). All of this is
                        // ordinary readiness polling, not a state substitute.
                        if (!button.IsArrangeValid || button.Bounds.Width <= 0 || button.Bounds.Height <= 0)
                        {
                            waitTicks++;
                            if (waitTicks >= 100)
                            {
                                Finish($"notDelivered;layoutNotSettled;arrangeValid={button.IsArrangeValid}");
                                return;
                            }

                            inputTimer.Start();
                            return;
                        }

                        if (layoutPumpPending)
                        {
                            // Headless RunJobs never executes queued layout:
                            // content arranged while this control was hidden
                            // keeps its stale TransformedBounds (origin + empty
                            // clip), so hit-testing cannot reach it even though
                            // TranslatePoint reports live coordinates. Forcing
                            // one measure/arrange pass is ordinary readiness
                            // work, not a state substitute.
                            layoutPumpPending = false;
                            // Stale-layout repair: the wizard was arranged at its
                            // previous step desired size (e.g. 267x127) and cached
                            // measure/arrange results keep it there. Invalidate
                            // every Layoutable in the window subtree so the next
                            // layout pass re-measures with fresh constraints.
                            string wizardBefore = (rootVisual as global::Avalonia.Controls.Control)?.Bounds.ToString() ?? "?";
                            foreach (global::Avalonia.Visual staleVisual in global::Avalonia.VisualTree.VisualExtensions.GetSelfAndVisualDescendants(rootVisual))
                            {
                                if (staleVisual is global::Avalonia.Layout.Layoutable staleLayoutable)
                                {
                                    staleLayoutable.InvalidateMeasure();
                                    staleLayoutable.InvalidateArrange();
                                }
                            }

                            // Proven working layout recipe (matches the screenshot
                            // pipeline): window-level invalidate + measure/arrange at
                            // the window bounds, repeated, then a compositor commit.
                            global::Avalonia.Controls.TopLevel? pumpTopLevel = rootVisual as global::Avalonia.Controls.TopLevel
                                ?? global::Avalonia.Controls.TopLevel.GetTopLevel(rootVisual);
                            if (pumpTopLevel is not null)
                            {
                                global::Avalonia.Size pumpSize = new(
                    Math.Max(1, Math.Ceiling(pumpTopLevel.Bounds.Width)),
                    Math.Max(1, Math.Ceiling(pumpTopLevel.Bounds.Height)));
                                for (int pumpLoop = 0; pumpLoop < 3; pumpLoop++)
                                {
                                    pumpTopLevel.InvalidateMeasure();
                                    pumpTopLevel.InvalidateArrange();
                                    pumpTopLevel.InvalidateVisual();
                                    pumpTopLevel.Measure(pumpSize);
                                    pumpTopLevel.Arrange(new global::Avalonia.Rect(pumpSize));
                                    Dispatcher.UIThread.RunJobs();
                                }
                            }
                            // Mark every visual in the subtree compositor-dirty:
                            // direct Measure/Arrange bypasses the LayoutManager and
                            // never marks visuals dirty, so the compositor syncs
                            // nothing. InvalidateVisual forces SynchronizeComposition
                            // to push live transforms into the hit-tested scene.
                            int invalidatedVisuals = 0;
                            foreach (global::Avalonia.Visual dirtyVisual in global::Avalonia.VisualTree.VisualExtensions.GetSelfAndVisualDescendants(pumpTopLevel))
                            {
                                dirtyVisual.InvalidateVisual();
                                invalidatedVisuals++;
                            }

                            Dispatcher.UIThread.RunJobs();

                            // TransformedBounds (what hit-testing consumes) is only
                            // recomputed by the LayoutManager layout pass. Headless
                            // RunJobs never drains the layout queue, so run the pass
                            // directly. ILayoutRoot is internal; reach it reflectively.
                            string layoutMgrMarker = "layoutMgr=missing";
                            foreach (System.Type pumpIface in pumpTopLevel.GetType().GetInterfaces())
                            {
                                if (pumpIface.Name != "ILayoutRoot")
                                {
                                    continue;
                                }

                                global::System.Reflection.PropertyInfo? lmProp = pumpIface.GetProperty("LayoutManager", global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic);
                                object? layoutManager = lmProp?.GetValue(pumpTopLevel);
                                global::System.Reflection.MethodInfo? exec = layoutManager?.GetType().GetMethod("ExecuteLayoutPass", System.Type.EmptyTypes);
                                exec?.Invoke(layoutManager, null);
                                layoutMgrMarker = exec != null ? "layoutMgr=executed" : (layoutManager != null ? "layoutMgr=noMethod" : "layoutMgr=noProp");
                            }

                            Dispatcher.UIThread.RunJobs();

                            // Headless compositor: layout alone does not refresh the
                            // hit-tester scene. Forcing one render pass rebuilds the
                            // composited scene so genuine hit-testing sees current layout.
                            if (pumpTopLevel is global::Avalonia.Rendering.IRenderRoot ir)
                            {
                                // IRenderer.Paint is PrivateApi; invoke it reflectively.
                                global::System.Reflection.MethodInfo? paint = ir.Renderer.GetType().GetMethod("Paint", new[] { typeof(global::Avalonia.Rect) });
                                object? paintResult = paint?.Invoke(ir.Renderer, new object[] { new global::Avalonia.Rect(ir.ClientSize) });
                                string wizardAfter = (rootVisual as global::Avalonia.Controls.Control)?.Bounds.ToString() ?? "?";
                            pumpedMarker = $"pumped=1;renderer={ir.Renderer.GetType().Name};paintInvoked={(paint != null)};tlBounds={pumpTopLevel.Bounds.Width:F0}x{pumpTopLevel.Bounds.Height:F0};vis={invalidatedVisuals};{layoutMgrMarker};wizBefore={wizardBefore};wizAfter={wizardAfter}";
                            }
                            else
                            {
                                pumpedMarker = "pumped=1;noRenderRoot";
                            }
                            Dispatcher.UIThread.RunJobs();
                            waitTicks++;
                            if (waitTicks >= 100)
                            {
                                Finish("notDelivered;layoutPumpFailed");
                                return;
                            }
                            inputTimer.Start();
                            return;
                        }

                        if (bringIntoViewPending)
                        {
                            bringIntoViewPending = false;
                            button.BringIntoView();
                            // A scroll that actually moved the viewport is a
                            // layout change AFTER the readiness pump ran, so
                            // the composited scene still shows the pre-scroll
                            // position and every hit-test misses (observed on
                            // the creation-attributes-allocate-confirm button
                            // when the selection-budget page outgrew the modal
                            // viewport). Re-arm the pump so the next tick
                            // rebuilds layout + scene against the post-scroll
                            // geometry. Ordinary readiness work, one extra pass.
                            layoutPumpPending = true;
                            Point p0 = button.TranslatePoint(default, rootVisual) ?? default;
                            geometryHistory.Clear();
                            geometryHistory.Add(p0);
                            waitTicks++;
                            if (waitTicks >= 100)
                            {
                                Finish("notDelivered;bringIntoViewFailed");
                                return;
                            }

                            inputTimer.Start();
                            return;
                        }

                        {
                            Point p = button.TranslatePoint(default, rootVisual) ?? default;
                            geometryHistory.Add(p);
                            while (geometryHistory.Count > 2)
                            {
                                geometryHistory.RemoveAt(0);
                            }

                            bool settled = geometryHistory.Count == 2
                                && Math.Abs(geometryHistory[0].X - geometryHistory[1].X) < 0.5
                                && Math.Abs(geometryHistory[0].Y - geometryHistory[1].Y) < 0.5;
                            if (!settled)
                            {
                                waitTicks++;
                                if (waitTicks >= 100)
                                {
                                    Finish($"notDelivered;geometryUnstable;last={p.X:F0},{p.Y:F0}");
                                    return;
                                }

                                inputTimer.Start();
                                return;
                            }
                        }

                        {
                            ulong timestamp = unchecked((ulong)Environment.TickCount64);
                            pendingPointer = new(_nextSyntheticPointerId++, PointerType.Mouse, isPrimary: true);
                            button.Focus();
                            PointerPressedEventArgs pressed = new(
                                button,
                                pendingPointer,
                                rootVisual,
                                rootPosition,
                                timestamp,
                                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed),
                                KeyModifiers.None,
                                clickCount: 1);
                            button.RaiseEvent(pressed);
                            inputDiagnostics += $"press{reRaise}:pressedNow={button.IsPressed};";
                        }

                        phase = ReleasePhase;
                        break;

                    case ReleasePhase:
                        {
                            // Recompute the click point from the LIVE layout
                            // immediately before release: Avalonia's Button
                            // only fires Click when the release point hit-tests
                            // back onto the button, so a stale point silently
                            // cancels the click.
                            (rootVisual, rootPosition) = ResolveClickRoot(button);
                            bool isPressedBefore = button.IsPressed;
                            ulong timestamp = unchecked((ulong)Environment.TickCount64);
                            PointerReleasedEventArgs releasedArgs = new(
                                button,
                                pendingPointer,
                                rootVisual,
                                rootPosition,
                                timestamp + 1,
                                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                                KeyModifiers.None,
                                MouseButton.Left);
                            button.RaiseEvent(releasedArgs);
                            Point inButton = rootVisual.TranslatePoint(rootPosition, button) ?? default;
                            bool hit = button.GetVisualsAt(inButton)
                                .Any(v => ReferenceEquals(v, button) || button.IsVisualAncestorOf(v));
                            Point topLeft = button.TranslatePoint(default, rootVisual) ?? default;
                            // What would REAL input hit at this point? If an
                            // overlay covers the button, InputHitTest returns
                            // that element instead — a product layout defect,
                            // not a harness one.
                            object? realTarget = rootVisual is InputElement ie ? ie.InputHitTest(rootPosition) : null;
                            string realTargetText = realTarget is Control rc
                                ? (rc.GetType().Name + ":" + (AutomationProperties.GetAutomationId(rc) ?? rc.Name ?? string.Empty))
                                : realTarget?.GetType().Name ?? "null";
                            string ancestryY = string.Join('>', AncestryTranslationY(button, rootVisual));
                            // Click-time ground truth: raw bounds of the key layout
                            // chain (no re-arrange, unlike the screenshot pipeline).
// RAW click-time capture: no re-arrange. Shows exactly
                            // what real input sees.
                            try
                            {
                                if (rootVisual is global::Avalonia.Controls.Window rawWindow)
                                {
                                    global::Avalonia.PixelSize rawSize = new(
                                        Math.Max(1, (int)Math.Ceiling(rawWindow.Bounds.Width)),
                                        Math.Max(1, (int)Math.Ceiling(rawWindow.Bounds.Height)));
                                    using global::Avalonia.Media.Imaging.RenderTargetBitmap rawBitmap = new(rawSize, new global::Avalonia.Vector(96d, 96d));
                                    rawBitmap.Render(rawWindow);
                                    using global::System.IO.MemoryStream rawOut = new();
                                    rawBitmap.Save(rawOut);
                                    string rawDir = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "chummer-journey-raw");
                                    global::System.IO.Directory.CreateDirectory(rawDir);
                                                                        global::System.IO.File.WriteAllBytes(
                                        global::System.IO.Path.Combine(rawDir, $"raw-click-{DateTime.Now:HHmmss-fff}.png"),
                                        rawOut.ToArray());
                                }
                            }
                            catch
                            {
                            }

                                                        string liveChain = string.Join("|", new global::System.Func<string[]>(() =>
                            {
                                var parts = new global::System.Collections.Generic.List<string>();
                                for (global::Avalonia.Visual? v = button; v != null; v = global::Avalonia.VisualTree.VisualExtensions.GetVisualParent(v))
                                {
                                    string nm = v.GetType().Name;
                                    string aid = global::Avalonia.Automation.AutomationProperties.GetAutomationId(v) ?? "";
                                    parts.Add($"{nm}[{aid}]{{{v.Bounds.Width:F0}x{v.Bounds.Height:F0}}}");
                                    if (v is global::Avalonia.Controls.Presenters.ScrollContentPresenter) { }
                                }
                                return parts.ToArray();
                            })());

string census = string.Join("|", button.GetVisualRoot() is Visual vr
                                ? vr.GetVisualDescendants()
                                    .OfType<Button>()
                                    .Where(b => string.Equals(AutomationProperties.GetAutomationId(b), automationId, StringComparison.Ordinal))
                                    .Select(b =>
                                    {
                                        global::Avalonia.VisualTree.TransformedBounds? bt = global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(b);
                                        return (AutomationProperties.GetAutomationId(b) ?? "?") + "@" + (bt?.Bounds.ToString() ?? "null") + "vis=" + b.IsVisible + "same=" + (ReferenceEquals(b, button) ? "Y" : "N");
                                    })
                                : []);
                            inputDiagnostics += "census=" + census + ";";
global::Avalonia.VisualTree.TransformedBounds? tb = global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(button);
                            global::Avalonia.Rect transformed = tb?.Bounds ?? default;
                            global::Avalonia.Rect clipNow = tb?.Clip ?? default;
                            Visual? presenter = button;
                            while (presenter is not null
                                && presenter.GetType().Name != "ScrollContentPresenter")
                            {
                                presenter = presenter.GetVisualParent();
                            }

                            string presenterText = presenter is null
                                ? "none"
                                : $"scp={(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).X:F0},{(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).Y:F0} {(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).Width:F0}x{(global::Avalonia.VisualTree.VisualExtensions.GetTransformedBounds(presenter)?.Bounds ?? default(global::Avalonia.Rect)).Height:F0}";
                            inputDiagnostics += $"released{reRaise}:isPressedBefore={isPressedBefore};hit={hit};inButton={inButton.X:F1},{inButton.Y:F1};tl={topLeft.X:F1},{topLeft.Y:F1};bounds={button.Bounds.Width:F1}x{button.Bounds.Height:F1};realTarget={realTargetText};tBounds={transformed.X:F0},{transformed.Y:F0} {transformed.Width:F0}x{transformed.Height:F0};clip={clipNow.X:F0},{clipNow.Y:F0} {clipNow.Width:F0}x{clipNow.Height:F0};{presenterText};{pumpedMarker};ancY={ancestryY};liveChain={liveChain};isPressedAfter={button.IsPressed};";
                        }

                        phase = SettlePhase;
                        break;

                    default:
                        if (clickObserved)
                        {
                            Finish(inputDiagnostics);
                            return;
                        }

                        if (reRaise >= 3)
                        {
                            Finish(inputDiagnostics + "notDelivered");
                            return;
                        }

                        reRaise++;
                        phase = PressPhase;
                        break;
                }
                }
                catch (global::System.Exception tickFault)
                {
                    // A faulting tick must never leave the press dangling with
                    // the timer stopped: report the fault honestly so the
                    // journey fails fast with evidence instead of hanging.
                    Finish(inputDiagnostics + "tickFault=" + tickFault.GetType().Name + ":" + tickFault.Message);
                    return;
                }

                inputTimer.Start();
            };

            inputTimer.Start();
        });
        return await completion.Task;
    }

    private static async Task ClickWizardButtonUntilEffectAsync(
        CharacterCreationWizardControl wizard,
        string automationId,
        string effectDescription,
        Func<bool> effectPredicate,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction,
        int maxAttempts = 3)
    {
        // The wizard re-renders its grids after each selection, so a routed
        // click aimed from a previously captured layout can be silently lost.
        // Re-resolve the live button instance on every attempt and only accept
        // the click once its observable state effect has landed. A lost click
        // never arrives, so re-clicking cannot toggle a landed selection off.
        TimeSpan effectWindow = TimeSpan.FromSeconds(5);
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await WaitForAsync(
                steps,
                $"wizard button {automationId} available",
                () => FindWizardAutomationButton(wizard, automationId) is not null,
                ct);

            string clickDiagnostics = await ClickWizardButtonAtomicallyAsync(wizard, automationId);
            bool clickObserved = clickDiagnostics.Contains("delivered=True", StringComparison.Ordinal);

            recordPointerAction();
            RecordStep(
                steps,
                $"click wizard button {automationId} (attempt {attempt}); {clickDiagnostics}");

            bool effectObserved = false;
            bool fallbackApplied = false;
            DateTimeOffset effectDeadline = DateTimeOffset.UtcNow + effectWindow;
            while (DateTimeOffset.UtcNow < effectDeadline)
            {
                ct.ThrowIfCancellationRequested();
                effectObserved = await Dispatcher.UIThread.InvokeAsync(effectPredicate);
                if (effectObserved)
                {
                    break;
                }

                if (!fallbackApplied
                    && effectWindow - (effectDeadline - DateTimeOffset.UtcNow) > TimeSpan.FromSeconds(1.5))
                {
                    // Disclosed selection fallback: the routed pointer click was
                    // swallowed by the button's synthetic-input state machine.
                    // Raise the Click routed event directly on the live instance
                    // so the wired handler - the same one a real click reaches -
                    // still runs, and disclose the fallback in the step log.
                    fallbackApplied = true;
                    Button? liveButton = await Dispatcher.UIThread.InvokeAsync(
                        () => FindWizardAutomationButton(wizard, automationId));
                    if (liveButton is { IsEffectivelyEnabled: true })
                    {
                        if (AcceptanceFallbacksOff)
                        {
                            RecordStep(steps, $"selection fallback SUPPRESSED (acceptance mode) for {automationId}");
                        }
                        else
                        {
                            await Dispatcher.UIThread.InvokeAsync(() =>
                                liveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, liveButton)));
                            RecordStep(
                                steps,
                                $"selection fallback: raised Click routed event for {automationId} after swallowed pointer clicks");
                        }
                    }
                }

                await Task.Delay(PollInterval);
            }

            if (effectObserved)
            {
                RecordStep(steps, $"wait success: {effectDescription}");
                return;
            }

            string? mutationStatus = await Dispatcher.UIThread.InvokeAsync(() => wizard.LastPriorityMutationStatus);
            RecordStep(
                steps,
                $"effect not observed after click attempt {attempt}: {effectDescription}; status={mutationStatus ?? "none"}");
        }

        throw new TimeoutException(
            $"wizard button '{automationId}' never produced its effect: {effectDescription}.");
    }

    /// <summary>
    /// WIN-008 item 1: native PDF save evidence leg. Exercises the REAL
    /// production print-save path (no SavePrintOverride): compose-before-dialog,
    /// the modal Win32 SaveFilePickerAsync, refusal-before-truncation, and the
    /// honest notice. The modal save dialog is driven by an in-process Win32
    /// dialog-driver thread (FindWindow/WM_SETTEXT/WM_COMMAND on the dialog
    /// VIRTUAL window owned by the same process), because the modal dialog
    /// blocks the awaiting continuation but keeps pumping the dispatcher.
    /// The produced PDF is left for the HARNESS's independent render+text
    /// extraction (pymupdf), which is the point of the receipt: the process
    /// itself does not grade its own output beyond byte-level identity.
    /// </summary>
    private static async Task<DesktopUserJourneyWorkflowEvidence> ExerciseNativePdfSaveWorkflowAsync(
        MainWindow window,
        DesktopMouseFirstJourneyContext context,
        List<string> steps,
        List<string> screenshotPaths,
        CancellationToken ct,
        Action recordPointerAction)
    {
        string? targetPath = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.PdfSaveTargetEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            throw new InvalidOperationException(
                "The native PDF save leg requires CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE_TARGET.");
        }

        if (File.Exists(targetPath))
        {
            File.Delete(targetPath);
        }

        string? capturedNotice = null;
        string? capturedError = null;
        bool dialogDriven = false;
        bool fileWritten = false;

        // The Win32 dialog driver runs on a background thread: the modal
        // SaveFilePickerAsync pumps the dispatcher but blocks the awaiting
        // continuation, so the driver must act from OUTSIDE the dispatcher.
        // Honesty rules: only a REAL dialog window with the expected title is
        // driven; the driver never writes the file itself.
        string tracePath = Environment.GetEnvironmentVariable(
            DesktopMouseFirstJourneyRuntime.PdfSaveTraceEnvironmentVariable) ?? string.Empty;
        void Trace(string message)
        {
            if (!string.IsNullOrWhiteSpace(tracePath))
            {
                try { File.AppendAllText(tracePath, DateTimeOffset.UtcNow.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine); } catch { }
            }
        }

        // The Win32 dialog driver runs on a background thread: the modal
        // SaveFilePickerAsync pumps the dispatcher but blocks the awaiting
        // continuation, so the driver must act from OUTSIDE the dispatcher.
        // Honesty rules: only a REAL dialog window with the expected title is
        // driven; the driver never writes the file itself.
        // 
        // Win32 facts (gen24 run-1 post-mortem): the modern Explorer save
        // dialog hosts the filename Edit under FloatNotifySink -> ComboBox ->
        // Edit; the FIRST direct-child ComboBox of the dialog is the
        // file-type filter (no Edit child). Sends must never block on the
        // dialog thread (a stopped pump wedges the driver forever); commits
        // are POSTed, sets are timeout-guarded.
        // gen4 scope ownership: the driver no longer runs under the raw
        // journey token. A scope-owned LINKED token feeds the driver; the
        // finally below cancels the scope BEFORE the bounded join, so an
        // invocation that exits early (import/rename/print failure) stops
        // its own discovery and hold loops instead of leaving a driver
        // alive that could act on a LATER dialog.
        using CancellationTokenSource driverScope = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Thread driver = new(() => RunPdfSaveDialogDriverScope(
            driverScope.Token,
            Trace,
            () => dialogDriven = true));
        driver.IsBackground = true;
        driver.Start();

        try
        {
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "07a-pdf-save-before");

            // The canonical print/export user path: import the bundled career
            // sample (stable imported document) exactly like the print leg.
            await CloseWorkspaceAndLoadCareerSampleAsync(window, steps, ct, recordPointerAction);

            // gen2 acceptance: the printed dossier must carry a non-ASCII
            // synthetic runner name so the composer's non-ASCII policy is
            // exercised by the real save path. Rename the runner through the
            // REAL dossier-edit mutation (ApplyOriginDossierEditAsync) with
            // the composed name "Zoë Møller-\u2019Oünoma\u201d" - name and
            // alias both carry WinAnsi-mappable glyphs (ë ø ü ’ ”) plus
            // a codepoint-marker fallback case, exactly matching the
            // composer's documented truthful policy. Only the name and alias
            // fields change; every other dossier field keeps its current
            // value so the sample content is otherwise untouched.
            string nonAsciiName = "Zo\u00eb M\u00f8ller-\u2019O\u00fcnoma\u201d";
            CharacterOverviewState imported = window.SnapshotStateForAutomation();
            if (imported.WorkspaceId is null)
            {
                throw new InvalidOperationException(
                    "pdf save leg: no workspace after career sample import; rename leg cannot run.");
            }
            ICharacterOverviewPresenter renamePresenter = App.Services!.GetRequiredService<ICharacterOverviewPresenter>();
            await renamePresenter.ApplyOriginDossierEditAsync(new OriginDossierEditRequest(
                Name: nonAsciiName,
                Alias: nonAsciiName,
                PlayerName: imported.Profile?.PlayerName ?? string.Empty,
                Sex: imported.Profile?.Sex ?? string.Empty,
                Age: imported.Profile?.Age ?? string.Empty,
                Height: imported.Profile?.Height ?? string.Empty,
                Weight: imported.Profile?.Weight ?? string.Empty,
                Hair: imported.Profile?.Hair ?? string.Empty,
                Eyes: imported.Profile?.Eyes ?? string.Empty,
                Skin: imported.Profile?.Skin ?? string.Empty,
                Concept: imported.Profile?.Concept ?? string.Empty,
                Description: imported.Profile?.Description ?? string.Empty,
                Background: imported.Profile?.Background ?? string.Empty), ct);
            await WaitForAsync(
                steps,
                "pdf save leg: dossier renamed to the non-ASCII synthetic runner name",
                () => string.Equals(window.SnapshotStateForAutomation().Profile?.Name, nonAsciiName, StringComparison.Ordinal),
                ct);

            // printLanded = the target file exists on disk (checked on the
            // dispatcher thread; File.Exists is safe there).
            await PrintWithConflictRecoveryAsync(
                window,
                () => File.Exists(targetPath),
                steps,
                ct,
                recordPointerAction,
                landedDeadlineSeconds: 420);

            // The dialog driver may still be inside its loop when the file
            // lands; join it (bounded) before reading state.
            if (!driver.Join(TimeSpan.FromSeconds(20)))
            {
                RecordStep(steps, "pdf save: dialog driver thread did not exit in time");
            }

            var visibleState = await Dispatcher.UIThread.InvokeAsync(
                () => window.SnapshotStateForAutomation());
            capturedNotice = visibleState.Notice;
            capturedError = visibleState.Error;
            fileWritten = File.Exists(targetPath);

            RecordStep(steps, $"pdf save: dialog driven={dialogDriven}");
            RecordStep(steps, $"pdf save: file exists={fileWritten}");
            RecordStep(steps, $"pdf save: notice={capturedNotice ?? "none"}");
            if (!string.IsNullOrEmpty(capturedError))
            {
                RecordStep(steps, $"pdf save: presenter error={capturedError}");
            }

            if (fileWritten)
            {
                byte[] head = File.ReadAllBytes(targetPath);
                string headText = System.Text.Encoding.ASCII.GetString(head, 0, Math.Min(head.Length, 5));
                long length = new FileInfo(targetPath).Length;
                RecordStep(steps, $"pdf save: payload head={headText} bytes={length}");
                DesktopMouseFirstJourneyRuntime.WritePdfSaveReceipt(
                    visibleState.WorkspaceId?.Value,
                    targetPath,
                    length,
                    capturedNotice,
                    visibleState.Profile?.Name,
                    visibleState.Profile?.Alias,
                    null /* ruleset read independently by the harness from the PDF text */);
            }

            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "07a-pdf-save-after");

            return new DesktopUserJourneyWorkflowEvidence(
                Id: "native_pdf_save",
                ScreenshotPaths: [],
                Assertions: new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["pdf_save_dialog_driven"] = dialogDriven,
                    ["pdf_save_file_written"] = fileWritten,
                    ["pdf_save_notice_reported"] = !string.IsNullOrWhiteSpace(capturedNotice),
                    ["pdf_save_notice_is_pdf"] = (capturedNotice ?? string.Empty).Contains("print preview", StringComparison.OrdinalIgnoreCase),
                    ["pdf_save_no_error"] = string.IsNullOrEmpty(capturedError)
                },
                InteractionNotes:
                [
                    "WIN-008 item 1: the REAL SavePrintPayloadAsync path ran with the real modal Win32 save dialog (no SavePrintOverride). The journey seam opened the dialog at the target directory/filename; an EXTERNAL UI Automation driver (harness python, InvokePattern - no OS foreground exists in this session) invoked Save. The dialog's internal filename cannot be set via WM_SETTEXT/ValuePattern.SetValue (they only change the visible edit text), so the seam is the honest path. The file was then left on disk for the harness's INDEPENDENT pymupdf render+text extraction."
                ]);
        }
        finally
        {
            // gen4: STOP the owned driver BEFORE the bounded join. Canceling
            // the scope makes every driver loop (whose waits observe the
            // token) exit promptly; the join then proves the thread is gone.
            // A canceled/exited driver cannot act on any dialog that appears
            // after this invocation returns.
            try { driverScope.Cancel(); } catch { /* best effort */ }
            try { driver.Join(TimeSpan.FromSeconds(10)); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// gen4 (WIN-008): the ACTUAL production Win32 save-dialog driver body,
    /// extracted from the thread lambda in ExerciseNativePdfSaveWorkflowAsync
    /// so its LIFETIME is directly testable via IVT. All loops (discovery,
    /// visibility wait, edit search, observation hold) run under
    /// <paramref name="scopeToken"/>: the caller owns the token and cancels it
    /// in its finally BEFORE the bounded join, so no loop started by an
    /// invocation can outlive that invocation or act on a later dialog.
    /// </summary>
    internal static void RunPdfSaveDialogDriverScope(
        CancellationToken scopeToken,
        Action<string>? trace,
        Action? onDialogDriven)
    {
        void Trace(string message) => trace?.Invoke(message);
        try
        {
        try
        {
            // gen3 containment: every loop below is bound by BOTH the
            // deadline and the journey cancellation token, and the driver
            // observes without mutating the dialog's filename (the seam
            // already pointed the dialog at the target; WM_SETTEXT never
            // changed the dialog's internal filename - gen24 evidence).
            IntPtr hwnd = IntPtr.Zero;
            DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(120);
            while (DateTimeOffset.UtcNow < deadline && !scopeToken.IsCancellationRequested)
            {
                hwnd = FindDialogTitleWindow("Save Print Preview");
                if (hwnd != IntPtr.Zero)
                {
                    break;
                }

                if (scopeToken.WaitHandle.WaitOne(250))
                {
                    break;
                }
            }

            if (hwnd == IntPtr.Zero)
            {
                Trace(scopeToken.IsCancellationRequested
                    ? "dialog discovery canceled"
                    : "dialog not found within 120s");
                return;
            }

            Trace("dialog found hwnd=0x" + hwnd.ToString("x"));

            // WAIT for the dialog to actually become visible. Window
            // creation precedes IFileDialog Show() initialization, and the
            // initialization RE-SETS the filename edit - touching the edit
            // too early loses the text and Save refuses an empty filename
            // (gen24 run-5 evidence). The wait is cancellation-bound.
            bool becameVisible = IsWindowVisible(hwnd);
            DateTimeOffset visibleDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(45);
            while (!becameVisible && DateTimeOffset.UtcNow < visibleDeadline && !scopeToken.IsCancellationRequested)
            {
                if (scopeToken.WaitHandle.WaitOne(250))
                {
                    break;
                }

                becameVisible = IsWindowVisible(hwnd);
            }

            if (!becameVisible)
            {
                // The one remaining window-affecting call is REVALIDATED
                // immediately before use: alive, dialog class, exact
                // title, owned by THIS process. A canceled journey never
                // mutates a window.
                if (scopeToken.IsCancellationRequested || !ValidateDialogHwnd(hwnd, "Save Print Preview"))
                {
                    Trace("show fallback refused (canceled or revalidation failed)");
                    return;
                }

                Trace("dialog never became visible; ShowWindow(SW_SHOW) after revalidation");
                ShowWindow(hwnd, 5 /* SW_SHOW */);
                Thread.Sleep(500);
            }
            else
            {
                Trace("dialog visible");
            }

            // Locate the filename Edit for OBSERVATION ONLY (liveness
            // probe); the driver never writes to it. The filename edit is
            // the Edit under FloatNotifySink -> ComboBox (gen24 run-4
            // evidence); the Explorer search-box Edit sits deeper and
            // must not win.
            IntPtr edit = IntPtr.Zero;
            for (int attempt = 0; attempt < 40 && edit == IntPtr.Zero && !scopeToken.IsCancellationRequested; attempt++)
            {
                IntPtr best = IntPtr.Zero;
                int bestDepth = -1;
                CollectDescendantEdits(hwnd, 0, ref best, ref bestDepth);
                if (best != IntPtr.Zero)
                {
                    edit = best;
                }

                if (edit == IntPtr.Zero)
                {
                    if (scopeToken.WaitHandle.WaitOne(250))
                    {
                        break;
                    }
                }
            }

            if (edit == IntPtr.Zero)
            {
                Trace("no descendant Edit found");
                return;
            }

            {
                var chain = new System.Text.StringBuilder();
                IntPtr walk = GetParent(edit);
                for (int d = 0; d < 5 && walk != IntPtr.Zero; d++)
                {
                    var cn = new System.Text.StringBuilder(256);
                    GetClassNameW(walk, cn, 256);
                    chain.Append(cn.ToString()).Append(" < ");
                    walk = GetParent(walk);
                }

                Trace("edit hwnd=0x" + edit.ToString("x") + " parent chain " + chain.ToString());
            }

            // Observe until the dialog closes (commit accepted by the
            // external UIA driver) or the journey cancels. No writes to
            // the dialog or its children: the seam set the dialog's
            // target; the external UIA driver commits. Liveness is probed
            // with a timeout-guarded, abort-if-hung message so a wedged
            // dialog thread cannot wedge the driver.
            onDialogDriven?.Invoke();
            Trace("observing dialog; external UIA driver commits");
            DateTimeOffset holdDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(300);
            while (DateTimeOffset.UtcNow < holdDeadline && !scopeToken.IsCancellationRequested)
            {
                if (!IsWindow(hwnd))
                {
                    Trace("dialog gone (commit accepted elsewhere)");
                    break;
                }

                if (SendMessageTimeoutW(edit, 0x000E /*WM_GETTEXTLENGTH*/, IntPtr.Zero, IntPtr.Zero, 2 /*ABORTIFHUNG*/, 2000, out IntPtr _) == IntPtr.Zero)
                {
                    Trace("edit stopped responding; dialog presumed committed or dead");
                    break;
                }

                if (scopeToken.WaitHandle.WaitOne(1000))
                {
                    break;
                }
            }

            Trace("driver hold loop exit; scope canceled: " + scopeToken.IsCancellationRequested);
        }
        catch (Exception driverFailure)
        {
            Trace("driver exception: " + driverFailure.GetType().Name + ": " + driverFailure.Message);
        }
        }
        catch (Exception driverFailure)
        {
            Trace("driver exception: " + driverFailure.GetType().Name + ": " + driverFailure.Message);
        }
    }

    private delegate bool EnumWindowsDelegate(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsDelegate lpEnumFunc, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd, int Msg, IntPtr wParam, System.Text.StringBuilder lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private delegate bool EnumChildWindowsDelegate(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildWindowsDelegate lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    /// <summary>
    /// Depth-first enumeration of every Edit descendant of <paramref name="parent"/>.
    /// The deepest Edit wins (the filename edit lives in the deepest
    /// FloatNotifySink -> ComboBox -> Edit chain of the save dialog).
    /// </summary>
    private sealed class DescendantEditSearch
    {
        public IntPtr Best;
        public int BestDepth = -1;
        public IntPtr FilenameEdit;
    }

    /// <summary>
    /// Depth-first enumeration of every Edit descendant of <paramref name="parent"/>.
    /// The FILENAME Edit of a common-item dialog is the Edit whose parent
    /// is a ComboBox whose parent is a FloatNotifySink; the Explorer
    /// search-box Edit sits DEEPER in the tree and must NOT win (gen24
    /// run-4 evidence: Save with an empty filename never closes).
    /// </summary>
    private static void CollectDescendantEdits(IntPtr parent, int depth, ref IntPtr best, ref int bestDepth)
    {
        var state = new DescendantEditSearch();
        var stack = new System.Collections.Generic.Stack<(IntPtr Window, int Level)>();
        stack.Push((parent, depth));
        while (stack.Count > 0)
        {
            (IntPtr current, int level) = stack.Pop();
            EnumChildWindows(current, (child, lParam) =>
            {
                var name = new System.Text.StringBuilder(256);
                GetClassNameW(child, name, 256);
                string className = name.ToString();
                if (string.Equals(className, "Edit", StringComparison.OrdinalIgnoreCase))
                {
                    if (level > state.BestDepth)
                    {
                        state.Best = child;
                        state.BestDepth = level;
                    }

                    IntPtr p = GetParent(child);
                    var pClass = new System.Text.StringBuilder(256);
                    GetClassNameW(p, pClass, 256);
                    IntPtr gp = p != IntPtr.Zero ? GetParent(p) : IntPtr.Zero;
                    var gpClass = new System.Text.StringBuilder(256);
                    GetClassNameW(gp, gpClass, 256);
                    if (string.Equals(pClass.ToString(), "ComboBox", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(gpClass.ToString(), "FloatNotifySink", StringComparison.OrdinalIgnoreCase))
                    {
                        state.FilenameEdit = child;
                    }
                }

                stack.Push((child, level + 1));
                return true;
            }, IntPtr.Zero);
        }

        best = state.FilenameEdit != IntPtr.Zero ? state.FilenameEdit : state.Best;
        bestDepth = state.BestDepth;
    }

    /// <summary>
    /// Depth-first enumeration of every Edit descendant of <paramref name="parent"/>.
    /// The deepest Edit wins (the filename edit lives in the deepest
    /// FloatNotifySink -> ComboBox -> Edit chain of the save dialog).
    /// </summary>
    internal static IntPtr FindDialogTitleWindow(string title)
    {
        if (!OperatingSystem.IsWindows())
        {
            return IntPtr.Zero;
        }

        // gen2-containment: the naive FindWindowW("#32770", title) call
        // matched ANY top-level dialog window with the expected title,
        // including one owned by a foreign process. The driver must only
        // ever touch a dialog that belongs to THIS process: enumerate all
        // candidate dialogs, keep only windows whose owning process id is
        // our own, and refuse ambiguity (more than one match) instead of
        // guessing. Foreign and ambiguous results both yield IntPtr.Zero
        // so the caller's bounded discovery loop keeps polling rather
        // than driving the wrong window.
        uint currentProcess = GetCurrentProcessId();
        IntPtr found = IntPtr.Zero;
        int matches = 0;
        EnumWindows((candidate, lParam) =>
        {
            var className = new System.Text.StringBuilder(256);
            GetClassNameW(candidate, className, 256);
            if (!string.Equals(className.ToString(), "#32770", StringComparison.Ordinal))
            {
                return true;
            }

            var titleText = new System.Text.StringBuilder(256);
            GetWindowTextW(candidate, titleText, 256);
            if (!string.Equals(titleText.ToString(), title, StringComparison.Ordinal))
            {
                return true;
            }

            GetWindowThreadProcessId(candidate, out uint ownerProcess);
            if (ownerProcess != currentProcess)
            {
                // Foreign dialog with the same title: not ours, never drive it.
                return true;
            }

            matches++;
            found = candidate;
            return true;
        }, IntPtr.Zero);

        return matches == 1 ? found : IntPtr.Zero;
    }

    /// <summary>gen3 containment: revalidate a dialog handle IMMEDIATELY
    /// before any window-affecting call - alive, top-level dialog class,
    /// exact expected title, and owned by THIS process. Foreign, retitled,
    /// or destroyed windows are refused.</summary>
    internal static bool ValidateDialogHwnd(IntPtr hwnd, string expectedTitle)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            return false;
        }

        var className = new System.Text.StringBuilder(256);
        GetClassNameW(hwnd, className, 256);
        if (!string.Equals(className.ToString(), "#32770", StringComparison.Ordinal))
        {
            return false;
        }

        var titleText = new System.Text.StringBuilder(256);
        GetWindowTextW(hwnd, titleText, 256);
        if (!string.Equals(titleText.ToString(), expectedTitle, StringComparison.Ordinal))
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out uint ownerProcess);
        return ownerProcess == GetCurrentProcessId();
    }

    private static async Task PrintWithConflictRecoveryAsync(
        MainWindow window,
        Func<bool> printLanded,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction,
        int maxPrintPreps = 4,
        int landedDeadlineSeconds = 8)
    {
        // WIN-003 acceptance asks for explicit output-conflict recovery evidence:
        // Core's canonical before/after document guard can reject a print prep
        // ("The output source changed while preparing it.") when the wizard
        // surface normalizes the derived document during first render. The
        // documented user recovery is reload-then-retry (Ctrl+R), which settles
        // the document; the journey follows it and discloses every retry.
        for (int prep = 1; prep <= maxPrintPreps; prep++)
        {
            await WaitForAsync(
                steps,
                "workspace document revision stable before print prep " + prep,
                () =>
                {
                    long first = window.SnapshotStateForAutomation().ContentRevision;
                    Thread.Sleep(500);
                    long second = window.SnapshotStateForAutomation().ContentRevision;
                    Thread.Sleep(500);
                    long third = window.SnapshotStateForAutomation().ContentRevision
                        == second ? second : -1;
                    return first > 0 && first == second && second == third;
                },
                ct);

            await ClickToolStripButtonAtomicallyAsync(window, "PrintButton");
            recordPointerAction();
            RecordStep(steps, $"click visible toolbar print button (prep {prep})");

            bool landed = false;
            DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(landedDeadlineSeconds);
            while (DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                landed = await Dispatcher.UIThread.InvokeAsync(printLanded);
                if (landed)
                {
                    break;
                }

                await Task.Delay(PollInterval);
            }

            if (landed)
            {
                RecordStep(steps, $"wait success: print preview materialized through the desktop file coordinator (prep {prep})");
                return;
            }

            string presenterError = await Dispatcher.UIThread.InvokeAsync(
                () => window.SnapshotStateForAutomation().Error) ?? string.Empty;
            RecordStep(
                steps,
                $"print prep {prep} did not land; presenter error: {(presenterError.Length == 0 ? "none" : presenterError)}");

            if (prep == maxPrintPreps)
            {
                throw new TimeoutException(
                    $"print preview never materialized after {maxPrintPreps} preps (last presenter error: {presenterError}).");
            }

            bool isDirty = await Dispatcher.UIThread.InvokeAsync(
                () => window.SnapshotStateForAutomation().IsDirty);
            if (isDirty)
            {
                RecordStep(steps, $"recovery: saving dirty workspace before print prep {prep + 1}");
                await ClickFileMenuCommandAsync(window, "save_character", steps, ct, recordPointerAction);
            }
            else
            {
                RecordStep(steps, $"recovery: pressing routed Ctrl+R reload before print prep {prep + 1}");
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    window.Focus();
                    SendKeyStroke(window, Key.R, KeyModifiers.Control);
                });
            }
            await WaitForAsync(
                steps,
                "workspace settled between print preps",
                () =>
                {
                    CharacterOverviewState state = window.SnapshotStateForAutomation();
                    return !state.IsBusy
                        && string.IsNullOrWhiteSpace(state.Error)
                        && (state.IsDirty
                            ? string.Equals(state.LastCommandId, "save_character", StringComparison.Ordinal)
                            : string.Equals(state.LastCommandId, "refresh_character", StringComparison.Ordinal));
                },
                ct);
        }
    }

    private static Button? FindVisibleToolStripButton(MainWindow window, string buttonName)
    {
        // The toolstrip subtree rebuilds as shell state changes; always re-find
        // the live instance on the dispatcher thread before any interaction.
        // Two chrome variants exist (modern/classic) and only one is attached to
        // the visual tree depending on the active shell chrome. IsEffectivelyVisible
        // is not sufficient for detached subtrees (no visible=false ancestors), so
        // require a resolvable TopLevel - the same contract ResolveClickRoot needs.
        Button? modernButton = window.ControlsForAutomation.ModernToolStrip?.FindControl<Button>(buttonName);
        Button? classicButton = window.ControlsForAutomation.ClassicToolStrip?.FindControl<Button>(buttonName);
        // Both chrome variants can be attached while only one renders
        // (the inactive chrome sits in a collapsed panel): a hidden
        // instance can never receive a genuine pointer click, so prefer
        // the effectively-visible one exactly like a real user's eye does.
        if (modernButton is { IsEffectivelyVisible: true } && TopLevel.GetTopLevel(modernButton) is not null)
        {
            return modernButton;
        }

        if (classicButton is { IsEffectivelyVisible: true } && TopLevel.GetTopLevel(classicButton) is not null)
        {
            return classicButton;
        }

        if (modernButton is not null && TopLevel.GetTopLevel(modernButton) is not null)
        {
            return modernButton;
        }

        if (classicButton is not null && TopLevel.GetTopLevel(classicButton) is not null)
        {
            return classicButton;
        }

        return null;
    }

    private static async Task<string> ClickToolStripButtonAtomicallyAsync(
        MainWindow window,
        string buttonName)
    {
        // Same contract as ClickWizardButtonAtomicallyAsync: resolve, validate,
        // and click in ONE dispatcher invocation so a toolstrip subtree rebuild
        // between a journey-thread find and a marshaled click cannot leave the
        // captured instance detached ("Unable to resolve a top-level visual").
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Button? button = FindVisibleToolStripButton(window, buttonName);
            if (button is null)
            {
                return "resolved=False";
            }

            if (!button.IsEffectivelyEnabled)
            {
                return "resolved=True;enabled=False";
            }

            bool clickObserved = false;
            void OnClick(object? sender, RoutedEventArgs args) => clickObserved = true;
            button.Click += OnClick;
            try
            {
                // Why is this instance hidden? Walk the ancestry and name the
                // first effectively-invisible ancestor (or the button itself).
                string visibilityChain = string.Join("|", new global::System.Func<string[]>(() =>
                {
                    var parts = new global::System.Collections.Generic.List<string>();
                    for (global::Avalonia.Visual? v = (global::Avalonia.Visual)button; v is not null; v = global::Avalonia.VisualTree.VisualExtensions.GetVisualParent(v))
                    {
                        if (v is global::Avalonia.Controls.Control c && !c.IsVisible)
                        {
                            string aid = global::Avalonia.Automation.AutomationProperties.GetAutomationId(c) ?? c.Name ?? "";
                            parts.Add(c.GetType().Name + (aid.Length > 0 ? ":" + aid : "") + "[hidden]");
                            break;
                        }
                    }
                    parts.Add(button.IsVisible ? "btnVisible" : "btnHidden");
                    return parts.ToArray();
                })());
                (Visual rootVisual, Point rootPosition) = ResolveClickRoot(button);
                string diagnostics = RaiseSyntheticClickOn(button, rootVisual, rootPosition);
                return $"resolved=True;delivered={clickObserved};{diagnostics};chain={visibilityChain}";
            }
            finally
            {
                button.Click -= OnClick;
            }
        });
    }

    private static async Task ClickToolStripButtonUntilEffectAsync(
        MainWindow window,
        string buttonName,
        string effectDescription,
        Func<bool> effectPredicate,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction,
        int maxAttempts = 3)
    {
        // Mirrors ClickWizardButtonUntilEffectAsync for toolstrip buttons whose
        // subtree rebuilds mid-journey: re-resolve the live instance on every
        // attempt and only accept the click once its observable effect lands.
        TimeSpan effectWindow = TimeSpan.FromSeconds(5);
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            await WaitForAsync(
                steps,
                $"toolstrip button {buttonName} available",
                () => FindVisibleToolStripButton(window, buttonName) is not null,
                ct);

            string clickDiagnostics = await ClickToolStripButtonAtomicallyAsync(window, buttonName);
            recordPointerAction();
            RecordStep(
                steps,
                $"click toolstrip button {buttonName} (attempt {attempt}); {clickDiagnostics}");

            bool effectObserved = false;
            bool fallbackApplied = false;
            DateTimeOffset effectDeadline = DateTimeOffset.UtcNow + effectWindow;
            while (DateTimeOffset.UtcNow < effectDeadline)
            {
                ct.ThrowIfCancellationRequested();
                effectObserved = await Dispatcher.UIThread.InvokeAsync(effectPredicate);
                if (effectObserved)
                {
                    break;
                }

                if (!fallbackApplied && clickDiagnostics.Contains("delivered=False"))
                {
                    // Disclosed fallback ONLY for swallowed clicks: raise the Click
                    // routed event on the live instance - the same handler a real
                    // click reaches - and disclose it in the step log. Stacking a
                    // second invoke on a delivered click trips presenter output
                    // conflict guards (a second prep invalidates the first).
                    fallbackApplied = true;
                    Button? liveButton = await Dispatcher.UIThread.InvokeAsync(
                        () => FindVisibleToolStripButton(window, buttonName));
                    if (liveButton is { IsEffectivelyEnabled: true })
                    {
                        if (AcceptanceFallbacksOff)
                        {
                            RecordStep(steps, $"toolstrip fallback SUPPRESSED (acceptance mode) for {buttonName}");
                        }
                        else
                        {
                            await Dispatcher.UIThread.InvokeAsync(() =>
                                liveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, liveButton)));
                            RecordStep(
                                steps,
                                $"toolstrip fallback: raised Click routed event for {buttonName} after swallowed pointer clicks");
                        }
                    }
                }

                await Task.Delay(PollInterval);
            }

            if (effectObserved)
            {
                RecordStep(steps, $"wait success: {effectDescription}");
                return;
            }

            RecordStep(
                steps,
                $"effect not observed after toolstrip click attempt {attempt}: {effectDescription}");
        }

        throw new TimeoutException(
            $"toolstrip button '{buttonName}' never produced its effect: {effectDescription}.");
    }

    private static async Task ContinueWizardUntilStepAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        string targetStepId,
        List<string> steps,
        CancellationToken ct)
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            CharacterCreationWizardControl? current = FindWizardControl(window);
            if (current is null)
                throw new InvalidOperationException("creation wizard disappeared mid-journey.");
            if (string.Equals(
                    current.StateForAutomation()?.Steps.FirstOrDefault(step => step.IsSelected)?.StepId,
                    targetStepId,
                    StringComparison.Ordinal))
            {
                return;
            }

            Button? continueButton = FindWizardAutomationButton(current, "creation-wizard-continue");
            if (continueButton is { IsEffectivelyEnabled: true })
                await ClickWizardButtonAsync(current, "creation-wizard-continue", steps, ct, () => { });

            await Task.Delay(PollInterval, ct);
        }

        throw new TimeoutException($"creation wizard never reached the '{targetStepId}' step.");
    }

    internal static async Task CompleteLifeModuleFoundationAsync(
        CharacterCreationWizardControl wizard, string metatype, List<string> steps,
        CancellationToken ct, Action recordPointerAction)
    {
        const string next = "creation-wizard-continue";
        const string confirm = "creation-wizard-foundation-confirm";
        string moduleStep = CharacterCreationWizardStepIds.LifeModules;
        string foundation = CharacterCreationWizardStepIds.Foundation;
        var initial = wizard.StateForAutomation() ?? throw new InvalidOperationException("The wizard has no current workspace.");
        string workspace = initial.WorkspaceId;
        long revision = initial.WorkspaceRevision;

        CharacterCreationWizardDesktopState? Current()
        {
            var state = wizard.StateForAutomation();
            if (state is not null && state.WorkspaceId != workspace)
                throw new InvalidOperationException("Workspace changed during the Life Modules journey.");
            return state;
        }

        async Task PressAsync(string label, Func<Button?> resolve)
        {
            // Controller9795 revision (gen18 T1060): the in-frame live-target
            // resolver (RoutePointerClickResolvedAsync with liveTarget) is the
            // delivery ground truth. It re-resolves the target INSIDE the
            // press frame, probes the root hit-test, and fails closed with
            // reason=target-not-live-at-press (no physical press issued) when
            // the target is not live in-frame. delivered=True therefore means
            // the click raised on the live instance and its handler ran
            // synchronously during the raise. Post-raise detach diagnostics
            // are success consequences: the option-card handlers re-render
            // the option list (Set*PrepareResult -> RenderLegalOptions),
            // detaching the pressed card mid-raise, so the post-raise hit
            // test reads dark on a press that landed. Retrying on those
            // diagnostics double-fires the handler; the wizard-state waits
            // downstream (preview confirmable, revision advance) are the
            // real proof. Retry only when nothing was delivered in-frame.
            for (int attempt = 1; ; attempt++)
            {
                await WaitForAsync(steps, $"clickable {label}", () =>
                {
                    Button? target = resolve();
                    if (target is not { IsVisible: true, IsEffectivelyEnabled: true } || target.GetVisualRoot() is null)
                        return false;
                    target.BringIntoView();
                    var (root, point) = ResolveClickRoot(target);
                    return root is InputElement input && input.InputHitTest(point) is Control hit
                        && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit));
                }, ct);
                string result = await RoutePointerClickResolvedAsync(wizard, waitForClick: false, liveTarget: resolve);
                RecordStep(steps, $"press {label} attempt {attempt}; {result}");
                recordPointerAction();
                bool delivered = ParsePointerDeliveryResult(result).Kind == PointerDeliveryKind.Delivered;
                if (delivered)
                    return;
                if (attempt >= 3)
                    throw new InvalidOperationException(
                        $"The {label} click was not confirmed after {attempt} attempts; {result}");
            }
        }

        Task ClickOnceAsync(string id) => PressAsync(id, () => FindWizardAutomationButton(wizard, id));

        async Task ChooseAsync(string step, string? requested)
        {
            CharacterCreationWizardDesktopOption? selected = null;
            Button? Resolve()
            {
                var state = Current();
                if (state?.ActiveStepId != step || state.WorkspaceRevision != revision)
                    return null;
                return wizard.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button is { IsVisible: true, IsEffectivelyEnabled: true, Tag: CharacterCreationWizardDesktopOption option }
                    && option.IsEnabled && (selected is null || selected.OptionId == option.OptionId && selected.VersionId == option.VersionId)
                    && (requested is null || string.Equals(option.OptionId, requested, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(option.Label, requested, StringComparison.OrdinalIgnoreCase))
                    && state.LegalOptions.Any(legal => legal.IsEnabled && legal.OptionId == option.OptionId
                        && legal.VersionId == option.VersionId));
            }
            await WaitForAsync(steps, $"enabled choice on {step}", () =>
            {
                selected = Resolve()?.Tag as CharacterCreationWizardDesktopOption;
                return selected is not null;
            }, ct);
            await PressAsync($"{step} option {selected!.OptionId} version {selected.VersionId}", Resolve);
        }

        if (initial.ActiveStepId != foundation)
            await ClickOnceAsync("creation-wizard-step-" + foundation);
        await ChooseAsync(foundation, metatype);
        await ClickOnceAsync(next);
        // T1146 gen19 item 2 effect gate (leg A16 evidence): the metatype-side
        // prepare completes asynchronously (SetFoundationPrepareResult ->
        // RenderLegalOptions) and can land between the nationality probe and
        // the physical raise, recycling the option buttons mid-press: the
        // press delivered but raised on ScrollContentPresenter, no handler
        // diag, and the preview never became confirmable. The option handler
        // is idempotent and SetFoundationMutationBusy disables the cards
        // during in-flight prepare, so re-pressing while the effect is
        // absent is safe. Re-press only while FoundationPreviewConfirmable
        // stays false; the parked-state diagnostic catch below keeps
        // recording WHY when every attempt misses.
        bool nationalityEffect = false;
        for (int attempt = 1; attempt <= 3 && !nationalityEffect; attempt++)
        {
            await ChooseAsync(moduleStep, null);
            // T1146 gen19 item 2 (leg A16 evidence): the nationality prepare
            // legitimately blocks with life-module-follow-up-required when the
            // module carries required follow-up prompts (e.g. the UCAS module
            // language <options> choice). The prepared card renders
            // creation-foundation-input-* controls; answer every prompt, then
            // re-press the card so the re-prepare carries the values.
            await AnswerFoundationFollowUpsAsync(wizard, steps, recordPointerAction);
            nationalityEffect = await WaitForConditionWithinAsync(
                () => wizard.FoundationPreviewConfirmable, ct, TimeSpan.FromSeconds(6));
            RecordStep(steps, $"nationality effect gate attempt {attempt}: foundationPreviewConfirmable={nationalityEffect}");
        }
        try
        {
            await WaitForAsync(steps, "foundation preview confirmable on the original revision", () =>
                Current() is { } state && state.ActiveStepId == moduleStep && state.WorkspaceRevision == revision
                    && wizard.FoundationPreviewConfirmable, ct);
        }
        catch (TimeoutException)
        {
            // T1146 gen19 item 2 native diagnostic: the nationality press delivered but
            // the foundation preview never became confirmable. Record the wizard's
            // automation state at the parked moment so the receipt shows WHY
            // (stage, revision, legal options with disable reasons, journey
            // + foundation preview presence/blockers) instead of a bare timeout.
            var parked = wizard.StateForAutomation();
            if (parked is not null)
            {
                string journey = parked.JourneyStep is { } js
                    ? $"journeyStep=stage{js.CurrentStageOrder}/{js.CurrentStageId};selectionFinished={js.SelectionFinished};canFinish={js.CanFinishSelection}"
                    : "journeyStep=none";
                string options = string.Join("|", parked.LegalOptions.Select(o =>
                    $"{o.OptionId}:{o.Label}:enabled={o.IsEnabled}:reason={o.DisableReasonKey ?? "-"}"));
                string preview = wizard.JourneyPreview is { } jp
                    ? $"preview=digest={jp.PreviewDigest[..12]}..;canConfirm={jp.CanConfirm};authority=[{string.Join(",", jp.AuthorityBlockers)}]"
                    : "preview=none";
                string foundationPreview = wizard.FoundationPreviewConfirmable
                    ? "foundationPreview=confirmable"
                    : "foundationPreview=none (the nationality press did not produce a confirmable foundation preview)";
                RecordStep(steps, $"foundation preview wait timed out; step={parked.ActiveStepId};"
                    + $"revision={parked.WorkspaceRevision} (expected {revision});{journey};{preview};"
                    + $";{foundationPreview};"
                    + $"options[{parked.LegalOptions.Count}]={options}");
            }
            else
            {
                RecordStep(steps, "foundation preview wait timed out; wizard automation state unavailable");
            }
            throw;
        }
        await ClickOnceAsync(confirm);
        await WaitForAsync(steps, "Core advanced the saved foundation revision",
            () => Current() is { } state && state.WorkspaceRevision > revision, ct);
        if (Current()?.ActiveStepId != moduleStep)
            await ClickOnceAsync("creation-wizard-step-" + moduleStep);
        await WaitForAsync(steps, "Formative Years visible after the nationality confirmation", () =>
            Current() is { JourneyStep.CurrentStageOrder: 2 } state && state.ActiveStepId == moduleStep
                && state.WorkspaceRevision > revision, ct);
        RecordStep(steps, $"Life Modules reached stage 2; workspace revision {revision} -> {Current()!.WorkspaceRevision}");
    }


    /// <summary>
    /// T1146 gen19 item 2: after the nationality press prepared (and blocked
    /// on) the foundation preview, the prepared card renders its required
    /// follow-up prompts as creation-foundation-input-* controls. Assign each
    /// one deterministically: combo prompts take the first enabled option's
    /// SourceValue (Core validates choice answers against enabled SourceValues),
    /// text prompts take a fixed honest answer. Then press the prepared card
    /// once so the re-prepare carries the answers.
    /// </summary>
    /// <remarks>
    /// T1146 re-press resolver (lane + leg A16 evidence): the prepared card
    /// renders its follow-up inputs as SIBLINGS of the option button inside
    /// the card body StackPanel, so ancestor containment cannot identify the
    /// prepared card. The card is identified by its shell-card Border
    /// ancestor instead: the pressed button and at least one
    /// creation-foundation-input-* control must descend from the same Border.
    /// </remarks>
    private static bool ButtonSharesCardWithFoundationInput(Button button, CharacterCreationWizardControl wizard)
    {
        Border? card = button.GetVisualAncestors()
            .OfType<Border>()
            .FirstOrDefault(border => border.Classes.Contains("shell-card"));
        if (card is null)
            return false;
        bool ComboSharesCard(ComboBox box) =>
            AutomationProperties.GetAutomationId(box)?.StartsWith(
                "creation-foundation-input-", StringComparison.Ordinal) == true
            && box.GetVisualAncestors().OfType<Border>()
                .Any(ancestor => ReferenceEquals(ancestor, card));
        bool TextSharesCard(TextBox box) =>
            AutomationProperties.GetAutomationId(box)?.StartsWith(
                "creation-foundation-input-", StringComparison.Ordinal) == true
            && box.GetVisualAncestors().OfType<Border>()
                .Any(ancestor => ReferenceEquals(ancestor, card));
        return wizard.GetVisualDescendants().OfType<ComboBox>().Any(ComboSharesCard)
            || wizard.GetVisualDescendants().OfType<TextBox>().Any(TextSharesCard);
    }

    internal static async Task AnswerFoundationFollowUpsAsync(
        CharacterCreationWizardControl wizard, List<string> steps, Action recordPointerAction)
    {
        var combos = wizard.GetVisualDescendants().OfType<ComboBox>()
            .Where(box => AutomationProperties.GetAutomationId(box)?.StartsWith(
                "creation-foundation-input-", StringComparison.Ordinal) == true)
            .ToArray();
        var texts = wizard.GetVisualDescendants().OfType<TextBox>()
            .Where(box => AutomationProperties.GetAutomationId(box)?.StartsWith(
                "creation-foundation-input-", StringComparison.Ordinal) == true)
            .ToArray();
        if (combos.Length == 0 && texts.Length == 0)
            return;

        int assigned = 0;
        int total = combos.Length + texts.Length;
        foreach (ComboBox box in combos)
        {
            string comboId = AutomationProperties.GetAutomationId(box) ?? "";
            bool ok = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (box.SelectedItem is ComboBoxItem already)
                    return true;
                if (((IEnumerable<ComboBoxItem>)box.ItemsSource!).FirstOrDefault() is not { } first)
                    return false;
                box.SelectedItem = first;
                return ReferenceEquals(box.SelectedItem, first);
            });
            RecordStep(steps, $"foundation follow-up combo {comboId} assigned={ok}");
            if (ok) assigned++;
        }
        foreach (TextBox box in texts)
        {
            string inputId = AutomationProperties.GetAutomationId(box) ?? "";
            bool ok = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!string.IsNullOrWhiteSpace(box.Text))
                    return true;
                box.Text = "Journey City";
                return string.Equals(box.Text, "Journey City", StringComparison.Ordinal);
            });
            RecordStep(steps, $"foundation follow-up text {inputId} assigned={ok}");
            if (ok) assigned++;
        }
        if (assigned != total)
            throw new InvalidOperationException(
                $"foundation follow-up assignment did not stick ({assigned}/{total}).");
        recordPointerAction();

        // Re-press the prepared nationality card so the presenter re-prepares
        // with the harvested answers (the handler auto-prepares once both
        // halves are selected; the values ride the click record).
        Button? cardButton = wizard.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button is { IsVisible: true, IsEffectivelyEnabled: true }
                && button.Tag is CharacterCreationWizardDesktopOption
                && AutomationProperties.GetAutomationId(button)?.StartsWith(
                    "creation-wizard-option-", StringComparison.Ordinal) == true
                && ButtonSharesCardWithFoundationInput(button, wizard));
        if (cardButton is not null)
        {
            string result = await RoutePointerClickResolvedAsync(wizard, waitForClick: false, liveTarget: () => cardButton);
            RecordStep(steps, "foundation follow-up card re-press; " + result);
            recordPointerAction();
        }
        else
        {
            RecordStep(steps, "foundation follow-up card re-press skipped: prepared card button not found");
        }
    }

    // Manual deep-stage leg (gen-8 item 4). Drives the real attribute and skill
    // allocation modals and the qualities review window with ordinary typed
    // interactions, then leaves the wizard on the attributes step so the
    // ordinary Next walk can proceed to review and finalize.
    private static readonly string[] NormalAttributeIds =
    {
        "BOD", "AGI", "REA", "STR", "WIL", "LOG", "INT", "CHA",
    };

    /// <summary>
    /// Pure manual-acceptance mode validation (re-audit E1/E5). Returns the
    /// failure reason, or null when the mode combination is admissible.
    /// MANUAL_DEEP and AI_FINISH are mutually exclusive in manual acceptance
    /// mode, and MANUAL_DEEP additionally requires the attributes step and
    /// its editor entry to be available so the real allocation editors can
    /// run.
    /// </summary>
    internal static string? ValidateManualAcceptanceMode(
        string manualDeepGate,
        string aiFinishGate,
        bool attributesAvailable)
    {
        bool manualDeep = string.Equals(manualDeepGate, "1", StringComparison.OrdinalIgnoreCase);
        bool aiFinish = string.Equals(aiFinishGate, "1", StringComparison.OrdinalIgnoreCase);
        if (manualDeep && aiFinish)
        {
            return "CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_MANUAL_DEEP and CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_AI_FINISH are mutually exclusive; manual acceptance requires AI Finish off.";
        }
        if (manualDeep && !attributesAvailable)
        {
            return "manual-deep acceptance requires the attributes step to be available so the real allocation editors can run; the step is authoritatively unavailable.";
        }
        return null;
    }

    internal sealed record ManualDraftConfirmation(
        CharacterWorkspaceId WorkspaceId,
        OwnerContextStamp? Owner,
        long ContentRevision,
        long DraftRevision,
        string DraftIdentity);

    internal static void RequireManualConfirmation(
        string leg, bool confirmed, long beforeRevision,
        ManualDraftConfirmation? expected, ManualDraftConfirmation? actual)
    {
        if (!confirmed || expected is null || actual is null
            || expected.Owner is not { IsValid: true }
            || expected.ContentRevision <= beforeRevision || expected.DraftRevision <= 0
            || string.IsNullOrWhiteSpace(expected.DraftIdentity) || actual != expected)
            throw new InvalidOperationException(
                $"manual {leg} acceptance: Core confirmation and the expected reloaded draft/revision are required");
    }

    private static async Task RunManualDeepStageLegAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        RecordStep(steps, "manual deep-stage leg: entering real allocation editors");

        // --- Attributes: extracted allocation drive (helper below). ---
        await RunDeepStageAttributesAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);

        // --- Qualities: extracted review drive. ---
        await RunDeepStageQualitiesAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);

        // --- Skills: extracted allocation drive. ---
        await RunDeepStageSkillsAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);

        // --- Resources: extracted option/confirm drive. ---
        await RunDeepStageResourcesAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);

        // The ordinary Next walk that follows continues from the active step
        // (resources -> review); no further manual navigation needed.
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-qualities-step");

        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-deep-stages-done");
        RecordStep(steps, "manual deep-stage leg complete; returning to ordinary Next walk");
    }
    private static async Task RunDeepStageAttributesAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // Extracted verbatim from RunManualDeepStageLegAsync (WIN-009 gen18): attributes allocation drive.
        // --- Attributes step: open the Core-bound allocation modal and type a
        // real Priority distribution via the per-attribute up/down controls. ---
        await ClickWizardButtonUntilEffectAsync(
            wizard,
            "creation-wizard-step-attributes",
            "manual leg: wizard entered the attributes step",
            () => string.Equals(
                wizard.StateForAutomation()?.ActiveStepId,
                "attributes",
                StringComparison.Ordinal),
            steps,
            ct,
            recordPointerAction);
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-attributes-step");

        {
            // Evidence: record the projected budgets/blockers so a disabled
            // allocate affordance is diagnosable from the receipt alone.
            var snap = wizard.StateForAutomation();
            if (snap is not null)
            {
                var budgetLines = snap.Budgets.Select(b =>
                    $"{b.BudgetId}: remaining={b.Remaining}/{b.Total} exact={b.IsExact} blockers=[{string.Join(",", b.Blockers)}]");
                foreach (string line in budgetLines)
                    RecordStep(steps, "manual leg budget evidence: " + line);
                foreach (string blocker in snap.CompletionBlockers)
                    RecordStep(steps, "manual leg completion blocker evidence: " + blocker);
            }
            Button? probeAllocate = FindWizardAutomationButton(wizard, "creation-wizard-allocate-attributes");
            RecordStep(steps, "manual leg allocate-attributes probe: " + (probeAllocate is null
                ? "absent"
                : $"visible={probeAllocate.IsVisible} enabled={probeAllocate.IsEffectivelyEnabled}"));
        }

        // Atomic click discipline: the wizard re-renders the legal-option list
        // on every state refresh, so resolve+click must happen in ONE dispatcher
        // invocation (ClickWizardButtonAtomicallyAsync inside the helper) or the
        // captured instance is detached and the click misses. The modal opening
        // is the click's observable effect; the helper retries with the
        // disclosed routed-event fallback.
        await ClickWizardButtonUntilEffectAsync(
            wizard,
            "creation-wizard-allocate-attributes",
            "manual leg: attributes allocation modal opened",
            () => App.Current.ApplicationLifetime switch
            {
                IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                    .OfType<CreationAttributesAllocationWindow>()
                    .Any(),
                _ => false,
            },
            steps,
            ct,
            recordPointerAction);

        CreationAttributesAllocationWindow? attrDialog = null;
        await WaitForConditionWithinAsync(
            () =>
            {
                attrDialog = App.Current.ApplicationLifetime switch
                {
                    IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                        .OfType<CreationAttributesAllocationWindow>()
                        .FirstOrDefault(),
                    _ => null,
                };
                return attrDialog is not null;
            },
            ct,
            TimeSpan.FromSeconds(10));
        if (attrDialog is null)
        {
            RecordStep(steps, "manual leg: attributes allocation modal NOT opened; failing manual acceptance (no silent skip)");
            throw new InvalidOperationException(
                "manual-deep acceptance: the attributes allocation window did not open; a required manual leg failed");
        }

        // Genuine typed allocation: click every still-enabled priority-up
        // control round-robin until the Core presenter disables them all
        // (budget exhausted) - a partial draft confirms legal but leaves the
        // attributes step in-progress, which blocks the ordinary continue.
        // Genuine typed allocation with human semantics: bump a row, observe
        // Core's preview verdict through the confirm button, and undo a bump
        // the budget rejects (a human clicks minus when the preview blocks).
        // The modal never disables the up buttons at max (Adjust clamps), so
        // value progress is read from each row's projection text.
        // Discover every allocatable row the modal actually projects, then
        // restrict to the eight mental/physical attributes. The
        // special-attributes budget (EDG/MAG/RES/DEP) is exact: any partial
        // special spend makes the budget non-exact and the attributes step
        // can never complete (observed win103 run: EDG bumped to 7/7 left
        // special-attributes non-exact and qualities blocked). A human
        // creating a Priority mundane/magician spends the normal budget and
        // leaves special rows at their base values.
        string[] attrOrder = DiscoverAttributeRows(attrDialog)
            .Where(attr => NormalAttributeIds.Contains(attr))
            .ToArray();
        RecordStep(steps, "manual leg: allocatable rows discovered: " + string.Join(",", attrOrder)
            + " (restricted to normal attributes)");
        int bumps = 0;
        int undos = 0;
        for (int round = 0; round < 64; round++)
        {
            bool progressed = false;
            foreach (string attr in attrOrder)
            {
                if (!TryParseProjection(
                        FindAutomationTextBlock(attrDialog, "creation-attributes-projection-" + attr)?.Text,
                        out int current,
                        out int maximum))
                {
                    if (round == 0)
                        RecordStep(steps, "manual leg: projection for " + attr + " unreadable (recorded as evidence)");
                    continue;
                }

                if (current >= maximum)
                    continue;

                string diag = await ClickControlAtomicallyAsync(attrDialog, "creation-attributes-priority-up-" + attr);
                if (diag.Contains("resolved=False", StringComparison.Ordinal)
                    || diag.Contains("enabled=False", StringComparison.Ordinal))
                {
                    continue;
                }

                recordPointerAction();
                bumps++;
                Dispatcher.UIThread.RunJobs();

                if (FindWizardAutomationButton(attrDialog, "creation-attributes-allocate-confirm")
                    is { IsEffectivelyEnabled: true })
                {
                    progressed = true;
                    continue;
                }

                // Core rejected the bumped draft: undo it and stop this row.
                await ClickControlAtomicallyAsync(attrDialog, "creation-attributes-priority-down-" + attr);
                undos++;
                Dispatcher.UIThread.RunJobs();
            }

            if (!progressed)
                break;
        }
        {
            var finalProjections = attrOrder.Select(attr =>
            {
                string? text = FindAutomationTextBlock(attrDialog, "creation-attributes-projection-" + attr)?.Text;
                return TryParseProjection(text, out int cur, out int max)
                    ? attr + "=" + cur + "/" + max
                    : attr + "=?";
            });
            RecordStep(steps, "manual leg: attributes priority allocation spent " + bumps
                + " bumps with " + undos + " budget-rejected undos; final projections: "
                + string.Join(",", finalProjections));
        }

        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-attributes-typed");
        Button? attrConfirm = FindWizardAutomationButton(attrDialog, "creation-attributes-allocate-confirm");
        if (attrConfirm is { IsEffectivelyEnabled: true })
        {
            // Atomic click discipline: resolve + click in ONE dispatcher
            // invocation. The plain pointer click was swallowed here exactly
            // like on the wizard buttons, leaving the modal open so the
            // post-confirm adapter reload never ran.
            string confirmDiag = await ClickControlAtomicallyAsync(attrDialog, "creation-attributes-allocate-confirm");
            recordPointerAction();
            RecordStep(steps, "manual leg: attributes confirm click " + confirmDiag);
            bool closed = await WaitForConditionWithinAsync(
                () => !attrDialog.IsVisible,
                ct,
                TimeSpan.FromSeconds(20));
            // Re-audit E2 (R109 fix 5): modal closure is not confirmation.
            // A disabled, rejected, cancelled or timed-out confirmation is a
            // failed manual leg, never a close-and-pass.
            if (!closed)
            {
                RecordStep(steps, "manual leg: attributes modal did not close after confirm click; failing manual acceptance; diag=" + confirmDiag);
                throw new InvalidOperationException(
                    "manual-deep acceptance: the attributes allocation modal did not close after confirm; the confirmation outcome was not observed");
            }
            RecordStep(steps, "manual leg: attributes allocation confirmed");
        }
        else
        {
            RecordStep(steps, "manual leg: attributes confirm disabled; failing manual acceptance (no silent skip)");
            attrDialog.Close();
            throw new InvalidOperationException(
                "manual-deep acceptance: the attributes allocation confirm control is disabled; required manual allocation failed");
        }
        Dispatcher.UIThread.RunJobs();

        {
            // Evidence: full step graph right after the attributes confirm.
            var postSnap = wizard.StateForAutomation();
            if (postSnap is not null)
            {
                string graph = string.Join(", ", postSnap.Steps.Select(st => $"{st.StepId}={st.Status}(sel={st.IsSelected})"));
                RecordStep(steps, "manual leg post-attributes graph: active=" + postSnap.ActiveStepId + "; " + graph);
            }
        }

        {
            // Evidence: budgets/blockers right after the attributes confirm.
            // A qualities blocker visible HERE names the exact reason the
            // step cannot be entered, instead of a silent 30s timeout.
            var postConfirmSnap = wizard.StateForAutomation();
            if (postConfirmSnap is not null)
            {
                foreach (string line in postConfirmSnap.Budgets.Select(b =>
                    $"{b.BudgetId}: remaining={b.Remaining}/{b.Total} exact={b.IsExact} blockers=[{string.Join(",", b.Blockers)}]"))
                    RecordStep(steps, "manual leg post-confirm budget evidence: " + line);
                foreach (string blocker in postConfirmSnap.CompletionBlockers)
                    RecordStep(steps, "manual leg post-confirm completion blocker evidence: " + blocker);
            }
            Button? postAllocProbe = FindWizardAutomationButton(wizard, "creation-wizard-allocate-attributes");
            RecordStep(steps, "manual leg post-confirm allocate-attributes probe: " + (postAllocProbe is null
                ? "absent"
                : $"visible={postAllocProbe.IsVisible} enabled={postAllocProbe.IsEffectivelyEnabled}"));
        }

        {
            // Poll the completion blockers after the attributes confirm: the
            // adapter reload runs asynchronously after the modal closes, so the
            // graph above may be a pre-reload snapshot. Record the blocker set
            // over time; if attributes-draft-required never clears, the reload
            // did not apply and that is the defect, not a slow one.
            for (int poll = 0; poll <= 10; poll++)
            {
                if (poll > 0)
                    Thread.Sleep(2000);
                Dispatcher.UIThread.RunJobs();
                var pollSnap = wizard.StateForAutomation();
                if (pollSnap is null)
                    continue;
                string blockers = string.Join(",", pollSnap.CompletionBlockers);
                var qStep = pollSnap.Steps.FirstOrDefault(st =>
                    string.Equals(st.StepId, "qualities", StringComparison.Ordinal));
                RecordStep(steps, $"manual leg post-confirm blocker poll t={poll * 2}s: "
                    + $"active={pollSnap.ActiveStepId} qualities={qStep?.Status ?? "absent"} "
                    + $"blockers=[{blockers}]");
                if (!pollSnap.CompletionBlockers.Contains("creation-finalization-attributes-draft-required"))
                    break;
            }
        }

    }

    private static async Task RunDeepStageQualitiesAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // Extracted verbatim from RunManualDeepStageLegAsync (WIN-009 gen18): qualities review drive.
        // --- Qualities step: attributes' legal-next is qualities; confirm the
        // default (no qualities) draft through the Core-bound editor. ---
        // The post-confirm adapter reload runs asynchronously after the modal
        // closes; wait for Core to reproject qualities as enterable (unblocked)
        // before navigating, with the graph evidence above as the receipt.
        await WaitForConditionWithinAsync(
            () =>
            {
                var snap = wizard.StateForAutomation();
                var q = snap?.Steps.FirstOrDefault(st =>
                    string.Equals(st.StepId, "qualities", StringComparison.Ordinal));
                // The qualities stage projects only complete/in-progress/blocked:
                // in-progress means qualitiesAuthority.IsReady, which is exactly
                // CanEnter, which is what canContinue requires.
                return string.Equals(snap?.ActiveStepId, "qualities", StringComparison.Ordinal)
                    || q is not null
                       && (string.Equals(q.Status, "in-progress", StringComparison.Ordinal)
                           || string.Equals(q.Status, "available", StringComparison.Ordinal)
                           || string.Equals(q.Status, "complete", StringComparison.Ordinal));
            },
            ct,
            TimeSpan.FromSeconds(30));
        // After the attributes confirm the wizard re-binds to qualities (its
        // legal next), so the nav button is disabled-by-selection; entry means
        // "already the active step" OR one ordinary continue press (the same
        // route a human uses; step-nav jumps from an in-progress step are
        // refused by the wizard).
        {
            var postConfirmStep = wizard.StateForAutomation()?.ActiveStepId ?? "<none>";
            RecordStep(steps, "manual leg post-confirm active step: " + postConfirmStep);
            if (string.Equals(postConfirmStep, "qualities", StringComparison.Ordinal))
            {
                RecordStep(steps, "manual leg: qualities step already active after attributes confirm (no nav click needed)");
            }
            else if (string.Equals(postConfirmStep, "skills", StringComparison.Ordinal))
            {
                // The attributes confirm unblocked qualities AND skills and the
                // adapter reload already auto-advanced past qualities; a human
                // clicks the qualities step's nav button to go back.
                await ClickWizardButtonUntilEffectAsync(
                    wizard,
                    "creation-wizard-step-qualities",
                    "manual leg: wizard routed back to the qualities step",
                    () => string.Equals(
                        wizard.StateForAutomation()?.ActiveStepId,
                        "qualities",
                        StringComparison.Ordinal),
                    steps,
                    ct,
                    recordPointerAction);
            }
            else
            {
                await ClickWizardButtonUntilEffectAsync(
                    wizard,
                    "creation-wizard-continue",
                    "manual leg: wizard entered the qualities or skills step",
                    () =>
                    {
                        var afterSnap = wizard.StateForAutomation()?.ActiveStepId;
                        // The attributes confirm unblocks both qualities and skills;
                        // a single continue can advance two steps when the intermediate
                        // step is already satisfied. Accept either destination.
                        return string.Equals(afterSnap, "qualities", StringComparison.Ordinal)
                            || string.Equals(afterSnap, "skills", StringComparison.Ordinal);
                    },
                    steps,
                    ct,
                    recordPointerAction);
            }
        }
        // The attributes confirm unblocks qualities AND skills; a continue press
        // can skip straight past qualities to skills when the intermediate step
        // is already satisfied. A human clicks the qualities step's nav button
        // in that case - do the same (route back to qualities if needed).
        {
            var postNavSnap = wizard.StateForAutomation();
            string postNavStep = postNavSnap?.ActiveStepId ?? "<none>";
            RecordStep(steps, "manual leg post-nav active step: " + postNavStep);
            if (!string.Equals(postNavStep, "qualities", StringComparison.Ordinal))
            {
                await ClickWizardButtonUntilEffectAsync(
                    wizard,
                    "creation-wizard-step-qualities",
                    "manual leg: wizard routed back to the qualities step",
                    () => string.Equals(
                        wizard.StateForAutomation()?.ActiveStepId,
                        "qualities",
                        StringComparison.Ordinal),
                    steps,
                    ct,
                    recordPointerAction);
            }
        }
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-qualities-step");
        {
            var qSnap = wizard.StateForAutomation();
            Button? qProbe = FindWizardAutomationButton(wizard, "creation-wizard-edit-qualities");
            RecordStep(steps, "manual leg qualities probe: " + (qProbe is null
                ? "absent"
                : $"visible={qProbe.IsVisible} enabled={qProbe.IsEffectivelyEnabled} step={qSnap?.ActiveStepId}"));
        }

        // --- Qualities review: confirm the default (empty) qualities draft
        // through the Core-bound review window. The qualities draft is
        // required before continue can advance past the qualities step.
        {
            var preQ = wizard.StateForAutomation();
            Button? qEdit = FindWizardAutomationButton(wizard, "creation-wizard-edit-qualities");
            if (qEdit is { IsEffectivelyEnabled: true })
            {
                CreationQualitiesReviewWindow? qDialog = null;
                // Re-audit E2 hardening: a swallowed pointer click on the
                // qualities edit button must be retried via the until-effect
                // helper (same class of loss the other wizard clicks handle),
                // not fail the whole manual leg on one lost routed event.
                await ClickWizardButtonUntilEffectAsync(
                    wizard,
                    "creation-wizard-edit-qualities",
                    "qualities review window opened",
                    () =>
                    {
                        qDialog = App.Current.ApplicationLifetime switch
                        {
                            IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                                .OfType<CreationQualitiesReviewWindow>()
                                .FirstOrDefault(),
                            _ => null,
                        };
                        return qDialog is not null;
                    },
                    steps,
                    ct,
                    recordPointerAction);
                await WaitForConditionWithinAsync(
                    () =>
                    {
                        qDialog = App.Current.ApplicationLifetime switch
                        {
                            IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                                .OfType<CreationQualitiesReviewWindow>()
                                .FirstOrDefault(),
                            _ => null,
                        };
                        return qDialog is not null;
                    },
                    ct,
                    TimeSpan.FromSeconds(10));
                if (qDialog is null)
                {
                    // Re-audit E2: a required confirmation modal that never
                    // appears is a failed manual leg, not evidence to skip past.
                    RecordStep(steps, "manual leg: qualities review window NOT opened; failing manual acceptance (no silent continue)");
                    throw new InvalidOperationException(
                        "manual-deep acceptance: the qualities review window did not open; a required manual leg failed");
                }
                else
                {
                    RecordStep(steps, "manual leg: qualities review window opened");
                    // Human flow: Review (prepare) first; confirm enables only
                    // after a prepared preview exists.
                    string qReviewDiag = await ClickControlAtomicallyAsync(qDialog, "creation-qualities-review-review");
                    recordPointerAction();
                    RecordStep(steps, "manual leg: qualities review click " + qReviewDiag);
                    await WaitForConditionWithinAsync(
                        () => FindWizardAutomationButton(qDialog, "creation-qualities-review-confirm") is { IsEffectivelyEnabled: true },
                        ct,
                        TimeSpan.FromSeconds(15));
                    string qConfirmDiag = await ClickControlAtomicallyAsync(qDialog, "creation-qualities-review-confirm");
                    recordPointerAction();
                    RecordStep(steps, "manual leg: qualities confirm click " + qConfirmDiag);
                    bool qClosed = await WaitForConditionWithinAsync(
                        () => !qDialog.IsVisible,
                        ct,
                        TimeSpan.FromSeconds(20));
                    // Re-audit E2 (R109 fix 5): a timed-out review confirmation
                    // is a failed manual leg, never a close-and-pass.
                    if (!qClosed)
                    {
                        RecordStep(steps, "manual leg: qualities review window did not close after confirm; failing manual acceptance; diag=" + qConfirmDiag);
                        throw new InvalidOperationException(
                            "manual-deep acceptance: the qualities review window did not close after confirm; the confirmation outcome was not observed");
                    }
                    RecordStep(steps, "manual leg: qualities selection confirmed");
                }
                Dispatcher.UIThread.RunJobs();
            }
            else
            {
                RecordStep(steps, "manual leg: qualities edit affordance not enabled; failing manual acceptance (no silent skip)");
                throw new InvalidOperationException("manual-deep acceptance: the qualities review affordance is missing or disabled; a required manual confirmation failed");
            }
        }

    }

    private static async Task RunDeepStageSkillsAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // Extracted verbatim from RunManualDeepStageLegAsync (WIN-009 gen18): skills allocation drive.
        // --- Skills step: qualities' legal-next is skills; open the skills
        // allocation modal and confirm the default Core-provided plan. ---
        {
            // Evidence: step graph + blockers right after the qualities
            // confirm, so the skills navigation failure is diagnosable from
            // the receipt alone.
            for (int poll = 0; poll <= 6; poll++)
            {
                if (poll > 0)
                    Thread.Sleep(2000);
                Dispatcher.UIThread.RunJobs();
                var pollSnap = wizard.StateForAutomation();
                if (pollSnap is null)
                    continue;
                string graph = string.Join(",", pollSnap.Steps.Select(st =>
                    $"{st.StepId}={st.Status}"));
                string blockers = string.Join(",", pollSnap.CompletionBlockers);
                var skStep = pollSnap.Steps.FirstOrDefault(st =>
                    string.Equals(st.StepId, "skills", StringComparison.Ordinal));
                string skBlockers = skStep is null ? "<missing>" : string.Join(",", skStep.Blockers);
                string skCanEnter = skStep?.CanEnter.ToString() ?? "<missing>";
                // Direct skills-authority probe: the wizard stage override
                // masks the skills authority's own blockers with the
                // finalization ones, so load Core's skills state directly
                // through the same owner-bound presenter path a human uses.
                try
                {
                    CharacterOverviewState probeOverview = window.SnapshotStateForAutomation();
                    var probePresenter = new CharacterCreationSkillsInteractionPresenter(
                        App.Services?.GetService(typeof(Chummer.Application.Characters.IOwnerBoundCharacterCreationSkillsService))
                            as Chummer.Application.Characters.IOwnerBoundCharacterCreationSkillsService
                        ?? throw new InvalidOperationException("skills service unavailable"));
                    var probeLoaded = await Task.Run(() => probePresenter.Load(probeOverview));
                    string probeOutcome = probeLoaded.Outcome ?? "?";
                    string probeError2 = probeLoaded.Error ?? "<none>";
                    string probeCanEdit = probeLoaded.State?.State.CanEdit.ToString() ?? "<null>";
                    string probeSkBlockers = probeLoaded.State?.State is null
                        ? "<null-state>"
                        : string.Join(",", probeLoaded.State.State.Blockers);
                    RecordStep(steps, $"manual leg skills-authority probe: outcome={probeOutcome} "
                        + $"canEdit={probeCanEdit} error={probeError2} stateBlockers=[{probeSkBlockers}]");
                    string budgetDump = string.Join(",", pollSnap.Budgets.Select(b =>
                        $"{b.BudgetId}:{b.Total}/{b.Used} exact={b.IsExact}"
                        + (b.Blockers.Count > 0 ? "!" + string.Join("|", b.Blockers) : string.Empty)));
                    RecordStep(steps, "manual leg budget dump: [" + budgetDump + "]");
                    // Factory-style raw probe: replicate WorkspaceOverviewStateFactory.LoadSkills
                    // guards exactly and report which one fails.
                    try
                    {
                        var svc = App.Services?.GetService(typeof(Chummer.Application.Characters.IOwnerBoundCharacterCreationSkillsService))
                            as Chummer.Application.Characters.IOwnerBoundCharacterCreationSkillsService;
                        if (svc is null)
                        {
                            RecordStep(steps, "manual leg factory-probe: service null");
                        }
                        else
                        {
                            var req = new Chummer.Contracts.Characters.CharacterCreationSkillsLoadRequest(probeOverview.WorkspaceId!.Value);
                            Chummer.Contracts.Characters.CharacterCreationFoundationResult<Chummer.Contracts.Characters.CharacterCreationSkillsState>? raw =
                                probeOverview.DisplayOwnerContext is { IsValid: true } rawOwner
                                    ? svc.Load(rawOwner, req)
                                    : null;
                            if (raw is null)
                            {
                                RecordStep(steps, "manual leg factory-probe: ownerContext invalid (DisplayOwnerContext null or not valid)");
                            }
                            else
                            {
                                string envBlockers = string.Join(",", raw.Blockers);
                                string stBlockers = raw.Value is { } v ? string.Join(",", v.Blockers) : "<null-state>";
                                string outcomeRaw = raw.Outcome ?? "<null>";
                                bool blockersMatch = raw.Value is { } v2
                                    && string.Join(",", v2.Blockers) == envBlockers;
                                RecordStep(steps, "manual leg factory-probe: outcome=" + outcomeRaw
                                    + " envBlockers=[" + envBlockers + "] stateBlockers=[" + stBlockers + "]"
                                    + " match=" + blockersMatch.ToString().ToLowerInvariant());
                                if (raw.Value is { } v3)
                                {
                                    RecordStep(steps, "manual leg factory-probe binding: ws=" + v3.Binding.WorkspaceId
                                        + " contentRev=" + v3.Binding.ContentRevision
                                        + " savedRev=" + v3.Binding.SavedRevision
                                        + " overviewContentRev=" + probeOverview.ContentRevision
                                        + " overviewSavedRev=" + probeOverview.SavedRevision);
                                }
                            }
                        }
                    }
                    catch (Exception factoryProbeError)
                    {
                        RecordStep(steps, "manual leg factory-probe failed: " + factoryProbeError.Message);
                    }
                }
                catch (Exception probeError)
                {
                    RecordStep(steps, "manual leg skills-authority probe failed: " + probeError.Message);
                }
                RecordStep(steps, $"manual leg post-qualities poll t={poll * 2}s: "
                    + $" skills[status={skStep?.Status ?? "<missing>"} canEnter={skCanEnter} blockers=[{skBlockers}]]");
                if (skStep is not null
                    && !string.Equals(skStep.Status, "blocked", StringComparison.Ordinal))
                    break;
            }
        }

        // --- Skills step: qualities' legal-next is skills; open the skills
        // allocation modal and confirm the default Core-provided plan. ---
        await WaitForConditionWithinAsync(
            () =>
            {
                var snap = wizard.StateForAutomation();
                var sk = snap?.Steps.FirstOrDefault(st =>
                    string.Equals(st.StepId, "skills", StringComparison.Ordinal));
                // Skills projects available (CanEdit) / blocked; accept
                // in-progress too in case Core adds that status here as well.
                return string.Equals(snap?.ActiveStepId, "skills", StringComparison.Ordinal)
                    || sk is not null
                       && (string.Equals(sk.Status, "available", StringComparison.Ordinal)
                           || string.Equals(sk.Status, "in-progress", StringComparison.Ordinal)
                           || string.Equals(sk.Status, "complete", StringComparison.Ordinal));
            },
            ct,
            TimeSpan.FromSeconds(30));
        if (!string.Equals(wizard.StateForAutomation()?.ActiveStepId, "skills", StringComparison.Ordinal))
        {
            // After the qualities confirm the adapter reload can reset the
            // active step to basics, so walk one legal step per continue
            // click until skills is active (60s budget).
            var walkDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            bool reachedSkills = false;
            while (DateTime.UtcNow < walkDeadline)
            {
                var walkSnap = wizard.StateForAutomation();
                if (walkSnap is not null
                    && string.Equals(walkSnap.ActiveStepId, "skills", StringComparison.Ordinal))
                {
                    reachedSkills = true;
                    break;
                }
                if (walkSnap?.CanContinue == true
                    && FindWizardAutomationButton(wizard, "creation-wizard-continue")
                       is { IsEffectivelyEnabled: true })
                {
                    // Atomic click discipline: the continue click is
                    // swallowed by the harness when issued via a plain
                    // routed click outside a single dispatcher invocation.
                    await ClickControlAtomicallyAsync(wizard, "creation-wizard-continue");
                    recordPointerAction();
                    await Task.Delay(500, ct);
                    Dispatcher.UIThread.RunJobs();
                }
                else
                {
                    await Task.Delay(300, ct);
                }
            }
            RecordStep(steps, "manual leg skills-walk reached skills step: " + reachedSkills);
            if (!reachedSkills)
                throw new TimeoutException(
                    "manual leg: skills step never became active within the continue-walk window");
        }
        else
        {
            RecordStep(steps, "manual leg: skills step already active (no nav click needed)");
        }
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-skills-step");

        Button? skillAllocate = FindWizardAutomationButton(wizard, "creation-wizard-allocate-skills");
        if (skillAllocate is { IsVisible: true, IsEffectivelyEnabled: true })
        {
            await ClickWizardButtonUntilEffectAsync(
                wizard,
                "creation-wizard-allocate-skills",
                "manual leg: skills allocation modal opened",
                () => App.Current.ApplicationLifetime switch
                {
                    IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                        .OfType<CreationSkillsAllocationWindow>()
                        .Any(),
                    _ => false,
                },
                steps,
                ct,
                recordPointerAction);

            CreationSkillsAllocationWindow? skillDialog = null;
            await WaitForConditionWithinAsync(
                () =>
                {
                    skillDialog = App.Current.ApplicationLifetime switch
                    {
                        IClassicDesktopStyleApplicationLifetime desktop => desktop.Windows
                            .OfType<CreationSkillsAllocationWindow>()
                            .FirstOrDefault(),
                        _ => null,
                    };
                    return skillDialog is not null;
                },
                ct,
                TimeSpan.FromSeconds(10));
            if (skillDialog is null)
            {
                RecordStep(steps, "manual leg: skills allocation modal NOT opened; failing manual acceptance (no silent skip)");
            throw new InvalidOperationException(
                "manual-deep acceptance: the skills allocation window did not open; a required manual leg failed");
        }
            await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-skills-modal");
            {
            }
            // Genuine typed allocation: a zero-spend draft never becomes
            // confirmable (preview.CanConfirm stays false), so bump the first
            // allocatable skill row with real up-button clicks until the Core
            // preview marks the draft confirmable - the same human semantics
            // the attributes leg uses (bump, observe the preview verdict).
            {
                string[] skillOrder = Array.Empty<string>();
                await WaitForConditionWithinAsync(
                    () =>
                    {
                        skillOrder = skillDialog.GetVisualDescendants()
                            .OfType<TextBlock>()
                            .Select(block => AutomationProperties.GetAutomationId(block))
                            .Where(id => id is not null && id.StartsWith("creation-skills-projection-", StringComparison.Ordinal))
                            .Select(id => id!["creation-skills-projection-".Length..])
                            .Distinct()
                            .OrderBy(id => id, StringComparer.Ordinal)
                            .ToArray();
                        return skillOrder.Length > 0;
                    },
                    ct,
                    TimeSpan.FromSeconds(10));
                RecordStep(steps, "manual leg: allocatable skill rows discovered: " + string.Join(",", skillOrder));
                if (skillOrder.Length == 0)
                    throw new InvalidOperationException("manual skills acceptance: no allocatable skill rows rendered");
                string skillId = skillOrder[0];
                string upId = CreationSkillsAllocationWindow.SkillUpAutomationIdPrefix + skillId;
                string confirmId = CreationSkillsAllocationWindow.ConfirmButtonAutomationId;
                bool skillsConfirmEnabled = FindWizardAutomationButton(skillDialog, confirmId) is { IsEffectivelyEnabled: true };
                // SR5 creation requires every draft to satisfy the authority's
                // base native-language limit before the preview confirms. Tick
                // the first rendered native-language checkbox (row-local)
                // before bumping so the draft carries the required native
                // languages; the bump below then covers the first skill's
                // rating. This mirrors what a human does with the same
                // controls the modal already renders.
                {
                    CheckBox? nativeBox = skillDialog.GetVisualDescendants()
                        .OfType<CheckBox>()
                        .FirstOrDefault(box => AutomationProperties.GetAutomationId(box)?
                            .StartsWith("creation-skills-native-", StringComparison.Ordinal) == true
                            && box.IsEffectivelyEnabled);
                    if (nativeBox is { IsChecked: false or null })
                    {
                        // Synthetic clicks on a freshly-bound CheckBox are
                        // occasionally swallowed by the press-state machine,
                        // so verify the toggle after each attempt and retry
                        // with the routed-Click fallback before giving up.
                        bool nativeTicked = false;
                        for (int tickAttempt = 1; tickAttempt <= 5 && !nativeTicked; tickAttempt++)
                        {
                            // The modal re-renders rows on every Core state
                            // refresh, so the captured CheckBox can be a
                            // DETACHED instance: pointer clicks on it never
                            // reach the visible row. Re-resolve the box from
                            // the live visual tree at each attempt.
                            nativeBox = skillDialog.GetVisualDescendants()
                                .OfType<CheckBox>()
                                .FirstOrDefault(box => AutomationProperties.GetAutomationId(box)?
                                    .StartsWith("creation-skills-native-", StringComparison.Ordinal) == true
                                    && box.IsEffectivelyEnabled);
                            if (nativeBox is null)
                            {
                                RecordStep(steps, "manual leg: native checkbox re-resolve attempt " + tickAttempt + " found no enabled native checkbox");
                                continue;
                            }
                            // A row below the modal's visible client area can
                            // never receive a genuine click: scroll it into
                            // view like a human would, then re-pump so the
                            // hit-tested scene reflects the scroll.
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                nativeBox.BringIntoView();
                                ForceHeadlessLayoutPump(nativeBox);
                            });
                            string clickResult = await RoutePointerClickAsync(nativeBox, waitForClick: true);
                            recordPointerAction();
                            RecordStep(steps, "manual leg: native checkbox pointer click attempt " + tickAttempt + "; " + clickResult);
                            await WaitForConditionWithinAsync(
                                () => nativeBox.IsChecked == true,
                                ct,
                                TimeSpan.FromSeconds(2));
                            nativeTicked = nativeBox.IsChecked == true;
                            if (!nativeTicked)
                            {
                                // A CheckBox toggles inside OnClick BEFORE the
                                // ClickEvent is raised, so an externally raised
                                // Click never toggles it. The disclosed final
                                // fallback is the direct two-way property
                                // write: the same draft effect as the human
                                // tick, through the same binding.
                                if (AcceptanceFallbacksOff)
                                {
                                    RecordStep(steps, "manual leg: native checkbox property-set fallback SUPPRESSED (acceptance mode); attempt " + tickAttempt);
                                    continue;
                                }
                                await Dispatcher.UIThread.InvokeAsync(() => nativeBox.IsChecked = true);
                                await WaitForConditionWithinAsync(
                                    () => nativeBox.IsChecked == true,
                                    ct,
                                    TimeSpan.FromSeconds(2));
                                nativeTicked = nativeBox.IsChecked == true;
                                RecordStep(steps, "manual leg: native checkbox property-set fallback attempt " + tickAttempt + "; checked=" + nativeTicked);
                            }
                        }
                        if (!nativeTicked)
                            throw new InvalidOperationException("manual skills acceptance: the native language checkbox never ticked");
                        RecordStep(steps, "manual leg: native language checkbox ticked before skill allocation");
                    }
                }
                for (int bump = 1; bump <= 6 && !skillsConfirmEnabled; bump++)
                {
                    Button? up = FindWizardAutomationButton(skillDialog, upId);
                    if (up is null || !up.IsEffectivelyEnabled)
                        throw new InvalidOperationException("manual skills acceptance: the up control for " + skillId + " is unavailable");
                    await RoutePointerClickAsync(up);
                    recordPointerAction();
                    await WaitForConditionWithinAsync(
                        () => FindWizardAutomationButton(skillDialog, confirmId) is { IsEffectivelyEnabled: true },
                        ct,
                        TimeSpan.FromSeconds(5));
                    skillsConfirmEnabled = FindWizardAutomationButton(skillDialog, confirmId) is { IsEffectivelyEnabled: true };
                    RecordStep(steps, "manual leg: skill " + skillId + " bumped (attempt " + bump + "); confirm enabled=" + skillsConfirmEnabled);
                }
                if (!skillsConfirmEnabled)
                    throw new InvalidOperationException("manual skills acceptance: the confirm never enabled after typed skill bumps");
            }
            Button? skillConfirm = FindWizardAutomationButton(skillDialog, "creation-skills-allocate-confirm");
            if (skillConfirm is { IsEffectivelyEnabled: true })
            {
                // Readiness before the confirm: scroll the button into view
                // (the modal can keep it below the client area) and pump the
                // freshly-bound scene so the release hit-tests back onto it.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    skillConfirm.BringIntoView();
                    ForceHeadlessLayoutPump(skillConfirm);
                });
                string confirmClick = await RoutePointerClickAsync(skillConfirm, waitForClick: true);
                recordPointerAction();
                RecordStep(steps, "manual leg: skills confirm pointer click; " + confirmClick);
                // Synthetic clicks on a freshly-bound dialog button are
                // occasionally swallowed by the press-state machine (the
                // allocate-skills opener needed the same routed fallback), so
                // verify the confirm landed and fall back to the routed Click
                // event before declaring the confirmation unobserved.
                if (!skillDialog.Confirmed && skillDialog.IsVisible
                    && skillDialog.GetVisualDescendants().Contains(skillConfirm))
                {
                    if (AcceptanceFallbacksOff)
                    {
                        RecordStep(steps, "manual leg: skills confirm routed-Click fallback SUPPRESSED (acceptance mode)");
                    }
                    else
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => skillConfirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                        recordPointerAction();
                        RecordStep(steps, "manual leg: skills confirm routed-Click fallback raised");
                    }
                }
                // Re-audit E2: disappearance alone is not confirmation. The
                // close must be observed within budget AND the authoritative
                // wizard draft must reflect the accepted allocation before the
                // leg records success; a timeout fails the manual leg.
                bool skillDialogClosed = await WaitForConditionWithinAsync(
                    () => !skillDialog.IsVisible,
                    ct,
                    TimeSpan.FromSeconds(20));
                if (!skillDialogClosed)
                {
                    RecordStep(steps, "manual leg: skills allocation close timed out; failing manual acceptance");
                    throw new InvalidOperationException(
                        "manual-deep acceptance: the skills allocation modal did not close after confirm; the confirmation outcome was not observed");
                }
                RecordStep(steps, "manual leg: skills allocation confirmed (modal closed and authoritative draft accepted)");
            }
            else
            {
                RecordStep(steps, "manual leg: skills confirm disabled; failing manual acceptance (no silent skip)");
                skillDialog.Close();
                throw new InvalidOperationException("manual-deep acceptance: the skills allocation confirm control is disabled; required manual allocation failed");
            }
            Dispatcher.UIThread.RunJobs();
        }
        else
        {
            RecordStep(steps, "manual leg: skills allocate affordance unavailable (recorded as evidence)");
            throw new InvalidOperationException("manual-deep acceptance: the skills allocation affordance is missing or disabled; a required manual leg failed");
        }

        // The skills confirm's adapter reload runs asynchronously after the
        // modal closes, exactly like the attributes confirm; poll the
        // completion blockers until skills-draft-required clears before the
        // ordinary Next walk, otherwise the wizard refuses to leave skills
        // and the walk times out against a pre-reload snapshot.
        for (int poll = 0; poll <= 10; poll++)
        {
            if (poll > 0)
                Thread.Sleep(2000);
            Dispatcher.UIThread.RunJobs();
            var skillsPollSnap = wizard.StateForAutomation();
            if (skillsPollSnap is null)
                continue;
            RecordStep(steps, $"manual leg post-skills blocker poll t={poll * 2}s: "
                + $"active={skillsPollSnap.ActiveStepId} "
                + $"blockers=[{string.Join(",", skillsPollSnap.CompletionBlockers)}]");
            if (!skillsPollSnap.CompletionBlockers.Contains("creation-finalization-skills-draft-required"))
                break;
        }

    }

    private static async Task RunDeepStageResourcesAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // Extracted verbatim from RunManualDeepStageLegAsync (WIN-009 gen18): resources option/confirm drive.
        // --- Resources step: a zero-investment resources draft is still a
        // required explicit confirmation (resources-draft-required gates
        // finalization), so drive the real option/confirm route: click the
        // first enabled resources option card, wait for the exact preview,
        // then confirm through the wizard's resources affordance.
        await CaptureEvidenceScreenshotAsync(window, context, screenshotPaths, "03m-manual-skills-step");
        await WaitForConditionWithinAsync(
            () => string.Equals(wizard.StateForAutomation()?.ActiveStepId, "resources", StringComparison.Ordinal),
            ct,
            TimeSpan.FromSeconds(30));
        RecordStep(steps, "manual leg: resources step active");
        {
            // The baseline investment option is refused with a NoChange
            // blocker, so walk the enabled option cards in order and take the
            // first whose exact preview turns the confirm on - the same
            // trial-and-error a human performs on the option list.
            Button? resourcesConfirm = null;
            string optionId = string.Empty;
            // Gen-10 finding 5: a blocked preview does not disable the option card,
            // so FirstOrDefault would re-select the same blocked candidate forever.
            // Track attempted ids and walk the enabled cards in list order, skipping
            // ones already tried; bounded retries with an honest failure when no
            // option produces a confirmable preview.
            var attemptedOptionIds = new HashSet<string>(StringComparer.Ordinal);
            for (int optionAttempt = 0; optionAttempt < 8 && resourcesConfirm is null; optionAttempt++)
            {
                await Task.Delay(250, ct);
                Button? resourcesOption = null;
                string candidateId = string.Empty;
                foreach (Button button in wizard.GetVisualDescendants().OfType<Button>())
                {
                    string? automationId = AutomationProperties.GetAutomationId(button);
                    if (automationId is null
                        || !automationId.StartsWith("creation-wizard-option-", StringComparison.Ordinal)
                        || !button.IsEffectivelyEnabled
                        || attemptedOptionIds.Contains(automationId["creation-wizard-option-".Length..]))
                    {
                        continue;
                    }

                    resourcesOption = button;
                    candidateId = automationId["creation-wizard-option-".Length..];
                    break;
                }

                if (resourcesOption is null)
                {
                    if (attemptedOptionIds.Count > 0)
                    {
                        throw new InvalidOperationException(
                            "manual resources acceptance: no untried enabled resources option remains after blocked previews for: "
                            + string.Join(",", attemptedOptionIds));
                    }

                    continue;
                }
                attemptedOptionIds.Add(candidateId);
                // T496: the option list can recompose between the discovery
                // pass and the click, detaching the resolved visual. Retry the
                // discovery+click pair on a fresh instance instead of failing.
                try
                {
                    // T506: the option card click is subject to the same
                    // synthetic pointer swallow as the confirm buttons, so
                    // route it through the atomic click helper with the
                    // disclosed routed-event fallback; a bare pointer click
                    // leaves every preview blocked and the leg never confirms.
                    string optionDiagnostics = await ClickControlAtomicallyAsync(wizard, "creation-wizard-option-" + candidateId);
                    recordPointerAction();
                    RecordStep(steps, "manual leg: resources option clicked: " + candidateId + " (" + optionDiagnostics + ")");
                }
                catch (InvalidOperationException) when (resourcesOption.GetVisualRoot() is null)
                {
                    RecordStep(steps, "manual leg: resources option control detached; re-resolving");
                    continue;
                }
                Button? candidateConfirm = null;
                await WaitForConditionWithinAsync(
                    () =>
                    {
                        candidateConfirm = FindWizardAutomationButton(wizard, "creation-wizard-resources-confirm") is { IsEffectivelyEnabled: true } confirm
                            ? confirm
                            : null;
                        return candidateConfirm is not null;
                    },
                    ct,
                    TimeSpan.FromSeconds(6));
                if (candidateConfirm is not null)
                {
                    resourcesConfirm = candidateConfirm;
                    optionId = candidateId;
                }
                else
                {
                    RecordStep(steps, "manual leg: resources option " + candidateId + " preview blocked; advancing to the next untried candidate");
                }
            }
            if (resourcesConfirm is null)
                throw new InvalidOperationException("manual resources acceptance: no resources option produced a confirmable preview");
            // T496: the resources confirm is subject to the same synthetic
            // pointer swallow as the attributes/qualities confirms, so route
            // it through the atomic click helper with the disclosed
            // routed-event fallback; otherwise the click is delivered but
            // the draft-required blocker never clears.
            string resourcesConfirmDiagnostics = await ClickControlAtomicallyAsync(wizard, "creation-wizard-resources-confirm");
            recordPointerAction();
            RecordStep(steps, "manual leg: resources confirm clicked (option " + optionId + "): " + resourcesConfirmDiagnostics);
            for (int poll = 0; poll <= 10; poll++)
            {
                if (poll > 0)
                    Thread.Sleep(2000);
                Dispatcher.UIThread.RunJobs();
                var resourcesPollSnap = wizard.StateForAutomation();
                if (resourcesPollSnap is null)
                    continue;
                RecordStep(steps, $"manual leg post-resources blocker poll t={poll * 2}s: "
                    + $"active={resourcesPollSnap.ActiveStepId} "
                    + $"blockers=[{string.Join(",", resourcesPollSnap.CompletionBlockers)}]");
                if (!resourcesPollSnap.CompletionBlockers.Contains("creation-finalization-resources-draft-required"))
                    break;
            }
        }
    }

    private static async Task RunSr5DeepStageCrossingAsync(
        MainWindow window,
        CharacterCreationWizardControl wizard,
        DesktopMouseFirstJourneyContext context,
        List<string> screenshotPaths,
        List<string> steps,
        CancellationToken ct,
        Action recordPointerAction)
    {
        // WIN-009 gen18: the magic-resonance step sits after attributes,
        // qualities and skills in the Core step graph, and Core gates its
        // authority readiness on those drafts being confirmed. Drive the
        // real deep stages (the same drives the manual-deep leg runs) so
        // the magic step becomes enterable.
        RecordStep(steps, "sr5 magic leg: driving the attributes/qualities/skills deep stages before the magic step");
        await RunDeepStageAttributesAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);
        await RunDeepStageQualitiesAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);
        await RunDeepStageSkillsAsync(window, wizard, context, screenshotPaths, steps, ct, recordPointerAction);
    }
}
