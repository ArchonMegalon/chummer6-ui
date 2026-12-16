using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Xml;
using Chummer.Application.Owners;
using Chummer.Application.Characters;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public async Task ApplyAttributeEditAsync(AttributeEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyAttributeEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyOriginDossierEditAsync(OriginDossierEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyOriginDossierEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyCollectionMutationAsync(WorkspaceCollectionMutationRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCollectionMutation(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task<OwnerBoundWorkspaceMutationDispatch> ApplyCollectionMutationAsync(
        WorkspaceCollectionMutationRequest request,
        OwnerContextStamp expectedOwner,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        OwnerBoundWorkspaceMutationDispatch dispatch = OwnerBoundWorkspaceMutationDispatch.NotDispatched;
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCollectionMutation(xml, request, _characterSourceDataResolver),
            ct,
            expectedOwner,
            // This is deliberately only a local synchronous state assignment.
            // It cannot reenter the owner authority while the client holds its lease.
            () => dispatch = OwnerBoundWorkspaceMutationDispatch.Dispatched).ConfigureAwait(false);
        // The complete existing mutation/recovery flow has joined. Dispatched
        // means only that Core may have run, never success or commit attribution.
        return dispatch;
    }

    public async Task<CareerReputationEditorState?> PrepareCareerReputationEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        OwnerContextStamp? originalOwner = originalState.DisplayOwnerContext;
        long generation = CaptureDisplayGeneration();
        CharacterWorkspaceId? currentWorkspace = originalState.WorkspaceId;
        long expectedContentRevision = originalState.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            TryPublishDisplayTransition(generation, originalState with { Error = "Open a saved career runner before editing reputation." }, originalState);
            return null;
        }

        bool OriginalViewIsCurrent()
            => IsDisplayGenerationCurrent(generation)
               && IsOriginalPersistenceOwnerCurrent(originalOwner)
               && State.WorkspaceId == currentWorkspace && State.ContentRevision == expectedContentRevision;
        if (!OriginalViewIsCurrent()) return null;

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await (originalOwner is { } owner
                ? ((IOwnerBoundWorkspaceMutationClient)_client).GetWorkspaceAsync(owner, currentWorkspace.Value, ct)
                : _client.GetWorkspaceAsync(currentWorkspace.Value, ct)).ConfigureAwait(false);
            if (!OriginalViewIsCurrent()) return null;
            if (!read.Success || read.Value is null)
            {
                TryPublishDisplayTransition(generation, originalState with { Error = read.Error ?? "Dossier could not be read for reputation editing." }, originalState);
                return null;
            }

            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                TryPublishDisplayTransition(generation, originalState with { Error = "The dossier changed before reputation editing could begin." }, originalState);
                return null;
            }

            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                TryPublishDisplayTransition(generation, originalState with { Error = "Reputation editing requires a native XML dossier." }, originalState);
                return null;
            }

            CareerReputationEditorState editor = CareerReputationEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                _characterSourceDataResolver);
            if (!OriginalViewIsCurrent()) return null;
            if (!TryPublishDisplayTransition(generation, State with { Error = null }, originalState)) return null;
            return editor with { OriginalOwner = originalOwner };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (OriginalViewIsCurrent())
                TryPublishDisplayTransition(generation, State with { Error = exception.Message }, originalState);
            return null;
        }
    }

    public Task<CommandResult<WorkspaceRevisionReceipt>> ApplyCareerReputationEditAsync(
        CareerReputationEditRequest request, OwnerContextStamp expectedOwner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OriginalOwner != expectedOwner)
            return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
                "The reputation draft belongs to another account context.", WorkspaceOperationOutcome.Conflict));
        return RunOriginalPersistenceGestureAsync<WorkspaceRevisionReceipt>(expectedOwner, request.WorkspaceId,
            request.ExpectedContentRevision, (_, observe) => ApplyOriginalWorkspaceXmlMutationAsync(
                request.WorkspaceId, request.ExpectedContentRevision, expectedOwner,
                xml => WorkspaceXmlMutationCatalog.ApplyCareerReputationEdit(xml, request, _characterSourceDataResolver),
                observe, ct));
    }

    public Task<CommandResult<WorkspaceRevisionReceipt>> ApplyBurnStreetCredAsync(
        BurnStreetCredRequest request, OwnerContextStamp expectedOwner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OriginalOwner != expectedOwner)
            return Task.FromResult(new CommandResult<WorkspaceRevisionReceipt>(false, null,
                "The Street Cred confirmation belongs to another account context.", WorkspaceOperationOutcome.Conflict));
        return RunOriginalPersistenceGestureAsync<WorkspaceRevisionReceipt>(expectedOwner, request.WorkspaceId,
            request.ExpectedContentRevision, (_, observe) => ApplyOriginalWorkspaceXmlMutationAsync(
                request.WorkspaceId, request.ExpectedContentRevision, expectedOwner,
                xml => WorkspaceXmlMutationCatalog.ApplyBurnStreetCred(xml, request), observe, ct));
    }

    private async Task ApplyOriginalWorkspaceXmlMutationAsync(CharacterWorkspaceId workspaceId, long revision,
        OwnerContextStamp originalOwner, Func<string, string> mutateXml,
        Action<CommandResult<WorkspaceRevisionReceipt>?> observe, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        await ApplyWorkspaceXmlMutationAsync(workspaceId, revision, mutateXml, operation.Token,
            expectedOwner: originalOwner, observeCanonical: observe).ConfigureAwait(false);
    }

    public async Task ApplyCareerReputationEditAsync(CareerReputationEditRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OriginalOwner is { } original)
        {
            await ApplyCareerReputationEditAsync(request, original, ct).ConfigureAwait(false);
            return;
        }
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while reputation was open. Reopen Reputation before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerReputationEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyBurnStreetCredAsync(BurnStreetCredRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OriginalOwner is { } original)
        {
            await ApplyBurnStreetCredAsync(request, original, ct).ConfigureAwait(false);
            return;
        }
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while reputation was open. Reopen Reputation before burning Street Cred." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyBurnStreetCred(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<SituationalModifiersEditorState?> PrepareSituationalModifiersEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing situational modifiers." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for situational modifier editing." });
                return null;
            }

            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before situational modifier editing could begin." });
                return null;
            }

            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Situational modifier editing requires a native XML dossier." });
                return null;
            }

            SituationalModifiersEditorState editor = SituationalModifiersEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplySituationalModifiersEditAsync(SituationalModifiersEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while situational modifiers were open. Reopen them before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplySituationalModifiersEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<PrimaryArmEditorState?> PreparePrimaryArmEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        OwnerContextStamp? originalOwner = originalState.DisplayOwnerContext;
        long generation = CaptureDisplayGeneration();
        CharacterWorkspaceId? currentWorkspace = originalState.WorkspaceId;
        long expectedContentRevision = originalState.ContentRevision;
        long expectedSavedRevision = originalState.SavedRevision;
        bool OriginalViewIsCurrent()
            => IsDisplayGenerationCurrent(generation)
               && IsOriginalPersistenceOwnerCurrent(originalOwner)
               && State.DisplayOwnerContext == originalOwner
               && State.Session.OwnerContext == originalState.Session.OwnerContext
               && State.WorkspaceId == currentWorkspace
               && State.ContentRevision == expectedContentRevision
               && State.SavedRevision == expectedSavedRevision
               && ReferenceEquals(State.Profile, originalState.Profile);
        if (!OriginalViewIsCurrent()) return null;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            TryPublishDisplayTransition(generation,
                originalState with { Error = "Open a saved runner before editing primary arm." }, originalState);
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await (originalOwner is { } owner
                ? ((IOwnerBoundWorkspaceMutationClient)_client).GetWorkspaceAsync(owner, currentWorkspace.Value, ct)
                : _client.GetWorkspaceAsync(currentWorkspace.Value, ct)).ConfigureAwait(false);
            if (!OriginalViewIsCurrent()) return null;
            if (!read.Success || read.Value is null)
            {
                TryPublishDisplayTransition(generation,
                    originalState with { Error = read.Error ?? "Dossier could not be read for primary-arm editing." }, originalState);
                return null;
            }

            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision
                || read.Value.SavedRevision != expectedSavedRevision)
            {
                TryPublishDisplayTransition(generation,
                    originalState with { Error = "The dossier changed before primary-arm editing could begin." }, originalState);
                return null;
            }

            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                TryPublishDisplayTransition(generation,
                    originalState with { Error = "Primary-arm editing requires a native XML dossier." }, originalState);
                return null;
            }

            PrimaryArmEditorState editor = PrimaryArmEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            if (!OriginalViewIsCurrent()) return null;
            if (!TryPublishDisplayTransition(generation, State with { Error = null }, originalState)) return null;
            return OriginalViewIsCurrent() ? editor : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (OriginalViewIsCurrent())
                TryPublishDisplayTransition(generation, State with { Error = exception.Message }, originalState);
            return null;
        }
    }

    public Task<CommandResult<WorkspaceRevisionReceipt>> ApplyPrimaryArmEditAsync(
        PrimaryArmEditRequest request, OwnerContextStamp expectedOwner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunOriginalPersistenceGestureAsync<WorkspaceRevisionReceipt>(expectedOwner, request.WorkspaceId,
            request.ExpectedContentRevision, (_, observe) => ApplyOriginalWorkspaceXmlMutationAsync(
                request.WorkspaceId, request.ExpectedContentRevision, expectedOwner,
                xml => WorkspaceXmlMutationCatalog.ApplyPrimaryArmEdit(xml, request), observe, ct));
    }

    public async Task ApplyPrimaryArmEditAsync(PrimaryArmEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Primary Arm was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyPrimaryArmEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<CareerMugshotEditorState?> PrepareCareerMugshotEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || State.Profile?.Created != true)
        {
            Publish(State with { Error = "Open a saved Career runner before editing mugshot state." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Career mugshot editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Career mugshot editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Career mugshot editing requires a native XML dossier." });
                return null;
            }

            CareerMugshotEditorState editor = CareerMugshotEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerMugshotMainEditAsync(
        CareerMugshotMainEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Mugshots was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerMugshotMainEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyCareerMugshotDeleteAsync(
        CareerMugshotDeleteRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Mugshots was open. Reopen it before deleting." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerMugshotDelete(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<CreationMugshotEditorState?> PrepareCreationMugshotEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || State.Profile?.Created != false)
        {
            Publish(State with { Error = "Open a saved Creation runner before editing mugshot state." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Creation mugshot editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Creation mugshot editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Creation mugshot editing requires a native XML dossier." });
                return null;
            }

            CreationMugshotEditorState editor = CreationMugshotEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCreationMugshotMainEditAsync(
        CreationMugshotMainEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This Creation runner changed while Mugshots was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCreationMugshotMainEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyCreationMugshotDeleteAsync(
        CreationMugshotDeleteRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This Creation runner changed while Mugshots was open. Reopen it before deleting." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCreationMugshotDelete(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GroupMembershipEditorState?> PrepareGroupMembershipEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing group membership." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for group-membership editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before group-membership editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Group-membership editing requires a native XML dossier." });
                return null;
            }

            GroupMembershipEditorState editor = GroupMembershipEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGroupMembershipEditAsync(GroupMembershipEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Group Membership was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGroupMembershipEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task<GroupNameEditorState?> PrepareGroupNameEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing the group name." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for group-name editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before group-name editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Group-name editing requires a native XML dossier." });
                return null;
            }

            GroupNameEditorState editor = GroupNameEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGroupNameEditAsync(GroupNameEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Group Name was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGroupNameEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<TraditionNameEditorState?> PrepareTraditionNameEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing the tradition name." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for tradition-name editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before tradition-name editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Tradition-name editing requires a native XML dossier." });
                return null;
            }

            TraditionNameEditorState editor = TraditionNameEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyTraditionNameEditAsync(TraditionNameEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Tradition Name was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyTraditionNameEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<TraditionDrainEditorState?> PrepareTraditionDrainEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing tradition drain attributes." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for tradition-drain editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before tradition-drain editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Tradition-drain editing requires a native XML dossier." });
                return null;
            }

            TraditionDrainEditorState editor = TraditionDrainEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyTraditionDrainEditAsync(TraditionDrainEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Tradition Drain was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyTraditionDrainEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task<TraditionSpiritCategoryEditorState?> PrepareTraditionSpiritCategoryEditAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing tradition spirit categories." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for spirit-category editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before spirit-category editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Spirit-category editing requires a native XML dossier." });
                return null;
            }

            TraditionSpiritCategoryEditorState editor = TraditionSpiritCategoryEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyTraditionSpiritCategoryEditAsync(
        TraditionSpiritCategoryEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Spirit Categories was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyTraditionSpiritCategoryEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task<ArmorTreeFlagEditorState?> PrepareArmorTreeFlagEditAsync(
        Guid armorId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || armorId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved creation runner before editing armor-tree flags." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for armor-tree editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before armor-tree editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Armor-tree flag editing requires a native XML dossier." });
                return null;
            }

            ArmorTreeFlagEditorState editor = ArmorTreeFlagEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                armorId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyArmorTreeFlagEditAsync(
        ArmorTreeFlagEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Armor Flags was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyArmorTreeFlagEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GearStolenEditorState?> PrepareGearStolenEditAsync(
        Guid rootGearId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved creation runner before editing Gear Stolen." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Gear Stolen editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Gear Stolen editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Stolen editing requires a native XML dossier." });
                return null;
            }

            GearStolenEditorState editor = GearStolenEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                rootGearId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGearStolenEditAsync(
        GearStolenEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Stolen was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearStolenEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<WeaponStolenEditorState?> PrepareWeaponStolenEditAsync(
        Guid rootWeaponId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || rootWeaponId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved creation runner before editing Weapon Stolen." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Weapon Stolen editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Weapon Stolen editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Weapon Stolen editing requires a native XML dossier." });
                return null;
            }

            WeaponStolenEditorState editor = WeaponStolenEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                rootWeaponId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyWeaponStolenEditAsync(
        WeaponStolenEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Weapon Stolen was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyWeaponStolenEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GearEquipmentEditorState?> PrepareGearEquipmentEditAsync(
        Guid rootGearId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before editing Gear Equipped." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Gear Equipped editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Gear Equipped editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Equipped editing requires a native XML dossier." });
                return null;
            }

            GearEquipmentEditorState editor = GearEquipmentEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                rootGearId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGearEquipmentEditAsync(
        GearEquipmentEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Equipped was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearEquipmentEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GearWirelessEditorState?> PrepareGearWirelessEditAsync(
        Guid rootGearId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved Career runner before editing Gear Wireless state." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Gear Wireless editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Gear Wireless editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Wireless editing requires a native XML dossier." });
                return null;
            }

            GearWirelessEditorState editor = GearWirelessEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                rootGearId);
            if (!editor.Nodes.Any(node => node.CanChangeWireless))
            {
                Publish(State with { Error = "Chummer5 exposes Gear Wireless only after the runner enters Career mode." });
                return null;
            }
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGearWirelessEditAsync(
        GearWirelessEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Wireless was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearWirelessEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<VehicleEquipmentInstalledEditorState?> PrepareVehicleEquipmentInstalledEditAsync(
        Guid vehicleId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || vehicleId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before editing Vehicle Installed state." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Vehicle Installed editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Vehicle Installed editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Vehicle Installed editing requires a native XML dossier." });
                return null;
            }

            VehicleEquipmentInstalledEditorState editor = VehicleEquipmentInstalledEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                vehicleId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyVehicleEquipmentInstalledEditAsync(
        VehicleEquipmentInstalledEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Vehicle Installed was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyVehicleEquipmentInstalledEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GearOverclockerEditorState?> PrepareGearOverclockerEditAsync(
        Guid rootGearId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved career runner before editing Gear Overclocker." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Gear Overclocker editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Gear Overclocker editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Overclocker editing requires a native XML dossier." });
                return null;
            }

            GearOverclockerEditorState editor = GearOverclockerEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                rootGearId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGearOverclockerEditAsync(
        GearOverclockerEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Overclocker was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearOverclockerEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GearAttackSwapEditorState?> PrepareGearAttackSwapEditAsync(
        Guid rootGearId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before swapping Gear Attack." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct).ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Gear Attack swapping." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Gear Attack swapping could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Attack swapping requires a native XML dossier." });
                return null;
            }

            GearAttackSwapEditorState editor = GearAttackSwapEditorProjector.Project(
                read.Value.Document.Content, currentWorkspace.Value, expectedContentRevision, rootGearId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGearAttackSwapEditAsync(
        GearAttackSwapEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Attack was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearAttackSwapEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<GearSleazeSwapEditorState?> PrepareGearSleazeSwapEditAsync(Guid rootGearId, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before swapping Gear Sleaze." });
            return null;
        }
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspace.Value, ct).ConfigureAwait(false);
            if (!read.Success || read.Value is null || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with { Error = read.Error ?? "The dossier changed before Gear Sleaze swapping began." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Sleaze swapping requires native XML." });
                return null;
            }
            GearSleazeSwapEditorState editor = GearSleazeSwapEditorProjector.Project(
                read.Value.Document.Content, workspace.Value, revision, rootGearId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception) { Publish(State with { Error = exception.Message }); return null; }
    }

    public async Task ApplyGearSleazeSwapEditAsync(GearSleazeSwapEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Sleaze was open. Reopen it." });
            return;
        }
        await ApplyWorkspaceXmlMutationAsync(xml => WorkspaceXmlMutationCatalog.ApplyGearSleazeSwapEdit(xml, request), ct)
            .ConfigureAwait(false);
    }

    public async Task<GearDataProcessingFirewallSwapEditorState?> PrepareGearDataProcessingFirewallSwapEditAsync(
        Guid rootGearId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || rootGearId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before swapping Gear Data Processing or Firewall." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(workspace.Value, ct).ConfigureAwait(false);
            if (!read.Success || read.Value is null || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with
                {
                    Error = read.Error
                        ?? "The dossier changed before Gear Data Processing or Firewall swapping began."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Gear Data Processing or Firewall swapping requires native XML." });
                return null;
            }

            GearDataProcessingFirewallSwapEditorState editor =
                GearDataProcessingFirewallSwapEditorProjector.Project(
                    read.Value.Document.Content, workspace.Value, revision, rootGearId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyGearDataProcessingFirewallSwapEditAsync(
        GearDataProcessingFirewallSwapEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while Gear Data Processing or Firewall was open. Reopen it."
            });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearDataProcessingFirewallSwapEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<VehicleDataProcessingFirewallSwapEditorState?> PrepareVehicleDataProcessingFirewallSwapEditAsync(
        Guid vehicleId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || vehicleId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before swapping Vehicle Matrix values." });
            return null;
        }
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with { Error = read.Error ?? "The dossier changed before Vehicle Matrix swapping began." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Vehicle Matrix swapping requires native XML." });
                return null;
            }
            VehicleDataProcessingFirewallSwapEditorState editor =
                VehicleDataProcessingFirewallSwapEditorProjector.Project(
                    read.Value.Document.Content, workspace.Value, revision, vehicleId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception) { Publish(State with { Error = exception.Message }); return null; }
    }

    public async Task ApplyVehicleDataProcessingFirewallSwapEditAsync(
        VehicleDataProcessingFirewallSwapEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Vehicle Matrix swapping was open. Reopen it." });
            return;
        }
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyVehicleDataProcessingFirewallSwapEdit(xml, request), ct)
            .ConfigureAwait(false);
    }

    public async Task<CyberwareMatrixSwapEditorState?> PrepareCyberwareMatrixSwapEditAsync(
        Guid cyberwareId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || cyberwareId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved runner before swapping Cyberware Matrix values." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with
                {
                    Error = read.Error ?? "The dossier changed before Cyberware Matrix swapping began."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Cyberware Matrix swapping requires native XML." });
                return null;
            }

            CyberwareMatrixSwapEditorState editor = CyberwareMatrixSwapEditorProjector.Project(
                read.Value.Document.Content, workspace.Value, revision, cyberwareId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCyberwareMatrixSwapEditAsync(
        CyberwareMatrixSwapEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while Cyberware Matrix swapping was open. Reopen it."
            });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCyberwareMatrixSwapEdit(xml, request), ct)
            .ConfigureAwait(false);
    }

    public async Task<WeaponMatrixSwapEditorState?> PrepareWeaponMatrixSwapEditAsync(
        Guid weaponId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || weaponId == Guid.Empty)
        {
            Publish(State with
            {
                Error = "Open a saved Career runner before swapping Weapon Matrix values."
            });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success
                || read.Value is null
                || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with
                {
                    Error = read.Error ?? "The dossier changed before Weapon Matrix swapping began."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Weapon Matrix swapping requires native XML." });
                return null;
            }

            WeaponMatrixSwapEditorState editor = WeaponMatrixSwapEditorProjector.Project(
                read.Value.Document.Content,
                workspace.Value,
                revision,
                weaponId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyWeaponMatrixSwapEditAsync(
        WeaponMatrixSwapEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while Weapon Matrix swapping was open. Reopen it."
            });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyWeaponMatrixSwapEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<CareerWeaponFireEditorState?> PrepareCareerWeaponFireAsync(
        Guid weaponId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || weaponId == Guid.Empty)
        {
            Publish(State with { Error = "Open a saved Career runner before firing a Weapon." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success
                || read.Value is null
                || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with
                {
                    Error = read.Error ?? "The dossier changed before Weapon firing began."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Weapon firing requires a native XML dossier." });
                return null;
            }

            CareerWeaponFireEditorState editor = CareerWeaponFireEditorProjector.Project(
                read.Value.Document.Content,
                workspace.Value,
                revision,
                weaponId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task<CareerWeaponFireCatalogEditorState?> PrepareCareerWeaponFireCatalogAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || State.Profile?.Created != true)
        {
            Publish(State with
            {
                Error = "Open a saved Career runner before loading table-safe Weapons."
            });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(workspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success
                || read.Value is null
                || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with
                {
                    Error = read.Error ?? "The dossier changed before table-safe Weapons loaded."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with
                {
                    Error = "Table-safe Weapon firing requires a native XML dossier."
                });
                return null;
            }

            CareerWeaponFireCatalogEditorState catalog =
                CareerWeaponFireEditorProjector.ProjectCatalog(
                    read.Value.Document.Content,
                    workspace.Value,
                    revision);
            Publish(State with { Error = null });
            return catalog;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerWeaponFireAsync(
        CareerWeaponFireRequest request,
        CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while Weapon firing was open. Reopen it."
            });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerWeaponFire(xml, request),
            ct,
            typedAction: new WorkspaceWeaponFire(request.Identity, request.ExpectedNodeRevision, request.Mode, request.ConfirmedPartial)).ConfigureAwait(false);
    }

    public async Task<VehicleWeaponFiringModeEditorState?> PrepareVehicleWeaponFiringModeEditAsync(
        Guid vehicleId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? workspace = ResolveCurrentWorkspaceId();
        long revision = State.ContentRevision;
        if (workspace is null || revision <= 0 || vehicleId == Guid.Empty)
        {
            Publish(State with
            {
                Error = "Open a saved runner before editing Vehicle Weapon firing modes."
            });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null || read.Value.ContentRevision != revision
                || !string.Equals(read.Value.Id.Value, workspace.Value.Value, StringComparison.Ordinal))
            {
                Publish(State with
                {
                    Error = read.Error ?? "The dossier changed before Vehicle Weapon firing-mode editing began."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Vehicle Weapon firing-mode editing requires native XML." });
                return null;
            }

            VehicleWeaponFiringModeEditorState editor = VehicleWeaponFiringModeEditorProjector.Project(
                read.Value.Document.Content, workspace.Value, revision, vehicleId);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyVehicleWeaponFiringModeEditAsync(
        VehicleWeaponFiringModeEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while Vehicle Weapon firing-mode editing was open. Reopen it."
            });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyVehicleWeaponFiringModeEdit(xml, request), ct)
            .ConfigureAwait(false);
    }

    public async Task<ImprovementActiveEditorState?> PrepareImprovementActiveEditAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing improvements." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Improvement Active editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Improvement Active editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Improvement Active editing requires a native XML dossier." });
                return null;
            }

            ImprovementActiveEditorState editor = ImprovementActiveEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyImprovementActiveEditAsync(
        ImprovementActiveEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Improvement Active was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyImprovementActiveEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<ImprovementNotesEditorState?> PrepareImprovementNotesEditAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing Improvement notes." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Improvement notes editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Improvement notes editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Improvement notes editing requires a native XML dossier." });
                return null;
            }

            ImprovementNotesEditorState editor = ImprovementNotesEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyImprovementNotesEditAsync(
        ImprovementNotesEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Improvement notes were open. Reopen them before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyImprovementNotesEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<ImprovementGroupActiveEditorState?> PrepareImprovementGroupActiveEditAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing Improvement groups." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Improvement group editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Improvement group editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Improvement group editing requires a native XML dossier." });
                return null;
            }

            ImprovementGroupActiveEditorState editor = ImprovementGroupActiveEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyImprovementGroupActiveEditAsync(
        ImprovementGroupActiveEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Improvement groups was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyImprovementGroupActiveEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<ImprovementGroupAddEditorState?> PrepareImprovementGroupAddAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before adding an Improvement group." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Improvement group creation." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Improvement group creation could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Improvement group creation requires a native XML dossier." });
                return null;
            }

            ImprovementGroupAddEditorState editor = ImprovementGroupAddEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyImprovementGroupAddAsync(
        ImprovementGroupAddRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Add Improvement Group was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyImprovementGroupAdd(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<FreeSpriteConversionEditorState?> PrepareFreeSpriteConversionAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved Sprite before converting it." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Free Sprite conversion." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Free Sprite conversion could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Free Sprite conversion requires a native XML dossier." });
                return null;
            }

            FreeSpriteConversionEditorState editor = FreeSpriteConversionEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyFreeSpriteConversionAsync(
        FreeSpriteConversionRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Convert to Free Sprite was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyFreeSpriteConversion(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<MartialArtNotesEditorState?> PrepareMartialArtNotesEditAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing Martial Arts notes." });
            return null;
        }
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Martial Arts notes." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Martial Arts notes could open." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Martial Arts notes require a native XML dossier." });
                return null;
            }

            MartialArtNotesEditorState editor = MartialArtNotesEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyMartialArtNotesEditAsync(
        MartialArtNotesEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Martial Arts notes was open. Reopen it before saving." });
            return;
        }
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyMartialArtNotesEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<MartialArtDeleteEditorState?> PrepareMartialArtDeleteAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before deleting a Martial Art or Technique." });
            return null;
        }
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Martial Art deletion." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Martial Art deletion could open." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Martial Art deletion requires a native XML dossier." });
                return null;
            }

            MartialArtDeleteEditorState editor = MartialArtDeleteEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyMartialArtDeleteAsync(
        MartialArtDeleteRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Martial Art deletion was open. Reopen it before saving." });
            return;
        }
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyMartialArtDelete(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<CreationLifestyleDeleteEditorState?> PrepareCreationLifestyleDeleteAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved Creation runner before deleting a Lifestyle." });
            return null;
        }
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Lifestyle deletion." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Lifestyle deletion could open." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Lifestyle deletion requires a native XML dossier." });
                return null;
            }

            CreationLifestyleDeleteEditorState editor = CreationLifestyleDeleteEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            if (editor.Lifestyles.Any(static lifestyle => lifestyle.Created))
            {
                Publish(State with { Error = "Lifestyle deletion is available only during Creation." });
                return null;
            }
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCreationLifestyleDeleteAsync(
        CreationLifestyleDeleteRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Lifestyle deletion was open. Reopen it before deleting." });
            return;
        }
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCreationLifestyleDelete(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task<CareerEdgeUseEditorState?> PrepareCareerEdgeUseEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing Edge use." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Edge-use editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Edge-use editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Edge-use editing requires a native XML dossier." });
                return null;
            }

            CareerEdgeUseEditorState editor = CareerEdgeUseEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerEdgeUseEditAsync(CareerEdgeUseEditRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Edge use was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerEdgeUseEdit(xml, request),
            ct,
            typedAction: new WorkspaceEdgeUse(request.ExpectedState, request.Action)).ConfigureAwait(false);
    }

    public async Task<CareerManualKarmaEditorState?> PrepareCareerManualKarmaEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        OwnerContextStamp? originalOwner = originalState.DisplayOwnerContext;
        long generation = CaptureDisplayGeneration();
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before recording manual Karma." });
            return null;
        }

        bool Current() => IsDisplayGenerationCurrent(generation)
            && IsOriginalPersistenceOwnerCurrent(originalOwner)
            && State.WorkspaceId == currentWorkspace && State.ContentRevision == expectedContentRevision;
        if (!Current()) return null;
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await (originalOwner is { } owner
                ? ((IOwnerBoundWorkspaceMutationClient)_client).GetWorkspaceAsync(owner, currentWorkspace.Value, ct)
                : _client.GetWorkspaceAsync(currentWorkspace.Value, ct)).ConfigureAwait(false);
            if (!Current()) return null;
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for manual-Karma editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before manual-Karma editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Manual-Karma editing requires a native XML dossier." });
                return null;
            }

            CareerManualKarmaEditorState editor = CareerManualKarmaEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                _characterSourceDataResolver);
            if (!Current()) return null;
            if (!TryPublishDisplayTransition(generation, State with { Error = null }, originalState)) return null;
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (Current()) TryPublishDisplayTransition(generation, State with { Error = exception.Message }, originalState);
            return null;
        }
    }

    public async Task ApplyCareerManualKarmaEditAsync(CareerManualKarmaEditRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        if (State.DisplayOwnerContext is { } owner
            && _client is not IWorkspaceWizardMutationClient { UsesTypedWizardMutations: true })
        {
            await ApplyCareerManualKarmaEditAsync(request, owner, ct).ConfigureAwait(false);
            return;
        }
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while manual Karma was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerManualKarmaEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct,
            typedAction: new WorkspaceManualKarmaEdit(request.ExpectedState, request.Action, request.Amount, request.Reason, request.ExpenseDateLocal, request.Refund, request.KarmaNuyenExchange, request.ForceCareerVisible)).ConfigureAwait(false);
    }

    public async Task<CareerManualNuyenEditorState?> PrepareCareerManualNuyenEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        OwnerContextStamp? originalOwner = originalState.DisplayOwnerContext;
        long generation = CaptureDisplayGeneration();
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before recording manual Nuyen." });
            return null;
        }

        bool Current() => IsDisplayGenerationCurrent(generation)
            && IsOriginalPersistenceOwnerCurrent(originalOwner)
            && State.WorkspaceId == currentWorkspace && State.ContentRevision == expectedContentRevision;
        if (!Current()) return null;
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await (originalOwner is { } owner
                ? ((IOwnerBoundWorkspaceMutationClient)_client).GetWorkspaceAsync(owner, currentWorkspace.Value, ct)
                : _client.GetWorkspaceAsync(currentWorkspace.Value, ct)).ConfigureAwait(false);
            if (!Current()) return null;
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for manual-Nuyen editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before manual-Nuyen editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Manual-Nuyen editing requires a native XML dossier." });
                return null;
            }

            CareerManualNuyenEditorState editor = CareerManualNuyenEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                _characterSourceDataResolver);
            if (!Current()) return null;
            if (!TryPublishDisplayTransition(generation, State with { Error = null }, originalState)) return null;
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (Current()) TryPublishDisplayTransition(generation, State with { Error = exception.Message }, originalState);
            return null;
        }
    }

    public async Task ApplyCareerManualNuyenEditAsync(CareerManualNuyenEditRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        if (State.DisplayOwnerContext is { } owner
            && _client is not IWorkspaceWizardMutationClient { UsesTypedWizardMutations: true })
        {
            await ApplyCareerManualNuyenEditAsync(request, owner, ct).ConfigureAwait(false);
            return;
        }
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while manual Nuyen was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerManualNuyenEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct,
            typedAction: new WorkspaceManualNuyenEdit(request.ExpectedState, request.Action, request.Amount, request.Percent, request.Reason, request.ExpenseDateLocal, request.Refund, request.KarmaNuyenExchange, request.ForceCareerVisible)).ConfigureAwait(false);
    }

    public async Task<CareerCreateExpenseEditorState?> PrepareCareerCreateExpenseEditAsync(
        CharacterCareerCreateExpenseOperation expenseOperation,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before creating an expense." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for expense creation." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before expense creation could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Expense creation requires a native XML dossier." });
                return null;
            }

            CareerCreateExpenseEditorState editor = CareerCreateExpenseEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                expenseOperation,
                _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerCreateExpenseEditAsync(CareerCreateExpenseEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Create Expense was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerCreateExpenseEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task<CareerNuyenExpenseEditorState?> PrepareCareerNuyenExpenseEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing Nuyen expenses." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Nuyen-expense editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Nuyen-expense editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Nuyen-expense editing requires a native XML dossier." });
                return null;
            }

            CareerNuyenExpenseEditorState editor = CareerNuyenExpenseEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerNuyenExpenseEditAsync(CareerNuyenExpenseEditRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while a Nuyen expense was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCareerNuyenExpenseEdit(xml, request),
            ct,
            typedAction: new WorkspaceNuyenExpenseEdit(request.ExpectedAvailableNuyen, request.ExpectedExpense, request.Amount, request.Reason, request.ExpenseDateLocal)).ConfigureAwait(false);
    }

    public async Task<CareerKarmaExpenseEditorState?> PrepareCareerKarmaExpenseEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState requestState = State;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = requestState.ContentRevision;
        string reasonNormalizationLanguage = DesktopLocalizationCatalog.NormalizeOrDefault(
            requestState.Preferences.Language);
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing Karma expenses." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Karma-expense editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Karma-expense editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Karma-expense editing requires a native XML dossier." });
                return null;
            }

            CareerKarmaExpenseEditorState editor = CareerKarmaExpenseEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision,
                Chummer5CareerExpenseReasonNormalizationAuthority.ForLanguage(
                    reasonNormalizationLanguage));
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerKarmaExpenseEditAsync(CareerKarmaExpenseEditRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        string reasonNormalizationLanguage = DesktopLocalizationCatalog.NormalizeOrDefault(
            requestState.Preferences.Language);
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision
            || !string.Equals(
                request.ExpectedReasonNormalizationLanguage,
                reasonNormalizationLanguage,
                StringComparison.Ordinal))
        {
            Publish(State with { Error = "This runner changed while a Karma expense was open. Reopen it before saving." });
            return;
        }

        ICareerExpenseReasonNormalizationAuthority reasonNormalizationAuthority =
            Chummer5CareerExpenseReasonNormalizationAuthority.ForLanguage(
                reasonNormalizationLanguage);
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerKarmaExpenseEdit(
                xml,
                request,
                reasonNormalizationAuthority),
            ct,
            typedAction: new WorkspaceKarmaExpenseEdit(request.ExpectedAvailableKarma, request.ExpectedExpense, request.Amount, request.Reason, request.ExpenseDateLocal, request.ExpectedReasonNormalizationLanguage)).ConfigureAwait(false);
    }

    public async Task<CareerCalendarEditorState?> PrepareCareerCalendarEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before editing its calendar." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for calendar editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before calendar editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Calendar editing requires a native XML dossier." });
                return null;
            }

            CareerCalendarEditorState editor = CareerCalendarEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public Task ApplyCareerCalendarAddAsync(CareerCalendarAddRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        ArgumentNullException.ThrowIfNull(request);
        return ApplyCareerCalendarMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerCalendarAdd(xml, request),
            ct, new WorkspaceCalendarAdd(request.ExpectedCalendarRevision, request.ExpectedSourceAuthorityDigest, request.NewIdentity, request.RequestedFirstYear, request.RequestedFirstWeek));
    }

    public Task ApplyCareerCalendarEditAsync(CareerCalendarEditRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        ArgumentNullException.ThrowIfNull(request);
        return ApplyCareerCalendarMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerCalendarEdit(xml, request),
            ct, new WorkspaceCalendarEdit(request.ExpectedCalendarRevision, request.ExpectedSourceAuthorityDigest, request.ExpectedWeek, request.ExpectedLogicalRevision, request.ExpectedSourceRevision, request.Notes, request.NotesColor));
    }

    public Task ApplyCareerCalendarDeleteAsync(CareerCalendarDeleteRequest request, CancellationToken ct)
    {
        BeginWizardMutationObservation();
        ArgumentNullException.ThrowIfNull(request);
        return ApplyCareerCalendarMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerCalendarDelete(xml, request),
            ct, new WorkspaceCalendarDelete(request.ExpectedCalendarRevision, request.ExpectedSourceAuthorityDigest, request.ExpectedWeek, request.ExpectedLogicalRevision, request.ExpectedSourceRevision, request.Confirmed));
    }

    private async Task ApplyCareerCalendarMutationAsync(
        CharacterWorkspaceId workspaceId,
        long expectedContentRevision,
        Func<string, string> mutateXml,
        CancellationToken ct, WorkspaceWizardAction typedAction)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(mutateXml);
        if (State.WorkspaceId != workspaceId
            || State.ContentRevision != expectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while the calendar was open. Reopen it before saving."
            });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            workspaceId,
            expectedContentRevision,
            mutateXml,
            ct, typedAction: typedAction).ConfigureAwait(false);
    }

    public async Task<CareerActiveSkillAdvanceEditorState?> PrepareCareerActiveSkillAdvanceAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before advancing an active skill." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for active-skill advancement." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before active-skill advancement could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Active-skill advancement requires a native XML dossier." });
                return null;
            }

            CareerActiveSkillAdvanceEditorState editor =
                CareerActiveSkillAdvanceEditorProjector.Project(
                    read.Value.Document.Content,
                    currentWorkspace.Value,
                    expectedContentRevision,
                    State.Preferences.CharacterSettingsCatalogJson,
                    _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerActiveSkillAdvanceAsync(CareerActiveSkillAdvanceRequest request, CancellationToken ct)
        => await TryApplyCareerActiveSkillAdvanceAsync(request, ct).ConfigureAwait(false);

    public async Task<bool> TryApplyCareerActiveSkillAdvanceAsync(
        CareerActiveSkillAdvanceRequest request,
        CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while active-skill advancement was open. Reopen it before saving."
            });
            return false;
        }

        string? settingsCatalogJson = requestState.Preferences.CharacterSettingsCatalogJson;
        bool committed = false;
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerActiveSkillAdvance(
                xml,
                request,
                settingsCatalogJson,
                _characterSourceDataResolver),
            ct,
            onCommitted: () => committed = true,
            expectedOwner: requestState.DisplayOwnerContext,
            typedAction: new WorkspaceActiveSkillAdvance(request.ExpectedSkill, request.ExpectedRuleDigest, request.Confirmed, request.ExpenseId, request.ExpenseDateLocal)).ConfigureAwait(false);
        return committed;
    }

    public async Task<CareerKnowledgeSkillAdvanceEditorState?> PrepareCareerKnowledgeSkillAdvanceAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with
            {
                Error = "Open a saved career runner before advancing a knowledge or language skill."
            });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with
                {
                    Error = read.Error ?? "Dossier could not be read for knowledge-skill advancement."
                });
                return null;
            }
            if (!string.Equals(
                    read.Value.Id.Value,
                    currentWorkspace.Value.Value,
                    StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with
                {
                    Error = "The dossier changed before knowledge-skill advancement could begin."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with
                {
                    Error = "Knowledge-skill advancement requires a native XML dossier."
                });
                return null;
            }

            CareerKnowledgeSkillAdvanceEditorState editor =
                CareerKnowledgeSkillAdvanceEditorProjector.Project(
                    read.Value.Document.Content,
                    currentWorkspace.Value,
                    expectedContentRevision,
                    State.Preferences.CharacterSettingsCatalogJson,
                    _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task<CharacterCareerKnowledgeSkillAdvanceReceipt?> ApplyCareerKnowledgeSkillAdvanceAsync(
        CareerKnowledgeSkillAdvanceRequest request,
        CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while knowledge-skill advancement was open. Reopen it before saving."
            });
            return null;
        }

        string? settingsCatalogJson = requestState.Preferences.CharacterSettingsCatalogJson;
        CareerKnowledgeSkillAdvanceMutationResult? prepared = null;
        CharacterCareerKnowledgeSkillAdvanceReceipt? committed = null;
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml =>
            {
                prepared = WorkspaceXmlMutationCatalog.ApplyCareerKnowledgeSkillAdvance(
                    xml,
                    request,
                    settingsCatalogJson,
                    _characterSourceDataResolver);
                return prepared.Xml;
            },
            ct,
            () => committed = prepared?.Receipt,
            typedAction: new WorkspaceKnowledgeSkillAdvance(request.ExpectedSkill, request.ExpectedRuleDigest, request.Confirmed, request.ExpenseId, request.ExpenseDateLocal)).ConfigureAwait(false);
        // A typed transaction performs its projection inside Core. Read its durable
        // receipt rather than manufacturing a UI receipt or dispatching a legacy edit.
        if (committed is null && LastWizardMutationResult is { Applied: true })
        {
            var current = await PrepareCareerKnowledgeSkillAdvanceAsync(ct).ConfigureAwait(false);
            if (current is not null && current.WorkspaceId == request.WorkspaceId
                && current.ContentRevision == checked(request.ExpectedContentRevision + 1))
            {
                var matches = current.RecoverableReceipts.Where(receipt =>
                    receipt.TransactionId == request.ExpenseId && receipt.Identity == request.ExpectedSkill.Identity)
                    .Take(2).ToArray();
                if (matches.Length == 1) committed = matches[0];
            }
        }
        return committed;
    }

    public async Task<CareerAttributeAdvanceEditorState?> PrepareCareerAttributeAdvanceAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with
            {
                Error = "Open a saved career runner before advancing an attribute."
            });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with
                {
                    Error = read.Error ?? "Dossier could not be read for attribute advancement."
                });
                return null;
            }
            if (!string.Equals(
                    read.Value.Id.Value,
                    currentWorkspace.Value.Value,
                    StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with
                {
                    Error = "The dossier changed before attribute advancement could begin."
                });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with
                {
                    Error = "Attribute advancement requires a native XML dossier."
                });
                return null;
            }

            if (!string.Equals(read.Value.Document.RulesetId, RulesetDefaults.Sr5, StringComparison.Ordinal))
            {
                Publish(State with { Error = "This attribute advancement editor supports SR5 only. SR6 advancement is unavailable in this preview." });
                return null;
            }

            CareerAttributeAdvanceEditorState editor =
                CareerAttributeAdvanceEditorProjector.Project(
                    read.Value.Document.Content,
                    currentWorkspace.Value,
                    expectedContentRevision,
                    State.Preferences.CharacterSettingsCatalogJson,
                    _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task<CharacterCareerAttributeAdvanceReceipt?> ApplyCareerAttributeAdvanceAsync(
        CareerAttributeAdvanceRequest request,
        CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while attribute advancement was open. Reopen it before saving."
            });
            return null;
        }

        string? settingsCatalogJson = requestState.Preferences.CharacterSettingsCatalogJson;
        CareerAttributeAdvanceMutationResult? prepared = null;
        CharacterCareerAttributeAdvanceReceipt? committed = null;
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml =>
            {
                prepared = WorkspaceXmlMutationCatalog.ApplyCareerAttributeAdvance(
                    xml,
                    request,
                    settingsCatalogJson,
                    _characterSourceDataResolver);
                return prepared.Xml;
            },
            ct,
            () => committed = LastWizardMutationResult?.Receipt?.AttributeReceipt ?? prepared?.Receipt, requiredRulesetId: RulesetDefaults.Sr5,
            typedAction: new WorkspaceAttributeAdvance(request.ExpectedAttribute, request.ExpectedLogicalRevision, request.ExpectedSourceRevision, request.ExpectedRuleDigest, request.Confirmed, request.ExpenseId, request.ExpenseDateLocal)).ConfigureAwait(false);
        return committed;
    }

    /// <summary>
    /// Quotes Core's owner-bound SR6 attribute advancement service for the
    /// currently open SR6 dossier and returns the dedicated SR6 editor
    /// snapshot, or null (with an honest error published) when the ruleset
    /// is not SR6 or the client surface is unavailable.
    /// </summary>
    public async Task<Sr6CareerAttributeAdvanceEditorSnapshot?> PrepareSr6CareerAttributeAdvanceAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState state = State;
        if (state.WorkspaceId is not { } workspaceId)
        {
            Publish(State with { Error = "Open a saved career runner before advancing an attribute." });
            return null;
        }

        // Recovery precedes any quote. It uses the original command even when
        // the current character revision has advanced since dispatch.
        long displayGeneration = CaptureDisplayGeneration();
        OwnerContextStamp? capturedOwner = state.DisplayOwnerContext;
        if (!await CanPrepareSr6AdvancementAsync(state, ct).ConfigureAwait(false)) return null;
        if (capturedOwner is not { } owner || !IsSr6RecoveryDisplayCurrent(state, owner, displayGeneration)) return null;
        CommandResult<WorkspaceDocumentSnapshot> read = await _client
            .GetWorkspaceAsync(workspaceId, ct)
            .ConfigureAwait(false);
        if (!IsSr6RecoveryDisplayCurrent(state, owner, displayGeneration)) return null;
        if (!read.Success || read.Value is null)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, read.Error ?? "Dossier could not be read for attribute advancement.");
            return null;
        }
        if (read.Value.ContentRevision != state.ContentRevision)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, "This runner changed while preparing advancement. Reload it before continuing.");
            return null;
        }
        if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, "Attribute advancement requires a native XML dossier.");
            return null;
        }
        if (!string.Equals(read.Value.Document.RulesetId, RulesetDefaults.Sr6, StringComparison.Ordinal))
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, "The SR6 advancement dialog requires an SR6 runner.");
            return null;
        }

        Sr6CareerAttributeAdvanceEditorSnapshot? editor = await _client
            .QuoteSr6CareerAttributeAsync(workspaceId, ct)
            .ConfigureAwait(false);
        if (!IsSr6RecoveryDisplayCurrent(state, owner, displayGeneration)) return null;
        if (editor is null)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, "SR6 attribute advancement is unavailable in this mode.");
            return null;
        }
        if (editor.WorkspaceId != workspaceId || editor.Owner != owner
            || editor.ContentRevision != read.Value.ContentRevision)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, "This runner changed while quoting advancement. Reopen the dialog.");
            return null;
        }
        return TryPublishDisplayTransition(displayGeneration, State with { Error = null }, state) ? editor : null;
    }

    /// <summary>
    /// Advances one SR6 attribute with karma through Core's owner-bound
    /// service (Core performs the atomic graph/expense/receipt commit).
    /// Publishes the Core receipt outcome honestly and leaves the dossier
    /// revision sync to the caller (the desktop surface re-reads on return).
    /// </summary>
    public async Task<Sr6CareerAttributeReceipt?> ApplySr6CareerAttributeAdvanceAsync(
        OwnerContextStamp owner,
        Sr6CareerAttributeCommand command,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(owner);
        CharacterOverviewState state = State;
        if (!owner.IsValid)
        {
            Publish(State with { Error = "The advancement dialog's owner authority is stale. Reopen the dialog." });
            return null;
        }
        if (state.WorkspaceId is not { } workspaceId)
        {
            Publish(State with { Error = "Open a saved career runner before advancing an attribute." });
            return null;
        }
        if (!string.Equals(command.Quote.WorkspaceId.Value, workspaceId.Value, StringComparison.Ordinal))
        {
            Publish(State with { Error = "This runner changed before the advancement could begin. Reopen the dialog." });
            return null;
        }
        if (command.Quote.WorkspaceRevision != state.ContentRevision)
        {
            Publish(State with { Error = "This runner changed after the quote was prepared. Reopen the dialog." });
            return null;
        }
        if (!command.ExplicitlyConfirmed)
        {
            Publish(State with { Error = "The advancement must be explicitly confirmed before it can commit." });
            return null;
        }
        // The quote-borne owner stamp must still be the displayed authority: a
        // stale dialog must never dispatch with recaptured authority after an
        // owner A -> B -> A transition.
        if (state.DisplayOwnerContext is { } displayed && displayed != owner)
        {
            Publish(State with { Error = "The displayed runner's owner authority changed after the quote was prepared. Reopen the dialog." });
            return null;
        }
        if (state.DisplayOwnerContext is null && !owner.Owner.IsLocalSingleUser)
        {
            Publish(State with { Error = "The displayed runner has no matching owner-bound read. Reopen the dialog." });
            return null;
        }

        if (!IsOriginalPersistenceOwnerCurrent(owner))
        {
            Publish(State with { Error = "The advancement dialog's owner authority is stale. Reopen the dialog." });
            return null;
        }
        long displayGeneration = CaptureDisplayGeneration();
        if (!_sr6CareerAttributeRecoveryStore.TryRead(owner.Owner, workspaceId, out var earlier))
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, Sr6RecoveryStorageError);
            return null;
        }
        if (earlier is not null)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration,
                "An earlier advancement is still unresolved for this runner. Recover it before purchasing again.");
            return null;
        }
        if (!Sr6CareerAttributeIntegrity.TryFreezeCommand(command, out var frozen)
            || frozen.Quote.OwnerId != owner.Owner.NormalizedValue)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, "The confirmed advancement command is invalid for this owner.");
            return null;
        }
        // Freeze the quote's collection as well: a later edit of the caller's
        // command must not change the intent or the command dispatched to Core.
        command = frozen with { Quote = frozen.Quote with { SourceAnchorIds = Array.AsReadOnly(frozen.Quote.SourceAnchorIds.ToArray()) } };
        var pending = new Sr6CareerAttributePendingRecovery(Guid.NewGuid(), owner.Owner.NormalizedValue,
            owner.Owner.IsLocalSingleUser, workspaceId, command, Sr6CareerAttributeIntegrity.Digest(command));
        if (!_sr6CareerAttributeRecoveryStore.TryAdd(pending))
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, Sr6RecoveryStorageError);
            return null;
        }
        // Durable persistence may have waited for another process. Keep the
        // original quote authority and view admission across that wait.
        if (!IsSr6RecoveryDisplayCurrent(state, owner, displayGeneration)) return null;
        Sr6CareerAttributeAdvanceDispatchResult? dispatched;
        try
        {
            dispatched = await _client.AdvanceSr6CareerAttributeAsync(owner, command, workspaceId, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cancellation and thrown/lost responses cannot retract the durable
            // intent: only a matching receipt may clear it.
            PublishSr6RecoveryError(state, owner, displayGeneration, Sr6RecoveryUnresolvedError);
            return null;
        }
        if (dispatched is null || !dispatched.CommitResolved
            || dispatched.Outcome is not (Sr6CareerAttributeOutcome.Applied or Sr6CareerAttributeOutcome.Replayed)
            || dispatched.Receipt is not { } receipt || !pending.MatchesReceipt(receipt)
            || Sr6CareerAttributeIntegrity.Digest(dispatched.Command) != pending.CommandDigest)
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, Sr6RecoveryUnresolvedError);
            return null;
        }
        if (!_sr6CareerAttributeRecoveryStore.TryClear(pending))
        {
            PublishSr6RecoveryError(state, owner, displayGeneration, Sr6RecoveryStorageError);
            return null;
        }
        string notice = "advanced " + command.Quote.AttributeId
            + " to natural rating " + command.Quote.TargetNaturalRating.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " for " + command.Quote.KarmaCost.ToString(System.Globalization.CultureInfo.InvariantCulture) + " karma.";

        // Refresh the original workspace under the existing owner/display guards
        // BEFORE reporting the new state, so the visible attributes, karma and
        // revision match the committed dossier.
        if (!IsDisplayGenerationCurrent(displayGeneration)) return receipt;
        if (!IsOriginalPersistenceOwnerCurrent(owner))
        {
            AbandonOriginalPersistenceView(displayGeneration, state, committed: true);
            return receipt;
        }

        using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
        WorkspaceOverviewLifecycleResult? reloaded = null;
        try
        {
            reloaded = _workspaceOverviewLifecycleCoordinator is IOwnerBoundWorkspaceOverviewLifecycleCoordinator boundLifecycle
                ? await boundLifecycle.LoadAsync(State, owner, workspaceId, postCommitBudget.Token).ConfigureAwait(false)
                : owner.Owner.IsLocalSingleUser
                    ? await _workspaceOverviewLifecycleCoordinator.LoadAsync(State, workspaceId, postCommitBudget.Token).ConfigureAwait(false)
                    : null;
        }
        catch
        {
            // The durable commit and its receipt are retained; a bounded refresh
            // failure is review-gated below rather than failing the mutation.
        }

        if (!IsDisplayGenerationCurrent(displayGeneration)) return receipt;
        if (!IsOriginalPersistenceOwnerCurrent(owner))
        {
            AbandonOriginalPersistenceView(displayGeneration, state, committed: true);
            return receipt;
        }
        if (reloaded is null || !reloaded.CanPublish)
        {
            Publish(State with
            {
                IsBusy = false,
                Error = null,
                Notice = notice + " The refreshed view needs review; keep this runner open.",
            });
            return receipt;
        }

        if (!PublishPostCommitState(reloaded.State with { Notice = notice }, displayGeneration)) return receipt;
        return receipt;
    }


    public async Task<CharacterCareerAttributeCorrectionPlan?> CorrectCareerAttributeAdvanceAsync(
        CareerAttributeCorrectionRequest request,
        CancellationToken ct)
    {
        BeginWizardMutationObservation();
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while attribute correction was open. Reopen it before saving."
            });
            return null;
        }

        string? settingsCatalogJson = requestState.Preferences.CharacterSettingsCatalogJson;
        CareerAttributeCorrectionMutationResult? prepared = null;
        CharacterCareerAttributeCorrectionPlan? committed = null;
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml =>
            {
                prepared = WorkspaceXmlMutationCatalog.ApplyCareerAttributeCorrection(
                    xml,
                    request,
                    settingsCatalogJson,
                    _characterSourceDataResolver);
                return prepared.Xml;
            },
            ct,
            () => committed = LastWizardMutationResult?.Receipt?.AttributeCorrection ?? prepared?.Correction,
            requiredRulesetId: RulesetDefaults.Sr5,
            typedAction: new WorkspaceAttributeCorrection(request.OriginalReceipt, request.ExpectedReceiptDigest,
                request.Confirmed, request.CorrectionId, request.Reason)).ConfigureAwait(false);
        return committed;
    }

    public async Task<CareerSkillGroupAdvanceEditorState?> PrepareCareerSkillGroupAdvanceAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before advancing a skill group." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for skill-group advancement." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before skill-group advancement could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Skill-group advancement requires a native XML dossier." });
                return null;
            }

            CareerSkillGroupAdvanceEditorState editor =
                CareerSkillGroupAdvanceEditorProjector.Project(
                    read.Value.Document.Content,
                    currentWorkspace.Value,
                    expectedContentRevision,
                    State.Preferences.CharacterSettingsCatalogJson,
                    _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerSkillGroupAdvanceAsync(CareerSkillGroupAdvanceRequest request, CancellationToken ct)
        => await TryApplyCareerSkillGroupAdvanceAsync(request, ct).ConfigureAwait(false);

    public async Task<bool> TryApplyCareerSkillGroupAdvanceAsync(
        CareerSkillGroupAdvanceRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while skill-group advancement was open. Reopen it before saving."
            });
            return false;
        }

        string? settingsCatalogJson = requestState.Preferences.CharacterSettingsCatalogJson;
        bool committed = false;
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerSkillGroupAdvance(
                xml,
                request,
                settingsCatalogJson,
                _characterSourceDataResolver),
            ct,
            onCommitted: () => committed = true,
            expectedOwner: requestState.DisplayOwnerContext).ConfigureAwait(false);
        return committed;
    }

    public async Task<CareerSkillSpecializationEditorState?> PrepareCareerSkillSpecializationAsync(
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner before buying a specialization." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for specialization purchase." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before specialization purchase could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Specialization purchase requires a native XML dossier." });
                return null;
            }

            CareerSkillSpecializationEditorState editor =
                CareerSkillSpecializationEditorProjector.Project(
                    read.Value.Document.Content,
                    currentWorkspace.Value,
                    expectedContentRevision,
                    State.Preferences.CharacterSettingsCatalogJson,
                    _characterSourceDataResolver);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task<CharacterCareerSkillSpecializationQuote?> PrepareCareerSkillSpecializationQuoteAsync(
        CareerSkillSpecializationQuoteRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while specialization selection was open. Reopen it before review."
            });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(request.WorkspaceId, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for specialization review." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, request.WorkspaceId.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != request.ExpectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before specialization review." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Specialization review requires a native XML dossier." });
                return null;
            }

            CharacterCareerSkillSpecializationQuote quote =
                CareerSkillSpecializationEditorProjector.ProjectQuote(
                    read.Value.Document.Content,
                    request.WorkspaceId,
                    request.ExpectedContentRevision,
                    request.SkillIdentity,
                    request.Selection,
                    requestState.Preferences.CharacterSettingsCatalogJson,
                    _characterSourceDataResolver);
            Publish(State with { Error = null });
            return quote;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCareerSkillSpecializationAsync(CareerSkillSpecializationRequest request, CancellationToken ct)
        => await TryApplyCareerSkillSpecializationAsync(request, ct).ConfigureAwait(false);

    public async Task<bool> TryApplyCareerSkillSpecializationAsync(
        CareerSkillSpecializationRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        CharacterOverviewState requestState = State;
        if (requestState.WorkspaceId != request.WorkspaceId
            || requestState.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed while specialization review was open. Reopen it before saving."
            });
            return false;
        }

        string? settingsCatalogJson = requestState.Preferences.CharacterSettingsCatalogJson;
        bool committed = false;
        await ApplyWorkspaceXmlMutationAsync(
            request.WorkspaceId,
            request.ExpectedContentRevision,
            xml => WorkspaceXmlMutationCatalog.ApplyCareerSkillSpecialization(
                xml,
                request,
                settingsCatalogJson,
                _characterSourceDataResolver),
            ct,
            onCommitted: () => committed = true,
            expectedOwner: requestState.DisplayOwnerContext).ConfigureAwait(false);
        return committed;
    }

    public async Task<SustainedObjectsEditorState?> PrepareSustainedObjectsEditAsync(CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved runner before editing sustained effects." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for sustained-effect editing." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before sustained-effect editing could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Sustained-effect editing requires a native XML dossier." });
                return null;
            }

            SustainedObjectsEditorState editor = SustainedObjectsEditorProjector.Project(
                read.Value.Document.Content,
                currentWorkspace.Value,
                expectedContentRevision);
            Publish(State with { Error = null });
            return editor;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplySustainedObjectEditAsync(SustainedObjectEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while sustained effects were open. Reopen them before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplySustainedObjectEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyPsycheActiveEditAsync(PsycheActiveEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Psyche state was open. Reopen sustained effects before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyPsycheActiveEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyGearLocationAddAsync(GearLocationAddRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Add Gear Location was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearLocationAdd(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyWeaponLocationAddAsync(WeaponLocationAddRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Add Weapon Location was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyWeaponLocationAdd(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyVehicleLocationAddAsync(VehicleLocationAddRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Add Vehicle Location was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyVehicleLocationAdd(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyVehicleHomeNodeEditAsync(VehicleHomeNodeEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Vehicle Home Node was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyVehicleHomeNodeEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyArmorHomeNodeEditAsync(ArmorHomeNodeEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Armor Home Node was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyArmorHomeNodeEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyWeaponHomeNodeEditAsync(WeaponHomeNodeEditRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Weapon Home Node was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyWeaponHomeNodeEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyWeaponActiveCommlinkEditAsync(
        WeaponActiveCommlinkEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Weapon Active Commlink was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyWeaponActiveCommlinkEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyArmorActiveCommlinkEditAsync(
        ArmorActiveCommlinkEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Armor Active Commlink was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyArmorActiveCommlinkEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyGearActiveCommlinkEditAsync(
        GearActiveCommlinkEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Active Commlink was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearActiveCommlinkEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyCyberwareActiveCommlinkEditAsync(
        CyberwareActiveCommlinkEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Cyberware Active Commlink was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCyberwareActiveCommlinkEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyVehicleActiveCommlinkEditAsync(
        VehicleActiveCommlinkEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Vehicle Active Commlink was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyVehicleActiveCommlinkEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyPrototypeTranshumanEditAsync(
        PrototypeTranshumanEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Prototype Transhuman was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyPrototypeTranshumanEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyArmorDamageAdjustmentAsync(
        ArmorDamageAdjustmentRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Armor Condition was open. Reopen it before adjusting damage." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyArmorDamageAdjustment(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyArmorEquipmentEditAsync(
        ArmorEquipmentEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Armor Equipment was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyArmorEquipmentEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyWeaponAccessoryIncludedEditAsync(
        WeaponAccessoryIncludedEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Included in Weapon was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyWeaponAccessoryIncludedEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyCritterPowerCountEditAsync(
        CritterPowerCountEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Critter Power Count was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCritterPowerCountEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplySpiritFetteredEditAsync(
        SpiritFetteredEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Fettered/Pet was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplySpiritFetteredEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplySpiritNameChoiceEditAsync(
        SpiritNameChoiceEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Spirit/Sprite Metatype was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplySpiritNameChoiceEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyGearQuantityEditAsync(
        GearQuantityEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Gear Quantity was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyGearQuantityEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyLifestyleIncrementEditAsync(
        LifestyleIncrementEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Lifestyle intervals were open. Reopen them before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyLifestyleIncrementEdit(xml, request),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyQualityLevelEditAsync(
        QualityLevelEditRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Quality Level was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyQualityLevelEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task<CyberwareCommerceEditorState?> PrepareCyberwareCommerceEditAsync(
        Guid cyberwareId,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        long expectedContentRevision = State.ContentRevision;
        if (cyberwareId == Guid.Empty || currentWorkspace is null || expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Open a saved career runner and select stable Cyberware before commerce." });
            return null;
        }

        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client
                .GetWorkspaceAsync(currentWorkspace.Value, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null)
            {
                Publish(State with { Error = read.Error ?? "Dossier could not be read for Cyberware commerce." });
                return null;
            }
            if (!string.Equals(read.Value.Id.Value, currentWorkspace.Value.Value, StringComparison.Ordinal)
                || read.Value.ContentRevision != expectedContentRevision)
            {
                Publish(State with { Error = "The dossier changed before Cyberware commerce could begin." });
                return null;
            }
            if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                Publish(State with { Error = "Cyberware commerce requires a native XML dossier." });
                return null;
            }

            CharacterCyberwareSummary[] matches = new CharacterSectionService(_characterSourceDataResolver)
                .ParseCyberwares(read.Value.Document.Content)
                .Cyberwares
                .Where(candidate => Guid.TryParseExact(candidate.Guid, "D", out Guid parsed)
                    && parsed == cyberwareId)
                .ToArray();
            if (matches.Length != 1 || matches[0].CommerceSemantics is null)
            {
                Publish(State with { Error = "The selected stable Cyberware commerce state is unavailable." });
                return null;
            }

            Publish(State with { Error = null });
            return new CyberwareCommerceEditorState(
                currentWorkspace.Value,
                expectedContentRevision,
                cyberwareId,
                matches[0].Name,
                matches[0].CommerceSemantics!);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Publish(State with { Error = exception.Message });
            return null;
        }
    }

    public async Task ApplyCyberwareCommerceEditAsync(
        CyberwareCommerceRequest request,
        CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Cyberware Commerce was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyCyberwareCommerceEdit(
                xml,
                request,
                _characterSourceDataResolver),
            ct).ConfigureAwait(false);
    }

    public async Task ApplyLocationRenameAsync(LocationRenameRequest request, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ArgumentNullException.ThrowIfNull(request);
        if (State.WorkspaceId != request.WorkspaceId
            || State.ContentRevision != request.ExpectedContentRevision)
        {
            Publish(State with { Error = "This runner changed while Rename Location was open. Reopen it before saving." });
            return;
        }

        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyLocationRename(xml, request),
            ct).ConfigureAwait(false);
    }

    private async Task ApplyQuickAddAsync(WorkspaceQuickAddRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ApplyWorkspaceXmlMutationAsync(
            xml => WorkspaceXmlMutationCatalog.ApplyQuickAdd(xml, request),
            ct);
    }

    private Task ApplyWorkspaceXmlMutationAsync(
        Func<string, string> mutateXml,
        CancellationToken ct,
        OwnerContextStamp? expectedOwner = null,
        Action? onDispatch = null,
        WorkspaceWizardAction? typedAction = null)
    {
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        if (currentWorkspace is null)
        {
            Publish(State with { Error = "No dossier loaded." });
            return Task.CompletedTask;
        }

        long expectedContentRevision = State.ContentRevision;
        if (expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Dossier revision is unavailable. Reload before editing." });
            return Task.CompletedTask;
        }

        return ApplyWorkspaceXmlMutationAsync(
            currentWorkspace.Value,
            expectedContentRevision,
            mutateXml,
            ct,
            expectedOwner: expectedOwner,
            onDispatch: onDispatch,
            typedAction: typedAction);
    }

    private async Task ApplyWorkspaceXmlMutationAsync(
        CharacterWorkspaceId expectedWorkspaceId,
        long expectedContentRevision,
        Func<string, string> mutateXml,
        CancellationToken ct,
        Action? onCommitted = null,
        OwnerContextStamp? expectedOwner = null,
        Action? onDispatch = null,
        Action<CommandResult<WorkspaceRevisionReceipt>>? observeCanonical = null,
        string? requiredRulesetId = null,
        Func<WorkspaceDocument, bool>? observeReplacement = null,
        WorkspaceWizardAction? typedAction = null,
        ConditionReviewRead? conditionReview = null)
    {
        ArgumentNullException.ThrowIfNull(mutateXml);
        CharacterOverviewState originalState = State;
        if (string.IsNullOrWhiteSpace(expectedWorkspaceId.Value))
        {
            Publish(State with { Error = "Dossier identity is unavailable. Reload before editing." });
            return;
        }
        if (expectedContentRevision <= 0)
        {
            Publish(State with { Error = "Dossier revision is unavailable. Reload before editing." });
            return;
        }

        CharacterWorkspaceId? activeWorkspace = ResolveCurrentWorkspaceId();
        if (activeWorkspace is null
            || !string.Equals(
                activeWorkspace.Value.Value,
                expectedWorkspaceId.Value,
                StringComparison.Ordinal)
            || State.ContentRevision != expectedContentRevision)
        {
            Publish(State with
            {
                Error = "This runner changed before the XML edit could begin. Reopen the editor before saving."
            });
            return;
        }

        string? returnTabId = State.ActiveTabId;
        string? returnActionId = State.ActiveActionId;
        string? returnSectionId = State.ActiveSectionId;
        long displayGeneration = CaptureDisplayGeneration();
        WorkspaceDocument? committedDocument = null;
        IWorkspaceRecoveryCaptureIntent? postCommitCaptureIntent = null;
        WorkspaceOperationExecution<CommandResult<WorkspaceRevisionReceipt>> execution;
        OwnerContextStamp? originalOwner = expectedOwner ?? originalState.DisplayOwnerContext;
        try
        {
            IOwnerBoundWorkspaceMutationClient? boundClient = _client as IOwnerBoundWorkspaceMutationClient;
            if (expectedOwner.HasValue && boundClient is null)
            {
                Publish(State with { Error = "This client does not support owner-bound local mutation dispatch." });
                return;
            }
            // Reuse the authority issued by the actual display read. Neither
            // a click nor a caller's pre-intent wait may recapture Current to
            // authorize an old view after an owner A -> B -> A transition.
            if (boundClient is not null
                && (originalOwner is not { IsValid: true }
                    || originalOwner != State.DisplayOwnerContext))
            {
                Publish(State with { Error = "The displayed runner has no matching owner-bound read. Reload before editing." });
                return;
            }
            if (HasAuthoritativeRecoveryLoader)
            {
                long anticipatedContentRevision = checked(expectedContentRevision + 1);
                RecoveryPayloads(originalOwner).TryBeginCaptureIntent(
                    expectedWorkspaceId,
                    anticipatedContentRevision,
                    out postCommitCaptureIntent);
            }

            execution = await _workspaceOperationCoordinator.RunCurrentAsync(
                expectedWorkspaceId,
                async token =>
                {
                    // Only a typed correction can consume the monitor's final checked document.
                    // Core still admits the live source and revision at preview and commit, and
                    // the caller independently verifies the saved checkpoint after dispatch.
                    if (conditionReview is not null)
                    {
                        token.ThrowIfCancellationRequested();
                        if (typedAction is not WorkspaceConditionCorrection || boundClient is null
                            || originalOwner != conditionReview.Owner
                            || !IsOriginalPersistenceOwnerCurrent(conditionReview.Owner)
                            || !IsDisplayGenerationCurrent(conditionReview.Generation)
                            || State.WorkspaceId != expectedWorkspaceId || State.ContentRevision != expectedContentRevision
                            || State.DisplayOwnerContext != conditionReview.Owner)
                            return new CommandResult<WorkspaceRevisionReceipt>(false, null, "Reopen the runner before correcting condition damage.",
                                WorkspaceOperationOutcome.Conflict);
                    }
                    CommandResult<WorkspaceDocumentSnapshot> read = conditionReview?.Document ?? await (boundClient is null
                        ? _client.GetWorkspaceAsync(expectedWorkspaceId, token)
                        : boundClient.GetWorkspaceAsync(
                            originalOwner ?? throw new InvalidOperationException("Owner authority was not captured."),
                            expectedWorkspaceId, token)).ConfigureAwait(false);
                    if (!read.Success || read.Value is null)
                    {
                        return new CommandResult<WorkspaceRevisionReceipt>(
                            false,
                            null,
                            read.Error ?? "Dossier could not be read for editing.",
                            read.Outcome);
                    }

                    if (!string.Equals(
                            read.Value.Id.Value,
                            expectedWorkspaceId.Value,
                            StringComparison.Ordinal))
                    {
                        return new CommandResult<WorkspaceRevisionReceipt>(
                            false,
                            null,
                            "Dossier read returned a different workspace than the requested edit target.",
                            WorkspaceOperationOutcome.Corrupt);
                    }

                    if (read.Value.ContentRevision != expectedContentRevision)
                    {
                        return new CommandResult<WorkspaceRevisionReceipt>(
                            false,
                            null,
                            "The dossier changed before the edit could be applied.",
                            WorkspaceOperationOutcome.Conflict);
                    }

                    if (read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
                    {
                        return new CommandResult<WorkspaceRevisionReceipt>(
                            false,
                            null,
                            "This edit requires a native XML dossier.",
                            WorkspaceOperationOutcome.Corrupt);
                    }

                    if (conditionReview is not null && (read.Outcome != WorkspaceOperationOutcome.Success
                        || read.Value.SavedRevision != expectedContentRevision))
                        return new CommandResult<WorkspaceRevisionReceipt>(false, null,
                            "Reopen a saved runner before correcting condition damage.", WorkspaceOperationOutcome.Unavailable);

                    if (requiredRulesetId is not null
                        && !string.Equals(read.Value.Document.RulesetId, requiredRulesetId, StringComparison.Ordinal))
                    {
                        return new CommandResult<WorkspaceRevisionReceipt>(false, null,
                            "This advancement action supports SR5 only. The runner's edition requires its own Core advancement operation.",
                            WorkspaceOperationOutcome.Conflict);
                    }

                    if (typedAction is not null)
                {
                    var typed = await TryApplyTypedWizardMutationAsync(typedAction, originalOwner,
                        expectedWorkspaceId, expectedContentRevision, onDispatch, token).ConfigureAwait(false);
                    if (typed.Result is { } result)
                    {
                        committedDocument = typed.Document;
                        observeCanonical?.Invoke(result);
                        return result;
                    }
                }

                    if (conditionReview is not null)
                        return new CommandResult<WorkspaceRevisionReceipt>(false, null,
                            "Typed condition correction is unavailable. Reopen before editing.", WorkspaceOperationOutcome.Unavailable);
                    string mutatedXml = mutateXml(read.Value.Document.Content);
                    WorkspaceDocument replacement = read.Value.Document with
                    {
                        State = read.Value.Document.State with { Payload = mutatedXml }
                    };
                    committedDocument = replacement;
                    // The replacement must be durably recorded BEFORE the dispatch: if the
                    // recovery store refuses, the intended bytes would be unattributable
                    // after a restart. Abort with a definite pre-dispatch refusal; zero
                    // mutation calls follow.
                    if (observeReplacement is { } observer && !observer(replacement))
                    {
                        return new CommandResult<WorkspaceRevisionReceipt>(
                            false,
                            null,
                            CareerRewardRecoveryMessages.PreDispatchRecoveryRefusal,
                            WorkspaceOperationOutcome.Conflict);
                    }
                    if (typedAction is not null && boundClient is null)
                {
                    WizardMutationDispatched = true;
                    LastWizardMutationResult = null;
                }
                CommandResult<WorkspaceRevisionReceipt> replacementResult = await (boundClient is null
                        ? _client.ReplaceWorkspaceDocumentAsync(
                            expectedWorkspaceId, expectedContentRevision, replacement, token)
                        : boundClient.ReplaceWorkspaceDocumentAsync(
                            originalOwner ?? throw new InvalidOperationException("Owner authority was not captured."),
                            expectedWorkspaceId, expectedContentRevision, replacement,
                            () =>
                        {
                            if (typedAction is not null)
                            {
                                WizardMutationDispatched = true;
                                LastWizardMutationResult = null;
                            }
                            onDispatch?.Invoke();
                        },
                        token)).ConfigureAwait(false);
                    observeCanonical?.Invoke(replacementResult);
                    return replacementResult;
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            postCommitCaptureIntent?.Dispose();
            if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
                AbandonOriginalPersistenceView(displayGeneration, originalState, committed: false);
            else TryPublishDisplayTransition(displayGeneration, State with { Error = ex.Message }, originalState);
            return;
        }

        if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
        {
            postCommitCaptureIntent?.Dispose();
            AbandonOriginalPersistenceView(displayGeneration, originalState,
                execution.HasValue && execution.Value.Success);
            return;
        }

        if (!execution.CanPublish)
        {
            if (execution.HasValue
                && execution.Value is { Success: true, Value: not null } staleResult
                && committedDocument is not null
                && HasAuthoritativeRecoveryLoader)
            {
                using var stalePostCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
                bool staleRecoveryCaptured = await TryCaptureRecoveryPayloadAsync(
                    expectedWorkspaceId,
                    staleResult.Value.ContentRevision,
                    stalePostCommitBudget.Token,
                    postCommitCaptureIntent,
                    committedDocument, originalOwner).ConfigureAwait(false);
                if (!staleRecoveryCaptured)
                {
                    GateStalePostCommitRecovery(
                        originalOwner,
                        expectedWorkspaceId,
                        staleResult.Value.ContentRevision,
                        "stale postcommit XML recovery",
                        "The edit committed after its view was superseded, but exact recovery validation failed. Review this runner before closing it.");
                }
                postCommitCaptureIntent = null;
            }

            postCommitCaptureIntent?.Dispose();
            return;
        }

        CommandResult<WorkspaceRevisionReceipt> replaced = execution.Value;
        if (!replaced.Success || replaced.Value is null)
        {
            postCommitCaptureIntent?.Dispose();
            WorkspaceSessionState failedSession = replaced.Outcome == WorkspaceOperationOutcome.Conflict
                ? SetOriginalSessionConflict(originalOwner,
                    expectedWorkspaceId,
                    new WorkspaceConflictState(
                        "XML edit",
                        expectedContentRevision,
                        ActualContentRevision: null,
                        replaced.Error ?? "The dossier changed before the edit could be applied."))
                : _workspaceSessionPresenter.State;
            Publish(State with
            {
                IsBusy = false,
                Error = replaced.Error,
                Notice = replaced.Outcome == WorkspaceOperationOutcome.Conflict
                    ? "Edit stopped because a newer dossier revision won. No overwrite or retry was attempted."
                    : State.Notice,
                Session = failedSession,
                OpenWorkspaces = failedSession.OpenWorkspaces
            });
            return;
        }

        if (committedDocument is null)
        {
            postCommitCaptureIntent?.Dispose();
            Publish(State with
            {
                IsBusy = false,
                Error = null,
                Notice = "The edit committed, but its exact postcommit document is unavailable. Keep this runner open for review."
            });
            return;
        }

        onCommitted?.Invoke();

        using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
        bool recoveryCaptured = !HasAuthoritativeRecoveryLoader;
        if (!recoveryCaptured)
        {
            recoveryCaptured = await TryCaptureRecoveryPayloadAsync(
                expectedWorkspaceId,
                replaced.Value.ContentRevision,
                postCommitBudget.Token,
                postCommitCaptureIntent,
                committedDocument, originalOwner).ConfigureAwait(false);
            postCommitCaptureIntent = null;
        }

        if (!IsDisplayGenerationCurrent(displayGeneration)) return;
        if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: true);
            return;
        }
        WorkspaceSessionState session = SetOriginalSessionRevisions(originalOwner,
            expectedWorkspaceId,
            replaced.Value.ContentRevision,
            replaced.Value.SavedRevision);
        CharacterOverviewState revisionState = State with
        {
            Session = session,
            OpenWorkspaces = session.OpenWorkspaces,
            Error = null
        };
        bool viewCaptureFailed = false;
        try
        {
            _workspaceOverviewLifecycleCoordinator.CaptureCurrentWorkspaceView(revisionState);
        }
        catch
        {
            viewCaptureFailed = true;
        }
        WorkspaceOverviewLifecycleResult? reloaded = null;
        try
        {
            reloaded = originalOwner is { } retained && _workspaceOverviewLifecycleCoordinator is IOwnerBoundWorkspaceOverviewLifecycleCoordinator boundLifecycle
                ? await boundLifecycle.LoadAsync(revisionState, retained, expectedWorkspaceId, postCommitBudget.Token)
                : originalOwner is null
                    ? await _workspaceOverviewLifecycleCoordinator.LoadAsync(revisionState, expectedWorkspaceId, postCommitBudget.Token)
                    : throw new InvalidOperationException("Original-owner postcommit refresh is unavailable.");
        }
        catch
        {
            // The durable mutation and exact recovery capture are retained;
            // bounded overview projection failure is review-gated below.
        }

        if (!IsDisplayGenerationCurrent(displayGeneration)) return;
        if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: true);
            return;
        }
        if (!recoveryCaptured || reloaded is null || !reloaded.CanPublish)
        {
            WorkspaceSessionState reviewSession = SetOriginalSessionConflict(originalOwner,
                expectedWorkspaceId,
                new WorkspaceConflictState(
                    "postcommit XML refresh",
                    replaced.Value.ContentRevision,
                    replaced.Value.ContentRevision,
                    recoveryCaptured
                        ? "The edit committed and its exact recovery copy is secured, but the refreshed view needs review."
                        : "The edit committed, but exact recovery validation needs review before this runner can close."));
            PublishPostCommitState(revisionState with
            {
                IsBusy = false,
                Error = null,
                Notice = recoveryCaptured
                    ? "Edit committed. Exact postcommit recovery is secured; keep this runner open while the refreshed view is reviewed."
                    : "Edit committed, but exact postcommit recovery is review-gated. Keep this runner open.",
                Session = reviewSession,
                OpenWorkspaces = reviewSession.OpenWorkspaces,
                DisplayOwnerContext = null
            }, displayGeneration);
            return;
        }

        if (!PublishPostCommitState(reloaded.State, displayGeneration)) return;
        if (viewCaptureFailed)
        {
            PublishPostCommitWarning(
                "The edit committed, but the local workspace view could not be retained; it will refresh on the next interaction.");
        }

        if (!string.IsNullOrWhiteSpace(returnSectionId)
            && !string.Equals(returnSectionId, "summary", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(returnSectionId, "validate", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await LoadSectionAsync(
                    returnSectionId,
                    returnTabId,
                    returnActionId,
                    postCommitBudget.Token);
            }
            catch
            {
                WorkspaceSessionState reviewSession = SetOriginalSessionConflict(originalOwner,
                    expectedWorkspaceId,
                    new WorkspaceConflictState(
                        "postcommit section refresh",
                        replaced.Value.ContentRevision,
                        replaced.Value.ContentRevision,
                        "The edit and exact recovery copy committed, but the requested section needs review."));
                PublishPostCommitState(State with
                {
                    IsBusy = false,
                    Error = null,
                    Notice = "Edit committed and exact recovery is secured, but the requested section refresh is review-gated.",
                    Session = reviewSession,
                    OpenWorkspaces = reviewSession.OpenWorkspaces
                });
            }
        }
    }

    private WorkspaceSessionState SetOriginalSessionRevisions(OwnerContextStamp? originalOwner,
        CharacterWorkspaceId workspaceId, long contentRevision, long savedRevision)
        => originalOwner is { } original
            ? _workspaceSessionPresenter.SetRevisions(original, workspaceId, contentRevision, savedRevision)
            : _workspaceSessionPresenter.SetRevisions(workspaceId, contentRevision, savedRevision);

    private WorkspaceSessionState SetOriginalSessionConflict(OwnerContextStamp? originalOwner,
        CharacterWorkspaceId workspaceId, WorkspaceConflictState conflict)
        => originalOwner is { } original
            ? _workspaceSessionPresenter.SetConflictState(original, workspaceId, conflict)
            : _workspaceSessionPresenter.SetConflictState(workspaceId, conflict);
}
