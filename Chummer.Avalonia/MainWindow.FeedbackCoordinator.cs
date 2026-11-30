using Avalonia.Controls;
using System.IO;
using Chummer.Contracts.Workspaces;
using Chummer.Avalonia.Controls;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

internal static class MainWindowFeedbackCoordinator
{
    public static void ShowImportRawRequired(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.import_raw_required"));
    }

    public static void ShowImportFileUnavailable(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.import_file_unavailable"));
    }

    public static void ShowImportFileCancelled(IToolStripSurface toolStrip, string operationTitle)
    {
        toolStrip.SetStatusText(F("desktop.shell.feedback.import_file_cancelled", operationTitle));
    }

    public static void ShowBundledDemoRunnerUnavailable(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.demo_runner_unavailable"));
    }

    public static void ShowBundledDemoRunnerLoading(IToolStripSurface toolStrip, string? sourceLabel)
    {
        toolStrip.SetStatusText(F("desktop.shell.feedback.demo_runner_loading", sourceLabel ?? "Samples/Legacy/Soma-Career.chum5"));
    }

    public static void ShowNoActiveWorkspace(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.no_active_workspace"));
    }

    public static void ShowDesktopHomeReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.desktop_home_reviewed"));
    }

    public static void ShowCampaignWorkspaceReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.campaign_workspace_reviewed"));
    }

    public static void ShowRuleEnvironmentStudioReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText("Rule environment studio reviewed.");
    }

    public static void ShowExplainFollowUpUnavailable(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText("Explain follow-up is unavailable for the current selection.");
    }

    public static void ShowExplainFollowUpReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText("Explain follow-up reviewed.");
    }

    public static void ShowLocalWorkspaceKept(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText("Local workspace remains visible while restore and conflict review stay manual.");
    }

    public static void ShowUpdateReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.update_reviewed"));
    }

    public static void ShowInstallLinkingReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.install_linking_reviewed"));
    }

    public static void ShowSupportReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.support_reviewed"));
    }

    public static void ShowReportIssueReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.report_issue_reviewed"));
    }

    public static void ShowSettingsReviewed(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.settings_reviewed"));
    }

    public static void ShowInstallSupportUnavailable(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText(S("desktop.shell.feedback.install_support_unavailable"));
    }

    public static void ShowDownloadUnavailable(SectionHostControl sectionHost)
    {
        sectionHost.SetNotice(S("desktop.shell.notice.download_unavailable"));
    }

    public static void ShowDownloadCancelled(SectionHostControl sectionHost, string? notice = null)
    {
        // UX-02: a cancellation can carry a reason (e.g. refused .pdf destination
        // while PDF composition failed) — show it instead of the generic text.
        sectionHost.SetNotice(string.IsNullOrWhiteSpace(notice)
            ? S("desktop.shell.notice.download_cancelled")
            : notice);
    }

    public static void ShowDownloadCompleted(
        SectionHostControl sectionHost,
        string? notice,
        string fallbackFileName)
    {
        sectionHost.SetNotice(notice ?? F("desktop.shell.notice.download_completed", fallbackFileName));
    }

    public static void ShowExportUnavailable(SectionHostControl sectionHost)
    {
        sectionHost.SetNotice(S("desktop.shell.notice.export_unavailable"));
    }

    public static void ShowExportCancelled(SectionHostControl sectionHost, string? notice = null)
    {
        // UX-02: cancellation may carry a reason (format/refusal detail).
        sectionHost.SetNotice(string.IsNullOrWhiteSpace(notice)
            ? S("desktop.shell.notice.export_cancelled")
            : notice);
    }

    public static void ShowExportCompleted(
        SectionHostControl sectionHost,
        string? notice,
        string fallbackFileName)
    {
        sectionHost.SetNotice(notice ?? F("desktop.shell.notice.export_completed", fallbackFileName));
    }

    public static void ShowPrintUnavailable(SectionHostControl sectionHost)
    {
        sectionHost.SetNotice(S("desktop.shell.notice.print_unavailable"));
    }

    public static void ShowPrintCancelled(SectionHostControl sectionHost, string? notice = null)
    {
        // UX-02: a refused .pdf destination (composition failure) must surface
        // its reason rather than a bare "cancelled" line.
        sectionHost.SetNotice(string.IsNullOrWhiteSpace(notice)
            ? S("desktop.shell.notice.print_cancelled")
            : notice);
    }

    public static void ShowPrintCompleted(
        SectionHostControl sectionHost,
        string? notice,
        string fallbackFileName)
    {
        sectionHost.SetNotice(notice ?? F("desktop.shell.notice.print_completed", fallbackFileName));
    }

    public static void ApplyUiActionFailure(
        IToolStripSurface toolStrip,
        SectionHostControl sectionHost,
        IStatusStripSurface statusStrip,
        MainWindowShellFrame shellFrame,
        string operationName,
        Exception ex)
    {
        toolStrip.SetState(new ToolStripState(
            F("desktop.shell.feedback.operation_failed_state", operationName, ex.Message)));
        sectionHost.SetState(shellFrame.SectionHostState with
        {
            Notice = F("desktop.shell.feedback.operation_failed_notice", operationName)
        });
        TryAppendUiActionFailureLog(operationName, ex);

        statusStrip.SetState(shellFrame.ChromeState.StatusStrip with
        {
            ServiceState = DesktopLocalizationCatalog.GetRequiredFormattedString(
                "desktop.shell.status.service",
                DesktopLocalizationCatalog.GetCurrentLanguage(),
                S("desktop.shell.state.value.error")),
            TimeState = DesktopLocalizationCatalog.GetRequiredFormattedString(
                "desktop.shell.status.time",
                DesktopLocalizationCatalog.GetCurrentLanguage(),
                DateTimeOffset.UtcNow.ToString("u"))
        });
    }

    /// <summary>WIN-009 gen19 T1109 diagnostic: append UI action failure detail to a file under the state root.</summary>
    public static void TryAppendUiActionFailureLog(string operationName, Exception ex)
    {
        try
        {
            string? root = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT");
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            string dir = Path.Combine(root, "Chummer6", "state", "diagnostics");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "ui-action-failure.log");
            string line = DateTimeOffset.UtcNow.ToString("o")
                + " | " + operationName
                + " | " + ex.GetType().FullName
                + " | " + ex.Message
                + " | " + (ex.StackTrace ?? "no-stack");
            File.AppendAllText(path, line + Environment.NewLine);
        }
        catch
        {
            // diagnostics must never break the failure path
        }
    }

    private static string S(string key)
        => DesktopLocalizationCatalog.GetRequiredString(key, DesktopLocalizationCatalog.GetCurrentLanguage());

    private static string F(string key, params object[] values)
        => DesktopLocalizationCatalog.GetRequiredFormattedString(key, DesktopLocalizationCatalog.GetCurrentLanguage(), values);
    /// <summary>WIN-009 gen19: no continuation-capable workspace/owner for draft save/open.</summary>
    public static void ShowDraftContinuationUnavailable(IToolStripSurface toolStrip, string reason)
    {
        toolStrip.SetStatusText("Draft continuation unavailable: " + reason + ".");
    }

    /// <summary>WIN-009 gen19: draft continuation written to disk.</summary>
    public static void ShowDraftContinuationSaved(IToolStripSurface toolStrip, string notice)
    {
        toolStrip.SetStatusText(notice);
    }

    /// <summary>WIN-009 gen19: review cancelled - nothing mutated.</summary>
    public static void ShowDraftContinuationCancelled(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText("Draft continuation open cancelled. No changes made.");
    }

    /// <summary>WIN-009 gen19: review outcome blocked restore - surfaced, no mutation.</summary>
    public static void ShowDraftContinuationBlocked(IToolStripSurface toolStrip, WorkspaceContinuationRestoreResult restore)
    {
        toolStrip.SetStatusText("Draft continuation restore blocked (" + restore.Outcome + "). No changes made.");
    }

    /// <summary>WIN-009 gen19: restore applied and workspace activated.</summary>
    public static void ShowDraftContinuationRestored(IToolStripSurface toolStrip)
    {
        toolStrip.SetStatusText("Draft continuation restored. Allocations retained.");
    }

    /// <summary>WIN-009 gen19: explicit-confirm review dialog for the Core admission review.</summary>
    public static async Task<DesktopDraftContinuationReviewOutcome> ShowDraftContinuationReviewDialogAsync(
        Window owner,
        IWorkspaceContinuationReview review,
        string? sourceLabel)
    {
        return await DesktopDraftContinuationReviewWindow.ShowAsync(owner, review, sourceLabel);
    }

}
