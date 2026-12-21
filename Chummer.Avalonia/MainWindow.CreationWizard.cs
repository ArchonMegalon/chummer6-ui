using System.Collections.Immutable;
using Avalonia.Controls;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Avalonia.Platform.Storage;
using Chummer.Avalonia.Creation;
using Chummer.Avalonia.Controls;
using Chummer.Contracts.AI;
using Chummer.Contracts.Rulesets;
using Chummer.Desktop.Runtime;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

public partial class MainWindow
{
    private readonly CharacterCreationWizardDesktopSession _creationWizardSession = new();
    private readonly CancellationTokenSource _creationWizardLifetime = new();
    private AvaloniaCreationWizardCheckpointStore? _creationWizardCheckpointStore;
    private CreationAttributesAllocationWindow? _creationAttributesWindow;
    private CharacterCreationWizardSnapshot? _boundCreationWizardSnapshot;
    private OwnerContextStamp? _boundCreationWizardOwner;
    // Build-Ghost turns are bound to the owner/session context that started
    // them: a late answer may only reach the transcript while the originating
    // turn, owner and window lifetime are still current (audit 2026-11-06).
    private long _creationWizardBuildGhostNextTurn;
    private long _creationWizardBuildGhostActiveTurn;
    private bool _creationContactsBusy;
    // Once dispatch begins, another click can only inspect the original outcome.
    private readonly Dictionary<string, CharacterCreationLifestylePreparedPreview> _pendingCreationLifestyles = new(StringComparer.Ordinal);
    private CharacterCreationContactPreparedPreview? _creationContactPreparedPreview;
    private CharacterCreationFoundationPreparedPreview? _creationFoundationPreparedPreview;
    private CharacterCreationResourcesPreparedPreview? _creationResourcesPreparedPreview;
    private string? _creationFoundationSelectedMetatype;
    private (string ModuleId, string? versionId)? _creationFoundationSelectedNationality;
    private bool _creationWizardBuildGhostPreferenceEnabled;
    private bool _creationWizardAiFinishFeatureEnabled;
    private bool _creationAiFinishBusy;
    private bool _creationQualitiesBusy;
    private bool _creationAttributesBusy;
    private bool _creationSkillsBusy;
    private bool _creationLifestylesBusy;
    private CharacterCreationLifestylePreparedPreview? _creationLifestylePreparedPreview;
    private CreationSkillsAllocationWindow? _creationSkillsWindow;
    private CreationMagicResonanceWindow? _creationMagicResonanceWindow;
    private bool _creationMagicResonanceBusy;
    private readonly Dictionary<Chummer.Contracts.Workspaces.CharacterWorkspaceId, CharacterCreationQualitiesInteraction> _pendingQualitySelections = new();
    private Sr6CreationWizardWindow? _creationSr6WizardWindow;
    private Chummer.Contracts.Workspaces.CharacterWorkspaceId? _creationSr6WizardWorkspaceId;
    private OwnerContextStamp? _creationSr6WizardOwner;
    private string? _creationSr6WizardSnapshotDigest;
    // Gen6 T795: owned-window migration of the SR5 creation wizard. The SAME
    // CharacterCreationWizardControl instance is reparented between the inline
    // center-surface host and the owned window; journeys and UI automation keep
    // working because FindWizardControl scans desktop windows too.
    private Window CreationDialogOwner => _creationWizardOwnedWindow is { IsVisible: true } host ? host : this;
    private Controls.OwnedWizardWindow? _creationWizardOwnedWindow;
    private bool _creationWizardOwnedWindowBound;
    // Gen8: true while the wizard is parked after a Cancel (footer Cancel or
    // owned-window X) in the default owned mode. While parked the active inline
    // wizard is NOT exposed; the shell shows the safe park surface and Resume
    // reopens the owned window. Cleared whenever the wizard is re-hosted.
    private bool _creationWizardParked;
    // Gen6 F03: reuse identity of the owned wizard host (workspace + owner) so the
    // same captured context reuses its window instead of recreating surfaces.
    private string? _creationWizardOwnedWindowWorkspaceId;
    private Chummer.Application.Owners.OwnerContextStamp? _creationWizardOwnedWindowOwner;
    // Gen6 F08: last bound desktop state, used to publish the readable
    // selected-step context (label + "Step n of m") to the owned host.
    private Presentation.Overview.CharacterCreationWizardDesktopState? _lastCreationWizardDesktopState;

    private void InitializeCreationWizard()
    {
        try
        {
            _creationWizardCheckpointStore = AvaloniaCreationWizardCheckpointStore.CreateDefault();
        }
        catch (InvalidOperationException)
        {
            _creationWizardCheckpointStore = null;
        }

        // Finish-with-AI ships dark (WINDOWS_HANDOFF 2026-11-02 item 2): the
        // affordance and its handler unlock only for an explicit session opt-in.
        _creationWizardAiFinishFeatureEnabled = CharacterCreationAiFinishGatePolicy.IsSessionEnabled();
        CharacterCreationWizardControl.SetFinishWithAiFeatureEnabled(_creationWizardAiFinishFeatureEnabled);

        CharacterCreationWizardControl.StepRequested += CreationWizard_OnStepRequested;
        CharacterCreationWizardControl.ContinueRequested += CreationWizard_OnContinueRequested;
        // Wave4 W1: footer Cancel is shown only while the wizard is owned-hosted;
        // the handler mirrors the user X contract (owned window closes, draft
        // preserved, inline restore) via the programmatic close path.
        CharacterCreationWizardControl.CancelRequested += CreationWizard_OnCancelRequested;
        CharacterCreationWizardControl.BuildGhostQuestionSubmitted += CreationWizard_OnBuildGhostQuestionSubmitted;
        CharacterCreationWizardControl.RecoverCheckpointRequested += CreationWizard_OnRecoverCheckpointRequested;
        CharacterCreationWizardControl.ExportCheckpointRequested += CreationWizard_OnExportCheckpointRequested;
        CharacterCreationWizardControl.ContactPreviewRequested += CreationWizard_OnContactPreviewRequested;
        CharacterCreationWizardControl.ContactConfirmRequested += CreationWizard_OnContactConfirmRequested;
        CharacterCreationWizardControl.LifestylePreviewRequested += CreationWizard_OnLifestylePreviewRequested;
        CharacterCreationWizardControl.LifestyleConfirmRequested += CreationWizard_OnLifestyleConfirmRequested;
        CharacterCreationWizardControl.FoundationOptionClickRequested += CreationWizard_OnFoundationOptionClickRequested;
        CharacterCreationWizardControl.FoundationConfirmRequested += CreationWizard_OnFoundationConfirmRequested;
        CharacterCreationWizardControl.JourneyOptionClickRequested += CreationWizard_OnJourneyOptionClickRequested;
        CharacterCreationWizardControl.JourneyConfirmRequested += CreationWizard_OnJourneyConfirmRequested;
        CharacterCreationWizardControl.JourneyFinishRequested += CreationWizard_OnJourneyFinishRequested;
        CharacterCreationWizardControl.JourneyFinishConfirmRequested += CreationWizard_OnJourneyFinishConfirmRequested;
        CharacterCreationWizardControl.ResourcesOptionClickRequested += CreationWizard_OnResourcesOptionClickRequested;
        CharacterCreationWizardControl.ResourcesConfirmRequested += CreationWizard_OnResourcesConfirmRequested;
        CharacterCreationWizardControl.QualitiesOptionClickRequested += CreationWizard_OnQualitiesOptionClickRequested;
        CharacterCreationWizardControl.QualitiesEditRequested += CreationWizard_OnQualitiesEditRequested;
        CharacterCreationWizardControl.AttributesEditRequested += CreationWizard_OnAttributesEditRequested;
        CharacterCreationWizardControl.SkillsEditRequested += CreationWizard_OnSkillsEditRequested;
        CharacterCreationWizardControl.MagicResonanceOptionClickRequested += CreationWizard_OnMagicResonanceOptionClickRequested;
        CharacterCreationWizardControl.FinalizeRequested += CreationWizard_OnFinalizeRequested;
        CharacterCreationWizardControl.PriorityConfirmRequested += CreationWizard_OnPriorityConfirmRequested;
        CharacterCreationWizardControl.ReloadChoicesRequested += CreationWizard_OnReloadChoicesRequested;
        CharacterCreationWizardControl.FinishWithAiRequested += CreationWizard_OnFinishWithAiRequested;
    }

    private void DetachCreationWizard()
    {
        _creationWizardLifetime.Cancel();
        CloseCreationWizardOwnedWindow();
        CloseSr6WizardWindow();
        _creationAttributesWindow?.Close();
        _creationSkillsWindow?.Close();
        _creationAttributesWindow = null;
        CharacterCreationWizardControl.StepRequested -= CreationWizard_OnStepRequested;
        CharacterCreationWizardControl.ContinueRequested -= CreationWizard_OnContinueRequested;
        // Gen7: symmetric unsubscribe - CancelRequested was subscribed in the
        // attach block (wave-4 W1 footer cancel) but never released here, so a
        // detached wizard kept the closed host in its invocation list.
        CharacterCreationWizardControl.CancelRequested -= CreationWizard_OnCancelRequested;
        CharacterCreationWizardControl.BuildGhostQuestionSubmitted -= CreationWizard_OnBuildGhostQuestionSubmitted;
        CharacterCreationWizardControl.RecoverCheckpointRequested -= CreationWizard_OnRecoverCheckpointRequested;
        CharacterCreationWizardControl.ExportCheckpointRequested -= CreationWizard_OnExportCheckpointRequested;
        CharacterCreationWizardControl.ContactPreviewRequested -= CreationWizard_OnContactPreviewRequested;
        CharacterCreationWizardControl.ContactConfirmRequested -= CreationWizard_OnContactConfirmRequested;
        CharacterCreationWizardControl.LifestylePreviewRequested -= CreationWizard_OnLifestylePreviewRequested;
        CharacterCreationWizardControl.LifestyleConfirmRequested -= CreationWizard_OnLifestyleConfirmRequested;
        CharacterCreationWizardControl.FoundationOptionClickRequested -= CreationWizard_OnFoundationOptionClickRequested;
        CharacterCreationWizardControl.FoundationConfirmRequested -= CreationWizard_OnFoundationConfirmRequested;
        CharacterCreationWizardControl.JourneyOptionClickRequested -= CreationWizard_OnJourneyOptionClickRequested;
        CharacterCreationWizardControl.JourneyConfirmRequested -= CreationWizard_OnJourneyConfirmRequested;
        CharacterCreationWizardControl.JourneyFinishRequested -= CreationWizard_OnJourneyFinishRequested;
        CharacterCreationWizardControl.JourneyFinishConfirmRequested -= CreationWizard_OnJourneyFinishConfirmRequested;
        CharacterCreationWizardControl.ResourcesOptionClickRequested -= CreationWizard_OnResourcesOptionClickRequested;
        CharacterCreationWizardControl.ResourcesConfirmRequested -= CreationWizard_OnResourcesConfirmRequested;
        CharacterCreationWizardControl.QualitiesOptionClickRequested -= CreationWizard_OnQualitiesOptionClickRequested;
        CharacterCreationWizardControl.QualitiesEditRequested -= CreationWizard_OnQualitiesEditRequested;
        CharacterCreationWizardControl.AttributesEditRequested -= CreationWizard_OnAttributesEditRequested;
        CharacterCreationWizardControl.SkillsEditRequested -= CreationWizard_OnSkillsEditRequested;
        CharacterCreationWizardControl.MagicResonanceOptionClickRequested -= CreationWizard_OnMagicResonanceOptionClickRequested;
        CharacterCreationWizardControl.FinalizeRequested -= CreationWizard_OnFinalizeRequested;
        CharacterCreationWizardControl.PriorityConfirmRequested -= CreationWizard_OnPriorityConfirmRequested;
        CharacterCreationWizardControl.ReloadChoicesRequested -= CreationWizard_OnReloadChoicesRequested;
        CharacterCreationWizardControl.FinishWithAiRequested -= CreationWizard_OnFinishWithAiRequested;
    }

