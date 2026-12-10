using System.Security.Cryptography;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Chummer.Presentation;

namespace Chummer.Desktop.Runtime;

/// <summary>Schedules a read-only restore review on the host's existing owner-bound read queue.</summary>
public interface IQueuedRuleEnvironmentReviewOwner
{
    IWorkspaceRuleEnvironmentReview ReadRuleEnvironmentReview(OwnerContextStamp owner,
        Func<IWorkspaceRuleEnvironmentReview> read, CancellationToken cancellationToken);
}

/// <summary>Queues existing Core export/admission operations; never grants custody-only play.</summary>
public sealed class WorkspaceRuleEnvironmentClient(IWorkspaceStore store, IOwnerContextAccessor owners,
    ICharacterSourceDataResolver sources, ICharacterFileQueries queries) : IOwnerBoundWorkspaceRuleEnvironmentClient, IOwnerBoundWorkspaceRuleEnvironmentResumeClient
{
    private static readonly System.Diagnostics.ActivitySource PortableReviewTimings1810 = new("Chummer.Workspaces.PortableReview");
    private readonly InProcessChummerClient.SerializedBackgroundExecutor _operations = new();
    private readonly FileWorkspaceStore? _file = store as FileWorkspaceStore;
    private readonly WorkspacePrivateRuleSourceClosureRestoreService? _restore = store is FileWorkspaceStore files
        ? new(files, owners, queries) : null;

    public WorkspaceRuleEnvironmentClient(IWorkspaceStore store, IOwnerContextAccessor owners,
        ICharacterSourceDataResolver sources, ICharacterFileQueries queries, TimeProvider reviewClock)
        : this(store, owners, sources, queries)
        => _restore = store is FileWorkspaceStore files ? new(files, owners, queries, reviewClock) : null;

    public Task<WorkspaceRuleEnvironmentExport> ExportAsync(OwnerContextStamp owner, CharacterWorkspaceId id, CancellationToken ct)
        => _operations.Execute(() =>
        {
            if (_file is null) throw new NotSupportedException("The local store cannot retain a private rule environment.");
            using var exported = new WorkspaceRoamingRuleEnvironmentBridge(_file, owners, sources, queries)
                .Export(owner, id, ct);
            return new WorkspaceRuleEnvironmentExport(exported.Snapshot.RuleEnvironment,
                exported.Continuation, exported.Bytes.ToArray());
        }, ct);

    // Diagnostic overlay only; calls disappear unless Root enables this symbol.
    [System.Diagnostics.Conditional("CHUMMER_NATIVE_RULE_UPDATE_TIMING3120")]
    private static void TraceReviewStage3120(string stage)
    {
        try
        {
            foreach (System.Diagnostics.TraceListener listener in System.Diagnostics.Trace.Listeners)
                listener.WriteLine(stage, "Chummer.RuleUpdate3120");
        }
        catch (Exception)
        {
            // Observation must never prevent lease release or change a Core result.
            // Missing markers leave diagnosis incomplete; they are never a PASS.
        }
    }

    public async Task<IWorkspaceRuleEnvironmentReview> ReviewAsync(OwnerContextStamp owner, ReadOnlyMemory<byte> bytes,
        WorkspaceRuleEnvironmentTransfer transfer, CancellationToken ct)
    {
        using var timing = PortableReviewTimings1810.StartActivity("portable-runtime-review");
        if (_restore is null) throw new NotSupportedException("The local store cannot adopt a private rule environment.");
        if (!transfer.IsValid(owner.Owner.NormalizedValue, transfer.Binding.WorkspaceId.Value, transfer.Binding.ContinuationDigest)
            || !transfer.MatchesBytes(bytes.Span)) throw new InvalidDataException("The selected rule environment is incomplete or changed.");
        TraceReviewStage3120("review.bytes-capture3120");
        byte[] captured = bytes.ToArray();
        TraceReviewStage3120("review.bytes-captured3120");
        try
        {
            TraceReviewStage3120("review.queue-submit3120");
            return await _operations.Execute<IWorkspaceRuleEnvironmentReview>(() =>
            {
                using var executionTiming = PortableReviewTimings1810.StartActivity("portable-runtime-execute");
                return owners is IQueuedRuleEnvironmentReviewOwner scheduled
                    ? scheduled.ReadRuleEnvironmentReview(owner, PrepareReview, ct)
                    : PrepareReview();
            }, ct).ConfigureAwait(false);

            IWorkspaceRuleEnvironmentReview PrepareReview()
            {
                using var prepareTiming = PortableReviewTimings1810.StartActivity("portable-runtime-prepare");
                TraceReviewStage3120("review.queue-admitted3120");
                TraceReviewStage3120("review.restore-admission3120");
                var review = _restore.ReviewWithPreview(owner, captured, transfer.Binding, ct);
                TraceReviewStage3120("review.restore-admission-return3120");
                try
                {
                    var expected = review.PreviewContinuation
                        ?? throw new InvalidDataException("The selected continuation is unavailable.");
                    var environment = review.PreviewCurrentEnvironment
                        ?? throw new InvalidDataException("Current rule environment is required.");
                    var summary = review.PreviewCharacter;
                    if (review.Result.Blockers?.Contains("private-closure-common-base-unproven") == true)
                    {
                        review.Dispose();
                        TraceReviewStage3120("review.update-admission3120");
                        review = _restore.ReviewUpdate(owner, captured, transfer.Binding, sources, ct);
                        TraceReviewStage3120("review.update-admission-return3120");
                    }
                    TraceReviewStage3120("review.export-continuation3120");
                    var result = new Review(this, owner, review.ProposedTransfer ?? transfer,
                        review.ProposedContinuation ?? expected, review, environment, summary);
                    TraceReviewStage3120("review.export-continuation-return3120");
                    return result;
                }
                catch { review.Dispose(); throw; }
            }
        }
        finally { CryptographicOperations.ZeroMemory(captured); }
    }

    public Task<IReadOnlyList<WorkspaceRuleUpdateAlternative>> ListUpdateAlternativesAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, CancellationToken ct)
        => _operations.Execute(() => _restore?.ListUpdateAlternatives(owner, id)
            ?? throw new NotSupportedException(), ct);

    public Task<WorkspaceRuleUpdatePreview> InspectUpdateAlternativeAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, CancellationToken ct)
        => _operations.Execute(() =>
        {
            using var review = _restore?.ReviewUpdateAlternative(owner, id, operationId, sources, ct)
                ?? throw new NotSupportedException();
            return review.UpdatePreview
                ?? throw new InvalidDataException("The retained branch cannot be evaluated with its original rules.");
        }, ct);

    public Task<IWorkspaceRuleEnvironmentReview> ReviewUpdateAlternativeAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, CancellationToken ct)
        => _operations.Execute<IWorkspaceRuleEnvironmentReview>(() =>
        {
            var review = _restore?.ReviewUpdateAlternative(owner, id, operationId, sources, ct)
                ?? throw new NotSupportedException();
            try
            {
                if (review.ProposedTransfer is not { } transfer || review.ProposedContinuation is not { } expected)
                    throw new InvalidDataException("The saved branch cannot be restored against the current runner. Review it again.");
                return new Review(this, owner, transfer, expected, review);
            }
            catch { review.Dispose(); throw; }
        }, ct);

    public Task<WorkspaceContinuationRestoreResult> ConfirmAsync(OwnerContextStamp owner,
        IWorkspaceRuleEnvironmentReview review, bool explicitlyConfirmed, CancellationToken ct)
        => _restore is not null && review is Review issued && ReferenceEquals(issued.Issuer, this) && issued.OwnerContext == owner
            ? _operations.Execute(() => _restore.ConfirmPortableReview(issued.Core, explicitlyConfirmed, ct), ct)
            : Task.FromResult(new WorkspaceContinuationRestoreResult(WorkspaceContinuationRestoreOutcome.ReviewConsumed));

    public Task<WorkspaceContinuationRestoreResult> ReadCompletedPortableImportAsync(OwnerContextStamp owner,
        WorkspaceRuleEnvironmentTransfer original, Guid operationId, string admissionDigest, CancellationToken ct)
        => _operations.Execute(() => _restore?.ReadCompletedPortableImport(owner, original, operationId, admissionDigest)
            ?? new WorkspaceContinuationRestoreResult(WorkspaceContinuationRestoreOutcome.Unavailable), ct);

    public async Task<WorkspaceContinuationRestoreResult> RecoverAsync(OwnerContextStamp owner, CharacterWorkspaceId id,
        Guid operationId, string admissionDigest, CancellationToken ct)
    {
        using var queuePhase = RecoveryPhaseMeasurement.Begin(RecoveryPhase.ReceiptQueue);
        return await _operations.Execute(() =>
        {
            queuePhase?.Returned();
            using var corePhase = RecoveryPhaseMeasurement.Begin(RecoveryPhase.ReceiptCore);
            var result = _restore?.Recover(owner, id, operationId, admissionDigest)
                ?? new WorkspaceContinuationRestoreResult(WorkspaceContinuationRestoreOutcome.Unavailable,
                    Blockers: ["current-rule-environment-local-store-unavailable"]);
            corePhase?.Returned();
            return result;
        }, ct).ConfigureAwait(false);
    }

    public async Task<WorkspaceContinuationRestoreResult> ResumeOriginalMissingTargetAsync(OwnerContextStamp owner,
        CharacterWorkspaceId id, Guid operationId, string admissionDigest, string closureDigest,
        OwnerContextStamp originalOwner, CancellationToken ct)
    {
        using var queuePhase = RecoveryPhaseMeasurement.Begin(RecoveryPhase.ResumeQueue);
        return await _operations.Execute(() =>
        {
            queuePhase?.Returned();
            using var corePhase = RecoveryPhaseMeasurement.Begin(RecoveryPhase.ResumeCore);
            var result = _restore?.ResumeOriginalMissingTarget(owner, id, operationId,
                    admissionDigest, closureDigest, originalOwner, ct)
                ?? new WorkspaceContinuationRestoreResult(WorkspaceContinuationRestoreOutcome.Unavailable,
                    Blockers: ["current-rule-environment-local-store-unavailable"]);
            corePhase?.Returned();
            return result;
        }, ct).ConfigureAwait(false);
    }

    private sealed class Review(WorkspaceRuleEnvironmentClient issuer, OwnerContextStamp owner,
        WorkspaceRuleEnvironmentTransfer transfer, WorkspaceContinuationExport expected,
        WorkspacePrivateRuleSourceClosureRestoreReview core, WorkspaceCurrentRuleEnvironmentBinding? environment = null,
        Chummer.Contracts.Characters.CharacterFileSummary? summary = null) : IWorkspaceRuleEnvironmentReview
    {
        internal WorkspaceRuleEnvironmentClient Issuer { get; } = issuer;
        internal WorkspacePrivateRuleSourceClosureRestoreReview Core { get; } = core;
        public OwnerContextStamp OwnerContext => owner;
        public CharacterWorkspaceId? WorkspaceId => transfer.Binding.WorkspaceId;
        public Guid OperationId => core.OperationId;
        public string? AdmissionDigest => core.AdmissionDigest;
        public string? SnapshotDigest => transfer.Binding.ContinuationDigest;
        public DateTimeOffset ExpiresAtUtc => core.ExpiresAtUtc;
        public WorkspaceContinuationRestoreResult Result => core.Result;
        public WorkspaceRuleUpdatePreview? UpdatePreview => core.UpdatePreview;
        public WorkspaceCurrentRuleEnvironmentBinding? CurrentEnvironment => environment;
        public Chummer.Contracts.Characters.CharacterFileSummary? Character => summary;
        public WorkspaceContinuationExport Expected => expected;
        public WorkspaceRuleEnvironmentTransfer Transfer => transfer;
        public void Dispose() => core.Dispose();
    }
}
