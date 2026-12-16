using System.Collections.Concurrent;
using System.Net.Mime;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chummer.Hub.Registry.Contracts.InstallLinking;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;

namespace Chummer.Desktop.Runtime;

public sealed record DesktopInstallLinkingStartupContext(
    DesktopInstallLinkingState State,
    DesktopInstallClaimResult? ClaimResult,
    string? StartupClaimCode,
    bool ShouldPrompt,
    string PromptReason);

public sealed record DesktopInstallClaimResult(
    bool Succeeded,
    bool AlreadyClaimed,
    string Message,
    DesktopInstallLinkingState State);

/// <summary>
/// Outcome of a signed "is this install already linked?" check against the Hub.
/// Recovered: the Hub reported the installation linked and the grant was adopted.
/// AlreadyLinked: the local state was already claimed before the check.
/// NotLinked: the Hub answered authoritatively that this installation is not
/// linked - the caller should offer the fallback claim-code portal.
/// </summary>
public sealed record DesktopInstallRecoveryResult(
    bool Recovered,
    bool AlreadyLinked,
    string Message,
    DesktopInstallLinkingState State,
    bool NotLinked);

public sealed record DesktopStartupAccountLaunchRequest(
    string? Ticket,
    string? Kind,
    string? ResourceId);

public sealed record DesktopStartupAccountLaunchResult(
    string Kind,
    string ResourceId,
    string Source);

/// <summary>
/// Projection of the remote browser-callback recovery state. Distinguishes an
/// operation that is actively being recovered (its proof is still inside the
/// reuse window) from one the runtime has deliberately stopped (the proof
/// expired while its outcome remained unknown) and from a conclusive terminal
/// rejection. The UI must present these differently: "checking the previous
/// approval" is only true while the recovery is actually running.
/// </summary>
public enum DesktopRemoteCallbackRecoveryProjection
{
    /// <summary>No retained approval is held; nothing to recover.</summary>
    None,

    /// <summary>The retained approval is being recovered; its proof is still replayable.</summary>
    Running,

    /// <summary>
    /// The retained approval's proof aged out while its outcome was unknown, but
    /// the runtime's poll worker is still registered for this installation, so
    /// an admitted HTTP request may still complete. The UI must keep observing
    /// the actual operation instead of declaring recovery stopped.
    /// </summary>
    InFlight,

    /// <summary>The retained approval's proof expired while its outcome was unknown; automatic recovery has stopped and must not be described as running.</summary>
    Stopped,

    /// <summary>The retained approval reached a conclusive terminal rejection/revocation.</summary>
    Terminal,

    /// <summary>The installation is already linked.</summary>
    Linked
}


public sealed record DesktopInstallLinkingState(
    string InstallationId,
    string HeadId,
    string ApplicationVersion,
    string ChannelId,
    string Platform,
    string Arch,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int LaunchCount,
    DateTimeOffset? LastStartedAtUtc,
    DateTimeOffset? ClaimedAtUtc,
    DateTimeOffset? LastPromptDismissedAtUtc,
    string PublicKey,
    string PrivateKey,
    string? ClaimTicketId = null,
    string? LastClaimCode = null,
    string? LastClaimMessage = null,
    string? LastClaimError = null,
    DateTimeOffset? LastClaimAttemptUtc = null,
    string? GrantId = null,
    string? GrantToken = null,
    DateTimeOffset? GrantIssuedAtUtc = null,
    DateTimeOffset? GrantExpiresAtUtc = null,
    string? UserId = null,
    string? SubjectId = null,
    string? LinkedEmail = null,
    DateTimeOffset? LastBrowserDispatchAttemptUtc = null,
    string? LastBrowserDispatchUri = null,
    string? LastBrowserDispatchFailure = null,
    long StateRevision = 0,
    long OwnerTransitionRevision = 0,
    string? BrowserApprovalRequest = null,
    string? BrowserApprovalReturnState = null,
    bool BrowserApprovalUncertain = false,
    bool BrowserApprovalTerminal = false);

internal readonly record struct DesktopInstallOwnerAuthorityStamp(
    OwnerScope Owner,
    string AuthorityInstanceId,
    long TransitionRevision);

public static partial class DesktopInstallLinkingRuntime
{
    // Controller9403 point 3: deterministic test seam. When a test sets this
    // hook, the runtime invokes it synchronously AFTER a successful durable
    // adoption save (TrySaveState succeeded, claimedState revision bumped) and
    // BEFORE the result is returned - exactly the window between the save and
    // the window's stale-repaint fence read, where a newer retained operation
    // can land in production. Tests must clear it in a finally.
    public static Action<DesktopInstallLinkingState>? TestPostAdoptionSaveHook;

    private sealed record RemoteCallbackPollRequest(
        string InstallationId,
        string HeadId,
        string ApplicationVersion,
        string ChannelId,
        string Platform,
        string Arch,
        string PublicKey,
        long IssuedAtUnixSeconds,
        string Nonce,
        string Signature,
        string? HostLabel,
        string OperationId);

    private const string ReleaseChannelEnvironmentVariable = "CHUMMER_DESKTOP_RELEASE_CHANNEL";
    private const string ApiBaseUrlEnvironmentVariable = "CHUMMER_API_BASE_URL";
    private const string ApiKeyEnvironmentVariable = "CHUMMER_API_KEY";
    private const string WebBaseUrlEnvironmentVariable = "CHUMMER_WEB_BASE_URL";
    private const string ClaimCodeEnvironmentVariable = "CHUMMER_INSTALL_CLAIM_CODE";
    private const string InstallLinkCallbackEnvironmentVariable = "CHUMMER_INSTALL_LINK_CALLBACK_URI";
    private const string InstallLinkHeadlessTimeoutSecondsEnvironmentVariable = "CHUMMER_INSTALL_LINK_HEADLESS_TIMEOUT_SECONDS";
    private const string InstallLinkHeadlessOpenBrowserEnvironmentVariable = "CHUMMER_INSTALL_LINK_HEADLESS_OPEN_BROWSER";
    private const string ClaimCodeSwitch = "--install-claim-code";
    private const string InstallLinkCallbackSwitch = "--install-link-callback";
    private const string InstallLinkHeadlessSwitch = "--install-link-headless";
    private const string InstallLinkConsoleSwitch = "--install-link-console";
    private const string StateRootDirectoryName = "install-linking";
    private const string PendingClaimCodeFileName = "pending-claim-code.txt";
    private const string PendingInstallLinkCallbackFileName = "pending-install-link-callback.txt";
    private const string ProtectedPrivateKeyFileName = "private-key.protected";
    private const string AppLocalInstallLinkCallbackPath = "/install-link/callback";
    private const string OriginDossierPortalRelativePath = "/app?command=new_character_origin";
    private const string RemoteCallbackProofContext = "chummer.install-link.remote-callback.v1";
    private const string RemoteCallbackTransport = "proof_poll";
    private const int MaxRemoteCallbackFailureLength = 512;
    private const string GuestStatus = "guest";
    private const string ClaimedStatus = "claimed";
    private static readonly object AppLocalCallbackListenerSync = new();
    private static readonly ConcurrentDictionary<string, byte> RemoteCallbackPolls =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Observation registry: maps each poll worker to its running Task.
    /// Registered before the worker can start and removed after its final
    /// state access. <see cref="RemoteCallbackPolls"/> keeps the atomic-claim
    /// role. Test teardown joins these tasks so no
    /// test-owned network work survives shared-state restoration.
    /// </summary>
    internal static readonly ConcurrentDictionary<string, Task> RemoteCallbackPollTasks =
        new(StringComparer.OrdinalIgnoreCase);
    private static AppLocalCallbackListenerState? _appLocalCallbackListener;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static async Task<DesktopInstallLinkingStartupContext> InitializeForStartupAsync(
        string headId,
        string[] args,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);
        ArgumentNullException.ThrowIfNull(args);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DesktopInstallLinkingState state = UpdateCurrentState(headId, current =>
            RefreshRuntimeMetadata(current, now) with
            {
                LaunchCount = current.LaunchCount + 1,
                LastStartedAtUtc = now,
                UpdatedAtUtc = now
            });

        DesktopInstallLinkingState preClaimState = state;
        if (TryExtractBrowserApprovalReturn(args, out string? approvalReturn))
        {
            return HandleBrowserApprovalReturn(headId, approvalReturn!);
        }

        string? startupBrowserCallbackCode = ExtractStartupBrowserCallbackCode(args, state);
        string? startupClaimCode = ExtractStartupClaimCode(args, state);
        DesktopInstallClaimResult? claimResult = null;
        if (!string.IsNullOrWhiteSpace(startupBrowserCallbackCode))
        {
            claimResult = await ExchangeBrowserCallbackCodeAsync(headId, startupBrowserCallbackCode, state, cancellationToken).ConfigureAwait(false);
            state = claimResult.State;
            if (claimResult.Succeeded)
            {
                TryDeletePendingClaimCode(preClaimState);
                TryDeletePendingClaimCode(state);
                TryDeletePendingInstallLinkCallback(preClaimState);
                TryDeletePendingInstallLinkCallback(state);
            }
        }
        else if (!string.IsNullOrWhiteSpace(startupClaimCode))
        {
            claimResult = await RedeemClaimCodeAsync(headId, startupClaimCode, state, cancellationToken).ConfigureAwait(false);
            state = claimResult.State;
            if (claimResult.Succeeded)
            {
                TryDeletePendingClaimCode(preClaimState);
                TryDeletePendingClaimCode(state);
                TryDeletePendingInstallLinkCallback(preClaimState);
                TryDeletePendingInstallLinkCallback(state);
            }
        }

        bool shouldPrompt = ShouldPromptForStartup(state);
        if (claimResult?.Succeeded == true)
        {
            shouldPrompt = false;
        }

        string promptReason = !string.IsNullOrWhiteSpace(startupBrowserCallbackCode)
            ? claimResult?.Succeeded == true ? "browser_callback_applied" : "browser_callback_present"
            : !string.IsNullOrWhiteSpace(startupClaimCode)
            ? claimResult?.Succeeded == true ? "claim_applied" : "claim_code_present"
            : shouldPrompt
                ? "claim_required"
                : IsClaimed(state)
                    ? "none"
                    : "local_channel_no_claim_required";