    private void ApplyCreationWizardState(CharacterOverviewState overview)
    {
        _creationAttributesWindow?.InvalidateIfContextChanged();
        _creationSkillsWindow?.InvalidateIfContextChanged();
        CharacterCreationWizardSnapshot? snapshot = overview.CreationWizard;
        ApplySr6WizardState(overview, snapshot);
        if (Sr6CreationWizardGatePolicy.IsSessionEnabled()
            && snapshot is not null && string.Equals(snapshot.RulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal))
        {
            // Moving into the separate SR6 window also leaves the SR5 conversation context.
            // Gen6 F03: the SR5 owned wizard host must not stay alive/empty behind the
            // SR6 window -- retire it explicitly on the qualified SR6 branch.
            CloseCreationWizardOwnedWindow();
            RetireCreationWizardBuildGhostTurn();
            CharacterCreationWizardControl.ResetBuildGhostConversation();
            _boundCreationWizardSnapshot = null;
            _boundCreationWizardOwner = null;
            _lastCreationWizardDesktopState = null;
            _lastBoundJourneyState = null;
            _creationJourneyPreview = null;
            _creationJourneyFinishOwner = default;
            CharacterCreationWizardControl.ClearJourneyPreviews();
            // The native SR6 wizard window owns the SR6 creation journey; the SR5
            // snapshot grid stays hidden for SR6 drafts.
            CharacterCreationWizardControl.IsVisible = false;
            CharacterCreationWizardControl.IsHitTestVisible = false;
            return;
        }
        CharacterCreationWizardControl.IsVisible = snapshot is not null;
        CharacterCreationWizardControl.IsHitTestVisible = snapshot is not null;
        // Gen9 finding 1: decide park persistence BEFORE anything re-exposes the
        // wizard. A same-owner refresh of the SAME draft while the park surface
        // is active must not resurrect the wizard (inline or owned) -- Resume is
        // the only route back. Identity keys on workspace + owner only; content
        // revisions (new saves arriving while parked) still stay parked.
        bool parkKept = _creationWizardParked
            && snapshot is not null
            && _boundCreationWizardSnapshot is { } parkedSnapshot
            && string.Equals(parkedSnapshot.WorkspaceId, snapshot.WorkspaceId, StringComparison.Ordinal)
            && _boundCreationWizardOwner == overview.DisplayOwnerContext;
        if (parkKept)
        {
            CharacterCreationWizardControl.IsVisible = false;
            CharacterCreationWizardControl.IsHitTestVisible = false;
        }
        if (snapshot is null)
        {
            // Gen6 F03: a completed/absent draft must retire the owned wizard host
            // immediately -- an alive/empty owned window is a stray surface.
            CloseCreationWizardOwnedWindow();
            if (_boundCreationWizardSnapshot is not null && overview.Profile?.Created == true)
            {
                TryDeleteWizardCheckpoint(_boundCreationWizardSnapshot.WorkspaceId);
            }

            _boundCreationWizardSnapshot = null;
            _boundCreationWizardOwner = null;
            _lastCreationWizardDesktopState = null;
            RetireCreationWizardBuildGhostTurn();
            CharacterCreationWizardControl.ResetBuildGhostConversation();
            _creationFoundationPreparedPreview = null;
            _creationFoundationSelectedMetatype = null;
            _creationFoundationSelectedNationality = null;
            _creationContactPreparedPreview = null;
            _creationLifestylePreparedPreview = null;
            _lastBoundJourneyState = null;
            _creationJourneyPreview = null;
            _creationJourneyFinishOwner = default;
            CharacterCreationWizardControl.ClearContactLifestylePreviews();
            CharacterCreationWizardControl.ClearJourneyPreviews();
            return;
        }

        // Gen6 T795/F02: the shared bind path (editor lock, owner/revision
        // invalidation, session Bind, snapshot/owner capture, SetState,
        // finalization/prerequisite availability, checkpoint persistence) MUST run
        // for both hosts. The host is only chosen afterwards -- the owned window
        // never bypasses the authority path the inline host performs.
        bool wizardIdentityChanged = _boundCreationWizardSnapshot is null
            || _boundCreationWizardOwner != overview.DisplayOwnerContext
            || _boundCreationWizardSnapshot.WorkspaceId != snapshot.WorkspaceId;
        bool wizardContentChanged = _boundCreationWizardSnapshot is not null
            && (_boundCreationWizardSnapshot.WorkspaceRevision != snapshot.WorkspaceRevision
                || !string.Equals(
                    _boundCreationWizardSnapshot.SnapshotDigest,
                    snapshot.SnapshotDigest,
                    StringComparison.Ordinal));
        if (wizardIdentityChanged || wizardContentChanged)
        {
            _creationFoundationPreparedPreview = null;
            _creationFoundationSelectedMetatype = null;
            _creationFoundationSelectedNationality = null;
            _creationContactPreparedPreview = null;
            _creationLifestylePreparedPreview = null;
            _creationJourneyPreview = null;
            _creationJourneyFinishOwner = default;
            if (wizardIdentityChanged)
            {
                // A different owner or character must never inherit drafts --
                // and must never receive an in-flight Build Ghost answer.
                RetireCreationWizardBuildGhostTurn();
                // Display isolation (audit win015): the previous context's
                // transcript and unsent question are content already on
                // screen -- a turn guard cannot remove them. The identity
                // boundary explicitly resets the Rook display so nothing
                // from the old context is presented as the new context's.
                CharacterCreationWizardControl.ResetBuildGhostConversation();
                CharacterCreationWizardControl.ClearContactLifestylePreviews();
                CharacterCreationWizardControl.ClearJourneyPreviews();
            }
            else
            {
                // Same character, new revision (e.g. one entry was saved): retire
                // the stale reviews but keep unrelated unsaved input (audit win009).
                CharacterCreationWizardControl.RetireContactLifestylePreviews();
                CharacterCreationWizardControl.ClearJourneyPreviews();
            }
        }

        _lastBoundJourneyState = CreationWizard_LoadJourneyState(overview);
        CharacterCreationWizardDesktopCheckpoint? checkpoint = ResolveCheckpoint(snapshot);
        CharacterCreationWizardDesktopState state = _creationWizardSession.Bind(
            snapshot,
            checkpoint,
            overview.CreationContacts,
            overview.CreationLifestyles,
            _lastBoundJourneyState);
        _boundCreationWizardSnapshot = snapshot;
        _boundCreationWizardOwner = overview.DisplayOwnerContext;
        CharacterCreationWizardControl.SetQualitiesSelection(overview.CreationQualities is { } qualities
            ? CharacterCreationQualitiesInteraction.SelectedIds(qualities) : []);
        CharacterCreationWizardControl.SetState(state);
        _lastCreationWizardDesktopState = state;
        UpdateCreationWizardOwnedStepContext();
        CharacterCreationWizardControl.SetStartingCashState(overview.CreationFinalization?.StartingCashSource);
        CharacterCreationWizardControl.SetFinalizeAvailability(
            overview.CreationFinalization is { } finalization && finalization.CanReview,
            overview.CreationFinalization?.Blockers ?? []);
        _creationWizardBuildGhostPreferenceEnabled = !overview.Preferences.DisableAiFeatures;
        CharacterCreationWizardControl.SetBuildGhostEnabled(_creationWizardBuildGhostPreferenceEnabled);
        CharacterCreationWizardControl.SetFinishWithAiAvailability(
            // Qualification gate remains separate; a live linked owner is also required.
        overview.CreationWizard is not null
            && _creationWizardBuildGhostPreferenceEnabled
            && CreationWizard_HasLinkedAiOwner(overview));
        TryPersistWizardCheckpoint();

        CharacterCreationWizardControl.SetPrerequisiteState(CreationWizard_LoadPrerequisiteState());

        // Gen6 F02 P1: the active-draft editor locking is COMMON path -- it must
        // run BEFORE host choice so the unrestricted main editor stays
        // unreachable for unfinished creation in BOTH hosts (an owned wizard
        // window must never coexist with an unlocked editor underneath it).
        // An unfinished character owns the center surface. The unrestricted editor remains
        // unreachable until canonical finalization makes CreationWizard null.
        ClassicFormPortHostControl.IsVisible = false;
        ClassicFormPortHostControl.IsHitTestVisible = false;
        SectionHostControl.IsVisible = false;
        SectionHostControl.IsHitTestVisible = false;
        RightShellRegion.IsVisible = false;
        RightShellRegion.IsHitTestVisible = false;
        RightShellRegion.Opacity = 0d;
        ApplyPaneWidth(RightShellRegion, false, RightShellWidth, 0d, RightShellWidth);
        if (ContentRegion.ColumnDefinitions.Count >= 3)
            ContentRegion.ColumnDefinitions[2].Width = new GridLength(0);

        // Gen6 F01/F02 + wave-4 W6: host choice happens AFTER the shared bind
        // path above. The owned window is the delivered default host; the inline
        // center surface remains the headless-journey path and the opt-out via
        // CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW=0.
        if (Creation.OwnedCreationWizardGate.IsSessionEnabled())
        {
            // Gen9 finding 1: while parked with the SAME draft identity, the
            // refresh path stops here -- the park surface stays, the owned
            // window stays closed, and Resume remains the only reopen route.
            if (!parkKept)
            {
                RouteCreationWizardToOwnedWindow(overview, snapshot);
            }
            return;
        }

        CloseCreationWizardOwnedWindow();

        CharacterCreationWizardControl.IsVisible = true;
        if (!InlineWizardHost.Children.Contains(CharacterCreationWizardControl))
            InlineWizardHost.Children.Add(CharacterCreationWizardControl);
}

    private void CreationWizard_OnContactPreviewRequested(
        object? sender,
        CharacterCreationContactPreviewRequested request)
    {
        if (_creationContactsInteractionPresenter is null || _creationContactsBusy)
            return;

        CharacterCreationContactsInteractionPrepareResult result;
        try
        {
            result = CreationWizardRenderedContextIsCurrent()
                ? _creationContactsInteractionPresenter.Prepare(_adapter.State,
                    request.Input with { DisplayOwnerContext = _boundCreationWizardOwner })
                : new(CharacterCreationContactOutcomes.Conflict, null, null,
                    ["The character or account changed. Reload before reviewing contacts."]);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            result = new(CharacterCreationContactOutcomes.Unavailable, null, null,
                ["The contact preview could not be loaded. No change was submitted."]);
        }
        if (result.PreparedPreview is { } prepared)
        {
            if (_creationContactPreparedPreview is { } previous
                && string.Equals(
                    previous.PreviewDigest,
                    prepared.PreviewDigest,
                    StringComparison.Ordinal))
            {
                prepared = prepared with { IdempotencyKey = previous.IdempotencyKey };
                result = result with { PreparedPreview = prepared };
            }
            _creationContactPreparedPreview = prepared;
        }
        else
        {
            _creationContactPreparedPreview = null;
        }

        CharacterCreationWizardControl.SetContactPrepareResult(result);
    }

