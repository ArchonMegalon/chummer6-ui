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

        Publish(State with
        {
            Error = null,
            ActiveDialog = _dialogFactory.CreateUiControlDialog(controlId, State.Preferences)
        });

        if (string.Equals(controlId, "gear_add", StringComparison.Ordinal))
        {
            DesktopDialogState attached = AttachGearCatalogPayload(State.ActiveDialog);
            if (!ReferenceEquals(attached, State.ActiveDialog))
            {
                Publish(State with { ActiveDialog = attached });
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Attaches resolver-priced gear catalog rows into the gear_add dialog state as the
    /// hidden uiGearCatalogPayload field. Owner-bound: rows priced through the
    /// ctor-injected owner-bound purchase service (QueryCatalog + per-row Preview),
    /// scoped to the saved workspace document's ContentRevision; no ambient statics.
    /// The payload field is preserved by the compliance-pinned static rebuild because
    /// it is unlisted in ReplaceDialogFields. Returns the dialog unchanged when the
    /// payload is already attached (idempotent), the service is absent, or the
    /// workspace/catalog is unavailable - the dialog then renders the legacy catalog.
    /// </summary>
    private DesktopDialogState AttachGearCatalogPayload(DesktopDialogState dialog)
    {
        if (dialog is null
            || !(string.Equals(dialog.Id, "gear_add", StringComparison.Ordinal)
                 || string.Equals(dialog.Id, "dialog.ui.gear_add", StringComparison.Ordinal)))
            return dialog;
        if (dialog.Fields.Any(f => string.Equals(f.Id, DesktopDialogFactory.GearCatalogPayloadFieldId, StringComparison.Ordinal)))
            return dialog; // idempotent: payload already attached

        Chummer.Application.Characters.ICharacterCareerGearPurchaseService? purchaseService = _gearCatalogSource;
        if (purchaseService is null) return dialog; // no owner-bound source wired: legacy catalog
        Chummer.Application.Workspaces.IWorkspaceStore? store = _workspaceStore;
        if (store is null) return dialog;
        CharacterWorkspaceId? wsIdMaybe = State.WorkspaceId;
        if (wsIdMaybe is null) return dialog;
        CharacterWorkspaceId wsId = wsIdMaybe.Value;

        try
        {
            var storeRead = store.Get(wsId);
            if (!storeRead.Success || storeRead.Value is null)
            {
                Publish(State with { Error = "Gear catalog attach: workspace read failed: " + storeRead.Error });
                return dialog;
            }

            var owner = Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
            var query = new CharacterCareerGearPurchaseCatalogQuery(wsId, storeRead.Value.ContentRevision);
            CharacterCareerGearPurchaseCatalogResult result = purchaseService.QueryCatalog(owner, query);
            if (result.Outcome != CharacterCareerGearPurchaseOutcome.Available || result.Catalog is null)
            {
                Publish(State with { Error = "Gear catalog attach: catalog unavailable: " + result.Outcome });
                return dialog;
            }

            var payloadRows = new List<DesktopDialogFactory.GearCatalogPayloadRow>();
            foreach (CharacterCareerGearPurchaseCatalogRow row in result.Catalog.Rows)
            {
                // 2-arg Preview (no selection): the catalog row is the anonymous
                // offer; a selection binds quantity/ammunition choices which the
                // quick-add dialog does not make. Mirrors the proven pricing
                // shape used by the runner's own resolver-priced rows.
                var request = new CharacterCareerGearPurchaseRequest(
                    wsId,
                    Guid.NewGuid(),
                    row.SourceId,
                    row.Ratings?.Minimum ?? 0,
                    1m,
                    // IsValidRequest requires Kind == Unspecified (local date
                    // without tz), so UtcNow is refused for every row.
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

            string payload = DesktopDialogFactory.EncodeGearCatalogPayload(payloadRows);
            var payloadField = new DesktopDialogField(
                DesktopDialogFactory.GearCatalogPayloadFieldId,
                "GearCatalog",
                payload,
                string.Empty,
                IsReadOnly: true,
                InputType: "hidden",
                LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);
            return dialog with { Fields = dialog.Fields.Append(payloadField).ToArray() };
        }
        catch (Exception ex)
        {
            Publish(State with { Error = "Gear catalog attach failed: " + ex.Message });
            return dialog;
        }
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
