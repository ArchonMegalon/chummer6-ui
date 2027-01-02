using Chummer.Contracts.Session;

namespace Chummer.Presentation.Overview;

public enum Sr5LocalPlayProjectionFailureKind { Conflict, Validation, Unavailable, Unknown }

// Display-only evidence from one failed projection, never authority to retry.
// External messages and unrecognized codes cannot enter this model.
public sealed record Sr5LocalPlayProjectionFailure
{
    public Sr5LocalPlayProjectionFailureKind Kind { get; }
    public string Code { get; }
    public string Message { get; }
    public string AutomationId => "sr5-local-play-projection-failure-" + Kind.ToString().ToLowerInvariant() + "-" + Code;

    private Sr5LocalPlayProjectionFailure(Sr5LocalPlayProjectionFailureKind kind, string code, string message)
        => (Kind, Code, Message) = (kind, code, message);

    public static Sr5LocalPlayProjectionFailure From(SessionPlayFailure failure)
    {
        var kind = failure.Kind switch
        {
            "conflict" => Sr5LocalPlayProjectionFailureKind.Conflict,
            "validation" => Sr5LocalPlayProjectionFailureKind.Validation,
            "unavailable" => Sr5LocalPlayProjectionFailureKind.Unavailable,
            _ => Sr5LocalPlayProjectionFailureKind.Unknown
        };
        // Explicit wire-code allowlist keeps first-read causes distinguishable
        // without exposing IDs, arbitrary blocker text or exception messages.
        string? guidance = failure.Code switch
        {
            "session-owner-lease-changed" or "resolved-owner-character-edition-mismatch"
                => "Runner ownership could not be verified. Reopen this runner from the roster before reviewing Edge. No action was sent.",
            "selected-runtime-differs-from-character-runtime" or "canonical-base-or-runtime-changed"
                or "session-imported-current-observation-changed" or "authority-digest-invalid"
                => "The runner's saved rules and current Play authority do not match. Open Career and check the selected rules, then reopen Local play. History was not replaced.",
            "session-initial-source-capture-expired"
                => "Preparing the runner's saved rules exceeded its review window. Choose Reload current local play for a new rules check, then review Edge again. No action was sent.",
            "session-initial-source-capture-recovery-required" or "session-initial-source-capture-proof-missing"
                => "Saving the runner's rule sources needs recovery. Open Career to reconcile the saved source state before reopening Local play. No Edge request was sent.",
            "session-initial-source-capture-conflict" or "session-initial-source-capture-readback-changed"
                or "session-initial-save-changed"
                => "The saved runner changed while its rule sources were being prepared. Reopen the runner from the roster, then review current Local play. No action was sent.",
            "session-initial-source-capture-canceled" or "session-initial-source-capture-review-consumed"
                or "session-initial-source-capture-already-current" or "session-initial-source-capture-recovered"
                or "session-initial-source-capture-not-applied"
                => "The runner's source review was interrupted. Reopen the runner from the roster, then start a new Local play review. No action was sent.",
            "session-initial-source-capture-unavailable" or "session-initial-source-capture-rejected"
                or "session-initial-retained-source-required" or "session-initial-native-source-unavailable"
                or "session-current-source-store-unavailable" or "session-current-source-admission-unavailable"
                or "session-current-source-resolution-unavailable" or "session-imported-current-context-unavailable"
                or "session-imported-current-context-changed" or "session-imported-retained-resolution-unavailable"
                or "effective-runtime-unavailable"
                => "The runner's saved rule sources could not be verified. Open Career and check its saved rules before reopening Local play. No action was sent.",
            "session-initial-clean-save-required" or "session-initial-saved-source-required"
                or "session-initial-current-record-required" or "session-initial-native-history-required"
                or "session-initial-native-finalization-required" or "session-initial-career-required"
                or "session-initial-saved-damage-required" or "session-initial-pending-workspace-operation"
                or "owner-workspace-unavailable" or "sr5-career-required" or "edition-not-supported"
                => "Local play needs a verified saved Career runner. Open Career, finish or recover the pending save, then reopen Local play. No action was sent.",
            "condition-transfer-requires-original-recovery" when kind == Sr5LocalPlayProjectionFailureKind.Unavailable
                => "A previous Play save is unconfirmed. Check the original save result in Play changes and recovery. Do not save those changes again.",
            "pending-operation-requires-recovery"
                => "A saved Play request needs recovery. Recover the original request before reviewing another action.",
            "session-initial-condition-counters-missing"
                => "Saved Physical or Stun damage is missing. In Windows, review and save both damage tracks on the original runner, then export it again and import the new file here. Other Career tools remain available where supported. No action was sent.",
            "canonical-condition-metadata-changed" or "condition-initial-binding-changed"
                or "condition-initial-rules-changed" or "condition-initial-trackers-changed"
                or "condition-initial-authority-invalid" or "condition-retained-source-required"
                or "condition-derived-authority-required" or "condition-body-monitor-required"
                or "condition-monitor-outside-supported-track" or "condition-unsupported-or-ambiguous-track"
                or "condition-damage-invalid" or "uninjured-derived-authority-unavailable"
                => "The runner's saved damage and Play condition sources could not be verified. Open Career and review saved Physical and Stun damage before reopening Local play. No action was sent.",
            "journal-io-recover-original-operation"
                => "Local play storage is busy or unavailable. When the current load finishes, choose Reload current local play. Recover any saved original request before another action.",
            "journal-origin-missing" or "journal-already-created" or "journal-record-already-exists"
                or "journal-record-corrupt" or "journal-scope-mismatch"
                or "journal-sequence-gap" or "journal-intent-divergence" or "journal-result-divergence"
                or "journal-pending-predecessor" or "journal-snapshot-divergence" or "durable-replay-divergence"
                => "Local play history could not be verified. Reopen the runner and recover its saved original request before reviewing Edge. History was not replaced.",
            "invalid-or-unavailable-session-source" or "ambiguous-source-field" or "missing-source-field"
                or "invalid-source-field" or "invalid-source-integer" or "invalid-source-boolean"
                => "Core could not validate the runner's Play sources. Open Career and check its saved rules before reopening Local play. No action was sent.",
            _ => null
        };
        return new(kind, guidance is null ? "unrecognized" : failure.Code, guidance
            ?? "Core could not verify current Local play. Reopen the runner and review its saved rules and history before choosing another action. No action was sent.");
    }
}