    private async void CreationWizard_OnContactConfirmRequested(
        object? sender,
        CharacterCreationContactConfirmRequested request)
    {
        if (_creationContactsInteractionPresenter is null
            || _creationContactsBusy
            || _creationContactPreparedPreview is not { } prepared
            || !string.Equals(request.PreviewDigest, prepared.PreviewDigest, StringComparison.Ordinal))
        {
            return;
        }

        CharacterCreationWizardControl.SetContactMutationBusy(true);
        _creationContactsBusy = true;
        try
        {
            CharacterCreationContactsInteractionConfirmResult result =
                _creationContactsInteractionPresenter.Confirm(
                    _adapter.State,
                    new CharacterCreationContactConfirmation(
                        prepared,
                        prepared.PreviewDigest,
                        prepared.IdempotencyKey,
                        ExplicitlyConfirmed: true));
            CharacterCreationWizardControl.SetContactConfirmResult(result);
            if (result.Outcome is CharacterCreationContactOutcomes.Applied
                or CharacterCreationContactOutcomes.Replayed
                || result.Receipt is not null)
            {
                await ReloadCreationContactsAuthorityAsync(_creationWizardLifetime.Token)
                    .ConfigureAwait(true);
                return;
            }

            if (string.Equals(
                    result.Outcome,
                    CharacterCreationContactOutcomes.Unavailable,
                    StringComparison.Ordinal))
            {
                await RecoverAmbiguousCreationContactResultAsync(
                        prepared.IdempotencyKey,
                        _creationWizardLifetime.Token)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            await RecoverAmbiguousCreationContactResultAsync(
                    prepared.IdempotencyKey,
                    _creationWizardLifetime.Token)
                .ConfigureAwait(true);
        }
        finally
        {
            _creationContactsBusy = false;
            CharacterCreationWizardControl.SetContactMutationBusy(false);
        }
    }

    private CharacterCreationFoundationInteractionLoadResult? CreationWizard_LoadFoundationState()
    {
        if (_creationFoundationInteractionPresenter is null)
            return null;
        return _creationFoundationInteractionPresenter.Load(_adapter.State);
    }

    private void CreationWizard_OnFoundationOptionClickRequested(
        object? sender,
        CharacterCreationFoundationOptionClickRequested request)
    {
        CharacterCreationFoundationInteractionLoadResult? load = CreationWizard_LoadFoundationState();
        if (load?.State is not { } foundation)
        {
            Console.Error.WriteLine("[t1146-foundation] load failed: outcome={0} blockers=[{1}]"
                + " (presenter resolved: {2})",
                load?.Outcome.ToString() ?? "null-load",
                string.Join(",", load?.Blockers ?? []),
                _creationFoundationInteractionPresenter is not null);
            return;
        }

        CharacterCreationWizardDesktopOption option = request.Option;
        if (!option.IsEnabled)
        {
            Console.Error.WriteLine("[t1146-foundation] option disabled: {0}", option.OptionId);
            return;
        }

        // Classify the clicked card against the projected authority lists.
        CharacterCreationLegalOption? metatypeOption = foundation.MetatypeOptions
            .FirstOrDefault(candidate => string.Equals(candidate.OptionId, option.OptionId, StringComparison.Ordinal));
        LifeModuleLegalOptionDto? nationality = foundation.NationalityOptions
            .FirstOrDefault(candidate => string.Equals(candidate.ModuleId, option.OptionId, StringComparison.Ordinal));
        if (metatypeOption is null && nationality is null)
        {
            Console.Error.WriteLine("[t1146-foundation] classification miss: option {0} ({1}) matches neither metatype nor nationality list",
                option.OptionId, option.Label);
            return;
        }

        if (metatypeOption is not null)
        {
            // T1146 gen19 item 2 root-cause fix: the Core foundation service
            // echoes selectedMetatype.Label as the preview's RequestedMetatype
            // and resolves the requested metatype Label-first (OptionId only as
            // a GUID fallback), so the handler must hand the Label to the
            // presenter's Prepare input. Passing the OptionId GUID instead trips
            // the presenter's prepared-preview-mismatch echo check on every
            // nationality prepare, leaving the Life Modules journey parked with
            // no confirmable preview.
            _creationFoundationSelectedMetatype = metatypeOption.Label;
            _creationFoundationSelectedNationality = null;
            _creationFoundationPreparedPreview = null;
            CharacterCreationWizardControl.SelectMetatype(metatypeOption.OptionId);
            return;
        }
        if (nationality is not null)
        {
            _creationFoundationPreparedPreview = null;
            _creationFoundationSelectedNationality = (nationality.ModuleId, option.VersionId);
        }

        // Auto-prepare once both halves of the foundation selection are present.
        if (_creationFoundationSelectedMetatype is null || _creationFoundationSelectedNationality is null)
        {
            if (_creationFoundationSelectedMetatype is null)
                CreationWizard_OnStepRequested(this, new CharacterCreationWizardStepRequest(CharacterCreationWizardStepIds.Foundation));
            return;
        }

        CharacterCreationWizardControl.SetFoundationMutationBusy(true);
        try
        {
            CharacterCreationFoundationInteractionPrepareResult result =
                _creationFoundationInteractionPresenter!.Prepare(
                    _adapter.State,
                    new CharacterCreationFoundationSelectionInput(
                        _creationFoundationSelectedMetatype,
                        _creationFoundationSelectedNationality.Value.ModuleId,
                        _creationFoundationSelectedNationality.Value.versionId,
                        request.FollowUpValues));
            if (result.PreparedPreview is { } prepared)
                _creationFoundationPreparedPreview = prepared;
            CharacterCreationWizardControl.SetFoundationPrepareResult(result);
            Console.Error.WriteLine("[t1146-foundation] prepare outcome={0} blockers=[{1}] previewDigest={2}",
                result.Outcome.ToString(),
                string.Join(",", result.Blockers),
                result.PreparedPreview?.PreviewDigest ?? "none");
        }
        finally
        {
            CharacterCreationWizardControl.SetFoundationMutationBusy(false);
        }
    }

    private async void CreationWizard_OnQualitiesOptionClickRequested(
        object? sender, CharacterCreationQualitiesOptionClickRequested request)
        => await CreationWizard_EditQualitiesAsync(request.Option.OptionId, request.Remove);

    private async void CreationWizard_OnQualitiesEditRequested(object? sender, EventArgs args)
        => await CreationWizard_EditQualitiesAsync(null, false);

    private bool IsCreationWizardWindowUsable() => IsVisible && !_creationWizardLifetime.IsCancellationRequested;

    private async Task CreationWizard_EditQualitiesAsync(string? optionId, bool remove)
    {
        if (_creationQualitiesBusy || _creationWizardLifetime.IsCancellationRequested)
            return;
        _creationQualitiesBusy = true;
        CharacterCreationWizardControl.QualitiesMutationBusy(true);
        CharacterCreationWizardControl.QualitiesStatus("Loading your selected qualities…");
        try
        {
            CharacterOverviewState overview = _adapter.State;
            if (overview.WorkspaceId is not { } workspaceId)
                return;
            bool pending = _pendingQualitySelections.TryGetValue(workspaceId, out var interaction);
            interaction ??= new CharacterCreationQualitiesInteraction(
                ResolveService<ICharacterCreationQualitiesService>(),
                App.Services?.GetService(typeof(IOwnerBoundCharacterCreationQualitiesService)) as IOwnerBoundCharacterCreationQualitiesService,
                overview);
            interaction.ValidateContext(overview);
            CharacterCreationQualitiesState qualities = pending
                ? interaction.PendingReview!.Before
                : await Task.Run(interaction.Load);
            // Revalidation gap guard: the await above yields the UI thread, so the captured
            // overview can go stale (character switch, account transition, revision bump).
            // Discard the loaded state instead of presenting it (scope item 2, 3 Nov handoff).
            if (_creationWizardLifetime.IsCancellationRequested || !IsCreationWizardWindowUsable())
            {
                CharacterCreationWizardControl.QualitiesStatus(
                    "Qualities loading was cancelled. The loaded view was discarded.");
                return;
            }
            interaction.ValidateContext(_adapter.State);
            if (pending)
                interaction.RequireReconciliationDisplayContext(_adapter.State);
            else
                interaction.RequireDisplayContext(_adapter.State);
            var dialog = new CreationQualitiesReviewWindow(interaction, qualities, () => _adapter.State,
                pending ? null : optionId, remove);
            await dialog.ShowDialog<bool>(CreationDialogOwner);
            if (interaction.OutcomeUncertain)
                _pendingQualitySelections[workspaceId] = interaction;
            else
                _pendingQualitySelections.Remove(workspaceId);
            CharacterCreationWizardControl.QualitiesStatus(interaction.Status);
            if (interaction.Confirmed && _adapter.State.WorkspaceId == workspaceId
                && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
            {
                await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token);
                ApplyCreationWizardState(_adapter.State);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            CharacterCreationWizardControl.QualitiesStatus(
                "Qualities could not be loaded. Reload the character and check its prerequisites. Any pending confirmation must be checked before another change.");
        }
        finally
        {
            _creationQualitiesBusy = false;
            CharacterCreationWizardControl.QualitiesMutationBusy(false);
        }
    }

    private async void CreationWizard_OnAttributesEditRequested(object? sender, EventArgs args)
        => await CreationWizard_EditAttributesAsync();

    /// <summary>
    /// Opens the modal attributes-allocation editor. Load/Prepare/Confirm run through
    /// the Core-bound presenter; the fresh overview is re-captured after every await
    /// and the refreshed state is applied only when the workspace still matches
    /// (Chain-B display-revalidation discipline).
    /// </summary>
    private async Task CreationWizard_EditAttributesAsync()
    {
        if (_creationAttributesBusy || _creationWizardLifetime.IsCancellationRequested)
            return;
        _creationAttributesBusy = true;
        CharacterCreationWizardControl.AttributesMutationBusy(true);
        CharacterCreationWizardControl.AttributesStatus("Loading authoritative attributes…");
        try
        {
            CharacterOverviewState overview = _adapter.State;
            if (overview.WorkspaceId is not { } workspaceId)
                return;

            var presenter = new CharacterCreationAttributesInteractionPresenter(
                App.Services?.GetService(typeof(IOwnerBoundCharacterCreationAttributesService))
                    as IOwnerBoundCharacterCreationAttributesService
                ?? throw new InvalidOperationException(
                    "attributes service unavailable — cannot allocate attributes honestly"));
            CharacterCreationAttributesInteractionLoadResult loaded =
                await Task.Run(() => presenter.Load(overview));
            if (_creationWizardLifetime.IsCancellationRequested || !IsCreationWizardWindowUsable())
            {
                CharacterCreationWizardControl.AttributesStatus(
                    "Attributes loading was cancelled. The loaded view was discarded.");
                return;
            }
            if (loaded is not { Outcome: "ok", State: { } state })
            {
                CharacterCreationWizardControl.AttributesStatus(
                    "Attributes could not be loaded: " + (loaded.Error ?? loaded.Outcome));
                return;
            }
            if (!presenter.IsCurrentContext(_adapter.State))
            {
                CharacterCreationWizardControl.AttributesStatus(
                    "The workspace changed while attributes were loading. The loaded view was discarded.");
                return;
            }

            var dialog = new CreationAttributesAllocationWindow(presenter, state, () => _adapter.State);
            _creationAttributesWindow = dialog;
            await dialog.ShowDialog<bool>(CreationDialogOwner);
            _creationAttributesWindow = null;
            CharacterCreationWizardControl.AttributesStatus(dialog.Status);
            if (dialog.Confirmed
                && _adapter.State.WorkspaceId == workspaceId
                && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
            {
                await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token);
                if (!_creationWizardLifetime.IsCancellationRequested && IsCreationWizardWindowUsable()
                    && _adapter.State.WorkspaceId == workspaceId
                    && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
                    ApplyCreationWizardState(_adapter.State);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            CharacterCreationWizardControl.AttributesStatus(
                "Attributes could not be loaded. Reload the character and check its prerequisites.");
        }
        finally
        {
            _creationAttributesBusy = false;
            _creationAttributesWindow?.Close();
            _creationAttributesWindow = null;
            CharacterCreationWizardControl.AttributesMutationBusy(false);
        }
    }

    private async void CreationWizard_OnSkillsEditRequested(object? sender, EventArgs args)
        => await CreationWizard_EditSkillsAsync();

    /// <summary>
    /// Opens the modal skills-allocation editor. Load/Prepare/Confirm run through
    /// the Core-bound presenter; the fresh overview is re-captured after every await
    /// and the refreshed state is applied only when the workspace still matches
    /// (Chain-B display-revalidation discipline).
    /// </summary>
    private async Task CreationWizard_EditSkillsAsync()
    {
        if (_creationSkillsBusy || _creationWizardLifetime.IsCancellationRequested)
            return;
        _creationSkillsBusy = true;
        CharacterCreationWizardControl.SkillsMutationBusy(true);
        CharacterCreationWizardControl.SkillsStatus("Loading authoritative skills…");
        try
        {
            CharacterOverviewState overview = _adapter.State;
            if (overview.WorkspaceId is not { } workspaceId)
                return;

            var presenter = new CharacterCreationSkillsInteractionPresenter(
                App.Services?.GetService(typeof(IOwnerBoundCharacterCreationSkillsService))
                    as IOwnerBoundCharacterCreationSkillsService
                ?? throw new InvalidOperationException(
                    "skills service unavailable — cannot allocate skills honestly"));
            CharacterCreationSkillsInteractionLoadResult loaded =
                await Task.Run(() => presenter.Load(overview));
            if (_creationWizardLifetime.IsCancellationRequested || !IsCreationWizardWindowUsable())
            {
                CharacterCreationWizardControl.SkillsStatus(
                    "Skills loading was cancelled. The loaded view was discarded.");
                return;
            }
            if (loaded is not { Outcome: "ok", State: { } state })
            {
                CharacterCreationWizardControl.SkillsStatus(
                    "Skills could not be loaded: " + (loaded.Error ?? loaded.Outcome));
                return;
            }
            if (!presenter.IsCurrentContext(_adapter.State))
            {
                CharacterCreationWizardControl.SkillsStatus(
                    "The workspace changed while skills were loading. The loaded view was discarded.");
                return;
            }

            var dialog = new CreationSkillsAllocationWindow(presenter, state, () => _adapter.State);
            _creationSkillsWindow = dialog;
            await dialog.ShowDialog<bool>(CreationDialogOwner);
            _creationSkillsWindow = null;
            CharacterCreationWizardControl.SkillsStatus(dialog.Status);
            if (dialog.Confirmed
                && _adapter.State.WorkspaceId == workspaceId
                && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
            {
                await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token);
                if (!_creationWizardLifetime.IsCancellationRequested && IsCreationWizardWindowUsable()
                    && _adapter.State.WorkspaceId == workspaceId
                    && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
                    ApplyCreationWizardState(_adapter.State);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            CharacterCreationWizardControl.SkillsStatus(
                "Skills could not be loaded. Reload the character and check its prerequisites.");
        }
        finally
        {
            _creationSkillsBusy = false;
            _creationSkillsWindow?.Close();
            _creationSkillsWindow = null;
            CharacterCreationWizardControl.SkillsMutationBusy(false);
        }
    }

    private async void CreationWizard_OnMagicResonanceOptionClickRequested(
        object? sender, CharacterCreationMagicResonanceOptionClickRequested request)
        => await CreationWizard_EditMagicResonanceAsync();

    /// <summary>
    /// Opens the modal Magic/Resonance editor. Load/Prepare/Confirm run through the
    /// Core-bound presenter; the fresh overview is re-captured after every await and
    /// the refreshed state is applied only when the workspace still matches (Chain-B
    /// display-revalidation discipline).
    /// </summary>
    private async Task CreationWizard_EditMagicResonanceAsync()
    {
        if (_creationMagicResonanceBusy || _creationWizardLifetime.IsCancellationRequested)
            return;
        _creationMagicResonanceBusy = true;
        CharacterCreationWizardControl.MagicResonanceMutationBusy(true);
        CharacterCreationWizardControl.MagicResonanceStatus("Loading authoritative Magic/Resonance\u2026");
        try
        {
            CharacterOverviewState overview = _adapter.State;
            if (overview.WorkspaceId is not { } workspaceId)
                return;

            var presenter = new CharacterCreationMagicResonanceInteractionPresenter(
                App.Services?.GetService(typeof(IOwnerBoundCharacterCreationMagicResonanceService))
                    as IOwnerBoundCharacterCreationMagicResonanceService
                ?? throw new InvalidOperationException(
                    "magic/resonance service unavailable \u2014 cannot edit magic choices honestly"));
            CharacterCreationMagicResonanceInteractionLoadResult loaded =
                await Task.Run(() => presenter.Load(overview));
            if (_creationWizardLifetime.IsCancellationRequested || !IsCreationWizardWindowUsable())
            {
                CharacterCreationWizardControl.MagicResonanceStatus(
                    "Magic/Resonance loading was cancelled. The loaded view was discarded.");
                return;
            }
            if (loaded is not { Outcome: "ok", State: { } state })
            {
                CharacterCreationWizardControl.MagicResonanceStatus(
                    "Magic/Resonance could not be loaded: " + (loaded.Error ?? loaded.Outcome));
                return;
            }
            if (!presenter.IsCurrentContext(_adapter.State))
            {
                CharacterCreationWizardControl.MagicResonanceStatus(
                    "The workspace changed while Magic/Resonance was loading. The loaded view was discarded.");
                return;
            }

            var dialog = new CreationMagicResonanceWindow(presenter, state, () => _adapter.State);
            _creationMagicResonanceWindow = dialog;
            await dialog.ShowDialog<object?>(CreationDialogOwner);
            _creationMagicResonanceWindow = null;
            CharacterCreationWizardControl.MagicResonanceStatus(dialog.Status);
            if (dialog.Confirmed
                && _adapter.State.WorkspaceId == workspaceId
                && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
            {
                await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token);
                if (!_creationWizardLifetime.IsCancellationRequested && IsCreationWizardWindowUsable()
                    && _adapter.State.WorkspaceId == workspaceId
                    && _adapter.State.DisplayOwnerContext == overview.DisplayOwnerContext)
                    ApplyCreationWizardState(_adapter.State);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            CharacterCreationWizardControl.MagicResonanceStatus(
                "Magic/Resonance could not be loaded. Reload the character and check its prerequisites.");
        }
        finally
        {
            _creationMagicResonanceBusy = false;
            _creationMagicResonanceWindow?.Close();
            _creationMagicResonanceWindow = null;
            CharacterCreationWizardControl.MagicResonanceMutationBusy(false);
        }
    }

    private CharacterCreationLifeModuleJourneyInteractionState? _lastBoundJourneyState;
    private CharacterCreationLifeModuleFinishPreview? _creationJourneyPreview;
    private OwnerContextStamp _creationJourneyFinishOwner;

    private CharacterCreationLifeModuleJourneyInteractionState? CreationWizard_LoadJourneyState(
        CharacterOverviewState overview)
    {
        try
        {
            return CreationWizard_InJourneyContext(overview,
                () => _creationLifeModuleJourneyInteractionPresenter?.Load(overview).State, requireBoundContext: false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private T CreationWizard_InJourneyContext<T>(CharacterOverviewState overview, Func<T> action, bool requireBoundContext = true)
    {
        if (overview.DisplayOwnerContext is not { IsValid: true } owner
            || overview.WorkspaceId != _adapter.State.WorkspaceId
            || _adapter.State.DisplayOwnerContext != owner
            || (requireBoundContext && (_boundCreationWizardOwner != owner
                || _boundCreationWizardSnapshot?.WorkspaceId != overview.CreationWizard?.WorkspaceId
                || _boundCreationWizardSnapshot?.SnapshotDigest != overview.CreationWizard?.SnapshotDigest)))
            throw new InvalidOperationException("The runner context changed; reload it before continuing.");
        // Display-context guard only. Core owns admission of the captured owner
        // and the owner-scoped store view for each synchronous operation.
        return action();
    }

    private async void CreationWizard_OnFoundationConfirmRequested(
        object? sender,
        CharacterCreationFoundationConfirmRequested request)
    {
        if (_creationFoundationInteractionPresenter is null
            || _creationFoundationPreparedPreview is not { } prepared
            || !string.Equals(request.PreviewDigest, prepared.PreviewDigest, StringComparison.Ordinal))
        {
            return;
        }

        CharacterCreationWizardControl.SetFoundationMutationBusy(true);
        try
        {
            CharacterCreationFoundationInteractionConfirmResult result =
                _creationFoundationInteractionPresenter.Confirm(
                    _adapter.State,
                    new CharacterCreationFoundationConfirmation(
                        prepared,
                        prepared.PreviewDigest,
                        ExplicitlyConfirmed: true));
            CharacterCreationWizardControl.SetFoundationConfirmResult(result);
            if (result.Receipt is not null)
            {
                _creationFoundationPreparedPreview = null;
                _creationFoundationSelectedMetatype = null;
                _creationFoundationSelectedNationality = null;
                if (_adapter.State.WorkspaceId is { } workspaceId)
                {
                    await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
                    ApplyCreationWizardState(_adapter.State);
                }
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // Authority refresh on the next state application will reconcile.
        }
        finally
        {
            CharacterCreationWizardControl.SetFoundationMutationBusy(false);
        }
    }

    private bool _creationJourneyBusy;

    private void CreationWizard_OnJourneyOptionClickRequested(
        object? sender,
        CharacterCreationJourneyOptionClickRequested request)
    {
        if (_creationLifeModuleJourneyInteractionPresenter is null
            || _lastBoundJourneyState is null
            || _creationJourneyBusy)
        {
            return;
        }

        CharacterCreationWizardControl.SetJourneyMutationBusy(true);
        try
        {
            CharacterCreationLifeModuleJourneyInteractionPrepareResult result =
                CreationWizard_InJourneyContext(_adapter.State, () =>
                    _creationLifeModuleJourneyInteractionPresenter.Prepare(
                        _adapter.State,
                        new CharacterCreationLifeModuleSelectionInput(request.Option.OptionId, request.Option.VersionId, request.FollowUpValues)));
            CharacterCreationWizardControl.SetJourneyPrepareResult(result);
            if (result.State is not null)
            {
                _lastBoundJourneyState = result.State;
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            CharacterCreationWizardControl.SetJourneyStatus("The life module result could not be loaded. Reload the runner to check its saved state before trying again.");
        }
        finally
        {
            _creationJourneyBusy = false;
            CharacterCreationWizardControl.SetJourneyMutationBusy(false);
        }
    }

    private void CreationWizard_OnJourneyConfirmRequested(
        object? sender,
        CharacterCreationJourneyConfirmRequested request)
    {
        if (_creationLifeModuleJourneyInteractionPresenter is null
            || _lastBoundJourneyState is null
            || _creationJourneyBusy
            || CharacterCreationWizardControl.JourneyPreview is not { } prepared
            || !string.Equals(request.PreviewDigest, prepared.PreviewDigest, StringComparison.Ordinal))
        {
            return;
        }

        _ = CreationWizard_ConfirmJourneyAsync(prepared);
    }

    private async Task CreationWizard_ConfirmJourneyAsync(
        CharacterCreationLifeModulePreparedPreview prepared)
    {
        if (_creationLifeModuleJourneyInteractionPresenter is null)
            return;

        _creationJourneyBusy = true;
        CharacterCreationWizardControl.SetJourneyMutationBusy(true);
        try
        {
            CharacterCreationLifeModuleJourneyInteractionConfirmResult result =
                CreationWizard_InJourneyContext(_adapter.State, () => _creationLifeModuleJourneyInteractionPresenter.Confirm(
                    _adapter.State,
                    new CharacterCreationLifeModuleConfirmation(
                        prepared,
                        prepared.PreviewDigest,
                        ExplicitlyConfirmed: true)));
            CharacterCreationWizardControl.SetJourneyConfirmResult(result);
            if (result.Outcome == CharacterCreationFoundationOutcomes.Success)
            {
                if (result.RefreshedState is not null)
                {
                    _lastBoundJourneyState = result.RefreshedState;
                }
                _creationJourneyPreview = null;
                _creationJourneyFinishOwner = default;
                if (_adapter.State.WorkspaceId is { } workspaceId)
                {
                    await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
                    ApplyCreationWizardState(_adapter.State);
                }
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            CharacterCreationWizardControl.SetJourneyStatus("The life module result could not be loaded. Reload the runner to check its saved state before trying again.");
        }
        finally
        {
            _creationJourneyBusy = false;
            CharacterCreationWizardControl.SetJourneyMutationBusy(false);
        }
    }

    private void CreationWizard_OnJourneyFinishRequested(
        object? sender,
        CharacterCreationJourneyFinishRequested request)
    {
        if (_creationLifeModuleJourneyInteractionPresenter is null
            || _lastBoundJourneyState is null
            || _creationJourneyBusy
            || _lastBoundJourneyState.CanFinishSelection == false)
        {
            return;
        }

        CharacterCreationWizardControl.SetJourneyMutationBusy(true);
        try
        {
            CharacterCreationLifeModuleJourneyInteractionFinishPrepareResult result =
                CreationWizard_InJourneyContext(_adapter.State, () => _creationLifeModuleJourneyInteractionPresenter.PrepareFinish(_adapter.State));
            CharacterCreationWizardControl.SetJourneyFinishPrepareResult(result);
            if (result.FinishPreview is not null)
            {
                _creationJourneyPreview = result.FinishPreview;
                _creationJourneyFinishOwner = result.OwnerContext;
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            CharacterCreationWizardControl.SetJourneyStatus("The life module result could not be loaded. Reload the runner to check its saved state before trying again.");
        }
        finally
        {
            _creationJourneyBusy = false;
            CharacterCreationWizardControl.SetJourneyMutationBusy(false);
        }
    }

    private async void CreationWizard_OnJourneyFinishConfirmRequested(
        object? sender,
        CharacterCreationJourneyFinishConfirmRequested request)
    {
        if (_creationLifeModuleJourneyInteractionPresenter is null
            || _lastBoundJourneyState is null
            || _creationJourneyBusy
            || _creationJourneyPreview is not CharacterCreationLifeModuleFinishPreview finishPreview
            || !string.Equals(
                request.PreviewDigest,
                finishPreview.PreviewDigest,
                StringComparison.Ordinal))
        {
            return;
        }

        _creationJourneyBusy = true;
        CharacterCreationWizardControl.SetJourneyMutationBusy(true);
        try
        {
            CharacterCreationLifeModuleJourneyInteractionFinishConfirmResult result =
                CreationWizard_InJourneyContext(_adapter.State, () => _creationLifeModuleJourneyInteractionPresenter.ConfirmFinish(
                    _adapter.State,
                    new CharacterCreationLifeModuleFinishConfirmation(
                        _lastBoundJourneyState.DraftDigest,
                        request.PreviewDigest,
                        ExplicitlyConfirmed: true,
                        OwnerContext: _creationJourneyFinishOwner)));
            CharacterCreationWizardControl.SetJourneyFinishConfirmResult(result);
            if (result.Outcome == CharacterCreationFoundationOutcomes.Success)
            {
                if (result.RefreshedState is not null)
                {
                    _lastBoundJourneyState = result.RefreshedState;
                }
                _creationJourneyPreview = null;
                _creationJourneyFinishOwner = default;
                if (_adapter.State.WorkspaceId is { } workspaceId)
                {
                    await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
                    ApplyCreationWizardState(_adapter.State);
                }
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            CharacterCreationWizardControl.SetJourneyStatus("The life module result could not be loaded. Reload the runner to check its saved state before trying again.");
        }
        finally
        {
            _creationJourneyBusy = false;
            CharacterCreationWizardControl.SetJourneyMutationBusy(false);
        }
    }

    private void CreationWizard_OnResourcesOptionClickRequested(
        object? sender,
        CharacterCreationResourcesOptionClickRequested request)
    {
        if (_creationResourcesInteractionPresenter is null)
            return;
        CharacterCreationWizardDesktopOption option = request.Option;
        if (!option.IsEnabled)
            return;

        CharacterCreationWizardControl.SetResourcesMutationBusy(true);
        try
        {
            CharacterCreationResourcesInteractionPrepareResult result =
                _creationResourcesInteractionPresenter.Prepare(
                    _adapter.State,
                    option.OptionId);
            if (result.PreparedPreview is { } prepared)
                _creationResourcesPreparedPreview = prepared;
            CharacterCreationWizardControl.SetResourcesPrepareResult(result);
        }
        finally
        {
            CharacterCreationWizardControl.SetResourcesMutationBusy(false);
        }
    }

    private async void CreationWizard_OnResourcesConfirmRequested(
        object? sender,
        CharacterCreationResourcesConfirmRequested request)
    {
        if (_creationResourcesInteractionPresenter is null
            || _creationResourcesPreparedPreview is not { } prepared
            || !string.Equals(request.PreviewDigest, prepared.PreviewDigest, StringComparison.Ordinal))
        {
            return;
        }

        CharacterCreationWizardControl.SetResourcesMutationBusy(true);
        try
        {
            CharacterCreationResourcesInteractionConfirmResult result =
                _creationResourcesInteractionPresenter.Confirm(
                    _adapter.State,
                    new CharacterCreationResourcesConfirmation(
                        prepared,
                        prepared.PreviewDigest,
                        prepared.IdempotencyKey,
                        ExplicitlyConfirmed: true));
            CharacterCreationWizardControl.SetResourcesConfirmResult(result);
            if (result.Receipt is not null)
            {
                _creationResourcesPreparedPreview = null;
                // Core finalization requires the gear draft domain to be saved,
                // but the SR5 wizard surfaces gear only through AI completion.
                // A manual creation therefore commits the honest zero-basket
                // draft here (same owner-bound Core service AI completion uses;
                // deterministic idempotency key). Failure is surfaced on the
                // resources status line; the reload below reports the remaining
                // finalization blockers either way.
                try
                {
                    if (_aiFinishService is not null && _adapter.State.WorkspaceId is { } gearWorkspaceId)
                    {
                        var gearResult = _aiFinishService.EnsureManualGearDraftHeld(gearWorkspaceId.Value);
                        CharacterCreationWizardControl.ResourcesStatus(gearResult.Success
                            ? "Gear draft saved: no purchases made during creation."
                            : "Gear draft save failed: " + string.Join(" ", gearResult.Blockers));
                    }
                    else
                    {
                    }
                }
                catch (Exception gearEx) when (gearEx is IOException or InvalidOperationException)
                {
                    CharacterCreationWizardControl.ResourcesStatus("Gear draft save failed: " + gearEx.Message);
                }
                if (_adapter.State.WorkspaceId is { } workspaceId)
                {
                    await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
                    ApplyCreationWizardState(_adapter.State);
                }
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // Authority refresh on the next state application will reconcile.
        }
        finally
        {
            CharacterCreationWizardControl.SetResourcesMutationBusy(false);
        }
    }

    private async void CreationWizard_OnFinalizeRequested(object? sender, EventArgs e)
    {
        if (_creationFinalizationService is null
            || _adapter.State.WorkspaceId is not { } workspaceId
            || _adapter.State.CreationFinalization is not { } finalizationState
            || !finalizationState.CanReview)
        {
            return;
        }

        CharacterCreationWizardControl.SetFinalizeMutationBusy(true);
        try
        {
            CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> review =
                _creationFinalizationService.Review(
                    new CharacterCreationFinalizationReviewRequest(finalizationState.Binding)
                {
                    StartingCash = CharacterCreationWizardControl.GetStartingCashChoice(),
                });
            if (!review.Success || review.Value is not { } reviewValue)
            {
                CharacterCreationWizardControl.SetFinalizeResult(review.Outcome, review.Blockers);
                return;
            }

            if (!reviewValue.CanConfirm)
            {
                CharacterCreationWizardControl.SetFinalizeResult("blocked", reviewValue.Blockers);
                return;
            }

            string idempotencyKey = $"win002-finalize:{workspaceId:D}:{reviewValue.PreviewDigest}";
            CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> confirm =
                _creationFinalizationService.Confirm(
                    new CharacterCreationFinalizationConfirmRequest(
                        reviewValue.Binding,
                        reviewValue.PreviewDigest,
                        reviewValue.Plan?.PlanDigest
                            ?? throw new InvalidOperationException(
                                "Whole-build review returned no plan digest for a confirmable finalization."),
                        idempotencyKey,
                        ExplicitlyConfirmed: true)
                    {
                        StartingCash = CharacterCreationWizardControl.GetStartingCashChoice()
                    });
            if (confirm.Success)
            {
                CharacterCreationWizardControl.SetFinalizeResult(confirm.Outcome, confirm.Blockers);
                await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
                ApplyCreationWizardState(_adapter.State);
            }
            else
            {
                CharacterCreationWizardControl.SetFinalizeResult(confirm.Outcome, confirm.Blockers);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            CharacterCreationWizardControl.SetFinalizeResult("invalid", [ex.Message]);
        }
        finally
        {
            CharacterCreationWizardControl.SetFinalizeMutationBusy(false);
        }
    }
    private bool CreationWizard_HasLinkedAiOwner(CharacterOverviewState state) =>
        DesktopInstallLinkingRuntime.IsClaimed(_installLinkingState)
        && state.DisplayOwnerContext is { } owner
        && owner.Owner == DesktopInstallLinkingRuntime.ResolveOwnerScope(_installLinkingState)
        && _aiFinishService?.IsCurrentOwner(owner) == true;

    private async void CreationWizard_OnFinishWithAiRequested(object? sender, EventArgs e)
    {
        CharacterOverviewState original = _adapter.State;
        if (_aiFinishService is null || _creationAiFinishBusy
            || !_creationWizardAiFinishFeatureEnabled || !_creationWizardBuildGhostPreferenceEnabled
            || !CreationWizard_HasLinkedAiOwner(original)
            || original.DisplayOwnerContext is not { } owner
            || original.WorkspaceId is not { } workspaceId) return;

        bool Current(bool revision = true) => !_creationWizardLifetime.IsCancellationRequested
            && IsCreationWizardWindowUsable() && CreationWizard_HasLinkedAiOwner(_adapter.State)
            && _adapter.State.DisplayOwnerContext == owner
            && _adapter.State.WorkspaceId == workspaceId
            && (!revision || (_adapter.State.ContentRevision == original.ContentRevision
                && _adapter.State.SavedRevision == original.SavedRevision));
        void ShowResults(IReadOnlyList<CreationAiFinishService.AiFinishDomainResult> results, bool recovered)
        {
            if (!Current(false)) return;
            bool success = results.Count > 0 && results.All(row => row.Success);
            CharacterCreationWizardControl.SetFinishWithAiResult(success,
                (recovered ? "Saved AI operation (read-only inspection): " : "AI completion: ")
                + string.Join("; ", results.Select(row => row.Domain + ": "
                    + (row.Success ? "confirmed" : string.Join(" ", row.Blockers)))));
        }

        _creationAiFinishBusy = true;
        CharacterCreationWizardControl.SetFinishWithAiBusy(true);
        try
        {
            var saved = await Task.Run(() => _aiFinishService.InspectSavedResult(workspaceId.Value, owner),
                _creationWizardLifetime.Token);
            if (!Current()) return;
            if (saved is not null)
            {
                ShowResults(saved, true);
                // Read-only recovery surface (re-audit 2026-11-05): the pinned
                // Core has no draft-completion receipt/replay contract, so an
                // unobserved stage's outcome is genuinely unknown and is NEVER
                // re-dispatched. Typed classification, no message matching:
                // OutcomeUnknown names the uncertain stage so the player can
                // inspect it manually; Completed/Failed/Unrecoverable stay
                // silent because InspectSavedResult already surfaced them.
                var (recoveryState, uncertainDomain) = await Task.Run(
                    () => _aiFinishService.ClassifyRecoveryOutcome(workspaceId.Value, owner),
                    _creationWizardLifetime.Token);
                if (Current() && recoveryState == CreationAiFinishRunStore.RecoveryState.OutcomeUnknown
                    && uncertainDomain is not null)
                {
                    var explain = new CreationAiFinishResumeWindow(uncertainDomain);
                    await explain.ShowDialog<bool>(CreationDialogOwner);
                    if (!Current()) return;
                }
                return;
            }
            var proposal = await Task.Run(() => _aiFinishService.BuildProposal(workspaceId.Value),
                _creationWizardLifetime.Token);
            if (!Current() || proposal.ExpectedOwner != owner) return;
            if (!proposal.NeedsChanges)
            {
                CharacterCreationWizardControl.SetFinishWithAiResult(true,
                    "No additional supported recommendations. Review any remaining manual steps.");
                return;
            }
            var dialog = new CreationAiFinishReviewWindow(proposal);
            void ContextChanged(object? sender, EventArgs args) { if (!Current()) dialog.Close(false); }
            _adapter.Updated += ContextChanged;
            bool approved;
            try { approved = await dialog.ShowDialog<bool>(CreationDialogOwner); }
            finally { _adapter.Updated -= ContextChanged; }
            if (!approved || !Current()) return;
            var results = await Task.Run(() => _aiFinishService.Apply(workspaceId.Value, proposal),
                _creationWizardLifetime.Token);
            ShowResults(results, false);
            if (Current(false))
            {
                await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token);
                if (Current(false)) ApplyCreationWizardState(_adapter.State);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested) { }
        catch (CreationAiFinishService.CreationAiFinishException ex)
        {
            if (Current(false)) CharacterCreationWizardControl.SetFinishWithAiResult(false, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            if (Current(false)) CharacterCreationWizardControl.SetFinishWithAiResult(false,
                "AI completion could not finish. Reload the character to inspect the saved outcome. No automatic retry was sent.");
        }
        finally
        {
            _creationAiFinishBusy = false;
            CharacterCreationWizardControl.SetFinishWithAiBusy(false);
        }
    }

    private bool CreationWizardRenderedContextIsCurrent()
        => !_creationWizardLifetime.IsCancellationRequested
            && _boundCreationWizardSnapshot is { } rendered
            && _adapter.State.CreationWizard is { } current
            && rendered.WorkspaceId == current.WorkspaceId
            && rendered.WorkspaceRevision == current.WorkspaceRevision
            && rendered.SnapshotDigest == current.SnapshotDigest
            && _boundCreationWizardOwner == _adapter.State.DisplayOwnerContext;

    private async void CreationWizard_OnLifestylePreviewRequested(
        object? sender,
        CharacterCreationLifestylePreviewRequested request)
    {
        if (_creationLifestylesInteractionPresenter is null || _creationLifestylesBusy)
            return;

        if (CreationWizardRenderedContextIsCurrent()
            && _pendingCreationLifestyles.TryGetValue(_boundCreationWizardSnapshot!.WorkspaceId, out var pending))
        {
            await RecoverAmbiguousCreationLifestyleResultAsync(pending, _creationWizardLifetime.Token);
            return;
        }

        CharacterCreationLifestylesInteractionPrepareResult result;
        try
        {
            result = CreationWizardRenderedContextIsCurrent()
                ? _creationLifestylesInteractionPresenter.Prepare(_adapter.State,
                    request.Input with { DisplayOwnerContext = _boundCreationWizardOwner })
                : new(CharacterCreationLifestyleOutcomes.Conflict, null, null,
                    ["The character or account changed. Reload before reviewing lifestyles."]);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            result = new(CharacterCreationLifestyleOutcomes.Unavailable, null, null,
                ["The lifestyle preview could not be loaded. No change was submitted."]);
        }
        if (result.PreparedPreview is { } prepared)
        {
            if (_creationLifestylePreparedPreview is { } previous
                && string.Equals(
                    previous.PreviewDigest,
                    prepared.PreviewDigest,
                    StringComparison.Ordinal))
            {
                prepared = prepared with { IdempotencyKey = previous.IdempotencyKey };
                result = result with { PreparedPreview = prepared };
            }
            _creationLifestylePreparedPreview = prepared;
        }
        else
        {
            _creationLifestylePreparedPreview = null;
        }

        CharacterCreationWizardControl.SetLifestylePrepareResult(result);
    }

    private async void CreationWizard_OnLifestyleConfirmRequested(
        object? sender,
        CharacterCreationLifestyleConfirmRequested request)
    {
        if (_creationLifestylesInteractionPresenter is null
            || _creationLifestylePreparedPreview is not { } prepared
            || !string.Equals(request.PreviewDigest, prepared.PreviewDigest, StringComparison.Ordinal)
            || _creationLifestylesBusy)
        {
            return;
        }

        CharacterCreationWizardControl.SetLifestyleMutationBusy(true);
        _creationLifestylesBusy = true;
        try
        {
            string workspace = prepared.Binding.WorkspaceId.Value;
            if (_pendingCreationLifestyles.TryGetValue(workspace, out var pending))
            {
                await RecoverAmbiguousCreationLifestyleResultAsync(pending, _creationWizardLifetime.Token);
                return;
            }
            _pendingCreationLifestyles[workspace] = prepared;
            CharacterCreationLifestylesInteractionConfirmResult result =
                _creationLifestylesInteractionPresenter.Confirm(
                    _adapter.State,
                    new CharacterCreationLifestyleConfirmation(
                        prepared,
                        prepared.PreviewDigest,
                        prepared.IdempotencyKey,
                        ExplicitlyConfirmed: true));
            CharacterCreationWizardControl.SetLifestyleConfirmResult(result);
            if (result.Receipt is not null
                && !result.Blockers.Contains(CharacterCreationLifestylesInteractionBlockers.ReceiptMismatch))
            {
                _pendingCreationLifestyles.Remove(workspace);
                await ReloadCreationContactsAuthorityAsync(_creationWizardLifetime.Token)
                    .ConfigureAwait(true);
            }
            else if (result.Outcome is not (CharacterCreationLifestyleOutcomes.Blocked
                    or CharacterCreationLifestyleOutcomes.Invalid
                    or CharacterCreationLifestyleOutcomes.Conflict)
                || result.Blockers.Contains(CharacterCreationLifestylesInteractionBlockers.ReceiptMismatch))
            {
                await RecoverAmbiguousCreationLifestyleResultAsync(prepared, _creationWizardLifetime.Token);
            }
            else
            {
                // A definite rejection permits a new review. An uncertain write does not.
                _pendingCreationLifestyles.Remove(workspace);
            }
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            await RecoverAmbiguousCreationLifestyleResultAsync(prepared, _creationWizardLifetime.Token);
        }
        finally
        {
            _creationLifestylesBusy = false;
            CharacterCreationWizardControl.SetLifestyleMutationBusy(false);
        }
    }

    private async Task RecoverAmbiguousCreationLifestyleResultAsync(
        CharacterCreationLifestylePreparedPreview prepared,
        CancellationToken ct)
    {
        if (_creationLifestylesInteractionPresenter is null || ct.IsCancellationRequested
            || _adapter.State.WorkspaceId != prepared.Binding.WorkspaceId
            || _adapter.State.DisplayOwnerContext?.Owner != prepared.DisplayOwnerContext?.Owner)
            return;
        CharacterCreationLifestylesInteractionReceiptLookupResult lookup;
        try
        {
            // Fresh authorization, original workspace/key, read-only. Never confirm again here.
            lookup = _creationLifestylesInteractionPresenter.LookupReceipt(_adapter.State, prepared.IdempotencyKey);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            lookup = new(CharacterCreationLifestyleOutcomes.Unavailable, null, null, []);
        }
        // Lookup validates current authority; recovery also binds the receipt to
        // the exact reviewed operation rather than accepting an unrelated receipt.
        if (lookup.Receipt is { } receipt &&
            (lookup.Blockers.Contains(CharacterCreationLifestylesInteractionBlockers.ReceiptMismatch)
             || receipt.WorkspaceId != prepared.Binding.WorkspaceId
             || receipt.LifestyleId != prepared.Mutation.LifestyleId
             || receipt.MutationKind != prepared.Mutation.MutationKind
             || receipt.PreviousWorkspaceRevision != prepared.Binding.WorkspaceRevision
             || receipt.WritePlan.PlanDigest != prepared.WritePlan.PlanDigest))
            lookup = lookup with { Receipt = null, CurrentState = null,
                Blockers = [CharacterCreationLifestylesInteractionBlockers.ReceiptMismatch] };
        CharacterCreationWizardControl.SetLifestyleReceiptLookupResult(lookup);
        if (lookup.Receipt is not null)
        {
            _pendingCreationLifestyles.Remove(prepared.Binding.WorkspaceId.Value);
            _creationLifestylePreparedPreview = null;
            try { await ReloadCreationContactsAuthorityAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                CharacterCreationWizardControl.SetLifestyleReceiptLookupResult(lookup);
            }
        }
    }

    private async Task RecoverAmbiguousCreationContactResultAsync(
        string idempotencyKey,
        CancellationToken ct)
    {
        if (_creationContactsInteractionPresenter is null)
            return;

        CharacterCreationContactsInteractionReceiptLookupResult lookup;
        try
        {
            lookup = _creationContactsInteractionPresenter.LookupReceipt(
                _adapter.State,
                idempotencyKey);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            lookup = new CharacterCreationContactsInteractionReceiptLookupResult(
                CharacterCreationContactOutcomes.Unavailable,
                null,
                null,
                [CharacterCreationContactsBlockers.AuthorityUnavailable]);
        }
        CharacterCreationWizardControl.SetContactReceiptLookupResult(lookup);
        if (lookup.Receipt is not null)
        {
            await ReloadCreationContactsAuthorityAsync(ct).ConfigureAwait(true);
        }
    }

    private async Task ReloadCreationContactsAuthorityAsync(CancellationToken ct)
    {
        if (_adapter.State.WorkspaceId is not { } workspaceId)
            return;
        OwnerContextStamp? owner = _adapter.State.DisplayOwnerContext;
        await _adapter.LoadAsync(workspaceId, ct).ConfigureAwait(true);
        if (!ct.IsCancellationRequested && _adapter.State.WorkspaceId == workspaceId
            && _adapter.State.DisplayOwnerContext == owner)
            ApplyCreationWizardState(_adapter.State);
    }

    private CharacterCreationWizardDesktopCheckpoint? ResolveCheckpoint(
        CharacterCreationWizardSnapshot snapshot)
    {
        if (_boundCreationWizardSnapshot is not null
            && string.Equals(
                _boundCreationWizardSnapshot.WorkspaceId,
                snapshot.WorkspaceId,
                StringComparison.Ordinal))
        {
            return _creationWizardSession.CreateCheckpoint();
        }

        AvaloniaCreationWizardCheckpointLoad load = _creationWizardCheckpointStore?.Load(snapshot.WorkspaceId)
            ?? new AvaloniaCreationWizardCheckpointLoad(null, null);
        if (load.Checkpoint is not null)
            return load.Checkpoint;
        return load.RecoveryReason is null
            ? null
            : new CharacterCreationWizardDesktopCheckpoint(
                Schema: "invalid",
                WorkspaceId: snapshot.WorkspaceId,
                WorkspaceRevision: snapshot.WorkspaceRevision,
                SnapshotDigest: snapshot.SnapshotDigest,
                SelectedStepId: snapshot.ActiveStepId);
    }

    private void CreationWizard_OnStepRequested(
        object? sender,
        CharacterCreationWizardStepRequest request)
    {
        if (_creationWizardSession.TrySelectStep(request.StepId))
            RefreshCreationWizardControlAndCheckpoint();
    }

    private void CreationWizard_OnContinueRequested(object? sender, EventArgs e)
    {
        if (_creationWizardSession.TryContinue())
            RefreshCreationWizardControlAndCheckpoint();
    }

    private void RefreshCreationWizardControlAndCheckpoint()
    {
        _lastCreationWizardDesktopState = _creationWizardSession.State;
        CharacterCreationWizardControl.SetState(_lastCreationWizardDesktopState);
        UpdateCreationWizardOwnedStepContext();
        TryPersistWizardCheckpoint();
    }

    private void TryPersistWizardCheckpoint()
    {
        try
        {
            _creationWizardCheckpointStore?.Save(_creationWizardSession.CreateCheckpoint());
        }
        catch (IOException)
        {
            // Navigation remains usable. Recovery/export stays fail-closed until storage returns.
        }
        catch (UnauthorizedAccessException)
        {
            // Navigation remains usable. Recovery/export stays fail-closed until storage returns.
        }
    }

    private void TryDeleteWizardCheckpoint(string workspaceId)
    {
        try
        {
            _creationWizardCheckpointStore?.Delete(workspaceId);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void RetireCreationWizardBuildGhostTurn()
    {
        _creationWizardBuildGhostActiveTurn = ++_creationWizardBuildGhostNextTurn;
        CharacterCreationWizardControl.SetBuildGhostBusy(false);
    }

    private void CreationWizard_OnBuildGhostQuestionSubmitted(
        object? sender,
        CharacterCreationWizardBuildGhostQuestion question)
    {
        if (!CharacterCreationWizardBuildGhostPolicy.CanSend(
                _creationWizardSession.State,
                _creationWizardBuildGhostPreferenceEnabled))
        {
            CharacterCreationWizardControl.AppendBuildGhostAnswer(
                "Rook",
                "Build Ghost is waiting for authoritative runtime and wizard context.");
            return;
        }

        OwnerContextStamp? requestOwner = _boundCreationWizardOwner;
        long turnId = ++_creationWizardBuildGhostNextTurn;
        _creationWizardBuildGhostActiveTurn = turnId;
        _ = AskCreationWizardBuildGhostAsync(question, requestOwner, turnId, _creationWizardLifetime.Token);
    }

    private async Task AskCreationWizardBuildGhostAsync(
        CharacterCreationWizardBuildGhostQuestion turn,
        OwnerContextStamp? requestOwner,
        long turnId,
        CancellationToken ct)
    {
        CharacterCreationWizardControl.SetBuildGhostBusy(true);
        try
        {
            string contextJson = CharacterCreationWizardDesktopSession.SerializeBuildGhostContext(turn.Context);
            string groundedMessage =
                "You are the Build Ghost inside Chummer's character-creation wizard. "
                + "Answer the user's question from the revision-bound context below. "
                + "Advice and reviewable suggestions only: do not claim to apply, confirm, finalize, or mutate anything."
                + Environment.NewLine
                + contextJson
                + Environment.NewLine
                + $"User question: {turn.Question}";
            AiConversationTurnRequest request = new(
                Message: groundedMessage,
                ConversationId: $"creation-wizard:{turn.Context.WorkspaceId}",
                RuntimeFingerprint: turn.Context.RuntimeFingerprint,
                CharacterId: turn.Context.WorkspaceId,
                WorkspaceId: turn.Context.WorkspaceId);
            AvaloniaCoachSidecarCallResult<AiConversationTurnResponse> result =
                await _coachSidecarClient.SendBuildTurnAsync(request, ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested || !BuildGhostTurnIsCurrent(requestOwner, turnId))
                return;

            if (!MatchesCurrentBuildGhostContext(turn.Context))
            {
                CharacterCreationWizardControl.AppendBuildGhostAnswer(
                    "Rook",
                    "The character changed while I was answering. Ask again so the advice can bind to the current draft.");
                return;
            }

            string answer = result.IsSuccess && result.Payload is { } response
                ? response.Answer
                : result.ErrorMessage ?? "Build Ghost is unavailable for this revision.";
            CharacterCreationWizardControl.AppendBuildGhostAnswer("Rook", answer);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            if (BuildGhostTurnIsCurrent(requestOwner, turnId))
            {
                CharacterCreationWizardControl.AppendBuildGhostAnswer(
                    "Rook",
                    "Build Ghost is unavailable for this revision.");
            }
        }
        finally
        {
            // A superseded turn must not clear the busy flag of the turn
            // that replaced it (owner change while the response was held).
            if (turnId == _creationWizardBuildGhostActiveTurn
                && !_creationWizardLifetime.IsCancellationRequested)
            {
                CharacterCreationWizardControl.SetBuildGhostBusy(false);
            }
        }
    }

    private bool BuildGhostTurnIsCurrent(OwnerContextStamp? requestOwner, long turnId)
        => turnId == _creationWizardBuildGhostActiveTurn
           && !_creationWizardLifetime.IsCancellationRequested
           && _boundCreationWizardOwner == requestOwner;

    private bool MatchesCurrentBuildGhostContext(CharacterCreationWizardBuildGhostContext expected)
    {
        if (_boundCreationWizardSnapshot is null)
            return false;
        CharacterCreationWizardBuildGhostContext current = _creationWizardSession.State.BuildGhostContext;
        return string.Equals(current.WorkspaceId, expected.WorkspaceId, StringComparison.Ordinal)
               && current.WorkspaceRevision == expected.WorkspaceRevision
               && string.Equals(current.WizardSnapshotDigest, expected.WizardSnapshotDigest, StringComparison.Ordinal)
               && string.Equals(current.ActiveStepId, expected.ActiveStepId, StringComparison.Ordinal);
    }

    private void CreationWizard_OnRecoverCheckpointRequested(object? sender, EventArgs e)
        => _ = RunCreationWizardFileActionAsync(
            () => RecoverCreationWizardCheckpointAsync(_creationWizardLifetime.Token),
            _creationWizardLifetime.Token);

    private async Task RecoverCreationWizardCheckpointAsync(CancellationToken ct)
    {
        if (_boundCreationWizardSnapshot is null || !StorageProvider.CanOpen)
            return;

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Recover Character Creation Navigation",
            AllowMultiple = false,
            FileTypeFilter = [WizardCheckpointFileType()]
        });
        IStorageFile? file = files.FirstOrDefault();
        if (file is null)
            return;

        byte[] payload;
        try
        {
            await using Stream input = await file.OpenReadAsync();
            payload = await ReadBoundedCheckpointAsync(input, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CharacterCreationWizardControl.AppendBuildGhostAnswer(
                "System",
                "That checkpoint could not be read. Character data was not changed.");
            return;
        }

        if (payload.Length > AvaloniaCreationWizardCheckpointStore.MaximumCheckpointBytes
            || !CharacterCreationWizardDesktopSession.TryDeserializeCheckpoint(
                payload,
                out CharacterCreationWizardDesktopCheckpoint? checkpoint)
            || checkpoint is null)
        {
            CharacterCreationWizardControl.AppendBuildGhostAnswer(
                "System",
                "That checkpoint is invalid. Character data was not changed.");
            return;
        }

        CharacterCreationWizardDesktopState recovered = _creationWizardSession.Bind(
            _boundCreationWizardSnapshot,
            checkpoint,
            _adapter.State.CreationContacts,
            _adapter.State.CreationLifestyles,
            _lastBoundJourneyState);
        CharacterCreationWizardControl.SetState(recovered);
        TryPersistWizardCheckpoint();
    }

    private void CreationWizard_OnExportCheckpointRequested(object? sender, EventArgs e)
        => _ = RunCreationWizardFileActionAsync(
            () => ExportCreationWizardCheckpointAsync(_creationWizardLifetime.Token),
            _creationWizardLifetime.Token);

    private async Task ExportCreationWizardCheckpointAsync(CancellationToken ct)
    {
        if (_boundCreationWizardSnapshot is null || !StorageProvider.CanSave)
            return;

        IStorageFile? target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Character Creation Navigation",
            SuggestedFileName = "chummer-creation-navigation.json",
            FileTypeChoices = [WizardCheckpointFileType()],
            ShowOverwritePrompt = true
        });
        if (target is null)
            return;

        byte[] payload = CharacterCreationWizardDesktopSession.SerializeCheckpoint(
            _creationWizardSession.CreateCheckpoint());
        await using Stream output = await target.OpenWriteAsync();
        if (output.CanSeek)
            output.SetLength(0);
        await output.WriteAsync(payload, ct);
        await output.FlushAsync(ct);
    }

    private async Task RunCreationWizardFileActionAsync(Func<Task> action, CancellationToken ct)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CharacterCreationWizardControl.AppendBuildGhostAnswer(
                "System",
                "The checkpoint operation failed. Character data was not changed.");
        }
    }

    private static async Task<byte[]> ReadBoundedCheckpointAsync(Stream input, CancellationToken ct)
    {
        byte[] payload = new byte[AvaloniaCreationWizardCheckpointStore.MaximumCheckpointBytes + 1];
        int count = 0;
        while (count < payload.Length)
        {
            int read = await input.ReadAsync(payload.AsMemory(count, payload.Length - count), ct);
            if (read == 0)
                break;
            count += read;
        }

        return payload[..count];
    }

    private static FilePickerFileType WizardCheckpointFileType()
        => new("Chummer Creation Navigation")
        {
            Patterns = ["*.json"],
            MimeTypes = ["application/json"]
        };
    private CharacterCreationPrerequisiteState? CreationWizard_LoadPrerequisiteState()
    {
        if (_creationPrerequisiteService is null
            || _adapter.State.WorkspaceId is not { } workspaceId)
        {
            return null;
        }

        try
        {
            CharacterCreationFoundationResult<CharacterCreationPrerequisiteState> result =
                _creationPrerequisiteService.Load(new CharacterCreationPrerequisiteLoadRequest(workspaceId));
            return result.Value;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private void CreationWizard_OnReloadChoicesRequested(object? sender, EventArgs e)
    {
        if (!_priorityMutationBusy && sender is CharacterCreationWizardControl wizard
            && _boundCreationWizardSnapshot?.WorkspaceId == _adapter.State.WorkspaceId?.Value
            && Equals(_boundCreationWizardOwner, _adapter.State.DisplayOwnerContext))
            wizard.SetPrerequisiteState(CreationWizard_LoadPrerequisiteState());
    }

    private bool _priorityMutationBusy;

    private async void CreationWizard_OnPriorityConfirmRequested(object? sender, EventArgs e)
    {
        if (_priorityMutationBusy
            || sender is not CharacterCreationWizardControl wizard
            || _creationPrerequisiteService is null
            || _adapter.State.WorkspaceId is not { } workspaceId)
        {
            return;
        }

        string? failure = null;
        IReadOnlyDictionary<string, string> selections = wizard.GetPrioritySelections();
        _priorityMutationBusy = true;
        wizard.ReportPriorityMutationStatus("guard passed; selections=" + string.Join(",", selections.Select(kv => kv.Key + "=" + kv.Value).OrderBy(kv => kv, StringComparer.Ordinal)));
        wizard.SetPriorityMutationBusy(true);
        try
        {
            CharacterCreationPrerequisiteState? state = CreationWizard_LoadPrerequisiteState();
            if (state is null)
            {
                failure = "Couldn’t load priorities. Reopen this draft to refresh the choices.";
                wizard.ReportPriorityMutationStatus("exited: prerequisite load returned no state");
                return;
            }

            var binding = state.Binding;
            CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> preview =
                _creationPrerequisiteService.Preview(
                    new CharacterCreationPrerequisitePreviewRequest(binding, selections)
                    {
                        HeritageSelectionId = wizard.GetPriorityHeritageSelectionId(),
                        TalentSelectionId = wizard.GetPriorityTalentSelectionId(),
                    });
            if (preview.Value is not { CanConfirm: true } previewState)
            {
                failure = "Check your ranks, metatype and talent. These choices couldn’t be confirmed.";
                wizard.ReportPriorityMutationStatus(
                    "exited: preview cannot confirm; resultBlockers=["
                    + string.Join(", ", preview.Blockers) + "]");
                return;
            }

            CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> confirm =
                _creationPrerequisiteService.Confirm(
                    new CharacterCreationPrerequisiteConfirmRequest(
                        binding,
                        selections,
                        previewState.PreviewDigest,
                        ExplicitlyConfirmed: true)
                    {
                        HeritageSelectionId = wizard.GetPriorityHeritageSelectionId(),
                        TalentSelectionId = wizard.GetPriorityTalentSelectionId(),
                    });
            if (confirm.Outcome != CharacterCreationFoundationOutcomes.Success || confirm.Value is null)
            {
                wizard.ReportPriorityMutationStatus("exited: confirmation rejected");
                failure = "Priorities weren’t confirmed. Reopen this draft to check its current choices.";
                return;
            }
            // Rebind the authoritative prerequisite state (PendingDraft) into the
            // control: SetState alone does not refresh the Priority surface.
            wizard.ReportPriorityMutationStatus(
                "confirm accepted; resultBlockers=[" + string.Join(", ", confirm.Blockers) + "]");
            await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
            ApplyCreationWizardState(_adapter.State);
            wizard.ReportPriorityMutationStatus("rebound authoritative state after confirm");
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            failure = "Couldn’t verify the result. Reopen the draft to check your priorities.";
            wizard.ReportPriorityMutationStatus("exited: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            _priorityMutationBusy = false;
            CharacterCreationWizardControl.SetPriorityMutationBusy(false);
            if (failure is not null && _adapter.State.WorkspaceId == workspaceId)
                wizard.ShowPriorityError(failure);
        }
    }

    /// <summary>
    /// Native SR6 creation wizard: a dedicated Windows-desktop wizard window
    /// bound to the Core SR6 creation foundation service. Opened while an
    /// unfinished SR6 draft owns the workspace; closed when the snapshot clears
    /// (profile created / workspace left). Owner + workspace identity are
    /// checked on every state application so a different owner or character
    /// never inherits an open SR6 wizard window.
    /// </summary>
    private void ApplySr6WizardState(CharacterOverviewState overview, CharacterCreationWizardSnapshot? snapshot)
    {
        // Gen9 WIN-012 (shutdown race): a refresh queued before the owner began
        // closing can reach this method after OnClosed - including the SR6
        // finalization reload continuation, which calls it directly. Showing the
        // SR6 wizard against a closed owner throws 'Cannot show a window with a
        // closed owner'; skip all routing once the owner is gone.
        if (!IsVisible)
        {
            return;
        }
        if (!Sr6CreationWizardGatePolicy.IsSessionEnabled())
        {
            CloseSr6WizardWindow();
            return;
        }
        _creationSr6FoundationInteractionPresenter ??= App.Services?.GetService(
            typeof(ISr6CreationFoundationInteractionPresenter)) as ISr6CreationFoundationInteractionPresenter;
        if (snapshot is null
            || !string.Equals(snapshot.RulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal)
            || overview.Profile?.Created == true
            || _creationSr6FoundationInteractionPresenter is null
            || overview.WorkspaceId is not { } workspaceId
            || overview.DisplayOwnerContext is not { IsValid: true } owner)
        {
            CloseSr6WizardWindow();
            return;
        }

        if (_creationSr6WizardWindow is { IsVisible: true }
            && _creationSr6WizardWorkspaceId == workspaceId
            && _creationSr6WizardOwner == owner
            && _creationSr6WizardSnapshotDigest == snapshot.SnapshotDigest)
            return;

        CloseSr6WizardWindow();
        bool ContextIsCurrent() => !_creationWizardLifetime.IsCancellationRequested
            && _adapter.State.WorkspaceId == workspaceId
            && _adapter.State.DisplayOwnerContext == owner
            && _adapter.State.CreationWizard?.SnapshotDigest == snapshot.SnapshotDigest;
        var wizard = new Sr6CreationWizardWindow(
            _creationSr6FoundationInteractionPresenter, overview, ContextIsCurrent);
        _creationSr6WizardWindow = wizard;
        _creationSr6WizardWorkspaceId = workspaceId;
        _creationSr6WizardOwner = owner;
        _creationSr6WizardSnapshotDigest = snapshot.SnapshotDigest;
        wizard.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_creationSr6WizardWindow, wizard))
                return;
            _creationSr6WizardWindow = null;
            _creationSr6WizardWorkspaceId = null;
            _creationSr6WizardOwner = null;
            _creationSr6WizardSnapshotDigest = null;
            if (wizard.Finalized && ContextIsCurrent())
                _ = ReloadOverviewAfterSr6FinalizationAsync(workspaceId, owner);
        };
        wizard.Show(this);
    }

    /// <summary>
    /// Reloads the overview after the SR6 wizard completed the one-way career
    /// transition, mirroring the SR5 finalization path: adapter reload, then a
    /// fresh creation-wizard state application (which retires the closed
    /// window's context bindings).
    /// </summary>
    private async Task ReloadOverviewAfterSr6FinalizationAsync(
        Chummer.Contracts.Workspaces.CharacterWorkspaceId workspaceId, OwnerContextStamp owner)
    {
        if (_creationWizardLifetime.IsCancellationRequested
            || _adapter.State.WorkspaceId != workspaceId
            || _adapter.State.DisplayOwnerContext != owner)
            return;
        try
        {
            await _adapter.LoadAsync(workspaceId, _creationWizardLifetime.Token).ConfigureAwait(true);
            if (!_creationWizardLifetime.IsCancellationRequested
                && _adapter.State.WorkspaceId == workspaceId
                && _adapter.State.DisplayOwnerContext == owner)
                ApplyCreationWizardState(_adapter.State);
        }
        catch (OperationCanceledException) when (_creationWizardLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine("[sr6-finalization] overview reload failed; reopen the saved character.");
        }
    }

    /// <summary>Unconditionally closes the open SR6 wizard window, if any.
    /// Used when the workspace left the SR6 draft context.</summary>
    private void CloseSr6WizardWindow()
    {
        Sr6CreationWizardWindow? openWindow = _creationSr6WizardWindow;
        _creationSr6WizardWindow = null;
        _creationSr6WizardWorkspaceId = null;
        _creationSr6WizardOwner = null;
        _creationSr6WizardSnapshotDigest = null;
        openWindow?.Close();
    }

    /// <summary>
    /// Gen6 T795: reparents the SR5 creation wizard control into an owned
    /// window while a creation draft is active, and back into the inline
    /// center-surface host when the draft ends. The same control instance
    /// moves; event wiring and state binding are untouched.
    /// </summary>
    /// <summary>
    /// Gen6 F08: pushes the readable selected-step context (label and
    /// "Step n of m" from the bound desktop state) into the owned wizard
    /// host's native title. Raw ActiveStepId identifiers
    /// are never user-visible.
    /// </summary>
    private void UpdateCreationWizardOwnedStepContext()
    {
        if (_creationWizardOwnedWindow is not { } open)
            return;
        if (_lastCreationWizardDesktopState is not { } state)
        {
            open.SetStepContext(null, 0, 0);
            return;
        }
        var pages = state.Steps.Where(Controls.CharacterCreationWizardControl.IsWizardPage).ToList();
        int count = pages.Count;
        for (int i = 0; i < count; i++)
        {
            if (pages[i].IsSelected)
            {
                open.SetStepContext(pages[i].Label, i + 1, count);
                return;
            }
        }
        open.SetStepContext(null, 0, count);
    }

    private void RouteCreationWizardToOwnedWindow(CharacterOverviewState overview, CharacterCreationWizardSnapshot snapshot)
    {
        // The shared bind path already ran in ApplyCreationWizardState before this
        // routing call (gen6 F02). Here only the host is chosen/wired.
        // Gen9 WIN-012 (shutdown race): a refresh queued before the owner began
        // closing can execute after OnClosed (posted callbacks are not drained)
        // and must not construct and Show an owned window against the closed
        // owner ('Cannot show a window with a closed owner'). OnClosed already
        // closed the owned window, cleared park state and reset flags, so a
        // plain return is safe; live refreshes on a visible owner keep routing
        // exactly as before.
        if (!IsVisible)
        {
            return;
        }

        if (_creationWizardOwnedWindow is { IsVisible: true } open
            && _creationWizardOwnedWindowBound
            && _creationWizardOwnedWindowWorkspaceId == snapshot.WorkspaceId
            && _creationWizardOwnedWindowOwner == overview.DisplayOwnerContext)
        {
            UpdateCreationWizardOwnedStepContext();
            return;
        }

        // Gen8: leaving the parked state - the wizard is going back to the owned
        // window, so the park surface must disappear.
        _creationWizardParked = false;
        CreationWizardParkPanel.IsVisible = false;
        CloseCreationWizardOwnedWindow();
        // Gen6 F01: the control is a child of the inline host grid -- an element can
        // never hold two logical parents. Remove it explicitly BEFORE assigning it
        // to the owned window's content presenter.
        InlineWizardHost.Children.Remove(CharacterCreationWizardControl);
        // Gen8: the park surface hid the control; the re-host must restore
        // visibility or the reopened owned window would show an empty shell.
        CharacterCreationWizardControl.IsVisible = true;
        CharacterCreationWizardControl.IsHitTestVisible = true;
        var hosted = new Controls.OwnedWizardWindow("Character Creation", CharacterCreationWizardControl);
        _creationWizardOwnedWindow = hosted;
        _creationWizardOwnedWindowBound = true;
        _creationWizardOwnedWindowWorkspaceId = snapshot.WorkspaceId;
        _creationWizardOwnedWindowOwner = overview.DisplayOwnerContext;
        hosted.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_creationWizardOwnedWindow, hosted))
                return;
            _creationWizardOwnedWindow = null;
            _creationWizardOwnedWindowBound = false;
            _creationWizardOwnedWindowWorkspaceId = null;
            _creationWizardOwnedWindowOwner = null;
            // Gen6 F01 P1: a user-initiated close (X / Alt+F4) reaches this
            // handler with the hosted control still inside the closing
            // window's ContentPresenter -- the programmatic path detaches
            // via SetContent(null) BEFORE Close(), but the user-close path
            // must detach explicitly here too, or the restore below would
            // re-parent a control that still has a visual parent.
            hosted.SetContent(null);
            // Gen8: a user X close in the default owned mode parks the wizard
            // (draft preserved, inline wizard hidden, Resume surface shown);
            // the inline opt-out keeps the proven inline restore.
            if (Creation.OwnedCreationWizardGate.IsSessionEnabled())
            {
                ParkCreationWizardAfterCancel();
            }
            else
            {
                // Returning the control to the inline host keeps the center surface
                // authoritative when the user closes the wizard window.
                ReturnCreationWizardToInlineHost();
            }
        };
        UpdateCreationWizardOwnedStepContext();
        // Wave4 W1: owned-hosted wizard offers footer Cancel; the inline host
        // keeps Cancel hidden (its affordances live in the shell toolbar).
        CharacterCreationWizardControl.ShowCancelInFooter();
        hosted.Show(this);
    }

    /// <summary>
    /// Wave4 W1 / Gen8: footer Cancel from the owned-hosted wizard. Gen8
    /// contract: Cancel exits the owned wizard while KEEPING the draft, and
    /// the active inline wizard is NOT re-exposed inside MainWindow in the
    /// default owned mode (an extra-window wizard must not silently become an
    /// inline editor). The shell instead parks on a safe summary surface with
    /// a Resume affordance that reopens the owned window. No discard, commit,
    /// or replay happens on either path.
    /// </summary>
    private void CreationWizard_OnCancelRequested(object? sender, EventArgs e)
    {
        ParkCreationWizardAfterCancel();
    }

    /// <summary>
    /// Gen8: park the wizard after Cancel (footer Cancel or the owned window's
    /// user close) when the owned route is the active host mode. The wizard
    /// control is detached from the owned window and hidden from the inline
    /// host; draft identity/state stay bound and the park surface with Resume
    /// becomes the visible shell content.
    /// </summary>
    private void ParkCreationWizardAfterCancel()
    {
        CloseCreationWizardOwnedWindow();
        if (!Creation.OwnedCreationWizardGate.IsSessionEnabled())
        {
            // Explicit inline opt-out keeps the proven inline restore behavior.
            return;
        }
        _creationWizardParked = true;
        // The active inline wizard must not stay visible in the shell.
        CharacterCreationWizardControl.IsVisible = false;
        CharacterCreationWizardControl.IsHitTestVisible = false;
        CreationWizardParkPanel.IsVisible = true;
    }

    /// <summary>
    /// Gen8: Resume from the park surface. Re-runs the owned-host routing for
    /// the still-bound snapshot so the SAME draft identity reopens the owned
    /// wizard window (fresh layout pass, no replay of any prior operation).
    /// </summary>
    private void CreationWizardParkResumeButton_OnClick(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        _creationWizardParked = false;
        CreationWizardParkPanel.IsVisible = false;
        if (_boundCreationWizardSnapshot is { } snapshot
            && _adapter is { } adapter
            && adapter.State.CreationWizard is { } current
            && string.Equals(current.WorkspaceId, snapshot.WorkspaceId, StringComparison.Ordinal))
        {
            RouteCreationWizardToOwnedWindow(adapter.State, snapshot);
        }
    }

    /// <summary>
    /// Gen9 (finding 1) native-route seam: re-applies the CURRENT session
    /// state exactly as an external state refresh would, WITHOUT changing
    /// the draft identity. Used by the journey harness to prove the park
    /// survives a same-owner refresh on real window bytes.
    /// </summary>
    public void RefreshCreationWizardStateForAutomation()
    {
        if (_adapter?.State is { } overview)
        {
            ApplyCreationWizardState(overview);
        }
    }

    /// <summary>Gen6 T795/F03: closes the owned creation wizard window, if any.</summary>
    private void CloseCreationWizardOwnedWindow()
    {
        Controls.OwnedWizardWindow? openWindow = _creationWizardOwnedWindow;
        _creationWizardOwnedWindow = null;
        _creationWizardOwnedWindowBound = false;
        _creationWizardOwnedWindowWorkspaceId = null;
        _creationWizardOwnedWindowOwner = null;
        if (openWindow is not null)
        {
            // Detach the hosted control first so the Closed handler sees the
            // control already returned to the inline host (no re-entry).
            openWindow.SetContent(null);
            openWindow.Close();
        }
        // Gen8: non-cancel closes (detach, finalization, SR6 branch, opt-out)
        // also clear any parked surface so a stale banner cannot survive.
        _creationWizardParked = false;
        CreationWizardParkPanel.IsVisible = false;
        ReturnCreationWizardToInlineHost();
    }

    /// <summary>Gen6 T795/F01: puts the wizard control back into the inline center-surface host.</summary>
    private void ReturnCreationWizardToInlineHost()
    {
        // Gen6 F01: Parent-based detection is unreliable here -- the control's
        // visual parent is the window's ContentPresenter (never the Window itself),
        // and after SetContent(null) the Parent is already cleared. Restore
        // unconditionally: adding twice to the same grid is impossible after the
        // explicit Remove, and Contains guards the normal path.
        if (!InlineWizardHost.Children.Contains(CharacterCreationWizardControl))
            InlineWizardHost.Children.Add(CharacterCreationWizardControl);
        // Wave4 W1: footer Cancel is owned-host-only; hide it on inline restore.
        CharacterCreationWizardControl.HideCancelInFooter();
        // Visibility is caller-managed: the null-snapshot branch already set
        // IsVisible=false before this call; active-draft callers keep it true.
    }
}