        return new DesktopInstallLinkingStartupContext(
            State: state,
            ClaimResult: claimResult,
            StartupClaimCode: startupClaimCode,
            ShouldPrompt: shouldPrompt,
            PromptReason: promptReason);
    }

    public static DesktopInstallLinkingStartupContext InitializeForStartup(
        string headId,
        string[] args,
        CancellationToken cancellationToken)
        => Task.Run(() => InitializeForStartupAsync(headId, args, cancellationToken), cancellationToken)
            .GetAwaiter()
            .GetResult();

    // A proof-poll return is only a wake-up hint. The saved, signed operation and
    // the Hub response remain the sole authority for completing the link.
    public static bool TryExtractBrowserApprovalReturn(IReadOnlyList<string> args, out string? callbackUri)
    {
        callbackUri = null;
        for (int index = 0; index < args.Count; index++)
        {
            string candidate = args[index].Trim().Trim('"');
            string option = candidate.TrimStart('-', '/');
            bool explicitCallback = option.Equals("install-link-callback", StringComparison.OrdinalIgnoreCase)
                || option.StartsWith("install-link-callback=", StringComparison.OrdinalIgnoreCase)
                || option.StartsWith("install-link-callback:", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(option, "install-link-callback", StringComparison.OrdinalIgnoreCase))
                candidate = index + 1 < args.Count ? args[++index] : string.Empty;
            else if (option.StartsWith("install-link-callback=", StringComparison.OrdinalIgnoreCase)
                || option.StartsWith("install-link-callback:", StringComparison.OrdinalIgnoreCase))
                candidate = option["install-link-callback=".Length..];
            else if (!candidate.StartsWith("chummer:", StringComparison.OrdinalIgnoreCase))
                continue;

            candidate = candidate.Trim().Trim('"');
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
            {
                if (!explicitCallback) continue;
                callbackUri = string.Empty;
                return true;
            }
            if (IsStartupAccountLaunchUri(uri)) continue;
            // Legacy code-bearing callbacks keep their existing exchange path.
            // A code added to a proof return must not bypass its state check.
            bool proofReturnState = string.Equals(uri.Scheme, "chummer", StringComparison.OrdinalIgnoreCase)
                && ParseQueryParameters(uri.Query).ContainsKey("state");
            if (!proofReturnState && (TryExtractBrowserCallbackCodeFromCallbackUri(candidate, out _)
                || TryExtractClaimCodeFromCallbackUri(candidate, out _)))
                continue;
            if (callbackUri is not null)
            {
                callbackUri = string.Empty; // Multiple returns are ambiguous: refuse all.
                return true;
            }
            callbackUri = candidate;
        }
        return callbackUri is not null;
    }

    public static bool IsCurrentBrowserApprovalReturn(DesktopInstallLinkingState state, string callbackUri)
    {
        if (callbackUri.Length > 2048
            || !Uri.TryCreate(callbackUri, UriKind.Absolute, out Uri? uri)
            || !string.Equals(uri.Scheme, "chummer", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uri.Host, "install-link", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.Trim('/').Length != 0 || uri.UserInfo.Length != 0
            || !uri.IsDefaultPort || uri.Fragment.Length != 0)
            return false;
        // Exactly one parameter prevents duplicate-state and mixed code/state
        // ambiguity. This is the exact URI emitted by the proof-poll contract.
        string[] parts = uri.Query.TrimStart('?').Split('&');
        if (parts.Length != 1 || !parts[0].StartsWith("state=", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(state.BrowserApprovalReturnState))
            return false;
        string returnedState = Uri.UnescapeDataString(parts[0][6..]);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(returnedState), Encoding.UTF8.GetBytes(state.BrowserApprovalReturnState)))
            return false;
        try
        {
            return ReadRetainedRemoteCallbackRequest(state) is not null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    public static bool IsSameBrowserApprovalOperation(DesktopInstallLinkingState current, DesktopInstallLinkingState observed)
    {
        try
        {
            RemoteCallbackPollRequest? currentRequest = ReadRetainedRemoteCallbackRequest(current);
            RemoteCallbackPollRequest? observedRequest = ReadRetainedRemoteCallbackRequest(observed);
            // A definitively pending operation may renew its proof while the
            // window is opening. Its immutable target and operation must still
            // match; only the proof timestamp and signature may have changed.
            return currentRequest is not null && observedRequest is not null
                && (currentRequest with { IssuedAtUnixSeconds = 0, Signature = string.Empty })
                    == (observedRequest with { IssuedAtUnixSeconds = 0, Signature = string.Empty });
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    public static DesktopInstallLinkingStartupContext HandleBrowserApprovalReturn(string headId, string callbackUri)
    {
        DesktopInstallLinkingState current = LoadOrCreateState(headId);
        string reason = "browser_return_rejected";
        if (IsCurrentBrowserApprovalReturn(current, callbackUri))
        {
            reason = DescribeRemoteCallbackRecovery(current) switch
            {
                DesktopRemoteCallbackRecoveryProjection.Linked => "browser_return_linked",
                DesktopRemoteCallbackRecoveryProjection.Terminal => "browser_return_terminal",
                DesktopRemoteCallbackRecoveryProjection.Stopped => "browser_return_stopped",
                _ => "browser_return_pending"
            };
            if (reason == "browser_return_pending")
                TryResumeRemoteCallbackPolling(current);
        }
        return new(current, null, null, true, reason);
    }

    public static string GetBrowserApprovalActivationLockPath(string headId)
        => DesktopInstallLinkingPaths.Create(headId, DesktopRuntimePlatformIdentity.Current()).StateFilePath + ".activation";

    public static bool TryExtractStartupAccountLaunchFromArguments(
        IReadOnlyList<string> args,
        out DesktopStartupAccountLaunchRequest? launch)
    {
        ArgumentNullException.ThrowIfNull(args);
        return TryExtractStartupAccountLaunchFromArgumentsCore(args, out launch);
    }

    public static async Task<DesktopStartupAccountLaunchResult?> ResolveStartupAccountLaunchAsync(
        string headId,
        IReadOnlyList<string> args,
        DesktopInstallLinkingState state,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(state);

        if (!TryExtractStartupAccountLaunchFromArgumentsCore(args, out DesktopStartupAccountLaunchRequest? launch)
            || launch is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(launch.Ticket)
            && IsClaimed(state)
            && !string.IsNullOrWhiteSpace(state.GrantToken))
        {
            DesktopStartupAccountLaunchResult? exchanged = await TryExchangeStartupAccountLaunchTicketAsync(
                state,
                launch.Ticket!,
                cancellationToken).ConfigureAwait(false);
            if (exchanged is not null)
            {
                return exchanged;
            }
        }

        string? normalizedKind = NormalizeLaunchKind(launch.Kind);
        string? normalizedResourceId = NormalizeLaunchResourceId(launch.ResourceId);
        if (normalizedKind is null || normalizedResourceId is null)
        {
            return null;
        }

        return new DesktopStartupAccountLaunchResult(
            Kind: normalizedKind,
            ResourceId: normalizedResourceId,
            Source: "uri_fallback");
    }

    public static async Task<int?> TryHandleHeadlessInstallLinkModeAsync(
        string headId,
        string[] args,
        DesktopInstallLinkingStartupContext startupContext,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(startupContext);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (!IsHeadlessInstallLinkRequested(args))
        {
            return null;
        }

        if (startupContext.PromptReason == "browser_return_rejected")
        {
            await error.WriteLineAsync("The browser return does not match the saved approval. Reopen Chummer and refresh the original approval.").ConfigureAwait(false);
            return 1;
        }

        DesktopInstallLinkingState state = startupContext.State;
        await output.WriteLineAsync("Chummer claim-your-copy headless mode").ConfigureAwait(false);
        await output.WriteLineAsync($"Install ID: {state.InstallationId}").ConfigureAwait(false);
        await output.WriteLineAsync($"Head: {state.HeadId}").ConfigureAwait(false);
        await output.WriteLineAsync($"Platform: {state.Platform}/{state.Arch}").ConfigureAwait(false);

        if (startupContext.ClaimResult is { Succeeded: false } failedClaim)
        {
            await error.WriteLineAsync($"Startup claim link was received but not accepted: {failedClaim.Message}").ConfigureAwait(false);
        }

        if (startupContext.ClaimResult?.Succeeded == true || IsClaimed(state))
        {
            await output.WriteLineAsync($"Install already linked: {ResolveLinkedUserLabel(state)}").ConfigureAwait(false);
            return 0;
        }

        bool recoveringRetainedApproval = false;
        if (!TryPrepareBrowserApproval(state, out state, out string? approvalError))
        {
            // A refused preparation usually means a retained approval is still being
            // recovered (including an uncertain send from a previous process). The
            // GUI entry points keep polling the retained request in that case, so
            // headless mode must recover it too instead of exiting before the poll
            // can ever reach the Hub. Recovery reuses the exact signed request; no
            // new browser approval is created and the request identity is unchanged.
            RemoteCallbackPollRequest? recoverable = null;
            try
            {
                recoverable = ReadRetainedRemoteCallbackRequest(state);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                recoverable = null;
            }
            if (recoverable is null || state.BrowserApprovalTerminal)
            {
                await error.WriteLineAsync(approvalError).ConfigureAwait(false);
                return 1;
            }
            recoveringRetainedApproval = true;
            await output.WriteLineAsync(
                "Checking the result of the previous browser approval before opening a new one.")
                .ConfigureAwait(false);
        }
        string relativePath = BuildClaimPortalRelativePathForInstall(state);
        string absoluteUri = BuildPublicPortalAbsoluteUri(relativePath);
        bool remoteProofPolling = TryExportRemoteCallbackPublicKey(state.PublicKey, out _);
        StartRemoteBrowserCallbackPolling(state);
        if (recoveringRetainedApproval)
        {
            // Recovery of the retained operation: do NOT open a browser approval for
            // the current metadata (that would mint a different signed target). The
            // existing approval page keeps working for the original operation; the
            // recovered proof poll completes the link once the browser confirms it.
            await output.WriteLineAsync(
                    "The pending approval was created by an earlier session or version. If its approval page is still open, confirm it there; this copy is checking for its result.")
                .ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(remoteProofPolling
                ? "Open this secure approval URL in any browser:"
                : "Open this URL to sign in and claim this Linux copy:").ConfigureAwait(false);
            await output.WriteLineAsync(absoluteUri).ConfigureAwait(false);
            if (remoteProofPolling)
            {
                await output.WriteLineAsync(
                    "The browser may be on another computer. Keep Chummer running here while the device-key approval returns over HTTPS.")
                    .ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync("If the browser cannot return to WSL, copy the claim URL from the browser page and run:").ConfigureAwait(false);
                await output.WriteLineAsync($"{InstallLinkHeadlessSwitch} {InstallLinkCallbackSwitch} \"<callback-url>\"").ConfigureAwait(false);
            }
        }

        if (!recoveringRetainedApproval && ShouldOpenHeadlessInstallLinkBrowser())
        {
            bool opened = TryOpenClaimPortalForInstall(state, out string dispatchedUri, out string? failureReason);
            if (!string.Equals(dispatchedUri, absoluteUri, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(dispatchedUri))
            {
                await output.WriteLineAsync($"Browser URL: {dispatchedUri}").ConfigureAwait(false);
            }

            await output.WriteLineAsync(opened
                ? remoteProofPolling
                    ? "Secure browser approval opened; waiting for Chummer to confirm the handoff."
                    : "Browser claim requested; waiting for this copy to finish."
                : string.IsNullOrWhiteSpace(failureReason)
                    ? remoteProofPolling
                        ? "Browser approval could not be opened automatically; use the URL above."
                        : "Browser claim could not be opened automatically; use the URL above."
                    : remoteProofPolling
                        ? $"Browser approval could not be opened automatically: {failureReason}. Use the URL above."
                        : $"Browser claim could not be opened automatically: {failureReason}. Use the URL above.")
                .ConfigureAwait(false);
        }
        else if (!recoveringRetainedApproval)
        {
            await output.WriteLineAsync("Browser auto-open disabled; use the URL above.").ConfigureAwait(false);
        }

        TimeSpan timeout = ResolveHeadlessInstallLinkTimeout();
        if (timeout <= TimeSpan.Zero)
        {
            await WriteHeadlessTimeoutOutcomeAsync(output, error, state, headlessDeadlineExceeded: true).ConfigureAwait(false);
            return 2;
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DesktopInstallLinkingState currentState = LoadOrCreateState(headId);
                if (IsClaimed(currentState))
                {
                    await output.WriteLineAsync($"Install linked: {ResolveLinkedUserLabel(currentState)}").ConfigureAwait(false);
                    return 0;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await error.WriteLineAsync("Install-link headless mode was cancelled.").ConfigureAwait(false);
            return 130;
        }

        state = LoadOrCreateState(headId);
        if (IsClaimed(state))
        {
            await output.WriteLineAsync($"Install linked: {ResolveLinkedUserLabel(state)}").ConfigureAwait(false);
            return 0;
        }

        await WriteHeadlessTimeoutOutcomeAsync(output, error, state, headlessDeadlineExceeded: false).ConfigureAwait(false);
        return 2;
    }

    // A headless timeout is NOT evidence that the Hub rejected the approval: a lost
    // response can leave the server-side grant completed while this copy never saw
    // it. Report only what is established. A conclusive terminal rejection is a
    // different outcome and is reported as such; an unresolved operation keeps its
    // retained request so a later process can still recover it.
    private static async Task WriteHeadlessTimeoutOutcomeAsync(
        TextWriter output,
        TextWriter error,
        DesktopInstallLinkingState state,
        bool headlessDeadlineExceeded)
    {
        string timeoutCause = headlessDeadlineExceeded
            ? "Install-link headless timeout is disabled or misconfigured."
            : "Secure install approval timed out before Chummer confirmed the handoff.";

        if (state.BrowserApprovalTerminal)
        {
            string rejection = string.IsNullOrWhiteSpace(state.LastClaimError)
                ? "The approval request was rejected; this copy is not linked."
                : $"The approval request was rejected: {state.LastClaimError}";
            await error.WriteLineAsync($"{timeoutCause} {rejection}").ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(state.BrowserApprovalRequest))
        {
            await error.WriteLineAsync(
                $"{timeoutCause} This copy could not confirm the approval before timing out. "
                + "The approval may already have completed. The original request has been retained for recovery.")
                .ConfigureAwait(false);
            return;
        }

        await error.WriteLineAsync($"{timeoutCause} No approval request was in flight; nothing was linked.")
            .ConfigureAwait(false);
    }

    public static DesktopInstallLinkingState LoadOrCreateState(string headId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);

        DesktopRuntimeReleaseMetadata release = DesktopRuntimeReleaseMetadata.Load(headId);
        DesktopRuntimePlatformIdentity identity = DesktopRuntimePlatformIdentity.Current();
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(headId, identity);
        using DesktopInstallLinkingStateStore.StatePathLock stateLock = DesktopInstallLinkingStateStore.Acquire(paths);
        return LoadOrCreateStateUnderLock(release, identity, paths);
    }

    internal static DesktopInstallOwnerAuthorityStamp CaptureOwnerContext(string headId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);

        DesktopRuntimeReleaseMetadata release = DesktopRuntimeReleaseMetadata.Load(headId);
        DesktopRuntimePlatformIdentity identity = DesktopRuntimePlatformIdentity.Current();
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(headId, identity);
        using DesktopInstallLinkingStateStore.StatePathLock stateLock = DesktopInstallLinkingStateStore.Acquire(paths);
        DesktopInstallLinkingState state = LoadOrCreateStateUnderLock(release, identity, paths);
        return CreateOwnerContextStamp(state);
    }

    internal static bool TryAcquireOwnerContext(
        string headId,
        DesktopInstallOwnerAuthorityStamp expected,
        out IDisposable? authorityLock,
        out DesktopInstallOwnerAuthorityStamp admitted)
    {
        authorityLock = null;
        admitted = default;
        if (string.IsNullOrWhiteSpace(expected.Owner.Value)
            || string.IsNullOrWhiteSpace(expected.AuthorityInstanceId)
            || expected.TransitionRevision < 0)
        {
            return false;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(headId);
        DesktopRuntimeReleaseMetadata release = DesktopRuntimeReleaseMetadata.Load(headId);
        DesktopRuntimePlatformIdentity identity = DesktopRuntimePlatformIdentity.Current();
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(headId, identity);
        DesktopInstallLinkingStateStore.StatePathLock? stateLock = DesktopInstallLinkingStateStore.Acquire(paths);
        try
        {
            DesktopInstallLinkingState state = LoadOrCreateStateUnderLock(release, identity, paths);
            DesktopInstallOwnerAuthorityStamp actual = CreateOwnerContextStamp(state);
            if (actual != expected)
            {
                return false;
            }

            admitted = actual;
            authorityLock = stateLock;
            stateLock = null;
            return true;
        }
        finally
        {
            stateLock?.Dispose();
        }
    }

    private static DesktopInstallLinkingState LoadOrCreateStateUnderLock(
        DesktopRuntimeReleaseMetadata release,
        DesktopRuntimePlatformIdentity identity,
        DesktopInstallLinkingPaths paths)
    {
        DesktopInstallLinkingState? state = DesktopInstallLinkingStateStore.LoadAndMigrateUnderLock(paths);
        if (state is null)
        {
            return DesktopInstallLinkingStateStore.SaveUnderLock(
                paths,
                CreateInitialState(release, identity, DateTimeOffset.UtcNow));
        }

        if (string.IsNullOrWhiteSpace(state.PublicKey) || string.IsNullOrWhiteSpace(state.PrivateKey))
        {
            (string publicKey, string privateKey) = CreateInstallationKeyPair();
            state = DesktopInstallLinkingStateStore.SaveUnderLock(paths, state with
            {
                PublicKey = publicKey,
                PrivateKey = privateKey,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
        }

        return RefreshRuntimeMetadata(state, DateTimeOffset.UtcNow);
    }

    private static DesktopInstallOwnerAuthorityStamp CreateOwnerContextStamp(DesktopInstallLinkingState state)
        => new(
            ResolveOwnerScope(state),
            state.InstallationId,
            state.OwnerTransitionRevision);

    public static async Task<DesktopInstallClaimResult> RedeemClaimCodeAsync(
        string headId,
        string claimCode,
        CancellationToken cancellationToken)
        => await RedeemClaimCodeAsync(headId, claimCode, LoadOrCreateState(headId), cancellationToken).ConfigureAwait(false);

    private const string InstallStatusProofContext = "chummer.install-link.install-status.v1";

    /// <summary>
    /// Asks the Hub, with a signed installation proof, whether this install has
    /// already been linked (for example the user completed approval in the
    /// browser but the desktop callback never arrived). When the Hub reports the
    /// installation Active, the returned grant is adopted locally so the app
    /// becomes linked without a new approval. When it reports not linked, the
    /// caller can direct the user to the account page that shows the fallback
    /// claim code.
    /// </summary>
    public static async Task<DesktopInstallRecoveryResult> RecoverLinkedInstallAsync(
        string headId,
        CancellationToken cancellationToken)
    {
        DesktopInstallLinkingState state = LoadOrCreateState(headId);
        if (IsClaimed(state))
        {
            return new DesktopInstallRecoveryResult(
                true,
                true,
                "This copy is already linked to your Hub account.",
                state,
                NotLinked: false);
        }

        DesktopInstallLinkingState currentState = RefreshRuntimeMetadata(state, DateTimeOffset.UtcNow);
        if (!TryExportRemoteCallbackPublicKey(currentState.PublicKey, out string? publicKey)
            || string.IsNullOrWhiteSpace(currentState.PrivateKey))
        {
            return new DesktopInstallRecoveryResult(
                false,
                false,
                "This installation cannot prove its identity to the Hub. Start a fresh link from the app.",
                currentState,
                NotLinked: false);
        }

        long issuedAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        byte[] payload = Encoding.UTF8.GetBytes(string.Join(
            '\n',
            InstallStatusProofContext,
            currentState.InstallationId,
            currentState.HeadId,
            currentState.ApplicationVersion,
            currentState.ChannelId,
            currentState.Platform,
            currentState.Arch,
            issuedAtUnixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nonce));
        string signature;
        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(currentState.PrivateKey);
            if (rsa.KeySize is < 2048 or > 4096)
            {
                return new DesktopInstallRecoveryResult(
                    false,
                    false,
                    "This installation cannot prove its identity to the Hub. Start a fresh link from the app.",
                    currentState,
                    NotLinked: false);
            }

            signature = Convert.ToBase64String(
                rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return new DesktopInstallRecoveryResult(
                false,
                false,
                "This installation cannot prove its identity to the Hub. Start a fresh link from the app.",
                currentState,
                NotLinked: false);
        }

        RemoteCallbackPollRequest request = new(
            InstallationId: currentState.InstallationId,
            HeadId: currentState.HeadId,
            ApplicationVersion: currentState.ApplicationVersion,
            ChannelId: currentState.ChannelId,
            Platform: currentState.Platform,
            Arch: currentState.Arch,
            PublicKey: publicKey!,
            IssuedAtUnixSeconds: issuedAtUnixSeconds,
            Nonce: nonce,
            Signature: signature,
            HostLabel: null,
            OperationId: RemoteCallbackOperationId(nonce));

        DateTimeOffset attemptAtUtc = DateTimeOffset.UtcNow;
        try
        {
            using HttpClient client = CreateApiHttpClient(TimeSpan.FromSeconds(20));
            using StringContent content = new(
                JsonSerializer.Serialize(request, JsonOptions),
                Encoding.UTF8,
                MediaTypeNames.Application.Json);
            using HttpResponseMessage response = await client.PostAsync(
                "api/v1/install-linking/installations/status",
                content,
                cancellationToken).ConfigureAwait(false);
            string responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string error = BuildErrorMessage(response, responseText);
                return new DesktopInstallRecoveryResult(false, false, error, currentState, NotLinked: false);
            }

            InstallStatusResponse? status =
                JsonSerializer.Deserialize<InstallStatusResponse>(responseText, JsonOptions);
            if (status is null)
            {
                return new DesktopInstallRecoveryResult(
                    false,
                    false,
                    "The Hub returned an unreadable installation status.",
                    currentState,
                    NotLinked: false);
            }

            if (!status.Linked)
            {
                return new DesktopInstallRecoveryResult(
                    false,
                    false,
                    "The Hub has no linked installation for this copy yet. Open chummer.run/account to get the fallback claim code.",
                    currentState,
                    NotLinked: true);
            }
            if (status.Grant is null || status.Installation is null)
            {
                // linked:true with a missing installation/grant payload is an
                // invalid response, not a "not linked" answer (audit
                // 2026-11-20: Controller9308 defect 1). Fail closed and keep
                // the prior state untouched.
                return new DesktopInstallRecoveryResult(
                    false,
                    false,
                    "The Hub returned an inconsistent installation status. Try again.",
                    currentState,
                    NotLinked: false);
            }

            // Controller9308 defect 1: adopt only after the same redemption-time
            // validation policy the browser-callback and claim-code paths use -
            // installation identity, mutual grant/installation/account
            // consistency, grant usability, and grant time validity. Rejections
            // preserve the approval state and any valid owner binding.
            string[] recoveryProblems = ValidateRecoveryStatus(status.Installation, status.Grant, currentState, publicKey!, DateTimeOffset.UtcNow);
            if (recoveryProblems.Length > 0)
            {
                return new DesktopInstallRecoveryResult(
                    false,
                    false,
                    "The Hub's link for this copy could not be verified (" + string.Join("; ", recoveryProblems) + "). Open chummer.run/account to get a fallback claim code and try redeeming it instead.",
                    currentState,
                    NotLinked: false);
            }

            // Adopt the grant the Hub returned for this installation.
            DateTimeOffset adoptedAtUtc = DateTimeOffset.UtcNow;
            DesktopInstallLinkingState claimedState = currentState with
            {
                Status = ClaimedStatus,
                ClaimedAtUtc = currentState.ClaimedAtUtc ?? adoptedAtUtc,
                ClaimTicketId = currentState.ClaimTicketId,
                LastClaimAttemptUtc = adoptedAtUtc,
                LastClaimCode = null,
                LastClaimError = null,
                LastClaimMessage = "This copy was already linked on chummer.run. Chummer restored the link.",
                BrowserApprovalRequest = null,
                BrowserApprovalReturnState = null,
                BrowserApprovalUncertain = false,
                BrowserApprovalTerminal = false,
                UpdatedAtUtc = adoptedAtUtc,
                GrantId = status.Grant.GrantId,
                GrantToken = status.Grant.AccessToken,
                GrantIssuedAtUtc = status.Grant.IssuedAtUtc,
                GrantExpiresAtUtc = status.Grant.ExpiresAtUtc,
                UserId = status.Installation.UserId,
                SubjectId = status.Installation.SubjectId,
                LinkedEmail = ResolveLinkedEmail(
                    status.Installation.UserId,
                    status.Installation.SubjectId,
                    currentState.LinkedEmail)
            };
            if (!TrySaveState(claimedState, out claimedState))
            {
                return new DesktopInstallRecoveryResult(
                    false,
                    false,
                    "The Hub confirmed the link but this installation could not save it. Try again.",
                    claimedState,
                    NotLinked: false);
            }

            TestPostAdoptionSaveHook?.Invoke(claimedState);

            return new DesktopInstallRecoveryResult(
                true,
                false,
                claimedState.LastClaimMessage ?? "This copy is linked.",
                claimedState,
                NotLinked: false);
        }
        catch (Exception ex)
        {
            return new DesktopInstallRecoveryResult(
                false,
                false,
                "Install link recovery failed: " + ex.Message,
                currentState,
                NotLinked: false);
        }
    }

    // Controller9308 defect 1: shared validation for the recovery path so the
    // browser-callback, claim-code, and already-linked adoption paths cannot
    // drift apart. Returns an empty array when the response is adoptable.
    private static string[] ValidateRecoveryStatus(
        ClaimedInstallationDto installation,
        InstallationGrantDto grant,
        DesktopInstallLinkingState currentState,
        string exportedPublicKey,
        DateTimeOffset now)
    {
        List<string> problems = new();
        string publicKey = exportedPublicKey ?? string.Empty;

        // Installation identity must match this copy exactly. The public key is
        // compared against the EXPORTED wire form (same normalization the
        // redemption path uses), not the raw stored PEM.
        if (!string.Equals(installation.InstallationId, currentState.InstallationId, StringComparison.Ordinal)
            || !string.Equals(installation.PublicKey, publicKey, StringComparison.Ordinal)
            || !(installation.HeadId is null
                || string.Equals(installation.HeadId, currentState.HeadId, StringComparison.Ordinal))
            || !string.Equals(installation.Version, currentState.ApplicationVersion, StringComparison.Ordinal)
            || !string.Equals(installation.Channel, currentState.ChannelId, StringComparison.Ordinal)
            || !(installation.Platform is null
                || string.Equals(installation.Platform, currentState.Platform, StringComparison.Ordinal))
            || !(installation.Arch is null
                || string.Equals(installation.Arch, currentState.Arch, StringComparison.Ordinal)))
        {
            problems.Add("the returned installation does not match this copy");
        }

        // Mutual consistency: installation, grant, and account identities.
        if (!string.Equals(installation.GrantId, grant.GrantId, StringComparison.Ordinal)
            || !string.Equals(grant.InstallationId, installation.InstallationId, StringComparison.Ordinal)
            || !string.Equals(grant.UserId, installation.UserId, StringComparison.Ordinal)
            || !string.Equals(grant.SubjectId, installation.SubjectId, StringComparison.Ordinal))
        {
            problems.Add("the returned grant and installation disagree");
        }

        // Grant usability: real credential, usable status, real account ids.
        if (string.IsNullOrWhiteSpace(grant.AccessToken)
            || string.IsNullOrWhiteSpace(grant.GrantId)
            || string.IsNullOrWhiteSpace(installation.UserId)
            || string.IsNullOrWhiteSpace(installation.SubjectId)
            || !string.Equals(grant.Status, "active", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("the returned grant is not usable");
        }

        // Grant time validity: shared redemption-time helper.
        if (!IsGrantTimeValid(grant.IssuedAtUtc, grant.ExpiresAtUtc, now))
        {
            problems.Add("the returned grant is not currently valid");
        }

        // An already-linked copy must never be re-bound to a different owner.
        if (!string.IsNullOrWhiteSpace(currentState.UserId)
            && !string.Equals(currentState.UserId, installation.UserId, StringComparison.Ordinal))
        {
            problems.Add("the returned link belongs to a different account");
        }

        return problems.ToArray();
    }

    private sealed record InstallStatusResponse(
        bool Linked,
        ClaimedInstallationDto? Installation,
        InstallationGrantDto? Grant);

    public static void MarkPromptDismissed(string headId)
    {
        UpdateCurrentState(headId, state => state with
        {
            LastPromptDismissedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
    }

    public static DesktopInstallLinkingState UnlinkInstall(string headId)
    {
        DesktopInstallLinkingState state = LoadOrCreateState(headId);
        return ClearLinkedInstallState(state);
    }

    public static async Task<DesktopInstallLinkingState> UnlinkInstallAsync(string headId, CancellationToken cancellationToken)
    {
        DesktopInstallLinkingState state = LoadOrCreateState(headId);
        if (IsClaimed(state))
        {
            await TryRevokeInstallGrantAsync(state, cancellationToken).ConfigureAwait(false);
        }

        DesktopInstallLinkingState latest = LoadOrCreateState(headId);
        return string.Equals(latest.InstallationId, state.InstallationId, StringComparison.Ordinal)
               && latest.OwnerTransitionRevision == state.OwnerTransitionRevision
            ? ClearLinkedInstallState(latest)
            : latest;
    }

    private static DesktopInstallLinkingState ClearLinkedInstallState(DesktopInstallLinkingState state)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool cleared = false;
        DesktopInstallLinkingState unlinkedState = UpdateCurrentState(state.HeadId, current =>
        {
            if (!string.Equals(current.InstallationId, state.InstallationId, StringComparison.Ordinal)
                || current.OwnerTransitionRevision != state.OwnerTransitionRevision)
            {
                return null;
            }

            cleared = true;
            return RefreshRuntimeMetadata(current, now) with
            {
                Status = GuestStatus,
                ClaimedAtUtc = null,
                LastPromptDismissedAtUtc = now,
                ClaimTicketId = null,
                LastClaimCode = null,
                LastClaimMessage = null,
                LastClaimError = null,
                LastClaimAttemptUtc = null,
                GrantId = null,
                GrantToken = null,
                GrantIssuedAtUtc = null,
                GrantExpiresAtUtc = null,
                UserId = null,
                SubjectId = null,
                LinkedEmail = null,
                LastBrowserDispatchAttemptUtc = null,
                LastBrowserDispatchUri = null,
                LastBrowserDispatchFailure = null,
                BrowserApprovalRequest = null,
                BrowserApprovalReturnState = null,
                BrowserApprovalUncertain = false,
                BrowserApprovalTerminal = false,
                UpdatedAtUtc = now
            };
        });
        if (cleared)
        {
            TryDeletePendingClaimCode(unlinkedState);
            TryDeletePendingInstallLinkCallback(unlinkedState);
        }

        return unlinkedState;
    }

    public static bool TryOpenAccountPortal()
    {
        return TryOpenPublicPortal("/account#desktop");
    }

    public static bool ShouldPromptForStartup(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return !IsClaimed(state)
               && RequiresInstallLinkPrompt(state.ChannelId)
               && state.LastPromptDismissedAtUtc is null;
    }

    public static bool TryOpenAccountPortalForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryOpenAccountPortalForInstall(state, out _, out _);
    }

    public static bool TryOpenAccountPortalForInstall(
        DesktopInstallLinkingState state,
        out string absoluteUri,
        out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!TryPrepareBrowserApproval(state, out state, out failureReason))
        {
            absoluteUri = string.Empty;
            StartRemoteBrowserCallbackPolling(state);
            return false;
        }
        StartRemoteBrowserCallbackPolling(state);
        return TryOpenPublicPortalForInstallState(
            state,
            BuildAccountPortalRelativePathForInstall(state),
            out absoluteUri,
            out failureReason);
    }

    public static bool TryOpenClaimPortalForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryOpenClaimPortalForInstall(state, out _, out _);
    }

    public static bool TryOpenClaimPortalForInstall(
        DesktopInstallLinkingState state,
        out string absoluteUri,
        out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!TryPrepareBrowserApproval(state, out state, out failureReason))
        {
            absoluteUri = string.Empty;
            StartRemoteBrowserCallbackPolling(state);
            return false;
        }
        StartRemoteBrowserCallbackPolling(state);
        return TryOpenPublicPortalForInstallState(
            state,
            BuildClaimPortalRelativePathForInstall(state),
            out absoluteUri,
            out failureReason);
    }

    public static bool TryOpenRelativePortal(string relativePath)
        => TryOpenRelativePortal(relativePath, DesktopCrashRuntime.TryOpenPathInShell);

    public static bool TryOpenRelativePortal(string relativePath, Func<string, bool> launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        if (!IsRelativePortalVisibleForCurrentPreferences(relativePath))
        {
            return false;
        }

        return launcher(BuildPublicPortalAbsoluteUri(relativePath));
    }

    public static bool IsRelativePortalVisibleForCurrentPreferences(string relativePath)
    {
        string headId = DesktopRuntimeReleaseMetadata.Load("avalonia").HeadId;
        DesktopPreferenceRuntime.TryLoadState(headId, out var preferences);
        return IsRelativePortalVisible(relativePath, preferences);
    }

    public static bool IsRelativePortalVisible(string relativePath, Chummer.Presentation.Overview.DesktopPreferenceState preferences)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        // Resolve dot segments and query/fragment suffixes just as the browser launcher does.
        Uri target = new(ResolvePublicWebAddress(), relativePath.Trim());
        string route = Uri.UnescapeDataString(target.AbsolutePath);
        return !Chummer.Presentation.Overview.OverviewCommandPolicy.IsHiddenByOnlineCampaignRunPreferenceForRoute(route, preferences)
            && !Chummer.Presentation.Overview.OverviewCommandPolicy.IsBlockedByAiFeaturePreferenceForRoute(route, preferences);
    }

    public static string BuildPublicPortalAbsoluteUri(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        Uri uri = ResolvePublicWebAddress();
        return new Uri(uri, relativePath.Trim()).ToString();
    }

    public static Uri ResolvePublicPortalBaseAddress()
        => ResolvePublicWebAddress();

    public static string BuildClaimPortalAbsoluteUriForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return BuildPublicPortalAbsoluteUri(BuildClaimPortalRelativePathForInstall(state));
    }

    public static string BuildOriginDossierPortalRelativePath()
        => OriginDossierPortalRelativePath;

    public static string BuildOriginDossierPortalAbsoluteUri()
        => BuildPublicPortalAbsoluteUri(OriginDossierPortalRelativePath);

    public static bool TryOpenSupportPortal()
    {
        return TryOpenPublicPortal("/account/support");
    }

    public static string BuildShellWindowTitle(
        string shellTitle,
        string claimTitle,
        DesktopInstallLinkingState state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shellTitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(claimTitle);
        ArgumentNullException.ThrowIfNull(state);

        if (!IsClaimed(state))
        {
            return claimTitle.Trim();
        }

        return $"{shellTitle.Trim()} · {ResolveLinkedUserLabel(state)}";
    }

    public static string ResolveLinkedUserLabel(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        string? linkedEmail = NormalizeLinkedIdentityLabel(state.LinkedEmail);
        if (!string.IsNullOrWhiteSpace(linkedEmail))
        {
            return linkedEmail;
        }

        string? userId = NormalizeLinkedIdentityLabel(state.UserId);
        if (!string.IsNullOrWhiteSpace(userId))
        {
            return userId;
        }

        string? subjectId = NormalizeLinkedIdentityLabel(state.SubjectId);
        if (!string.IsNullOrWhiteSpace(subjectId))
        {
            return subjectId;
        }

        return "linked account";
    }

    private static string? NormalizeLinkedIdentityLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string normalized = value.Trim();
        return normalized.Contains('@', StringComparison.Ordinal)
            ? normalized
            : null;
    }

    private static bool LooksOpaqueIdentityToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (value.All(char.IsDigit))
        {
            return true;
        }

        return value.StartsWith("user-", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("subject-", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("sub-", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("uid-", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveLinkedEmail(string? userId, string? subjectId, string? existingLinkedEmail)
    {
        string? userEmail = NormalizeLinkedIdentityLabel(userId);
        if (!string.IsNullOrWhiteSpace(userEmail) && userEmail.Contains('@', StringComparison.Ordinal))
        {
            return userEmail;
        }

        string? subjectEmail = NormalizeLinkedIdentityLabel(subjectId);
        if (!string.IsNullOrWhiteSpace(subjectEmail) && subjectEmail.Contains('@', StringComparison.Ordinal))
        {
            return subjectEmail;
        }

        string? existingEmail = NormalizeLinkedIdentityLabel(existingLinkedEmail);
        if (!string.IsNullOrWhiteSpace(existingEmail) && existingEmail.Contains('@', StringComparison.Ordinal))
        {
            return existingEmail;
        }

        return null;
    }

    public static IReadOnlyList<string> BuildSupportDiagnosticsReceiptLines(
        DesktopInstallLinkingState installState,
        DesktopUpdateClientStatus updateStatus)
    {
        ArgumentNullException.ThrowIfNull(installState);
        ArgumentNullException.ThrowIfNull(updateStatus);

        // Support diagnostics receipt: delegated to the shared trust composer so the
        // runtime, desktop windows, and explain surfaces emit the same packet text.
        // Diagnostics receipt correlation key:
        // Support diagnostics packet id:
        // Support diagnostics correlation:
        // Support diagnostics explain receipt:
        // Support handoff receipt:
        // Support blocker diff receipt:
        // Support proof diff receipt:
        // Support environment tuple diff:
        // Support identity diff:
        // Support packet diff receipt:
        // support packet carries before/after environment truth
        // does not change local install state
        // last blocker
        return DesktopTrustReceiptComposer.BuildDiagnosticsDiff(installState, updateStatus);
    }

    public static bool TryOpenSupportPortalForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryOpenPublicPortal(BuildSupportPortalRelativePathForInstall(state));
    }

    public static bool TryOpenSupportPortalForUpdate(DesktopInstallLinkingState state, DesktopUpdateClientStatus updateStatus)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(updateStatus);
        return TryOpenPublicPortal(BuildSupportPortalRelativePathForUpdate(state, updateStatus));
    }

    public static bool TryOpenSupportPortalForWorkspace(DesktopInstallLinkingState state, WorkspaceListItem? workspace)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryOpenPublicPortal(BuildSupportPortalRelativePathForWorkspace(state, workspace));
    }

    public static bool TryOpenSupportPortalForBugReport(
        DesktopInstallLinkingState state,
        DesktopUpdateClientStatus? updateStatus,
        string title,
        string expectedBehavior,
        string actualBehavior,
        string reproSteps,
        string? evidenceNote = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryOpenPublicPortal(BuildSupportPortalRelativePathForBugReport(
            state,
            updateStatus,
            title,
            expectedBehavior,
            actualBehavior,
            reproSteps,
            evidenceNote));
    }

    public static bool TryOpenSupportPortalForFeedback(
        DesktopInstallLinkingState state,
        DesktopUpdateClientStatus? updateStatus,
        string summary,
        string detail)
    {
        ArgumentNullException.ThrowIfNull(state);
        return TryOpenPublicPortal(BuildSupportPortalRelativePathForFeedback(state, updateStatus, summary, detail));
    }

    public static bool TryOpenDownloadsPortal()
    {
        return TryOpenPublicPortal("/downloads");
    }

    public static bool TryOpenOriginDossierPortal()
    {
        return TryOpenPublicPortal(OriginDossierPortalRelativePath);
    }

    public static bool TryOpenWorkPortal()
    {
        return TryOpenPublicPortal("/account/work");
    }

    public static string BuildWorkspacePortalRelativePath(string workspaceId, string? fragment = null)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
        {
            return "/account/work";
        }

        string path = $"/account/work/workspaces/{Uri.EscapeDataString(workspaceId.Trim())}";
        if (string.IsNullOrWhiteSpace(fragment))
        {
            return path;
        }

        return $"{path}#{Uri.EscapeDataString(fragment.Trim())}";
    }

    public static bool TryOpenWorkspacePortal(string workspaceId)
    {
        return TryOpenPublicPortal(BuildWorkspacePortalRelativePath(workspaceId));
    }

    public static bool TryOpenWorkspacePortal(string workspaceId, string? fragment)
    {
        return TryOpenPublicPortal(BuildWorkspacePortalRelativePath(workspaceId, fragment));
    }

    public static string BuildSupportPortalRelativePathForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return BuildSupportPortalRelativePath(
            new SupportPortalPrefill(
                Kind: "install_help",
                Title: $"Desktop install handoff needs support for {state.HeadId}",
                Summary: $"This desktop install is {state.Status} on {state.ChannelId} {state.ApplicationVersion}.",
                Detail: string.Join(
                    "\n",
                    new[]
                    {
                        $"Install ID: {state.InstallationId}",
                        $"Head: {state.HeadId}",
                        $"Version: {state.ApplicationVersion}",
                        $"Channel: {state.ChannelId}",
                        $"Platform: {state.Platform}/{state.Arch}",
                        "Workspace continuity: support can review claimed-install entitlement and stale-state details.",
                        "Local workspace state stays under explicit user control.",
                        string.IsNullOrWhiteSpace(state.LastClaimMessage) ? null : $"Hub message: {state.LastClaimMessage}",
                        string.IsNullOrWhiteSpace(state.LastClaimError) ? null : $"Claim error: {state.LastClaimError}",
                        state.LastBrowserDispatchAttemptUtc is null
                            ? null
                            : $"Browser claim attempt: {state.LastBrowserDispatchAttemptUtc.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC",
                        string.IsNullOrWhiteSpace(state.LastBrowserDispatchFailure) ? null : $"Browser claim error: {state.LastBrowserDispatchFailure}"
                    }.Where(static item => !string.IsNullOrWhiteSpace(item))),
                InstallationId: state.InstallationId,
                ApplicationVersion: state.ApplicationVersion,
                ReleaseChannel: state.ChannelId,
                HeadId: state.HeadId,
                Platform: state.Platform,
                Arch: state.Arch));
    }

    public static string BuildAccountPortalRelativePathForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsClaimed(state))
        {
            return "/account/access#desktop";
        }

        bool remoteProofPolling = TryExportRemoteCallbackPublicKey(state.PublicKey, out string? publicKey);
        RemoteCallbackPollRequest? attempt = remoteProofPolling ? ReadRetainedRemoteCallbackRequest(state) : null;
        List<string> query = [];
        AppendQueryParameter(query, "installationId", state.InstallationId);
        AppendQueryParameter(query, "headId", state.HeadId);
        AppendQueryParameter(query, "applicationVersion", attempt?.ApplicationVersion ?? state.ApplicationVersion);
        AppendQueryParameter(query, "releaseChannel", attempt?.ChannelId ?? state.ChannelId);
        AppendQueryParameter(query, "platform", state.Platform);
        AppendQueryParameter(query, "arch", state.Arch);
        AppendQueryParameter(query, "installLinkMode", "browser_callback");
        if (remoteProofPolling)
        {
            AppendQueryParameter(query, "installLinkTransport", RemoteCallbackTransport);
            AppendQueryParameter(query, "installLinkOperationId", attempt?.OperationId);
            AppendQueryParameter(query, "installLinkCallbackUri", attempt is null
                ? "chummer://install-link"
                : "chummer://install-link?state=" + Uri.EscapeDataString(state.BrowserApprovalReturnState!));
            AppendQueryParameter(query, "publicKey", publicKey);
        }
        else
        {
            AppendQueryParameter(query, "installLinkTransport", "grant_callback");
            AppendQueryParameter(query, "installLinkCallbackUri", BuildInstallLinkCallbackUri(state));
        }

        return query.Count == 0
            ? "/account/access/install-link"
            : $"/account/access/install-link?{string.Join("&", query)}";
    }

    public static string BuildClaimPortalRelativePathForInstall(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        string next = BuildAccountPortalRelativePathForInstall(state);
        return $"/login?next={Uri.EscapeDataString(next)}";
    }

    public static string BuildSupportPortalRelativePathForUpdate(DesktopInstallLinkingState state, DesktopUpdateClientStatus updateStatus)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(updateStatus);
        return BuildSupportPortalRelativePath(
            new SupportPortalPrefill(
                Kind: "install_help",
                Title: $"Desktop update posture needs review for {updateStatus.HeadId}",
                Summary: $"This desktop install is {updateStatus.Status} on {updateStatus.ChannelId} {updateStatus.InstalledVersion}.",
                Detail: string.Join(
                    "\n",
                    new[]
                    {
                        $"Install ID: {state.InstallationId}",
                        $"Manifest: {updateStatus.LastManifestVersion ?? "unknown"}",
                        updateStatus.LastManifestPublishedAtUtc is null
                            ? null
                            : $"Manifest published: {updateStatus.LastManifestPublishedAtUtc.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC",
                        string.IsNullOrWhiteSpace(updateStatus.RolloutState) ? null : $"Release posture: {updateStatus.RolloutState}",
                        string.IsNullOrWhiteSpace(updateStatus.SupportabilityState) ? null : $"Supportability: {updateStatus.SupportabilityState}",
                        string.IsNullOrWhiteSpace(updateStatus.SupportabilitySummary) ? null : $"Supportability summary: {updateStatus.SupportabilitySummary}",
                        string.IsNullOrWhiteSpace(updateStatus.KnownIssueSummary) ? null : $"Known issues: {updateStatus.KnownIssueSummary}",
                        string.IsNullOrWhiteSpace(updateStatus.FixAvailabilitySummary) ? null : $"Fix availability: {updateStatus.FixAvailabilitySummary}",
                        string.IsNullOrWhiteSpace(updateStatus.ProofStatus) ? null : $"Local release proof: {updateStatus.ProofStatus}",
                        updateStatus.ProofGeneratedAtUtc is null
                            ? null
                            : $"Proof generated: {updateStatus.ProofGeneratedAtUtc.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC",
                        $"Recommended action: {updateStatus.RecommendedAction}",
                        string.IsNullOrWhiteSpace(updateStatus.LastError) ? null : $"Last error: {updateStatus.LastError}"
                    }.Where(static item => !string.IsNullOrWhiteSpace(item))),
                InstallationId: state.InstallationId,
                ApplicationVersion: updateStatus.InstalledVersion,
                ReleaseChannel: updateStatus.ChannelId,
                HeadId: updateStatus.HeadId,
                Platform: updateStatus.Platform,
                Arch: updateStatus.Arch));
    }

    public static string BuildSupportPortalRelativePathForWorkspace(DesktopInstallLinkingState state, WorkspaceListItem? workspace)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (workspace is null)
        {
            return BuildSupportPortalRelativePath(
                new SupportPortalPrefill(
                    Kind: "bug_report",
                    Title: $"Workspace continuity needs help for {state.HeadId}",
                    Summary: "No local workspace is selected, but continuity and stale-state details need support review.",
                    Detail: string.Join(
                        "\n",
                        new[]
                        {
                            "Workspace: none selected",
                            "Workspace ID: none",
                            "Ruleset: unknown",
                            "Local save state: no local workspace is selected.",
                            "Workspace continuity: support can review the current continuity packet.",
                            "Local workspace list stays under explicit user control.",
                            $"Install ID: {state.InstallationId}",
                            $"Head: {state.HeadId}",
                            $"Version: {state.ApplicationVersion}"
                        }.Where(static item => !string.IsNullOrWhiteSpace(item))),
                    InstallationId: state.InstallationId,
                    ApplicationVersion: state.ApplicationVersion,
                    ReleaseChannel: state.ChannelId,
                    HeadId: state.HeadId,
                    Platform: state.Platform,
                    Arch: state.Arch));
        }

        string workspaceName = string.IsNullOrWhiteSpace(workspace.Summary.Name)
            ? workspace.Id.Value
            : workspace.Summary.Name;
        return BuildSupportPortalRelativePath(
            new SupportPortalPrefill(
                Kind: "bug_report",
                Title: $"Workspace follow-through needs help for {workspaceName}",
                Summary: $"Current workspace {workspaceName} on {workspace.RulesetId} needs support from the desktop home cockpit.",
                Detail: string.Join(
                    "\n",
                    new[]
                    {
                        $"Workspace: {workspaceName}",
                        $"Workspace ID: {workspace.Id.Value}",
                        $"Ruleset: {workspace.RulesetId}",
                        $"Build method: {workspace.Summary.BuildMethod}",
                        $"Last local update: {workspace.LastUpdatedUtc.ToUniversalTime():yyyy-MM-dd HH:mm} UTC",
                        $"Local save state: {(workspace.HasSavedWorkspace ? "saved workspace is available" : "unsaved or missing local workspace file")}.",
                        "Workspace continuity: support can review the current continuity packet.",
                        "Local workspace state stays under explicit user control.",
                        $"Install ID: {state.InstallationId}",
                        $"Head: {state.HeadId}",
                        $"Version: {state.ApplicationVersion}"
                    }.Where(static item => !string.IsNullOrWhiteSpace(item))),
                InstallationId: state.InstallationId,
                ApplicationVersion: state.ApplicationVersion,
                ReleaseChannel: state.ChannelId,
                HeadId: state.HeadId,
                Platform: state.Platform,
                Arch: state.Arch));
    }

    public static string BuildSupportPortalRelativePathForBugReport(
        DesktopInstallLinkingState state,
        DesktopUpdateClientStatus? updateStatus,
        string title,
        string expectedBehavior,
        string actualBehavior,
        string reproSteps,
        string? evidenceNote = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        string normalizedTitle = string.IsNullOrWhiteSpace(title)
            ? $"Desktop bug report for {state.HeadId}"
            : title.Trim();
        string normalizedActualBehavior = NormalizeSupportDraftField(actualBehavior);
        return BuildSupportPortalRelativePath(
            new SupportPortalPrefill(
                Kind: "bug_report",
                Title: normalizedTitle,
                Summary: $"Bug report from {state.HeadId}: {normalizedActualBehavior}",
                Detail: string.Join(
                    "\n",
                    BuildSupportDraftContextLines(
                        state,
                        updateStatus,
                        $"Expected: {NormalizeSupportDraftField(expectedBehavior)}",
                        $"Actual: {normalizedActualBehavior}",
                        $"Repro: {NormalizeSupportDraftField(reproSteps)}",
                        string.IsNullOrWhiteSpace(evidenceNote) ? null : $"Evidence: {evidenceNote.Trim()}")),
                InstallationId: state.InstallationId,
                ApplicationVersion: state.ApplicationVersion,
                ReleaseChannel: state.ChannelId,
                HeadId: state.HeadId,
                Platform: state.Platform,
                Arch: state.Arch));
    }

    public static string BuildSupportPortalRelativePathForFeedback(
        DesktopInstallLinkingState state,
        DesktopUpdateClientStatus? updateStatus,
        string summary,
        string detail)
    {
        ArgumentNullException.ThrowIfNull(state);

        string normalizedSummary = NormalizeSupportDraftField(summary);
        return BuildSupportPortalRelativePath(
            new SupportPortalPrefill(
                Kind: "feedback",
                Title: string.IsNullOrWhiteSpace(summary)
                    ? $"Desktop feedback for {state.HeadId}"
                    : $"Desktop feedback: {summary.Trim()}",
                Summary: normalizedSummary,
                Detail: string.Join(
                    "\n",
                    BuildSupportDraftContextLines(
                        state,
                        updateStatus,
                        $"Feedback: {normalizedSummary}",
                        $"Detail: {NormalizeSupportDraftField(detail)}")),
                InstallationId: state.InstallationId,
                ApplicationVersion: state.ApplicationVersion,
                ReleaseChannel: state.ChannelId,
                HeadId: state.HeadId,
                Platform: state.Platform,
                Arch: state.Arch));
    }

    public static bool IsClaimed(DesktopInstallLinkingState state)
        => string.Equals(state.Status, ClaimedStatus, StringComparison.OrdinalIgnoreCase)
           && !string.IsNullOrWhiteSpace(state.GrantToken);

    /// <summary>
    /// True when this installation still holds a recoverable, non-terminal browser
    /// approval from an earlier session or version. The GUI must accompany that
    /// recovery with a state-specific message ("checking the previous approval")
    /// instead of offering a manual browser fallback that has no URL to show.
    /// </summary>
    public static bool IsRecoveringRetainedApproval(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsClaimed(state) || state.BrowserApprovalTerminal)
            return false;
        try
        {
            return ReadRetainedRemoteCallbackRequest(state) is not null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Projects the current retained-approval situation onto a UI-facing status.
    /// "Running" requires the retained request's proof to still be inside the
    /// reuse window (the poll loop can replay it); an uncertain request whose
    /// proof has aged out has been deliberately stopped by the runtime and must
    /// not be presented as an active check. A terminal flag always wins.
    /// </summary>
    public static DesktopRemoteCallbackRecoveryProjection DescribeRemoteCallbackRecovery(
        DesktopInstallLinkingState state)
        => DescribeRemoteCallbackRecovery(state, DateTimeOffset.UtcNow);

    /// <summary>Testable overload with an explicit projection time.</summary>
    public static DesktopRemoteCallbackRecoveryProjection DescribeRemoteCallbackRecovery(
        DesktopInstallLinkingState state,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsClaimed(state))
        {
            return DesktopRemoteCallbackRecoveryProjection.Linked;
        }

        if (state.BrowserApprovalTerminal)
        {
            return DesktopRemoteCallbackRecoveryProjection.Terminal;
        }

        RemoteCallbackPollRequest? request;
        try
        {
            request = ReadRetainedRemoteCallbackRequest(state);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return DesktopRemoteCallbackRecoveryProjection.None;
        }

        if (request is null)
        {
            return DesktopRemoteCallbackRecoveryProjection.None;
        }

        // Mirror of ResolveRemoteCallbackProofReuseDecision: an uncertain send
        // whose proof has aged out can no longer be replayed, so the poll loop
        // stops with an explicit recovery requirement instead of replaying it —
        // the UI must reflect that stop, not an active check. A request whose
        // outcome was definitively received (pending acknowledged) is re-signed
        // by the loop instead, so recovery genuinely continues.
        bool proofAgedOut = now.ToUnixTimeSeconds() - request.IssuedAtUnixSeconds >= ResolveRemoteCallbackProofReuseSecondsForTests();
        if (!(state.BrowserApprovalUncertain && proofAgedOut))
        {
            return DesktopRemoteCallbackRecoveryProjection.Running;
        }

        // Proof age alone is NOT evidence that the last admitted send has
        // finished (audit 8 Nov): the runtime only re-evaluates the reuse
        // decision between sends, never while an HTTP response is awaited.
        // While the poll worker remains registered for this installation, the
        // outcome is in flight and the dialog must keep observing the actual
        // operation instead of declaring recovery stopped.
        return IsRemoteCallbackPollActive(state.InstallationId)
            ? DesktopRemoteCallbackRecoveryProjection.InFlight
            : DesktopRemoteCallbackRecoveryProjection.Stopped;
    }

    /// <summary>
    /// True while the runtime's remote-callback poll worker is registered for
    /// the installation — i.e. an admitted request may still complete or the
    /// loop may still re-sign a definitively-pending operation. This is the
    /// runtime's actual operation state, not an inference from retained proof
    /// data: "may start a request" is a different fact from "a request is
    /// currently in flight".
    /// </summary>
    public static bool IsRemoteCallbackPollActive(string installationId)
        => !string.IsNullOrWhiteSpace(installationId)
           && RemoteCallbackPolls.ContainsKey(installationId);

    /// <summary>
    /// Resumes the bounded network continuation of a retained approval after
    /// the runtime's poll worker has ended (e.g. its observation deadline
    /// elapsed while the last response was definitively pending). Reuses the
    /// existing guarded start: it never replays an expired uncertain proof,
    /// never mints a replacement approval, and never re-enters a terminal or
    /// claimed operation — the same proof-reuse rules apply as for any other
    /// dispatch. Returns false when the operation cannot be resumed.
    /// </summary>
    public static bool TryResumeRemoteCallbackPolling(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (IsClaimed(state) || state.BrowserApprovalTerminal)
        {
            return false;
        }

        if (IsRemoteCallbackPollActive(state.InstallationId))
        {
            // A worker is already running; there is nothing to resume.
            return true;
        }

        try
        {
            if (ReadRetainedRemoteCallbackRequest(state) is null)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            return false;
        }

        StartRemoteBrowserCallbackPolling(state);
        return true;
    }

    public static OwnerScope ResolveOwnerScope(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (!IsClaimed(state))
        {
            return OwnerScope.LocalSingleUser;
        }

        string? claimedIdentity = NormalizeClaimedOwnerIdentity(state.SubjectId)
            ?? NormalizeClaimedOwnerIdentity(state.UserId);
        if (string.IsNullOrWhiteSpace(claimedIdentity))
        {
            return OwnerScope.LocalSingleUser;
        }

        return new OwnerScope($"install-account:{claimedIdentity}");
    }

    private static async Task<DesktopInstallClaimResult> RedeemClaimCodeAsync(
        string headId,
        string claimCode,
        DesktopInstallLinkingState state,
        CancellationToken cancellationToken)
    {
        string? normalizedClaimCode = NormalizeClaimCode(claimCode);
        if (normalizedClaimCode is null)
        {
            DesktopInstallLinkingState invalidState = state with
            {
                LastClaimAttemptUtc = DateTimeOffset.UtcNow,
                LastClaimCode = null,
                LastClaimError = "Claim code is required.",
                LastClaimMessage = null,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            if (!TrySaveState(invalidState, out invalidState))
            {
                return BuildStaleOwnerClaimResult(invalidState);
            }
            return new DesktopInstallClaimResult(false, false, "Claim code is required.", invalidState);
        }

        DesktopInstallLinkingState currentState = RefreshRuntimeMetadata(state, DateTimeOffset.UtcNow);
        DateTimeOffset attemptAtUtc = DateTimeOffset.UtcNow;
        try
        {
            RedeemInstallClaimRequestDto request = new(
                ClaimCode: normalizedClaimCode,
                InstallationId: currentState.InstallationId,
                HeadId: currentState.HeadId,
                ApplicationVersion: currentState.ApplicationVersion,
                ChannelId: currentState.ChannelId,
                Platform: currentState.Platform,
                Arch: currentState.Arch,
                PublicKey: currentState.PublicKey,
                HostLabel: null);

            using HttpClient client = CreateApiHttpClient(TimeSpan.FromSeconds(20));
            using StringContent content = new(
                JsonSerializer.Serialize(request, JsonOptions),
                Encoding.UTF8,
                MediaTypeNames.Application.Json);
            using HttpResponseMessage response = await client.PostAsync("api/v1/install-linking/redeem", content, cancellationToken).ConfigureAwait(false);
            string responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string error = BuildErrorMessage(response, responseText);
                DesktopInstallLinkingState failedState = currentState with
                {
                    LastClaimAttemptUtc = attemptAtUtc,
                    LastClaimCode = normalizedClaimCode,
                    LastClaimError = error,
                    LastClaimMessage = null,
                    UpdatedAtUtc = attemptAtUtc
                };
                if (!TrySaveState(failedState, out failedState))
                {
                    return BuildStaleOwnerClaimResult(failedState);
                }
                return new DesktopInstallClaimResult(false, false, error, failedState);
            }

            RedeemInstallClaimResponseDto? accepted = JsonSerializer.Deserialize<RedeemInstallClaimResponseDto>(responseText, JsonOptions);
            if (accepted?.Installation is null || accepted.Grant is null || accepted.Ticket is null)
            {
                string error = "Hub accepted install claim redemption but returned an unreadable payload.";
                DesktopInstallLinkingState invalidState = currentState with
                {
                    LastClaimAttemptUtc = attemptAtUtc,
                    LastClaimCode = normalizedClaimCode,
                    LastClaimError = error,
                    LastClaimMessage = null,
                    UpdatedAtUtc = attemptAtUtc
                };
                if (!TrySaveState(invalidState, out invalidState))
                {
                    return BuildStaleOwnerClaimResult(invalidState);
                }
                return new DesktopInstallClaimResult(false, false, error, invalidState);
            }

            if (!IsConsistentRedeemedClaimResponse(
                    accepted,
                    currentState.InstallationId,
                    currentState.HeadId,
                    currentState.ApplicationVersion,
                    currentState.ChannelId,
                    currentState.Platform,
                    currentState.Arch,
                    currentState.PublicKey,
                    DateTimeOffset.UtcNow))
            {
                string error = "Hub accepted install claim redemption but returned a response that does not match this installation's request.";
                DesktopInstallLinkingState rejectedState = currentState with
                {
                    LastClaimAttemptUtc = attemptAtUtc,
                    LastClaimCode = normalizedClaimCode,
                    LastClaimError = error,
                    LastClaimMessage = null,
                    UpdatedAtUtc = attemptAtUtc
                };
                if (!TrySaveState(rejectedState, out rejectedState))
                {
                    return BuildStaleOwnerClaimResult(rejectedState);
                }
                return new DesktopInstallClaimResult(false, false, error, rejectedState);
            }

            DesktopInstallLinkingState claimedState = currentState with
            {
                Status = ClaimedStatus,
                ClaimedAtUtc = currentState.ClaimedAtUtc ?? attemptAtUtc,
                ClaimTicketId = accepted.Ticket.TicketId,
                LastClaimAttemptUtc = attemptAtUtc,
                LastClaimCode = normalizedClaimCode,
                LastClaimError = null,
                LastClaimMessage = accepted.AlreadyClaimed
                    ? "This copy was already linked. Hub refreshed the installation grant."
                    : "This copy is now linked to your Hub account.",
                UpdatedAtUtc = attemptAtUtc,
                HeadId = accepted.Installation.HeadId ?? currentState.HeadId,
                ApplicationVersion = accepted.Installation.Version,
                ChannelId = accepted.Installation.Channel,
                Platform = accepted.Installation.Platform ?? currentState.Platform,
                Arch = accepted.Installation.Arch ?? currentState.Arch,
                GrantId = accepted.Grant.GrantId,
                GrantToken = accepted.Grant.AccessToken,
                GrantIssuedAtUtc = accepted.Grant.IssuedAtUtc,
                GrantExpiresAtUtc = accepted.Grant.ExpiresAtUtc,
                UserId = accepted.Installation.UserId,
                SubjectId = accepted.Installation.SubjectId,
                LinkedEmail = ResolveLinkedEmail(
                    accepted.Installation.UserId,
                    accepted.Installation.SubjectId,
                    currentState.LinkedEmail)
            };
            if (!TrySaveState(claimedState, out claimedState))
            {
                return BuildStaleOwnerClaimResult(claimedState);
            }
            return new DesktopInstallClaimResult(
                true,
                accepted.AlreadyClaimed,
                claimedState.LastClaimMessage ?? "This copy is linked.",
                claimedState);
        }
        catch (Exception ex)
        {
            DesktopInstallLinkingState failedState = currentState with
            {
                LastClaimAttemptUtc = attemptAtUtc,
                LastClaimCode = normalizedClaimCode,
                LastClaimError = ex.Message,
                LastClaimMessage = null,
                UpdatedAtUtc = attemptAtUtc
            };
            if (!TrySaveState(failedState, out failedState))
            {
                return BuildStaleOwnerClaimResult(failedState);
            }
            return new DesktopInstallClaimResult(false, false, $"Install linking failed: {ex.Message}", failedState);
        }
    }

    private static async Task<DesktopInstallClaimResult> ExchangeBrowserCallbackCodeAsync(
        string headId,
        string callbackCode,
        DesktopInstallLinkingState state,
        CancellationToken cancellationToken)
    {
        string? normalizedCallbackCode = NormalizeBrowserCallbackCode(callbackCode);
        if (normalizedCallbackCode is null)
        {
            DesktopInstallLinkingState invalidState = state with
            {
                LastClaimAttemptUtc = DateTimeOffset.UtcNow,
                LastClaimCode = null,
                LastClaimError = "Browser callback code is required.",
                LastClaimMessage = null,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            if (!TrySaveState(invalidState, out invalidState))
            {
                return BuildStaleOwnerClaimResult(invalidState);
            }
            return new DesktopInstallClaimResult(false, false, "Browser callback code is required.", invalidState);
        }

        DesktopInstallLinkingState currentState = RefreshRuntimeMetadata(state, DateTimeOffset.UtcNow);
        DateTimeOffset attemptAtUtc = DateTimeOffset.UtcNow;
        try
        {
            ExchangeInstallBrowserCallbackRequestDto request = new(
                CallbackCode: normalizedCallbackCode,
                InstallationId: currentState.InstallationId,
                HeadId: currentState.HeadId,
                ApplicationVersion: currentState.ApplicationVersion,
                ChannelId: currentState.ChannelId,
                Platform: currentState.Platform,
                Arch: currentState.Arch,
                PublicKey: currentState.PublicKey,
                HostLabel: null);

            using HttpClient client = CreateApiHttpClient(TimeSpan.FromSeconds(20));
            using StringContent content = new(
                JsonSerializer.Serialize(request, JsonOptions),
                Encoding.UTF8,
                MediaTypeNames.Application.Json);
            using HttpResponseMessage response = await client.PostAsync("api/v1/install-linking/callbacks/exchange", content, cancellationToken).ConfigureAwait(false);
            string responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string error = BuildErrorMessage(response, responseText);
                DesktopInstallLinkingState failedState = currentState with
                {
                    LastClaimAttemptUtc = attemptAtUtc,
                    LastClaimCode = null,
                    LastClaimError = error,
                    LastClaimMessage = null,
                    UpdatedAtUtc = attemptAtUtc
                };
                if (!TrySaveState(failedState, out failedState))
                {
                    return BuildStaleOwnerClaimResult(failedState);
                }
                return new DesktopInstallClaimResult(false, false, error, failedState);
            }

            ExchangeInstallBrowserCallbackResponseDto? accepted = JsonSerializer.Deserialize<ExchangeInstallBrowserCallbackResponseDto>(responseText, JsonOptions);
            if (accepted?.Installation is null || accepted.Grant is null || accepted.Callback is null
                || !IsConsistentAcceptedDirectBrowserCallback(accepted, currentState))
            {
                string error = "Hub accepted the browser install callback but returned a response that does not match this installation's request.";
                DesktopInstallLinkingState invalidState = currentState with
                {
                    LastClaimAttemptUtc = attemptAtUtc,
                    LastClaimCode = null,
                    LastClaimError = error,
                    LastClaimMessage = null,
                    UpdatedAtUtc = attemptAtUtc
                };
                if (!TrySaveState(invalidState, out invalidState))
                {
                    return BuildStaleOwnerClaimResult(invalidState);
                }
                return new DesktopInstallClaimResult(false, false, error, invalidState);
            }

            return ApplyAcceptedBrowserCallback(currentState, accepted, attemptAtUtc);
        }
        catch (Exception ex)
        {
            DesktopInstallLinkingState failedState = currentState with
            {
                LastClaimAttemptUtc = attemptAtUtc,
                LastClaimCode = null,
                LastClaimError = ex.Message,
                LastClaimMessage = null,
                UpdatedAtUtc = attemptAtUtc
            };
            if (!TrySaveState(failedState, out failedState))
            {
                return BuildStaleOwnerClaimResult(failedState);
            }
            return new DesktopInstallClaimResult(false, false, $"Install linking failed: {ex.Message}", failedState);
        }
    }

    private static DesktopInstallClaimResult ApplyAcceptedBrowserCallback(
        DesktopInstallLinkingState currentState,
        ExchangeInstallBrowserCallbackResponseDto accepted,
        DateTimeOffset attemptAtUtc)
    {
        bool applied = false;
        DesktopInstallLinkingState claimedState = UpdateCurrentState(currentState.HeadId, latestState =>
        {
            if (!IsSameOwnerAuthority(latestState, currentState)
                || !IsSameInstallCredentialGeneration(latestState, currentState))
            {
                return null;
            }

            applied = true;
            return latestState with
            {
                Status = ClaimedStatus,
                ClaimedAtUtc = latestState.ClaimedAtUtc ?? attemptAtUtc,
                LastClaimAttemptUtc = attemptAtUtc,
                LastClaimCode = null,
                LastClaimError = null,
                LastClaimMessage = accepted.AlreadyClaimed
                    ? "This copy was already linked. Hub refreshed the installation grant from the browser callback."
                    : "This copy is now linked to your Hub account.",
                UpdatedAtUtc = attemptAtUtc,
                HeadId = accepted.Installation.HeadId ?? latestState.HeadId,
                ApplicationVersion = accepted.Installation.Version,
                ChannelId = accepted.Installation.Channel,
                Platform = accepted.Installation.Platform ?? latestState.Platform,
                Arch = accepted.Installation.Arch ?? latestState.Arch,
                GrantId = accepted.Grant.GrantId,
                GrantToken = accepted.Grant.AccessToken,
                GrantIssuedAtUtc = accepted.Grant.IssuedAtUtc,
                GrantExpiresAtUtc = accepted.Grant.ExpiresAtUtc,
                UserId = accepted.Installation.UserId,
                SubjectId = accepted.Installation.SubjectId,
                LinkedEmail = ResolveLinkedEmail(
                    accepted.Installation.UserId,
                    accepted.Installation.SubjectId,
                    latestState.LinkedEmail)
            };
        });
        if (!applied)
        {
            return BuildStaleOwnerClaimResult(claimedState);
        }
        return new DesktopInstallClaimResult(
            true,
            accepted.AlreadyClaimed,
            claimedState.LastClaimMessage ?? "This copy is linked.",
            claimedState);
    }

    private static async Task TryRevokeInstallGrantAsync(
        DesktopInstallLinkingState state,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(state.GrantToken))
        {
            return;
        }

        try
        {
            RevokeInstallationGrantRequestDto request = new(
                InstallationId: state.InstallationId,
                AccessToken: state.GrantToken);

            using HttpClient client = CreateApiHttpClient(TimeSpan.FromSeconds(10));
            using StringContent content = new(
                JsonSerializer.Serialize(request, JsonOptions),
                Encoding.UTF8,
                MediaTypeNames.Application.Json);
            using HttpResponseMessage response = await client.PostAsync("api/v1/install-linking/grants/revoke", content, cancellationToken).ConfigureAwait(false);
            _ = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static DesktopInstallLinkingState CreateInitialState(
        DesktopRuntimeReleaseMetadata release,
        DesktopRuntimePlatformIdentity identity,
        DateTimeOffset now)
    {
        (string publicKey, string privateKey) = CreateInstallationKeyPair();
        return new DesktopInstallLinkingState(
            InstallationId: $"ins-{Guid.NewGuid():N}",
            HeadId: release.HeadId,
            ApplicationVersion: release.Version,
            ChannelId: release.ChannelId,
            Platform: identity.Platform,
            Arch: identity.Arch,
            Status: GuestStatus,
            CreatedAtUtc: now,
            UpdatedAtUtc: now,
            LaunchCount: 0,
            LastStartedAtUtc: null,
            ClaimedAtUtc: null,
            LastPromptDismissedAtUtc: null,
            PublicKey: publicKey,
            PrivateKey: privateKey);
    }

    private static string? NormalizeClaimedOwnerIdentity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    private static DesktopInstallLinkingState RefreshRuntimeMetadata(DesktopInstallLinkingState state, DateTimeOffset now)
    {
        DesktopRuntimeReleaseMetadata release = DesktopRuntimeReleaseMetadata.Load(state.HeadId);
        DesktopRuntimePlatformIdentity identity = DesktopRuntimePlatformIdentity.Current();
        return state with
        {
            HeadId = release.HeadId,
            ApplicationVersion = string.IsNullOrWhiteSpace(release.Version) ? state.ApplicationVersion : release.Version,
            ChannelId = string.IsNullOrWhiteSpace(release.ChannelId) ? state.ChannelId : release.ChannelId,
            Platform = identity.Platform,
            Arch = identity.Arch,
            UpdatedAtUtc = now
        };
    }

    private static DesktopInstallLinkingState SaveState(DesktopInstallLinkingState state)
    {
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(
            state.HeadId,
            new DesktopRuntimePlatformIdentity(state.Platform, state.Arch));
        return DesktopInstallLinkingStateStore.Save(paths, state);
    }

    private static bool TrySaveState(
        DesktopInstallLinkingState state,
        out DesktopInstallLinkingState persisted)
    {
        try
        {
            persisted = SaveState(state);
            return true;
        }
        catch (DesktopInstallLinkingStateConflictException)
        {
            persisted = LoadOrCreateState(state.HeadId);
            return false;
        }
    }

    private static DesktopInstallLinkingState UpdateCurrentState(
        string headId,
        Func<DesktopInstallLinkingState, DesktopInstallLinkingState?> update)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);
        ArgumentNullException.ThrowIfNull(update);

        DesktopRuntimeReleaseMetadata release = DesktopRuntimeReleaseMetadata.Load(headId);
        DesktopRuntimePlatformIdentity identity = DesktopRuntimePlatformIdentity.Current();
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(headId, identity);
        using DesktopInstallLinkingStateStore.StatePathLock stateLock = DesktopInstallLinkingStateStore.Acquire(paths);
        DesktopInstallLinkingState current = LoadOrCreateStateUnderLock(release, identity, paths);
        DesktopInstallLinkingState? proposed = update(current);
        return proposed is null
            ? current
            : DesktopInstallLinkingStateStore.SaveUnderLock(paths, proposed);
    }

    private static DesktopInstallClaimResult BuildStaleOwnerClaimResult(DesktopInstallLinkingState latest)
        => new(
            Succeeded: false,
            AlreadyClaimed: false,
            Message: "Install state or ownership changed while the Hub response was in flight. The stale response was not applied.",
            State: latest);

    private static string? ExtractStartupBrowserCallbackCode(IReadOnlyList<string> args, DesktopInstallLinkingState state)
    {
        if (TryExtractBrowserCallbackCodeFromCallbackUri(Environment.GetEnvironmentVariable(InstallLinkCallbackEnvironmentVariable), out string? callbackCode))
        {
            return callbackCode;
        }

        for (int i = 0; i < args.Count; i++)
        {
            if (TryReadBrowserCallbackCodeFromCallbackArgument(args, i, out string? callbackArgumentCode))
            {
                return callbackArgumentCode;
            }
        }

        foreach (string pendingPath in GetPendingInstallLinkCallbackPaths(state))
        {
            if (!File.Exists(pendingPath))
            {
                continue;
            }

            try
            {
                string pendingValue = File.ReadAllText(pendingPath, Encoding.UTF8);
                if (TryExtractBrowserCallbackCodeFromCallbackUri(pendingValue, out string? pendingCallbackCode))
                {
                    return pendingCallbackCode;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private static string? ExtractStartupClaimCode(IReadOnlyList<string> args, DesktopInstallLinkingState state)
    {
        string? fromEnvironment = NormalizeClaimCode(Environment.GetEnvironmentVariable(ClaimCodeEnvironmentVariable));
        if (fromEnvironment is not null)
        {
            return fromEnvironment;
        }

        if (TryExtractClaimCodeFromCallbackUri(Environment.GetEnvironmentVariable(InstallLinkCallbackEnvironmentVariable), out string? callbackClaimCode))
        {
            return callbackClaimCode;
        }

        for (int i = 0; i < args.Count; i++)
        {
            if (TryReadValueAfterSwitch(args, i, out string? claimCode))
            {
                return claimCode;
            }

            if (TryReadClaimCodeFromCallbackArgument(args, i, out string? callbackArgumentClaimCode))
            {
                return callbackArgumentClaimCode;
            }
        }

        foreach (string pendingPath in GetPendingClaimCodePaths(state))
        {
            if (!File.Exists(pendingPath))
            {
                continue;
            }

            try
            {
                string pendingValue = File.ReadAllText(pendingPath, Encoding.UTF8);
                string? normalizedPendingValue = NormalizeClaimCode(pendingValue);
                if (normalizedPendingValue is not null)
                {
                    return normalizedPendingValue;
                }
            }
            catch (IOException)
            {
                // Fall back to other candidate claim paths.
            }
            catch (UnauthorizedAccessException)
            {
                // Fall back to other candidate claim paths.
            }
        }

        foreach (string pendingPath in GetPendingInstallLinkCallbackPaths(state))
        {
            if (!File.Exists(pendingPath))
            {
                continue;
            }

            try
            {
                string pendingValue = File.ReadAllText(pendingPath, Encoding.UTF8);
                if (TryExtractClaimCodeFromCallbackUri(pendingValue, out string? pendingCallbackClaimCode))
                {
                    return pendingCallbackClaimCode;
                }
            }
            catch (IOException)
            {
                // Fall back to other candidate callback paths.
            }
            catch (UnauthorizedAccessException)
            {
                // Fall back to other candidate callback paths.
            }
        }

        return null;
    }

    public static bool IsHeadlessInstallLinkRequested(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (ArgumentMatchesSwitch(args[i], InstallLinkHeadlessSwitch)
                || ArgumentMatchesSwitch(args[i], InstallLinkConsoleSwitch))
            {
                return true;
            }
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable("CHUMMER_INSTALL_LINK_HEADLESS");
        return IsTruthyEnvironmentValue(fromEnvironment);
    }

    private static bool ShouldOpenHeadlessInstallLinkBrowser()
    {
        string? configured = Environment.GetEnvironmentVariable(InstallLinkHeadlessOpenBrowserEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            return true;
        }

        return !IsFalsyEnvironmentValue(configured);
    }

    private static TimeSpan ResolveHeadlessInstallLinkTimeout()
    {
        string? configured = Environment.GetEnvironmentVariable(InstallLinkHeadlessTimeoutSecondsEnvironmentVariable);
        if (int.TryParse(configured, out int seconds))
        {
            return TimeSpan.FromSeconds(Math.Max(0, seconds));
        }

        return TimeSpan.FromMinutes(10);
    }

    private static bool ArgumentMatchesSwitch(string? arg, string switchName)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return false;
        }

        string normalizedArg = NormalizeSwitchToken(arg);
        string normalizedSwitch = NormalizeSwitchToken(switchName);
        return string.Equals(normalizedArg, normalizedSwitch, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSwitchToken(string value)
    {
        string normalized = value.Trim().Trim('"');
        int equalsIndex = normalized.IndexOf('=');
        int colonIndex = normalized.IndexOf(':');
        int valueSeparatorIndex = equalsIndex >= 0 && colonIndex >= 0
            ? Math.Min(equalsIndex, colonIndex)
            : Math.Max(equalsIndex, colonIndex);
        if (valueSeparatorIndex >= 0)
        {
            normalized = normalized[..valueSeparatorIndex];
        }

        while (normalized.StartsWith("-", StringComparison.Ordinal) || normalized.StartsWith("/", StringComparison.Ordinal))
        {
            normalized = normalized[1..];
        }

        return normalized.Trim();
    }

    private static bool IsTruthyEnvironmentValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = value.Trim();
        return string.Equals(normalized, "1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(normalized, "true", StringComparison.OrdinalIgnoreCase)
               || string.Equals(normalized, "yes", StringComparison.OrdinalIgnoreCase)
               || string.Equals(normalized, "on", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFalsyEnvironmentValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string normalized = value.Trim();
        return string.Equals(normalized, "0", StringComparison.OrdinalIgnoreCase)
               || string.Equals(normalized, "false", StringComparison.OrdinalIgnoreCase)
               || string.Equals(normalized, "no", StringComparison.OrdinalIgnoreCase)
               || string.Equals(normalized, "off", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadValueAfterSwitch(IReadOnlyList<string> args, int index, out string? claimCode)
    {
        claimCode = null;
        string arg = args[index];
        ReadOnlySpan<char> argSpan = arg.AsSpan().Trim();
        if (argSpan.Length == 0)
        {
            return false;
        }

        if (string.Equals(argSpan.ToString(), ClaimCodeSwitch, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Count)
            {
                claimCode = NormalizeClaimCode(args[index + 1]);
                return claimCode is not null;
            }

            return false;
        }

        if (argSpan[0] == '/')
        {
            argSpan = argSpan[1..];
        }
        else if (argSpan[0] == '-')
        {
            argSpan = argSpan[1..];
            if (argSpan.Length > 0 && argSpan[0] == '-')
            {
                argSpan = argSpan[1..];
            }
        }

        string normalizedSwitch = ClaimCodeSwitch.AsSpan(2).ToString();
        string normalizedArg = argSpan.ToString();
        if (string.Equals(normalizedArg, normalizedSwitch, StringComparison.OrdinalIgnoreCase)
            && index + 1 < args.Count)
        {
            claimCode = NormalizeClaimCode(args[index + 1]);
            return claimCode is not null;
        }

        string legacyEqualsPrefix = $"{normalizedSwitch}=";
        if (normalizedArg.StartsWith(legacyEqualsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            claimCode = NormalizeClaimCode(normalizedArg[legacyEqualsPrefix.Length..]);
            return claimCode is not null;
        }

        string legacyColonPrefix = $"{normalizedSwitch}:";
        if (normalizedArg.StartsWith(legacyColonPrefix, StringComparison.OrdinalIgnoreCase))
        {
            claimCode = NormalizeClaimCode(normalizedArg[legacyColonPrefix.Length..]);
            return claimCode is not null;
        }

        return false;
    }

    private static bool TryReadClaimCodeFromCallbackArgument(IReadOnlyList<string> args, int index, out string? claimCode)
    {
        claimCode = null;

        if (index < 0 || index >= args.Count)
        {
            return false;
        }

        string arg = args[index];
        if (TryExtractClaimCodeFromCallbackUri(arg, out claimCode))
        {
            return true;
        }

        ReadOnlySpan<char> argSpan = arg.AsSpan().Trim();
        if (argSpan.Length == 0)
        {
            return false;
        }

        if (string.Equals(argSpan.ToString(), InstallLinkCallbackSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return index + 1 < args.Count && TryExtractClaimCodeFromCallbackUri(args[index + 1], out claimCode);
        }

        if (argSpan[0] == '/')
        {
            argSpan = argSpan[1..];
        }
        else if (argSpan[0] == '-')
        {
            argSpan = argSpan[1..];
            if (argSpan.Length > 0 && argSpan[0] == '-')
            {
                argSpan = argSpan[1..];
            }
        }

        string normalizedSwitch = InstallLinkCallbackSwitch.AsSpan(2).ToString();
        string normalizedArg = argSpan.ToString();
        if (string.Equals(normalizedArg, normalizedSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return index + 1 < args.Count && TryExtractClaimCodeFromCallbackUri(args[index + 1], out claimCode);
        }

        string equalsPrefix = $"{normalizedSwitch}=";
        if (normalizedArg.StartsWith(equalsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return TryExtractClaimCodeFromCallbackUri(normalizedArg[equalsPrefix.Length..], out claimCode);
        }

        string colonPrefix = $"{normalizedSwitch}:";
        if (normalizedArg.StartsWith(colonPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return TryExtractClaimCodeFromCallbackUri(normalizedArg[colonPrefix.Length..], out claimCode);
        }

        return false;
    }

    private static bool TryReadBrowserCallbackCodeFromCallbackArgument(IReadOnlyList<string> args, int index, out string? callbackCode)
    {
        callbackCode = null;

        if (index < 0 || index >= args.Count)
        {
            return false;
        }

        string arg = args[index];
        if (TryExtractBrowserCallbackCodeFromCallbackUri(arg, out callbackCode))
        {
            return true;
        }

        ReadOnlySpan<char> argSpan = arg.AsSpan().Trim();
        if (argSpan.Length == 0)
        {
            return false;
        }

        if (string.Equals(argSpan.ToString(), InstallLinkCallbackSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return index + 1 < args.Count && TryExtractBrowserCallbackCodeFromCallbackUri(args[index + 1], out callbackCode);
        }

        if (argSpan[0] == '/')
        {
            argSpan = argSpan[1..];
        }
        else if (argSpan[0] == '-')
        {
            argSpan = argSpan[1..];
            if (argSpan.Length > 0 && argSpan[0] == '-')
            {
                argSpan = argSpan[1..];
            }
        }

        string normalizedSwitch = InstallLinkCallbackSwitch.AsSpan(2).ToString();
        string normalizedArg = argSpan.ToString();
        if (string.Equals(normalizedArg, normalizedSwitch, StringComparison.OrdinalIgnoreCase))
        {
            return index + 1 < args.Count && TryExtractBrowserCallbackCodeFromCallbackUri(args[index + 1], out callbackCode);
        }

        string equalsPrefix = $"{normalizedSwitch}=";
        if (normalizedArg.StartsWith(equalsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return TryExtractBrowserCallbackCodeFromCallbackUri(normalizedArg[equalsPrefix.Length..], out callbackCode);
        }

        string colonPrefix = $"{normalizedSwitch}:";
        if (normalizedArg.StartsWith(colonPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return TryExtractBrowserCallbackCodeFromCallbackUri(normalizedArg[colonPrefix.Length..], out callbackCode);
        }

        return false;
    }

    private static bool TryExtractStartupAccountLaunchFromArgumentsCore(
        IReadOnlyList<string> args,
        out DesktopStartupAccountLaunchRequest? launch)
    {
        launch = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (TryExtractStartupAccountLaunchFromUri(args[i], out launch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractStartupAccountLaunchFromUri(string? rawValue, out DesktopStartupAccountLaunchRequest? launch)
    {
        launch = null;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        string candidate = rawValue.Trim().Trim('"');
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) || !IsStartupAccountLaunchUri(uri))
        {
            return false;
        }

        Dictionary<string, string> query = ParseQueryParameters(uri.Query);
        string? ticket = query.TryGetValue("ticket", out string? rawTicket) ? NormalizeLaunchTicket(rawTicket) : null;
        string? kind = query.TryGetValue("kind", out string? rawKind) ? NormalizeLaunchKind(rawKind) : null;
        string? resourceId = query.TryGetValue("id", out string? rawId) ? NormalizeLaunchResourceId(rawId) : null;
        if (ticket is null && (kind is null || resourceId is null))
        {
            return false;
        }

        launch = new DesktopStartupAccountLaunchRequest(ticket, kind, resourceId);
        return true;
    }

    private static IReadOnlyList<string> GetPendingClaimCodePaths(DesktopInstallLinkingState state)
    {
        HashSet<string> pendingPaths = [];
        string stateRoot = GetStateRoot();
        foreach (string platform in NormalizePlatformAliases(state.Platform))
        {
            foreach (string architecture in NormalizeArchitectureAliases(state.Arch))
            {
                pendingPaths.Add(Path.Combine(stateRoot, StateRootDirectoryName, state.HeadId, platform, architecture, PendingClaimCodeFileName));
                if (!string.IsNullOrWhiteSpace(platform) && !string.IsNullOrWhiteSpace(architecture))
                {
                    pendingPaths.Add(Path.Combine(stateRoot, StateRootDirectoryName, state.HeadId, $"{platform}-{architecture}", PendingClaimCodeFileName));
                }
            }
        }

        pendingPaths.Add(Path.Combine(GetStateDirectory(stateRoot, state), PendingClaimCodeFileName));
        return pendingPaths.Where(static path => !string.IsNullOrWhiteSpace(path)).ToList();
    }

    private static IReadOnlyList<string> GetPendingInstallLinkCallbackPaths(DesktopInstallLinkingState state)
    {
        HashSet<string> pendingPaths = [];
        string stateRoot = GetStateRoot();
        foreach (string platform in NormalizePlatformAliases(state.Platform))
        {
            foreach (string architecture in NormalizeArchitectureAliases(state.Arch))
            {
                pendingPaths.Add(Path.Combine(stateRoot, StateRootDirectoryName, state.HeadId, platform, architecture, PendingInstallLinkCallbackFileName));
                if (!string.IsNullOrWhiteSpace(platform) && !string.IsNullOrWhiteSpace(architecture))
                {
                    pendingPaths.Add(Path.Combine(stateRoot, StateRootDirectoryName, state.HeadId, $"{platform}-{architecture}", PendingInstallLinkCallbackFileName));
                }
            }
        }

        pendingPaths.Add(Path.Combine(GetStateDirectory(stateRoot, state), PendingInstallLinkCallbackFileName));
        return pendingPaths.Where(static path => !string.IsNullOrWhiteSpace(path)).ToList();
    }

    private static string GetStateDirectory(DesktopInstallLinkingState state)
    {
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(
            state.HeadId,
            new DesktopRuntimePlatformIdentity(state.Platform, state.Arch));
        string stateDirectory = Path.GetDirectoryName(paths.StateFilePath)
            ?? throw new InvalidOperationException("Desktop install-linking state path is invalid.");
        return stateDirectory;
    }

    private static string GetStateDirectory(string stateRoot, DesktopInstallLinkingState state)
    {
        return Path.Combine(stateRoot, StateRootDirectoryName, state.HeadId, state.Platform, state.Arch);
    }

    private static IEnumerable<string> NormalizeArchitectureAliases(string? architecture)
    {
        string normalized = string.IsNullOrWhiteSpace(architecture)
            ? string.Empty
            : architecture.Trim().ToLowerInvariant();

        yield return string.IsNullOrWhiteSpace(normalized) ? string.Empty : normalized;

        if (string.Equals(normalized, "x64", StringComparison.OrdinalIgnoreCase))
        {
            yield return "amd64";
        }

        if (string.Equals(normalized, "amd64", StringComparison.OrdinalIgnoreCase))
        {
            yield return "x64";
        }

        if (string.Equals(normalized, "x86", StringComparison.OrdinalIgnoreCase))
        {
            yield return "i386";
        }
    }

    private static IEnumerable<string> NormalizePlatformAliases(string? platform)
    {
        string normalized = string.IsNullOrWhiteSpace(platform)
            ? string.Empty
            : platform.Trim().ToLowerInvariant();

        HashSet<string> aliases =
        [
            normalized
        ];

        if (string.Equals(normalized, "win", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "windows", StringComparison.OrdinalIgnoreCase))
        {
            aliases.Add("windows");
            aliases.Add("win");
        }

        foreach (string alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                yield return alias;
            }
        }
    }

    private static string GetPendingClaimCodePath(DesktopInstallLinkingState state)
    {
        return Path.Combine(GetStateDirectory(state), PendingClaimCodeFileName);
    }

    private static void TryDeletePendingClaimCode(DesktopInstallLinkingState state)
    {
        foreach (string pendingPath in GetPendingClaimCodePaths(state))
        {
            try
            {
                if (File.Exists(pendingPath))
                {
                    File.Delete(pendingPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void TryDeletePendingInstallLinkCallback(DesktopInstallLinkingState state)
    {
        foreach (string pendingPath in GetPendingInstallLinkCallbackPaths(state))
        {
            try
            {
                if (File.Exists(pendingPath))
                {
                    File.Delete(pendingPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static TimeSpan ResolveRemoteCallbackObservationLifetime()
    {
        // Test hook: a non-positive override shortens the UI's observation window
        // (via ResolveInstallLinkObservationLifetime) without touching production.
        string? overrideSeconds = Environment.GetEnvironmentVariable("CHUMMER_INSTALL_LINK_OBSERVATION_LIFETIME_SECONDS");
        if (double.TryParse(overrideSeconds, out double seconds) && seconds > 0)
        {
            return TimeSpan.FromSeconds(seconds);
        }

        return RemoteCallbackObservationLifetime;
    }

    private static HttpClient CreateApiHttpClient(TimeSpan timeout)
    {
        HttpClient client = new()
        {
            BaseAddress = ResolveApiBaseAddress(),
            Timeout = timeout
        };

        string? apiKey = Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            client.DefaultRequestHeaders.Remove("X-Api-Key");
            client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        }

        return client;
    }

    private static Uri ResolveApiBaseAddress()
    {
        string? configured = Environment.GetEnvironmentVariable(ApiBaseUrlEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = Environment.GetEnvironmentVariable(WebBaseUrlEnvironmentVariable);
        }
        if (!string.IsNullOrWhiteSpace(configured) && Uri.TryCreate(configured, UriKind.Absolute, out Uri? uri))
        {
            return uri;
        }

        return ResolvePublicPortalBaseAddress();
    }

    private static Uri ResolvePublicWebAddress()
        => DesktopPublicPortalRuntime.ResolvePublicPortalBaseAddress();

    private static bool TryOpenPublicPortal(string relativePath)
    {
        Uri uri = ResolvePublicWebAddress();
        return DesktopCrashRuntime.TryOpenPathInShell(new Uri(uri, relativePath).ToString());
    }

    private static bool TryOpenPublicPortalForInstallState(
        DesktopInstallLinkingState state,
        string relativePath,
        out string absoluteUri,
        out string? failureReason)
    {
        Uri uri = ResolvePublicWebAddress();
        absoluteUri = new Uri(uri, relativePath).ToString();
        bool opened = DesktopCrashRuntime.TryOpenPathInShell(absoluteUri, out failureReason);
        RecordBrowserDispatchAttempt(state, absoluteUri, opened ? null : failureReason);
        return opened;
    }

    private static void RecordBrowserDispatchAttempt(
        DesktopInstallLinkingState state,
        string absoluteUri,
        string? failureReason)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? normalizedFailure = NormalizeBrowserDispatchFailure(failureReason);
        try
        {
            UpdateCurrentState(state.HeadId, currentState =>
            {
                if (!string.Equals(currentState.InstallationId, state.InstallationId, StringComparison.Ordinal)
                    || currentState.OwnerTransitionRevision != state.OwnerTransitionRevision)
                {
                    return null;
                }

                string? claimError = currentState.LastClaimError;
                if (normalizedFailure is not null && !IsClaimed(currentState))
                {
                    claimError = $"Browser claim could not open automatically: {normalizedFailure}";
                }
                else if (claimError?.StartsWith("Browser handoff could not open automatically:", StringComparison.OrdinalIgnoreCase) == true
                    || claimError?.StartsWith("Browser claim could not open automatically:", StringComparison.OrdinalIgnoreCase) == true)
                {
                    claimError = null;
                }

                return currentState with
                {
                    LastBrowserDispatchAttemptUtc = now,
                    LastBrowserDispatchUri = string.IsNullOrWhiteSpace(absoluteUri) ? null : absoluteUri.Trim(),
                    LastBrowserDispatchFailure = normalizedFailure,
                    LastClaimError = claimError,
                    UpdatedAtUtc = now
                };
            });
        }
        catch
        {
        }
    }

    private static string? NormalizeBrowserDispatchFailure(string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(failureReason))
        {
            return null;
        }

        string normalized = failureReason.Trim();
        return normalized.Length <= 600
            ? normalized
            : $"{normalized[..597]}...";
    }

    private static string BuildSupportPortalRelativePath(SupportPortalPrefill prefill)
    {
        List<string> query = [];
        AppendQueryParameter(query, "kind", prefill.Kind);
        AppendQueryParameter(query, "title", prefill.Title);
        AppendQueryParameter(query, "summary", prefill.Summary);
        AppendQueryParameter(query, "detail", prefill.Detail);
        AppendQueryParameter(query, "installationId", prefill.InstallationId);
        AppendQueryParameter(query, "applicationVersion", prefill.ApplicationVersion);
        AppendQueryParameter(query, "releaseChannel", prefill.ReleaseChannel);
        AppendQueryParameter(query, "headId", prefill.HeadId);
        AppendQueryParameter(query, "platform", prefill.Platform);
        AppendQueryParameter(query, "arch", prefill.Arch);
        return query.Count == 0
            ? "/contact"
            : $"/contact?{string.Join("&", query)}";
    }

    private static void AppendQueryParameter(List<string> query, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        query.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value.Trim())}");
    }

    private static string RemoteCallbackOperationId(string nonce)
        => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)), 0, 24)
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static RemoteCallbackPollRequest? ReadRetainedRemoteCallbackRequest(DesktopInstallLinkingState state)
    {
        if (state.BrowserApprovalRequest is null)
            return null;
        RemoteCallbackPollRequest? request = JsonSerializer.Deserialize<RemoteCallbackPollRequest>(state.BrowserApprovalRequest, JsonOptions);
        if (request is null || string.IsNullOrWhiteSpace(request.Nonce)
            || request.OperationId != RemoteCallbackOperationId(request.Nonce)
            || string.IsNullOrWhiteSpace(state.BrowserApprovalReturnState)
            || request.InstallationId != state.InstallationId || request.HeadId != state.HeadId
            || request.Platform != state.Platform || request.Arch != state.Arch
            || !TryExportRemoteCallbackPublicKey(state.PublicKey, out string? key) || request.PublicKey != key)
            throw new InvalidOperationException("The retained browser approval belongs to a different installation context. Recover that approval before starting another.");
        // The retained request carries the approval's ORIGINAL application version and
        // channel: it is the immutable signed target of that operation, not a claim
        // about the process performing recovery. An application update refreshes the
        // runtime metadata above, but it must not strand the retained operation —
        // recovery keeps polling the exact signed request within the reuse window.
        return request;
    }

    private static bool TryPrepareBrowserApproval(
        DesktopInstallLinkingState expected,
        out DesktopInstallLinkingState prepared,
        out string? failure)
    {
        prepared = expected;
        failure = null;
        if (IsClaimed(expected) || !TryExportRemoteCallbackPublicKey(expected.PublicKey, out _))
            return true;
        try
        {
            bool ready = false;
            prepared = UpdateCurrentState(expected.HeadId, current =>
            {
                if (!IsSameOwnerAuthority(current, expected) || !IsSameInstallCredentialGeneration(current, expected))
                    return null;
                if (current.BrowserApprovalUncertain)
                    return null;
                RemoteCallbackPollRequest? retained = current.BrowserApprovalTerminal
                    ? null : ReadRetainedRemoteCallbackRequest(current);
                if (retained is not null && !current.BrowserApprovalTerminal)
                {
                    ready = true;
                    return null;
                }
                DesktopInstallLinkingState fresh = current with { BrowserApprovalRequest = null };
                RemoteCallbackPollRequest request = CreateRemoteCallbackPollRequest(fresh)
                    ?? throw new InvalidOperationException("The installation key could not sign the browser approval.");
                ready = true;
                return fresh with
                {
                    BrowserApprovalRequest = JsonSerializer.Serialize(request, JsonOptions),
                    BrowserApprovalReturnState = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant(),
                    BrowserApprovalUncertain = false,
                    BrowserApprovalTerminal = false,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
            });
            if (!ready)
            {
                failure = "An earlier browser approval still needs to be checked. Keep this copy open while it recovers; a new approval has not been started.";
            }
            return ready;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            failure = "The saved browser approval could not be prepared. Your existing approval has been retained.";
            return false;
        }
    }

    private static bool TryRetainRemoteCallbackRequest(
        DesktopInstallLinkingState expected, RemoteCallbackPollRequest request,
        bool uncertain, bool terminal, out DesktopInstallLinkingState saved)
    {
        bool retained = false;
        saved = UpdateCurrentState(expected.HeadId, current =>
        {
            if (!IsSameOwnerAuthority(current, expected) || IsClaimed(current)
                || !IsSameInstallCredentialGeneration(current, expected)
                || current.BrowserApprovalRequest != expected.BrowserApprovalRequest
                || current.BrowserApprovalUncertain != expected.BrowserApprovalUncertain
                || current.BrowserApprovalTerminal != expected.BrowserApprovalTerminal)
                return null;
            retained = true;
            return current with
            {
                BrowserApprovalRequest = JsonSerializer.Serialize(request, JsonOptions),
                BrowserApprovalUncertain = uncertain,
                BrowserApprovalTerminal = terminal,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
        });
        return retained;
    }

    private static void StartRemoteBrowserCallbackPolling(DesktopInstallLinkingState state)
    {
        if (IsClaimed(state)
            || state.BrowserApprovalRequest is null || state.BrowserApprovalTerminal
            || string.IsNullOrWhiteSpace(state.PrivateKey)
            || !TryExportRemoteCallbackPublicKey(state.PublicKey, out _)
            || !RemoteCallbackPolls.TryAdd(state.InstallationId, 0))
        {
            return;
        }

        // A predecessor can still be finishing while the next generation
        // starts. Retain both handles until their own final state access ends.
        string pollTaskId = state.InstallationId + "/" + Guid.NewGuid().ToString("N");
        TaskCompletionSource registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task pollTask = null!;
        pollTask = Task.Run(async () =>
        {
            // The worker cannot observe the captured Task before assignment,
            // and callers can join it as soon as start returns.
            await registered.Task.ConfigureAwait(false);
            try
            {
                // Multiple workspace processes may share the installation. A
                // callback must not introduce a second proof sender while a
                // different window still owns an uncertain in-flight request.
                using FileStream? pollLease = TryAcquireRemoteCallbackPollLease(state);
                if (pollLease is not null)
                    await PollRemoteBrowserCallbackAsync(state, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    RemoteCallbackPolls.TryRemove(state.InstallationId, out _);
                    DesktopInstallLinkingState latest = LoadOrCreateState(state.HeadId);
                    if (IsSameOwnerAuthority(latest, state) && !IsClaimed(latest)
                        && latest.BrowserApprovalReturnState != state.BrowserApprovalReturnState)
                        StartRemoteBrowserCallbackPolling(latest);
                }
                finally
                {
                    // Remove only this worker; a successor may still be active.
                    RemoteCallbackPollTasks.TryRemove(
                        new KeyValuePair<string, Task>(pollTaskId, pollTask));
                }
            }
        });
        RemoteCallbackPollTasks[pollTaskId] = pollTask;
        registered.SetResult();
    }

    private static FileStream? TryAcquireRemoteCallbackPollLease(DesktopInstallLinkingState state)
    {
        DesktopInstallLinkingPaths paths = DesktopInstallLinkingPaths.Create(state.HeadId,
            new DesktopRuntimePlatformIdentity(state.Platform, state.Arch));
        try
        {
            return new FileStream(paths.StateFilePath + ".poll", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // Another process keeps the sole send authority. UI observation of
            // the durable state can continue; never queue a blind claim replay.
            return null;
        }
    }

    private static async Task PollRemoteBrowserCallbackAsync(
        DesktopInstallLinkingState initialState,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(ResolveRemoteCallbackObservationLifetime());
        int transientFailures = 0;
        bool waitingStateRecorded = false;
        if (initialState.BrowserApprovalRequest is null
            && !TryPrepareBrowserApproval(initialState, out initialState, out _))
            return;
        RemoteCallbackPollRequest? retainedRequest = ReadRetainedRemoteCallbackRequest(initialState);
        if (retainedRequest is null || initialState.BrowserApprovalTerminal)
            return;
        bool awaitingDefinitiveOutcome = initialState.BrowserApprovalUncertain;
        using HttpClient client = CreateApiHttpClient(TimeSpan.FromSeconds(20));
        while (DateTimeOffset.UtcNow < deadline)
        {
            DesktopInstallLinkingState currentState = LoadOrCreateState(initialState.HeadId);
            if (!IsSameOwnerAuthority(currentState, initialState)
                || currentState.BrowserApprovalReturnState != initialState.BrowserApprovalReturnState
                || currentState.BrowserApprovalTerminal
                || IsClaimed(currentState))
            {
                return;
            }

            RemoteCallbackProofReuseDecision reuseDecision =
                ResolveRemoteCallbackProofReuseDecision(
                    retainedRequest,
                    awaitingDefinitiveOutcome,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (reuseDecision == RemoteCallbackProofReuseDecision.EnterExplicitRecovery)
            {
                // The last send's outcome is still unknown and this proof can no longer
                // be replayed. Quietly minting a fresh proof here could present a new
                // approval as the recovery of one the Hub may have already completed,
                // so the loop stops with an explicit recovery request instead.
                RecordRemoteCallbackPollFailure(
                    currentState,
                    "The secure browser approval could not be confirmed before its request expired. If the browser already approved this copy, check the linked installations on your account before starting a new link.");
                return;
            }
            if (reuseDecision == RemoteCallbackProofReuseDecision.ResignAfterDefinitiveOutcome)
            {
                retainedRequest = CreateRemoteCallbackPollRequest(currentState);
                if (retainedRequest is null)
                {
                    RecordRemoteCallbackPollFailure(
                        currentState,
                        "Chummer could not sign the secure browser approval with this installation key. Start a fresh link from the app.");
                    return;
                }
            }

            try
            {
                // Save the exact signed request as uncertain before dispatch. A
                // restart or lost response can only retry this same operation.
                if (!TryRetainRemoteCallbackRequest(currentState, retainedRequest!, true, false, out currentState))
                    return;
                using StringContent content = new(
                    JsonSerializer.Serialize(retainedRequest, JsonOptions),
                    Encoding.UTF8,
                    MediaTypeNames.Application.Json);
                using HttpResponseMessage response = await client.PostAsync(
                    "api/v1/install-linking/callbacks/poll",
                    content,
                    cancellationToken).ConfigureAwait(false);
                string responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    if (!TryRetainRemoteCallbackRequest(currentState, retainedRequest!, false, false, out currentState))
                        return;
                    transientFailures = 0;
                    awaitingDefinitiveOutcome = false;
                    if (!waitingStateRecorded)
                    {
                        RecordRemoteCallbackPollWaiting(currentState);
                        waitingStateRecorded = true;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(1250), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (IsTransientRemoteCallbackStatus(response.StatusCode))
                {
                    // The request may or may not have reached the Hub. Replay the
                    // identical signed proof so a lost successful response can be
                    // recovered through the Hub's redemption receipt instead of
                    // being stranded behind a freshly signed, differently bound poll.
                    awaitingDefinitiveOutcome = true;
                    transientFailures += 1;
                    await Task.Delay(ResolveRemoteCallbackRetryDelay(response, transientFailures), cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    // A retry of an uncertain send must not turn an expired proof
                    // into permission to replace an outcome that may have committed.
                    if (!TryRetainRemoteCallbackRequest(currentState, retainedRequest!, awaitingDefinitiveOutcome, !awaitingDefinitiveOutcome, out currentState))
                        return;
                    RecordRemoteCallbackPollFailure(currentState, BuildErrorMessage(response, responseText));
                    return;
                }

                ExchangeInstallBrowserCallbackResponseDto? accepted =
                    JsonSerializer.Deserialize<ExchangeInstallBrowserCallbackResponseDto>(responseText, JsonOptions);
                if (accepted?.Installation is null || accepted.Grant is null || accepted.Callback is null
                    || !IsConsistentAcceptedBrowserCallback(accepted, retainedRequest))
                {
                    // A wrong, stale or internally inconsistent response must never
                    // change local link state: the retained operation stays exactly
                    // as it was, so a correct response can still recover it later.
                    RecordRemoteCallbackPollFailure(
                        currentState,
                        "Hub accepted the remote browser callback but returned a response that does not match this installation's approved request.");
                    return;
                }

                ApplyAcceptedBrowserCallback(currentState, accepted, DateTimeOffset.UtcNow);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (HttpRequestException) when (DateTimeOffset.UtcNow < deadline)
            {
                awaitingDefinitiveOutcome = true;
                transientFailures += 1;
                await Task.Delay(ResolveRemoteCallbackRetryDelay(null, transientFailures), cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
            {
                awaitingDefinitiveOutcome = true;
                transientFailures += 1;
                await Task.Delay(ResolveRemoteCallbackRetryDelay(null, transientFailures), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RecordRemoteCallbackPollFailure(currentState, ex.Message);
                return;
            }
        }

        DesktopInstallLinkingState finalState = LoadOrCreateState(initialState.HeadId);
        if (!IsClaimed(finalState)
            && IsSameOwnerAuthority(finalState, initialState))
        {
            RecordRemoteCallbackPollFailure(
                finalState,
                "Browser approval is still unresolved. Keep the existing approval for recovery before starting another.");
        }
    }

    private static bool IsSameOwnerAuthority(
        DesktopInstallLinkingState current,
        DesktopInstallLinkingState expected)
        => string.Equals(current.InstallationId, expected.InstallationId, StringComparison.Ordinal)
           && current.OwnerTransitionRevision == expected.OwnerTransitionRevision;

    // A successful poll response must describe the operation that was actually
    // requested before its grant and account identity are copied into local state.
    // "The local context has not changed" and "the response belongs to this local
    // installation" are different guarantees: the owner/credential-generation checks
    // inside ApplyAcceptedBrowserCallback cover the former; this covers the latter.
    // The approved version/channel are compared against the RETAINED request — the
    // immutable signed target of the operation — not against the running process,
    // so an application update can never invalidate its own recovery.
    private static bool IsConsistentAcceptedBrowserCallback(
        ExchangeInstallBrowserCallbackResponseDto accepted,
        RemoteCallbackPollRequest request)
        => IsConsistentAcceptedBrowserCallback(
            accepted,
            request.InstallationId,
            request.HeadId,
            request.ApplicationVersion,
            request.ChannelId,
            request.Platform,
            request.Arch,
            request.PublicKey,
            requireCallbackPublicKey: true);

    // Direct browser approvals can omit the approval key. The returned installation
    // must still bind to the current key, and any supplied approval key must match.
    // The local state's metadata remains the approved target of this exchange.
    private static bool IsConsistentAcceptedDirectBrowserCallback(
        ExchangeInstallBrowserCallbackResponseDto accepted,
        DesktopInstallLinkingState state)
        => IsConsistentAcceptedBrowserCallback(
            accepted,
            state.InstallationId,
            state.HeadId,
            state.ApplicationVersion,
            state.ChannelId,
            state.Platform,
            state.Arch,
            state.PublicKey,
            requireCallbackPublicKey: false);

    private static bool IsConsistentAcceptedBrowserCallback(
        ExchangeInstallBrowserCallbackResponseDto accepted,
        string installationId,
        string headId,
        string applicationVersion,
        string channelId,
        string platform,
        string arch,
        string publicKey,
        bool requireCallbackPublicKey)
    {
        bool callbackPublicKeyMatches = accepted.Callback.PublicKey is null
            ? !requireCallbackPublicKey
            : !string.IsNullOrWhiteSpace(accepted.Callback.PublicKey)
              && string.Equals(accepted.Callback.PublicKey, publicKey, StringComparison.Ordinal);
        if (!string.Equals(accepted.Callback.InstallationId, installationId, StringComparison.Ordinal)
            || !string.Equals(accepted.Callback.HeadId, headId, StringComparison.Ordinal)
            || !string.Equals(accepted.Callback.Platform, platform, StringComparison.Ordinal)
            || !string.Equals(accepted.Callback.Arch, arch, StringComparison.Ordinal)
            || !callbackPublicKeyMatches
            || !string.Equals(accepted.Callback.Version, applicationVersion, StringComparison.Ordinal)
            || !string.Equals(accepted.Callback.Channel, channelId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(accepted.Installation.InstallationId, installationId, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.PublicKey, publicKey, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.HeadId, headId, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.Platform, platform, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.Arch, arch, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.Version, applicationVersion, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.Channel, channelId, StringComparison.Ordinal))
        {
            return false;
        }

        // Mutual consistency of the returned objects: the grant must belong to the
        // same installation, the callback must reference that grant, and the account
        // identity fields must agree across callback, installation and grant.
        string? userId = accepted.Installation.UserId;
        string? subjectId = accepted.Installation.SubjectId;
        if (!string.Equals(accepted.Grant.InstallationId, installationId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(accepted.Callback.GrantId)
            || !string.Equals(accepted.Callback.GrantId, accepted.Grant.GrantId, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.GrantId, accepted.Grant.GrantId, StringComparison.Ordinal)
            || !string.Equals(accepted.Callback.UserId, userId, StringComparison.Ordinal)
            || !string.Equals(accepted.Callback.SubjectId, subjectId, StringComparison.Ordinal)
            || !string.Equals(accepted.Grant.UserId, userId, StringComparison.Ordinal)
            || !string.Equals(accepted.Grant.SubjectId, subjectId, StringComparison.Ordinal))
        {
            return false;
        }

        // Grant usability: the credential must be present and the grant must be in
        // a state a linked client can actually use.
        if (!string.IsNullOrWhiteSpace(accepted.Grant.AccessToken)
            && !string.IsNullOrWhiteSpace(accepted.Grant.GrantId)
            && !string.IsNullOrWhiteSpace(userId)
            && !string.IsNullOrWhiteSpace(subjectId)
            && string.Equals(accepted.Grant.Status, "active", StringComparison.OrdinalIgnoreCase))
        {
            // Grant time-validity (shared helper): never adopt an already-expired,
            // implausibly future-issued, or internally reversed credential.
            return IsGrantTimeValid(
                accepted.Grant.IssuedAtUtc,
                accepted.Grant.ExpiresAtUtc,
                DateTimeOffset.UtcNow);
        }
        return false;
    }

    // A redeemed claim response must bind to the installation that sent the
    // request: installation identity (id, key, approved target), mutual
    // consistency of the ticket/installation/grant references and account
    // identity, grant usability, and grant time-validity at redemption time.
    private static bool IsConsistentRedeemedClaimResponse(
        RedeemInstallClaimResponseDto accepted,
        string installationId,
        string headId,
        string applicationVersion,
        string channelId,
        string platform,
        string arch,
        string publicKey,
        DateTimeOffset now)
    {
        if (!string.Equals(accepted.Installation.InstallationId, installationId, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.PublicKey, publicKey, StringComparison.Ordinal)
            || !(accepted.Installation.HeadId is null
                || string.Equals(accepted.Installation.HeadId, headId, StringComparison.Ordinal))
            || !string.Equals(accepted.Installation.Version, applicationVersion, StringComparison.Ordinal)
            || !string.Equals(accepted.Installation.Channel, channelId, StringComparison.Ordinal)
            || !(accepted.Installation.Platform is null
                || string.Equals(accepted.Installation.Platform, platform, StringComparison.Ordinal))
            || !(accepted.Installation.Arch is null
                || string.Equals(accepted.Installation.Arch, arch, StringComparison.Ordinal)))
        {
            return false;
        }

        // Mutual consistency: the ticket and the grant must belong to the same
        // installation and the same account identity as the returned installation.
        if (string.IsNullOrWhiteSpace(accepted.Ticket.TicketId)
            || !(accepted.Ticket.InstallationId is null
                || string.Equals(accepted.Ticket.InstallationId, installationId, StringComparison.Ordinal))
            || !(accepted.Installation.ClaimTicketId is null
                || string.Equals(accepted.Installation.ClaimTicketId, accepted.Ticket.TicketId, StringComparison.Ordinal))
            || !string.Equals(accepted.Installation.GrantId, accepted.Grant.GrantId, StringComparison.Ordinal)
            || !string.Equals(accepted.Ticket.UserId, accepted.Installation.UserId, StringComparison.Ordinal)
            || !string.Equals(accepted.Ticket.SubjectId, accepted.Installation.SubjectId, StringComparison.Ordinal)
            || !string.Equals(accepted.Grant.InstallationId, installationId, StringComparison.Ordinal)
            || !string.Equals(accepted.Grant.UserId, accepted.Installation.UserId, StringComparison.Ordinal)
            || !string.Equals(accepted.Grant.SubjectId, accepted.Installation.SubjectId, StringComparison.Ordinal))
        {
            return false;
        }

        // Grant usability: the credential must be present and the grant must be in
        // a state a linked client can actually use.
        if (string.IsNullOrWhiteSpace(accepted.Grant.AccessToken)
            || string.IsNullOrWhiteSpace(accepted.Grant.GrantId)
            || string.IsNullOrWhiteSpace(accepted.Installation.UserId)
            || string.IsNullOrWhiteSpace(accepted.Installation.SubjectId)
            || !string.Equals(accepted.Grant.Status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Grant time-validity (shared helper): never adopt an already-expired,
        // implausibly future-issued, or internally reversed credential.
        return IsGrantTimeValid(
            accepted.Grant.IssuedAtUtc,
            accepted.Grant.ExpiresAtUtc,
            now);
    }

    // Shared grant-time validation for the browser-callback and claim-code
    // redemption acceptance paths so the two cannot drift (audit 2026-11-08:
    // the issuance/expiry interval ordering was never established). A
    // credential is adoptable only when it has not already expired at
    // validationTime, its issuance does not exceed the five-minute clock
    // tolerance mirrored from the Hub's remote-proof clock-skew window, and —
    // whenever both timestamps are present — expiry lies strictly after
    // issuance. Missing timestamps keep their existing optional-field
    // contract; the clock tolerance governs the relationship between two
    // clocks and never justifies a reversed validity interval.
    internal static bool IsGrantTimeValid(
        DateTimeOffset? issuedAtUtc,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset validationTime)
    {
        if (expiresAtUtc is DateTimeOffset expires && expires <= validationTime)
        {
            return false;
        }

        if (issuedAtUtc is DateTimeOffset issued &&
            issued > validationTime.AddMinutes(5))
        {
            return false;
        }

        if (issuedAtUtc is DateTimeOffset issuedAt &&
            expiresAtUtc is DateTimeOffset expiresAt &&
            expiresAt <= issuedAt)
        {
            return false;
        }

        return true;
    }

    private static bool IsSameInstallCredentialGeneration(
        DesktopInstallLinkingState current,
        DesktopInstallLinkingState expected)
        => string.Equals(current.PublicKey, expected.PublicKey, StringComparison.Ordinal)
           && string.Equals(current.GrantId, expected.GrantId, StringComparison.Ordinal)
           && string.Equals(current.GrantToken, expected.GrantToken, StringComparison.Ordinal)
           && current.GrantIssuedAtUtc == expected.GrantIssuedAtUtc
           && current.GrantExpiresAtUtc == expected.GrantExpiresAtUtc;

    // The Hub accepts a remote proof within a five-minute clock-skew window. Stop
    // replaying a proof well before that boundary so a retried request can never be
    // rejected purely for its age, and never re-sign on top of an unresolved send.
    private const long RemoteCallbackProofReuseSeconds = 240;

    /// <summary>
    /// Test hook: a positive override shortens the proof-reuse window so
    /// in-flight-across-boundary timing can be exercised without multi-minute
    /// wall-clock waits. Production behavior is unchanged without the
    /// environment variable.
    /// </summary>
    internal static long ResolveRemoteCallbackProofReuseSecondsForTests()
    {
        string? overrideSeconds = Environment.GetEnvironmentVariable("CHUMMER_PROOF_REUSE_SECONDS");
        if (long.TryParse(overrideSeconds, out long seconds) && seconds > 0
            && seconds < RemoteCallbackProofReuseSeconds)
        {
            return seconds;
        }

        return RemoteCallbackProofReuseSeconds;
    }

    /// <summary>
    /// The runtime browser-callback poll observes the active operation for up to
    /// this long before giving up on automatic recovery. The install-linking
    /// dialog mirrors the same lifetime so its observation never ends while the
    /// operation it displays is still being polled.
    /// </summary>
    public static readonly TimeSpan RemoteCallbackObservationLifetime = TimeSpan.FromMinutes(15);

    private enum RemoteCallbackProofReuseDecision
    {
        Reuse,
        ResignAfterDefinitiveOutcome,
        EnterExplicitRecovery
    }

    private static RemoteCallbackProofReuseDecision ResolveRemoteCallbackProofReuseDecision(
        RemoteCallbackPollRequest? retainedRequest,
        bool awaitingDefinitiveOutcome,
        long nowUnixSeconds)
    {
        if (retainedRequest is null)
        {
            return RemoteCallbackProofReuseDecision.ResignAfterDefinitiveOutcome;
        }

        if (nowUnixSeconds - retainedRequest.IssuedAtUnixSeconds < ResolveRemoteCallbackProofReuseSecondsForTests())
        {
            return RemoteCallbackProofReuseDecision.Reuse;
        }

        return awaitingDefinitiveOutcome
            ? RemoteCallbackProofReuseDecision.EnterExplicitRecovery
            : RemoteCallbackProofReuseDecision.ResignAfterDefinitiveOutcome;
    }

    private static bool IsTransientRemoteCallbackStatus(HttpStatusCode statusCode)
        => statusCode is HttpStatusCode.NotFound
            or HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout
            || (int)statusCode == 425;

    private static TimeSpan ResolveRemoteCallbackRetryDelay(
        HttpResponseMessage? response,
        int failureCount)
    {
        TimeSpan? retryAfter = response?.Headers.RetryAfter?.Delta;
        if (!retryAfter.HasValue && response?.Headers.RetryAfter?.Date is DateTimeOffset retryAt)
        {
            retryAfter = retryAt - DateTimeOffset.UtcNow;
        }

        if (retryAfter.HasValue
            && retryAfter.Value > TimeSpan.Zero
            && retryAfter.Value <= TimeSpan.FromSeconds(15))
        {
            return retryAfter.Value;
        }

        double exponentialMilliseconds = Math.Min(
            1250 * Math.Pow(1.7, Math.Clamp(failureCount - 1, 0, 8)),
            8000);
        return TimeSpan.FromMilliseconds(exponentialMilliseconds + Random.Shared.Next(80, 280));
    }

    private static RemoteCallbackPollRequest? CreateRemoteCallbackPollRequest(
        DesktopInstallLinkingState state)
    {
        if (!TryExportRemoteCallbackPublicKey(state.PublicKey, out string? publicKey))
        {
            return null;
        }

        long issuedAtUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        RemoteCallbackPollRequest? retained = ReadRetainedRemoteCallbackRequest(state);
        string nonce = retained?.Nonce
            ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        // A recovery re-sign keeps the retained operation's ORIGINAL application
        // version and channel: the signed target of an existing approval must not
        // drift just because the recovering process was updated in between. Only a
        // fresh approval (no retained request) signs with the current metadata.
        string applicationVersion = retained?.ApplicationVersion ?? state.ApplicationVersion;
        string channelId = retained?.ChannelId ?? state.ChannelId;
        byte[] payload = BuildRemoteCallbackProofPayload(
            state.InstallationId,
            state.HeadId,
            applicationVersion,
            channelId,
            state.Platform,
            state.Arch,
            issuedAtUnixSeconds,
            nonce);
        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(state.PrivateKey);
            if (rsa.KeySize is < 2048 or > 4096)
            {
                return null;
            }

            string signature = Convert.ToBase64String(
                rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            return new RemoteCallbackPollRequest(
                InstallationId: state.InstallationId,
                HeadId: state.HeadId,
                ApplicationVersion: applicationVersion,
                ChannelId: channelId,
                Platform: state.Platform,
                Arch: state.Arch,
                PublicKey: publicKey!,
                IssuedAtUnixSeconds: issuedAtUnixSeconds,
                Nonce: nonce,
                Signature: signature,
                HostLabel: null,
                OperationId: RemoteCallbackOperationId(nonce));
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool TryExportRemoteCallbackPublicKey(string? publicKeyPem, out string? publicKey)
    {
        publicKey = null;
        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return false;
        }

        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            if (rsa.KeySize is < 2048 or > 4096)
            {
                return false;
            }

            publicKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static byte[] BuildRemoteCallbackProofPayload(
        string installationId,
        string headId,
        string applicationVersion,
        string channelId,
        string platform,
        string arch,
        long issuedAtUnixSeconds,
        string nonce)
        => Encoding.UTF8.GetBytes(string.Join(
            '\n',
            RemoteCallbackProofContext,
            installationId,
            headId,
            applicationVersion,
            channelId,
            platform,
            arch,
            issuedAtUnixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nonce));

    private static void RecordRemoteCallbackPollFailure(
        DesktopInstallLinkingState state,
        string failureReason)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string normalizedFailure = string.IsNullOrWhiteSpace(failureReason)
            ? "Remote browser approval failed."
            : failureReason.Trim();
        if (normalizedFailure.Length > MaxRemoteCallbackFailureLength)
        {
            normalizedFailure = normalizedFailure[..MaxRemoteCallbackFailureLength];
        }

        UpdateCurrentState(state.HeadId, latestState =>
        {
            if (IsClaimed(latestState)
                || !string.Equals(latestState.InstallationId, state.InstallationId, StringComparison.Ordinal)
                || latestState.OwnerTransitionRevision != state.OwnerTransitionRevision)
            {
                return null;
            }

            return latestState with
            {
                LastClaimAttemptUtc = now,
                LastClaimError = normalizedFailure,
                LastClaimMessage = null,
                UpdatedAtUtc = now
            };
        });
    }

    private static void RecordRemoteCallbackPollWaiting(DesktopInstallLinkingState state)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        UpdateCurrentState(state.HeadId, latestState =>
        {
            if (IsClaimed(latestState)
                || !string.Equals(latestState.InstallationId, state.InstallationId, StringComparison.Ordinal)
                || latestState.OwnerTransitionRevision != state.OwnerTransitionRevision)
            {
                return null;
            }

            return latestState with
            {
                LastClaimAttemptUtc = now,
                LastClaimError = null,
                LastClaimMessage = "Secure approval is open. Waiting for your account confirmation and device-key handoff.",
                UpdatedAtUtc = now
            };
        });
    }

    private static string BuildInstallLinkCallbackUri(DesktopInstallLinkingState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        try
        {
            AppLocalCallbackListenerState listenerState = EnsureAppLocalCallbackListenerStarted();
            UriBuilder builder = new(listenerState.BaseAddress);
            builder.Path = AppLocalInstallLinkCallbackPath;
            builder.Query = $"state=desktop&installationId={Uri.EscapeDataString(state.InstallationId)}&headId={Uri.EscapeDataString(state.HeadId)}";
            return builder.Uri.ToString();
        }
        catch (Exception)
        {
            return "chummer://install-link";
        }
    }

    private static AppLocalCallbackListenerState EnsureAppLocalCallbackListenerStarted()
    {
        lock (AppLocalCallbackListenerSync)
        {
            if (_appLocalCallbackListener is not null)
            {
                return _appLocalCallbackListener;
            }

            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            AppLocalCallbackListenerState state = new(
                listener,
                new Uri($"http://127.0.0.1:{port}/", UriKind.Absolute));
            _ = Task.Run(() => RunAppLocalCallbackListenerAsync(state));
            _appLocalCallbackListener = state;
            return state;
        }
    }

    private static async Task RunAppLocalCallbackListenerAsync(AppLocalCallbackListenerState listenerState)
    {
        while (true)
        {
            TcpClient? client = null;
            try
            {
                client = await listenerState.Listener.AcceptTcpClientAsync().ConfigureAwait(false);
                _ = Task.Run(() => ProcessAppLocalCallbackClientAsync(listenerState, client));
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch
            {
                client?.Dispose();
            }
        }
    }

    private static async Task ProcessAppLocalCallbackClientAsync(AppLocalCallbackListenerState listenerState, TcpClient client)
    {
        using (client)
        {
            try
            {
                using NetworkStream stream = client.GetStream();
                using StreamReader reader = new(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

                string? requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                {
                    await WriteAppLocalCallbackResponseAsync(stream, 400, "Bad request", "Chummer could not read the browser handoff request.").ConfigureAwait(false);
                    return;
                }

                string[] requestParts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (requestParts.Length < 2
                    || !string.Equals(requestParts[0], "GET", StringComparison.OrdinalIgnoreCase)
                    || !Uri.TryCreate(listenerState.BaseAddress, requestParts[1], out Uri? requestUri))
                {
                    await WriteAppLocalCallbackResponseAsync(stream, 400, "Unsupported request", "Chummer expected a browser callback GET request.").ConfigureAwait(false);
                    return;
                }

                while (!string.IsNullOrEmpty(await reader.ReadLineAsync().ConfigureAwait(false)))
                {
                }

                AppLocalCallbackResult result = await HandleAppLocalCallbackAsync(requestUri).ConfigureAwait(false);
                await WriteAppLocalCallbackResponseAsync(
                    stream,
                    result.Success ? 200 : 400,
                    result.Success ? "Chummer linked" : "Chummer link failed",
                    result.Message).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static async Task<AppLocalCallbackResult> HandleAppLocalCallbackAsync(Uri callbackUri)
    {
        if (!TryExtractBrowserCallbackCodeFromCallbackUri(callbackUri.ToString(), out string? callbackCode))
        {
            return new AppLocalCallbackResult(false, "Chummer did not receive a valid install-link callback code.");
        }

        Dictionary<string, string> query = ParseQueryParameters(callbackUri.Query);
        if (!query.TryGetValue("headId", out string? headId) || string.IsNullOrWhiteSpace(headId))
        {
            return new AppLocalCallbackResult(false, "Chummer could not match the browser callback to an installed desktop head.");
        }

        DesktopInstallLinkingState state = LoadOrCreateState(headId.Trim());
        if (query.TryGetValue("installationId", out string? installationId)
            && !string.IsNullOrWhiteSpace(installationId)
            && !string.Equals(state.InstallationId, installationId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new AppLocalCallbackResult(false, "This browser callback does not match the current Chummer installation.");
        }

        DesktopInstallClaimResult result = await ExchangeBrowserCallbackCodeAsync(headId.Trim(), callbackCode!, state, CancellationToken.None).ConfigureAwait(false);
        return new AppLocalCallbackResult(result.Succeeded, result.Message);
    }

    private static async Task WriteAppLocalCallbackResponseAsync(NetworkStream stream, int statusCode, string title, string message)
    {
        string body = $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>{{WebUtility.HtmlEncode(title)}}</title>
  <style>
    body { font-family: system-ui, sans-serif; background: #0f1115; color: #f5f7fa; margin: 0; }
    main { max-width: 36rem; margin: 10vh auto; padding: 1.5rem; }
    h1 { font-size: 1.4rem; margin-bottom: 0.75rem; }
    p { line-height: 1.5; color: #d2d8e1; }
  </style>
</head>
<body>
  <main>
    <h1>{{WebUtility.HtmlEncode(title)}}</h1>
    <p>{{WebUtility.HtmlEncode(message)}}</p>
    <p>You can return to Chummer now.</p>
  </main>
</body>
</html>
""";
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string header =
            $"HTTP/1.1 {statusCode} {(statusCode == 200 ? "OK" : "Bad Request")}\r\n" +
            "Content-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private static Dictionary<string, string> ParseQueryParameters(string? rawQuery)
    {
        Dictionary<string, string> query = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return query;
        }

        ReadOnlySpan<char> querySpan = rawQuery.AsSpan().Trim();
        if (querySpan.Length > 0 && querySpan[0] == '?')
        {
            querySpan = querySpan[1..];
        }

        foreach (string segment in querySpan.ToString().Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separatorIndex = segment.IndexOf('=');
            string key = separatorIndex >= 0 ? segment[..separatorIndex] : segment;
            string value = separatorIndex >= 0 ? segment[(separatorIndex + 1)..] : string.Empty;
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            query[Uri.UnescapeDataString(key.Replace('+', ' '))] =
                Uri.UnescapeDataString(value.Replace('+', ' '));
        }

        return query;
    }

    private static string BuildErrorMessage(HttpResponseMessage response, string responseText)
    {
        try
        {
            ProblemEnvelope? problem = JsonSerializer.Deserialize<ProblemEnvelope>(responseText, JsonOptions);
            if (!string.IsNullOrWhiteSpace(problem?.Detail))
            {
                return problem.Detail.Trim();
            }

            if (!string.IsNullOrWhiteSpace(problem?.Title))
            {
                return problem.Title.Trim();
            }
        }
        catch
        {
            // Fall back to the HTTP status line below.
        }

        return $"Hub install linking returned {(int)response.StatusCode} {response.ReasonPhrase}.";
    }

    private static IReadOnlyList<string> BuildSupportDraftContextLines(
        DesktopInstallLinkingState state,
        DesktopUpdateClientStatus? updateStatus,
        params string?[] primaryLines)
    {
        List<string> lines = [];
        foreach (string? line in primaryLines)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                lines.Add(line.Trim());
            }
        }

        lines.Add($"Install ID: {state.InstallationId}");
        lines.Add($"Head: {state.HeadId}");
        lines.Add($"Version: {state.ApplicationVersion}");
        lines.Add($"Channel: {state.ChannelId}");
        lines.Add($"Platform: {state.Platform}/{state.Arch}");

        if (!string.IsNullOrWhiteSpace(state.LastClaimMessage))
        {
            lines.Add($"Hub message: {state.LastClaimMessage}");
        }

        if (!string.IsNullOrWhiteSpace(state.LastClaimError))
        {
            lines.Add($"Claim error: {state.LastClaimError}");
        }

        if (state.LastBrowserDispatchAttemptUtc is not null)
        {
            lines.Add($"Browser claim attempt: {state.LastBrowserDispatchAttemptUtc.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC");
        }

        if (!string.IsNullOrWhiteSpace(state.LastBrowserDispatchFailure))
        {
            lines.Add($"Browser claim error: {state.LastBrowserDispatchFailure}");
        }

        if (updateStatus is not null)
        {
            lines.Add($"Release status: {updateStatus.Status}");
            lines.Add($"Recommended action: {updateStatus.RecommendedAction}");

            if (!string.IsNullOrWhiteSpace(updateStatus.LastManifestVersion))
            {
                lines.Add($"Manifest: {updateStatus.LastManifestVersion}");
            }

            if (!string.IsNullOrWhiteSpace(updateStatus.SupportabilityState))
            {
                lines.Add($"Supportability: {updateStatus.SupportabilityState}");
            }

            if (!string.IsNullOrWhiteSpace(updateStatus.KnownIssueSummary))
            {
                lines.Add($"Known issues: {updateStatus.KnownIssueSummary}");
            }

            if (!string.IsNullOrWhiteSpace(updateStatus.LastError))
            {
                lines.Add($"Last error: {updateStatus.LastError}");
            }
        }

        return lines;
    }

    private static string NormalizeSupportDraftField(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? "Not provided."
            : value.Trim();

    private static bool TryExtractBrowserCallbackCodeFromCallbackUri(string? rawValue, out string? callbackCode)
    {
        callbackCode = null;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        string candidate = rawValue.Trim().Trim('"');
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) || !IsInstallLinkCallbackUri(uri))
        {
            return false;
        }

        callbackCode = TryReadBrowserCallbackCodeFromQueryString(uri.Query);
        if (callbackCode is not null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(uri.Fragment))
        {
            string fragment = uri.Fragment[0] == '#' ? uri.Fragment[1..] : uri.Fragment;
            if (fragment.Length > 0 && fragment[0] == '?')
            {
                fragment = fragment[1..];
            }

            callbackCode = TryReadBrowserCallbackCodeFromQueryString(fragment);
        }

        return callbackCode is not null;
    }

    private static bool TryExtractClaimCodeFromCallbackUri(string? rawValue, out string? claimCode)
    {
        claimCode = null;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        string candidate = rawValue.Trim().Trim('"');
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) || !IsInstallLinkCallbackUri(uri))
        {
            return false;
        }

        claimCode = TryReadClaimCodeFromQueryString(uri.Query);
        if (claimCode is not null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(uri.Fragment))
        {
            string fragment = uri.Fragment[0] == '#' ? uri.Fragment[1..] : uri.Fragment;
            if (fragment.Length > 0 && fragment[0] == '?')
            {
                fragment = fragment[1..];
            }

            claimCode = TryReadClaimCodeFromQueryString(fragment);
        }

        return claimCode is not null;
    }

    private static bool IsStartupAccountLaunchUri(Uri uri)
    {
        if (!string.Equals(uri.Scheme, "chummer", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(uri.Host, "open", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string absolutePath = uri.AbsolutePath.Trim('/');
        return string.Equals(absolutePath, "open", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInstallLinkCallbackUri(Uri uri)
    {
        if (string.Equals(uri.Scheme, "chummer", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string absolutePath = uri.AbsolutePath.Trim('/');
        return absolutePath.Contains("install-link", StringComparison.OrdinalIgnoreCase)
               || absolutePath.Contains("downloads/install", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<DesktopStartupAccountLaunchResult?> TryExchangeStartupAccountLaunchTicketAsync(
        DesktopInstallLinkingState state,
        string ticket,
        CancellationToken cancellationToken)
    {
        string? normalizedTicket = NormalizeLaunchTicket(ticket);
        if (normalizedTicket is null || string.IsNullOrWhiteSpace(state.GrantToken))
        {
            return null;
        }

        try
        {
            DesktopAccountLaunchExchangeRequestDto request = new(
                InstallationId: state.InstallationId,
                AccessToken: state.GrantToken,
                Ticket: normalizedTicket);

            using HttpClient client = CreateApiHttpClient(TimeSpan.FromSeconds(20));
            using StringContent content = new(
                JsonSerializer.Serialize(request, JsonOptions),
                Encoding.UTF8,
                MediaTypeNames.Application.Json);
            using HttpResponseMessage response = await client.PostAsync("api/v1/install-linking/desktop-launch/exchange", content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            DesktopAccountLaunchExchangeResponseDto? accepted = JsonSerializer.Deserialize<DesktopAccountLaunchExchangeResponseDto>(responseText, JsonOptions);
            string? kind = NormalizeLaunchKind(accepted?.Kind);
            string? resourceId = NormalizeLaunchResourceId(accepted?.ResourceId);
            if (kind is null || resourceId is null)
            {
                return null;
            }

            return new DesktopStartupAccountLaunchResult(
                Kind: kind,
                ResourceId: resourceId,
                Source: "validated_ticket");
        }
        catch
        {
            return null;
        }
    }

    private static string? NormalizeLaunchTicket(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeLaunchResourceId(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeLaunchKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "character" => "character",
            "campaign" => "campaign",
            "group" => "group",
            "example-character" => "example-character",
            _ => null
        };
    }

    private static string? TryReadBrowserCallbackCodeFromQueryString(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return null;
        }

        ReadOnlySpan<char> querySpan = rawQuery.AsSpan().Trim();
        if (querySpan.Length > 0 && querySpan[0] == '?')
        {
            querySpan = querySpan[1..];
        }

        foreach (string segment in querySpan.ToString().Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separatorIndex = segment.IndexOf('=');
            string key = separatorIndex >= 0 ? segment[..separatorIndex] : segment;
            string? value = separatorIndex >= 0 ? segment[(separatorIndex + 1)..] : null;
            if (!string.Equals(key, "code", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "callbackCode", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "installLinkCode", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string decodedValue = Uri.UnescapeDataString((value ?? string.Empty).Replace('+', ' '));
            string? normalized = NormalizeBrowserCallbackCode(decodedValue);
            if (normalized is not null)
            {
                return normalized;
            }
        }

        return null;
    }

    private static string? TryReadClaimCodeFromQueryString(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return null;
        }

        ReadOnlySpan<char> querySpan = rawQuery.AsSpan().Trim();
        if (querySpan.Length > 0 && querySpan[0] == '?')
        {
            querySpan = querySpan[1..];
        }

        foreach (string segment in querySpan.ToString().Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separatorIndex = segment.IndexOf('=');
            string key = separatorIndex >= 0 ? segment[..separatorIndex] : segment;
            string? value = separatorIndex >= 0 ? segment[(separatorIndex + 1)..] : null;
            if (!string.Equals(key, "claimCode", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "claim", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "installClaimCode", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(key, "claim_code", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string decodedValue = Uri.UnescapeDataString((value ?? string.Empty).Replace('+', ' '));
            string? normalized = NormalizeClaimCode(decodedValue);
            if (normalized is not null)
            {
                return normalized;
            }
        }

        return null;
    }

    private static string? NormalizeClaimCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return string.Concat(value.Trim().Where(char.IsLetterOrDigit)).ToUpperInvariant();
    }

    private static string? NormalizeBrowserCallbackCode(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();

    private static (string PublicKey, string PrivateKey) CreateInstallationKeyPair()
    {
        using RSA rsa = RSA.Create(2048);
        return (rsa.ExportRSAPublicKeyPem(), rsa.ExportPkcs8PrivateKeyPem());
    }

    private sealed record SupportPortalPrefill(
        string? Kind,
        string? Title,
        string? Summary,
        string? Detail,
        string? InstallationId,
        string? ApplicationVersion,
        string? ReleaseChannel,
        string? HeadId,
        string? Platform,
        string? Arch);

    private sealed record ProblemEnvelope(
        string? Title,
        string? Detail,
        int? Status);

    private sealed record AppLocalCallbackListenerState(
        TcpListener Listener,
        Uri BaseAddress);

    private sealed record AppLocalCallbackResult(
        bool Success,
        string Message);

    private sealed record DesktopRuntimeReleaseMetadata(
        string HeadId,
        string Version,
        string ChannelId)
    {
        public static DesktopRuntimeReleaseMetadata Load(string fallbackHeadId)
        {
            Assembly assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            return new DesktopRuntimeReleaseMetadata(
                HeadId: ReadAssemblyMetadata(assembly, "ChummerDesktopHeadId") ?? fallbackHeadId,
                Version: ReadAssemblyMetadata(assembly, "ChummerDesktopReleaseVersion")
                    ?? assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString()
                    ?? string.Empty,
                ChannelId: ResolveReleaseChannel(assembly));
        }

        private static string? ReadAssemblyMetadata(Assembly assembly, string key)
        {
            return assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))?
                .Value;
        }

        private static string ResolveReleaseChannel(Assembly assembly)
        {
            string? overrideChannel = Environment.GetEnvironmentVariable(ReleaseChannelEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(overrideChannel))
            {
                return overrideChannel.Trim();
            }

            return ReadAssemblyMetadata(assembly, "ChummerDesktopReleaseChannel") ?? "local";
        }
    }

    private static bool RequiresInstallLinkPrompt(string? channelId)
    {
        string normalized = channelId?.Trim().ToLowerInvariant() ?? "local";
        return normalized switch
        {
            "" => false,
            "local" => true,
            "docker" => false,
            "debug" => false,
            "development" => false,
            "dev" => false,
            "test" => false,
            _ => true
        };
    }

    private sealed record DesktopRuntimePlatformIdentity(
        string Platform,
        string Arch)
    {
        public static DesktopRuntimePlatformIdentity Current()
            => new(
                Platform: ResolvePlatform(),
                Arch: NormalizeArchitecture(RuntimeInformation.OSArchitecture));

        private static string ResolvePlatform()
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

            return "unknown";
        }

        private static string NormalizeArchitecture(Architecture architecture)
            => architecture switch
            {
                Architecture.X64 => "x64",
                Architecture.X86 => "x86",
                Architecture.Arm64 => "arm64",
                Architecture.Arm => "arm",
                _ => architecture.ToString().ToLowerInvariant()
            };
    }

    private sealed record DesktopInstallLinkingPaths(
        string StateFilePath,
        string ProtectedPrivateKeyFilePath,
        string LockFilePath)
    {
        public static DesktopInstallLinkingPaths Create(string headId, DesktopRuntimePlatformIdentity identity)
        {
            string root = Path.Combine(
                GetStateRoot(),
                StateRootDirectoryName,
                headId,
                identity.Platform,
                identity.Arch);
            return new DesktopInstallLinkingPaths(
                StateFilePath: Path.Combine(root, "state.json"),
                ProtectedPrivateKeyFilePath: Path.Combine(root, ProtectedPrivateKeyFileName),
                LockFilePath: Path.Combine(root, "state.lock"));
        }
    }

    private static string GetStateRoot()
    {
        return DesktopStateRootResolver.Resolve("Chummer6", "Chummer6");
    }

    private static class DesktopInstallLinkingStateStore
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessLocks =
            new(StringComparer.OrdinalIgnoreCase);

        public static DesktopInstallLinkingState? Load(DesktopInstallLinkingPaths paths)
        {
            using StatePathLock stateLock = Acquire(paths);
            return LoadAndMigrateUnderLock(paths);
        }

        public static DesktopInstallLinkingState Save(
            DesktopInstallLinkingPaths paths,
            DesktopInstallLinkingState state)
        {
            using StatePathLock stateLock = Acquire(paths);
            return SaveUnderLock(paths, state);
        }

        public static DesktopInstallLinkingState SaveUnderLock(
            DesktopInstallLinkingPaths paths,
            DesktopInstallLinkingState state)
        {
            DesktopInstallLinkingState? current = LoadRawUnderLock(paths);
            if (current is null)
            {
                if (state.StateRevision != 0)
                {
                    throw new DesktopInstallLinkingStateConflictException(
                        "Install-linking state disappeared before the update could be committed.");
                }

                DesktopInstallLinkingState created = state with
                {
                    StateRevision = 1,
                    OwnerTransitionRevision = 1
                };
                WriteUnderLock(paths, created);
                return created;
            }

            if (!string.Equals(current.InstallationId, state.InstallationId, StringComparison.Ordinal)
                || current.StateRevision != state.StateRevision)
            {
                throw new DesktopInstallLinkingStateConflictException(
                    "Install-linking state changed before the update could be committed.");
            }

            long currentOwnerRevision = Math.Max(1, current.OwnerTransitionRevision);
            long nextOwnerRevision = ResolveOwnerScope(current) == ResolveOwnerScope(state)
                ? currentOwnerRevision
                : checked(currentOwnerRevision + 1);
            DesktopInstallLinkingState persisted = state with
            {
                StateRevision = checked(current.StateRevision + 1),
                OwnerTransitionRevision = nextOwnerRevision
            };
            WriteUnderLock(paths, persisted);
            return persisted;
        }

        public static StatePathLock Acquire(DesktopInstallLinkingPaths paths)
        {
            string lockKey = Path.GetFullPath(paths.LockFilePath);
            SemaphoreSlim processLock = ProcessLocks.GetOrAdd(lockKey, static _ => new SemaphoreSlim(1, 1));
            processLock.Wait();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(paths.LockFilePath)!);
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        FileStream fileLock = new(
                            paths.LockFilePath,
                            FileMode.OpenOrCreate,
                            FileAccess.ReadWrite,
                            FileShare.None,
                            bufferSize: 1,
                            FileOptions.None);
                        return new StatePathLock(processLock, fileLock);
                    }
                    catch (IOException) when (attempt < 1000)
                    {
                        Thread.Sleep(10);
                    }
                }
            }
            catch
            {
                processLock.Release();
                throw;
            }
        }

        public static DesktopInstallLinkingState? LoadAndMigrateUnderLock(DesktopInstallLinkingPaths paths)
        {
            DesktopInstallLinkingState? state = LoadRawUnderLock(paths);
            if (state is null)
            {
                return null;
            }

            if (state.StateRevision < 0
                || state.OwnerTransitionRevision < 0
                || (state.StateRevision == 0) != (state.OwnerTransitionRevision == 0))
            {
                throw new InvalidDataException("Install-linking state contains an invalid revision history.");
            }

            bool needsRevisionMigration = state.StateRevision == 0;
            bool needsPrivateKeyMigration = ShouldProtectPrivateKeyAtRest()
                && ShouldMigratePlaintextPrivateKeyUnderLock(paths);
            if (!needsRevisionMigration && !needsPrivateKeyMigration)
            {
                return state;
            }

            state = state with
            {
                StateRevision = state.StateRevision <= 0 ? 1 : checked(state.StateRevision + 1),
                OwnerTransitionRevision = Math.Max(1, state.OwnerTransitionRevision)
            };
            WriteUnderLock(paths, state);
            return state;
        }

        private static DesktopInstallLinkingState? LoadRawUnderLock(DesktopInstallLinkingPaths paths)
        {
            if (!File.Exists(paths.StateFilePath))
            {
                return null;
            }

            DesktopInstallLinkingState? state = JsonSerializer.Deserialize<DesktopInstallLinkingState>(
                File.ReadAllText(paths.StateFilePath, Encoding.UTF8),
                JsonOptions);
            if (state is null)
            {
                return null;
            }

            if (!ShouldProtectPrivateKeyAtRest() || !string.IsNullOrWhiteSpace(state.PrivateKey))
            {
                return state;
            }

            string? privateKey = LoadProtectedPrivateKey(paths, state.InstallationId);
            return string.IsNullOrWhiteSpace(privateKey)
                ? state
                : state with { PrivateKey = privateKey };
        }

        private static void WriteUnderLock(DesktopInstallLinkingPaths paths, DesktopInstallLinkingState state)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(paths.StateFilePath)!);
            if (!ShouldProtectPrivateKeyAtRest())
            {
                TryDeleteProtectedPrivateKey(paths);
                WriteAllBytesAtomically(
                    paths.StateFilePath,
                    Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state, JsonOptions)));
                return;
            }

            SaveProtectedPrivateKey(paths, state);
            DesktopInstallLinkingState persisted = state with { PrivateKey = string.Empty };
            WriteAllBytesAtomically(
                paths.StateFilePath,
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(persisted, JsonOptions)));
        }

        public static bool ShouldMigratePlaintextPrivateKey(DesktopInstallLinkingPaths paths)
        {
            using StatePathLock stateLock = Acquire(paths);
            return ShouldMigratePlaintextPrivateKeyUnderLock(paths);
        }

        private static bool ShouldMigratePlaintextPrivateKeyUnderLock(DesktopInstallLinkingPaths paths)
        {
            if (!File.Exists(paths.StateFilePath))
            {
                return false;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(paths.StateFilePath, Encoding.UTF8));
                if (!document.RootElement.TryGetProperty("privateKey", out JsonElement privateKeyElement))
                {
                    return !File.Exists(paths.ProtectedPrivateKeyFilePath);
                }

                string? persistedPrivateKey = privateKeyElement.ValueKind == JsonValueKind.String
                    ? privateKeyElement.GetString()
                    : null;
                return !string.IsNullOrWhiteSpace(persistedPrivateKey)
                    || !File.Exists(paths.ProtectedPrivateKeyFilePath);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        private static string? LoadProtectedPrivateKey(DesktopInstallLinkingPaths paths, string installationId)
        {
            if (!File.Exists(paths.ProtectedPrivateKeyFilePath))
            {
                return null;
            }

            try
            {
                byte[] protectedBytes = File.ReadAllBytes(paths.ProtectedPrivateKeyFilePath);
                byte[] privateKeyBytes = ProtectedData.Unprotect(
                    protectedBytes,
                    BuildProtectionEntropy(installationId),
                    DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(privateKeyBytes);
            }
            catch (CryptographicException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        [SupportedOSPlatform("windows")]
        private static void SaveProtectedPrivateKey(DesktopInstallLinkingPaths paths, DesktopInstallLinkingState state)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(paths.ProtectedPrivateKeyFilePath)!);
            byte[] privateKeyBytes = Encoding.UTF8.GetBytes(state.PrivateKey);
            byte[] protectedBytes = ProtectedData.Protect(
                privateKeyBytes,
                BuildProtectionEntropy(state.InstallationId),
                DataProtectionScope.CurrentUser);
            WriteAllBytesAtomically(paths.ProtectedPrivateKeyFilePath, protectedBytes);
        }

        private static void WriteAllBytesAtomically(string destinationPath, byte[] contents)
        {
            string directory = Path.GetDirectoryName(destinationPath)!;
            Directory.CreateDirectory(directory);
            string temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                FileStreamOptions options = new()
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 4096,
                    Options = FileOptions.WriteThrough
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using (FileStream stream = new(temporaryPath, options))
                {
                    stream.Write(contents);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporaryPath, destinationPath, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryPath))
                    {
                        File.Delete(temporaryPath);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        private static void TryDeleteProtectedPrivateKey(DesktopInstallLinkingPaths paths)
        {
            try
            {
                if (File.Exists(paths.ProtectedPrivateKeyFilePath))
                {
                    File.Delete(paths.ProtectedPrivateKeyFilePath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static byte[] BuildProtectionEntropy(string installationId)
            => Encoding.UTF8.GetBytes($"chummer6.install-linking.private-key:{installationId}");

        public sealed class StatePathLock : IDisposable
        {
            private SemaphoreSlim? _processLock;
            private FileStream? _fileLock;

            public StatePathLock(SemaphoreSlim processLock, FileStream fileLock)
            {
                _processLock = processLock;
                _fileLock = fileLock;
            }

            public void Dispose()
            {
                FileStream? fileLock = Interlocked.Exchange(ref _fileLock, null);
                SemaphoreSlim? processLock = Interlocked.Exchange(ref _processLock, null);
                fileLock?.Dispose();
                processLock?.Release();
            }
        }
    }

    private sealed class DesktopInstallLinkingStateConflictException : IOException
    {
        public DesktopInstallLinkingStateConflictException(string message)
            : base(message)
        {
        }
    }

    [SupportedOSPlatformGuard("windows")]
    private static bool ShouldProtectPrivateKeyAtRest()
        => OperatingSystem.IsWindows();
}
