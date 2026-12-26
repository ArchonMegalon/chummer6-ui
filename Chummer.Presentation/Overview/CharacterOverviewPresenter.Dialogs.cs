using Chummer.Contracts.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Rulesets;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public Task HandleUiControlAsync(string controlId, CancellationToken ct)
    {
        Interlocked.Increment(ref _dialogOpeningGeneration);
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(controlId))
        {
            Publish(State with { Error = "UI control id is required." });
            return Task.CompletedTask;
        }

        if (string.Equals(controlId, "gear_add", StringComparison.Ordinal)
            && IsGearCatalogSourceWired())
        {
            // Gen39 item 2: the FIRST publish on a career path is already the
            // pending empty picker - the legacy default catalog never appears,
            // not even briefly. The parity-pin literal below still covers every
            // other open path verbatim (service-absent quick-add posture).
            DesktopDialogState factoryDialog = _dialogFactory.CreateUiControlDialog(controlId, State.Preferences);
            DesktopDialogState pending = DesktopDialogFactory.PrepareGearCatalogPending(factoryDialog);
            Publish(State with
            {
                Error = null,
                ActiveDialog = pending
            });
            BeginGearCatalogLoadAsync(State.ActiveDialog);
            return Task.CompletedTask;
        }

        Publish(State with
        {
            Error = null,
            ActiveDialog = _dialogFactory.CreateUiControlDialog(controlId, State.Preferences)
        });

        if (string.Equals(controlId, "gear_add", StringComparison.Ordinal))
        {
            BeginGearCatalogLoadAsync(State.ActiveDialog);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Gen39 item 2: the career-path discriminator. The owner-bound purchase
    /// service plus the workspace store plus an open workspace mean the
    /// resolver-priced picker must never offer the legacy sample catalog.
    /// </summary>
    private bool IsGearCatalogSourceWired()
    {
        return _gearCatalogSource is not null && _workspaceStore is not null && State.WorkspaceId is not null;
    }

    /// <summary>
    /// Gen39 item 2: async owner-bound gear catalog load for the gear_add dialog.
    /// The first published dialog is the pending empty picker (status field, no
    /// legacy rows, no add actions); rows load off the UI thread through the
    /// governed Core input, and results publish only if the same dialog on the
    /// same workspace at the same content revision is still displayed (CAS via
    /// TryPublishDisplayTransition), so stale or switched-workspace results are
    /// rejected.
    /// </summary>
    private void BeginGearCatalogLoadAsync(DesktopDialogState? dialog)
    {
        if (dialog is null
            || !(string.Equals(dialog.Id, "gear_add", StringComparison.Ordinal)
                 || string.Equals(dialog.Id, "dialog.ui.gear_add", StringComparison.Ordinal)))
        {
            return;
        }
        string? catalogStatus = DesktopDialogFieldValueParser.GetValue(dialog, DesktopDialogFactory.GearCatalogStatusFieldId);
        if (catalogStatus is not null
            && !string.Equals(catalogStatus, DesktopDialogFactory.GearCatalogStatusLoading, StringComparison.Ordinal))
        {
            return; // rows already attached / load already completed
        }
        Chummer.Application.Characters.ICharacterCareerGearPurchaseService? purchaseService = _gearCatalogSource;
        if (purchaseService is null) return; // no owner-bound source wired: legacy posture
        Chummer.Application.Workspaces.IWorkspaceStore? store = _workspaceStore;
        if (store is null) return;
        CharacterWorkspaceId? wsIdMaybe = State.WorkspaceId;
        if (wsIdMaybe is null) return;
        CharacterWorkspaceId wsId = wsIdMaybe.Value;
        long generation = CaptureDisplayGeneration();
        CharacterOverviewState original = State;

        // The call site published the pending empty picker before this call;
        // rows load against that pending dialog instance (CAS-checked on
        // publish, so a replaced dialog is rejected as stale).
        DesktopDialogState? pendingDialog = State.ActiveDialog;

        PresenterOperationLease? operation = null;
        try
        {
            operation = EnterPresenterOperation(CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                string? error = null;
                DesktopDialogFactory.GearCatalogPayloadRow[]? rows = null;
                try
                {
                    var storeRead = store.Get(wsId);
                    if (!storeRead.Success || storeRead.Value is null)
                    {
                        error = "Gear catalog attach: workspace read failed: " + storeRead.Error;
                    }
                    else
                    {
                        var owner = Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
                        var query = new CharacterCareerGearPurchaseCatalogQuery(wsId, storeRead.Value.ContentRevision);
                        CharacterCareerGearPurchaseCatalogResult result = purchaseService.QueryCatalog(owner, query);
                        if (result.Outcome != CharacterCareerGearPurchaseOutcome.Available || result.Catalog is null)
                        {
                            error = "Gear catalog attach: catalog unavailable: " + result.Outcome;
                        }
                        else
                        {
                            var payloadRows = new List<DesktopDialogFactory.GearCatalogPayloadRow>();
                            foreach (CharacterCareerGearPurchaseCatalogRow row in result.Catalog.Rows)
                            {
                                var request = new CharacterCareerGearPurchaseRequest(
                                    wsId,
                                    Guid.NewGuid(),
                                    row.SourceId,
                                    row.Ratings?.Minimum ?? 0,
                                    1m,
                                    // IsValidRequest requires Kind == Unspecified.
                                    new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Unspecified));
                                CharacterCareerGearPurchasePreviewResult preview = purchaseService.Preview(owner, request);
                                if (preview.Outcome != CharacterCareerGearPurchaseOutcome.Available || preview.Preview is null)
                                    continue;
                                var quote = preview.Preview.Quote;
                                string availability = quote.Availability.ToString(System.Globalization.CultureInfo.InvariantCulture) + quote.Legality;
                                payloadRows.Add(new DesktopDialogFactory.GearCatalogPayloadRow(
                                    quote.Source.Name,
                                    "General",
                                    "General",
                                    quote.Source.SourceBook,
                                    quote.Source.SourceBook,
                                    availability,
                                    quote.UnitCost,
                                    true));
                            }
                            rows = payloadRows.ToArray();
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = "Gear catalog attach failed: " + ex.Message;
                }

                // Publish directly from the worker thread (the roster watcher
                // precedent): the CAS transition rejects stale results - dialog
                // replaced, workspace switched, revision moved, presenter disposed.
                if (!IsDisplayGenerationCurrent(generation)) return;
                CharacterOverviewState current = State;
                DesktopDialogState? active = current.ActiveDialog;
                if (active is null
                    || !ReferenceEquals(active, pendingDialog)
                    || current.WorkspaceId is null
                    || current.WorkspaceId.Value != wsId
                    || current.ContentRevision != original.ContentRevision)
                {
                    return; // stale: dialog changed / workspace switched / revision moved
                }
                if (rows is not null && rows.Length > 0)
                {
                    string payload = DesktopDialogFactory.EncodeGearCatalogPayload(rows);
                    var payloadField = new DesktopDialogField(
                        DesktopDialogFactory.GearCatalogPayloadFieldId,
                        "GearCatalog",
                        payload,
                        string.Empty,
                        IsReadOnly: true,
                        InputType: "hidden",
                        LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);
                    DesktopDialogState loaded = active with
                    {
                        Fields = active.Fields.Append(payloadField).ToArray()
                    };
                    loaded = DesktopDialogFactory.MarkGearCatalogReady(loaded);
                    // Re-render via the dynamic rebuild so uiGearCandidateList
                    // (and every other control binding) sees the new payload.
                    loaded = DesktopDialogFactory.RebuildDynamicDialog(loaded, State.Preferences)
                        with { CreationAuthority = active.CreationAuthority }; 
                    TryPublishDisplayTransition(generation, State with { ActiveDialog = loaded }, current);
                    return;
                }
                // Empty or unavailable: keep the picker empty and mark unavailable
                // (the rebuild then renders the close-only empty state).
                DesktopDialogState unavailable = DesktopDialogFactory.MarkGearCatalogUnavailable(active);
                CharacterOverviewState failureState = error is null
                    ? State with { ActiveDialog = unavailable }
                    : State with { ActiveDialog = unavailable, Error = error };
                TryPublishDisplayTransition(generation, failureState, current);
            }
            catch
            {
                // Observer lane: a faulting catalog load must never crash the
                // presenter; the picker simply stays in its last state.
            }
        }, operation.Token).ContinueWith(
            _ => operation.Dispose(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }



    public Task UpdateDialogFieldAsync(string fieldId, string? value, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ct.ThrowIfCancellationRequested();
        DesktopDialogState? dialog = State.ActiveDialog;
        if (dialog is null)
            return Task.CompletedTask;

        if (string.IsNullOrWhiteSpace(fieldId))
        {
            Publish(State with { Error = "Dialog field id is required." });
            return Task.CompletedTask;
        }

        bool isCharacterSettingsDialog = string.Equals(
            dialog.Id,
            Chummer5CharacterSettingsProfiles.DialogId,
            StringComparison.Ordinal);
        if (isCharacterSettingsDialog)
        {
            DesktopDialogField[] requestedFields = dialog.Fields
                .Where(field => string.Equals(field.Id, fieldId, StringComparison.Ordinal))
                .ToArray();
            if (requestedFields.Length != 1 || requestedFields[0].IsReadOnly)
            {
                Publish(State with { Error = "Character settings field is not editable." });
                return Task.CompletedTask;
            }
        }

        bool trackCharacterSettingsField = isCharacterSettingsDialog
            && Chummer5CharacterSettingsProfiles.IsValueFieldId(fieldId);
        string editedCharacterSettingsFields = trackCharacterSettingsField
            ? Chummer5CharacterSettingsProfiles.RecordEditedFieldId(
                DesktopDialogFieldValueParser.GetValue(
                    dialog,
                    Chummer5CharacterSettingsProfiles.EditedFieldIdsFieldId),
                fieldId)
            : string.Empty;
        DesktopDialogField[] updatedFields = dialog.Fields
            .Select(field => string.Equals(field.Id, fieldId, StringComparison.Ordinal)
                ? field with { Value = DesktopDialogFieldValueParser.Normalize(field, value) }
                : trackCharacterSettingsField
                    && string.Equals(
                        field.Id,
                        Chummer5CharacterSettingsProfiles.EditedFieldIdsFieldId,
                        StringComparison.Ordinal)
                ? field with { Value = editedCharacterSettingsFields }
                : string.Equals(dialog.Id, "dialog.new_character.priority_workflow", StringComparison.Ordinal)
                    && string.Equals(field.Id, "newCharacterPriorityLastChangedFieldId", StringComparison.Ordinal)
                ? field with
                {
                    Value = fieldId,
                    Placeholder = fieldId
                }
                : field)
            .ToArray();
        DesktopDialogState updatedDialog = dialog with { Fields = updatedFields };
        updatedDialog = DesktopDialogFactory.RebuildDynamicDialog(updatedDialog, State.Preferences)
            with { CreationAuthority = dialog.CreationAuthority };

        Publish(State with
        {
            ActiveDialog = updatedDialog,
            Error = null
        });
        return Task.CompletedTask;
    }

    public async Task ExecuteDialogActionAsync(string actionId, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CreationDialogAuthority? creationAuthority = State.ActiveDialog?.CreationAuthority;
        bool isCreation = State.ActiveDialog?.Id == "dialog.new_character";
        if (isCreation && (creationAuthority is null || !IsCreationOwnerCurrent(creationAuthority)))
        {
            Publish(State with { ActiveDialog = null, Error = "The creation account changed. Reopen New Runner before creating a character." });
            return;
        }
        DialogCoordinationContext context = new(
            State: State,
            Publish: state =>
            {
                if (!isCreation || IsCreationDialogCurrent(creationAuthority)) Publish(state);
            },
            ImportAsync: ImportAsync,
            ExportAsync: ExportAsync,
            PrintAsync: PrintAsync,
            UpdateMetadataAsync: UpdateMetadataAsync,
            GetState: () => State,
            SetPreferredRulesetAsync: SetPreferredRulesetAsync,
            ApplyQuickAddAsync: ApplyQuickAddAsync,
            ExecuteCommandAsync: ExecuteCommandAsync,
            CreateCharacterBootstrapAsync: (request, token) => CreateCharacterBootstrapAsync(request, token, creationAuthority),
            LoadWorkspaceAsync: (id, token) => isCreation
                ? LoadCreatedWorkspaceAsync(id, creationAuthority, token)
                : LoadAsync(id, token),
            CreateCharacterBootstrapActivationAsync:
                _characterCreationBootstrapActivationService is null && _ownerBoundCharacterCreationBootstrapService is null
                    ? null
                    : (request, token) => CreateCharacterBootstrapActivationAsync(request, token, creationAuthority),
            ActivateCharacterBootstrapAsync:
                _characterCreationBootstrapActivationService is null && _ownerBoundCharacterCreationBootstrapService is null
                    ? null
                    : (activation, token) => ActivateCharacterBootstrapAsync(activation, token, creationAuthority));

        try
        {
            await _dialogCoordinator.CoordinateAsync(actionId, context, ct);
        }
        finally
        {
            // A completed Core create is never converted into a fresh-create
            // retry merely because activation, refresh or cancellation failed.
            if (creationAuthority?.Receipt is { } receipt
                && ReferenceEquals(State.ActiveDialog?.CreationAuthority, creationAuthority))
            {
                if (!IsCreationOwnerCurrent(creationAuthority))
                {
                    Publish(State with
                    {
                        ActiveDialog = null, IsBusy = false,
                        Error = "The account changed after character creation. Reopen the original account to find the created runner."
                    });
                }
                else
                {
                    string message = $"Character created and saved ({receipt.WorkspaceId.Value}). Reload the runner to continue; do not create it again.";
                    Publish(State with
                    {
                        IsBusy = false, Error = null, Notice = message,
                        ActiveDialog = new DesktopDialogState("dialog.character_created", "Character created",
                            message, [], [new DesktopDialogAction("close", "Close", true)])
                    });
                }
            }
        }
    }

    public Task CloseDialogAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _dialogOpeningGeneration);
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ct.ThrowIfCancellationRequested();
        Publish(State with
        {
            ActiveDialog = null,
            Error = null
        });
        return Task.CompletedTask;
    }

    private async Task SetPreferredRulesetAsync(string rulesetId, CancellationToken ct)
    {
        if (_shellPresenter is null)
            return;

        string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
        if (normalizedRulesetId is null)
        {
            Publish(State with { Error = "Ruleset id is required." });
            return;
        }

        await _shellPresenter.SetPreferredRulesetAsync(normalizedRulesetId, ct);
        IReadOnlyList<NavigationTabDefinition> navigationTabs = _shellPresenter.State.NavigationTabs;
        string? activeTabId = _shellPresenter.State.ActiveTabId;
        CharacterWorkspaceId? currentWorkspaceId = ResolveCurrentWorkspaceId();
        if (currentWorkspaceId is not null
            && !RulesetUiDirectiveCatalog.IsLoadedRunnerVisibleNavigationTab(activeTabId))
        {
            activeTabId = ResolveDefaultWorkspaceTabId(navigationTabs, State.LastCommandId)
                ?? navigationTabs.FirstOrDefault(tab => RulesetUiDirectiveCatalog.IsLoadedRunnerVisibleNavigationTab(tab.Id))?.Id
                ?? State.ActiveTabId;
        }

        CharacterOverviewState nextState = State with
        {
            Error = _shellPresenter.State.Error,
            Notice = _shellPresenter.State.Notice,
            Commands = _shellPresenter.State.Commands,
            NavigationTabs = navigationTabs,
            ActiveTabId = activeTabId
        };

        bool shouldReloadWorkspaceSurface = currentWorkspaceId is not null
            && string.IsNullOrWhiteSpace(_shellPresenter.State.Error)
            && !string.IsNullOrWhiteSpace(activeTabId)
            && !string.Equals(State.ActiveTabId, activeTabId, StringComparison.Ordinal);
        if (!shouldReloadWorkspaceSurface)
        {
            Publish(nextState);
            return;
        }

        Publish(nextState);
        await SelectTabAsync(activeTabId!, ct);
    }
}
