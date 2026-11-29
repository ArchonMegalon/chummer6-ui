using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

/// <summary>
/// WIN-009 gen19: explicit-confirm review dialog for opening a draft continuation
/// candidate (.chummer-draft). Renders the Core admission review (owner, workspace,
/// operation id, digests, expiry, restore result) as read-only facts, and returns a
/// Confirmed/Cancelled outcome. Cancel and window-close never mutate state.
/// </summary>
internal sealed class DesktopDraftContinuationReviewWindow : Window
{
    private DesktopDraftContinuationReviewOutcome _outcome = DesktopDraftContinuationReviewOutcome.Cancelled;

    private DesktopDraftContinuationReviewWindow(IWorkspaceContinuationReview review, string? sourceLabel)
    {
        Title = "Open Draft Continuation";
        Width = 620;
        Height = 480;
        MinWidth = 560;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Content = DesktopShellTheme.CreateWindowSurface(BuildBody(review, sourceLabel), padding: 12);
    }

    public static async Task<DesktopDraftContinuationReviewOutcome> ShowAsync(
        Window owner, IWorkspaceContinuationReview review, string? sourceLabel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(review);

        DesktopDraftContinuationReviewWindow dialog = new(review, sourceLabel);
        if (owner.Icon is not null)
        {
            dialog.Icon = owner.Icon;
        }

        await dialog.ShowDialog(owner);
        return dialog._outcome;
    }

    private Control BuildBody(IWorkspaceContinuationReview review, string? sourceLabel)
    {
        WorkspaceContinuationRestoreResult result = review.Result;
        List<Control> rows = new()
        {
            FactRow("Source", string.IsNullOrWhiteSpace(sourceLabel) ? "(no label)" : sourceLabel),
            FactRow("Owner", review.OwnerContext.Owner.NormalizedValue),
            FactRow("Workspace", review.WorkspaceId?.Value ?? "(none)"),
            FactRow("Operation", review.OperationId.ToString()),
            FactRow("Admission digest", review.AdmissionDigest ?? "(none)"),
            FactRow("Snapshot digest", review.SnapshotDigest ?? "(none)"),
            FactRow("Expires (UTC)", review.ExpiresAtUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture)),
            FactRow("Restore outcome", result.Outcome.ToString()),
            FactRow("Blockers", result.Blockers is { Count: > 0 } b ? string.Join("; ", b) : "(none)")
        };

        StackPanel stack = new() { Spacing = 8 };
        foreach (Control row in rows)
        {
            stack.Children.Add(row);
        }

        StackPanel root = new() { Spacing = 12 };
        root.Children.Add(new TextBlock
        {
            Text = "Open draft continuation?",
            FontSize = 17,
            FontWeight = FontWeight.SemiBold
        });
        root.Children.Add(new TextBlock
        {
            Text = "The draft replaces the current allocation state when confirmed. Cancel keeps everything unchanged.",
            TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(DesktopShellTheme.CreateUtilityPanel(stack, padding: 10, cornerRadius: 8));

        Button confirm = DesktopShellTheme.CreateButton("Open Draft", () =>
        {
            _outcome = DesktopDraftContinuationReviewOutcome.Confirmed;
            return Task.CompletedTask;
        }, closeWindow: true, isPrimary: true);
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(confirm, "DraftContinuationReviewConfirmButton");
        Button cancel = DesktopShellTheme.CreateButton("Cancel", () =>
        {
            _outcome = DesktopDraftContinuationReviewOutcome.Cancelled;
            return Task.CompletedTask;
        }, closeWindow: true);
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(cancel, "DraftContinuationReviewCancelButton");

        root.Children.Add(DesktopShellTheme.CreateStackActionRow([cancel, confirm]));
        return root;
    }

    private static Control FactRow(string label, string value)
    {
        TextBlock labelText = new()
        {
            Text = label,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Top
        };
        TextBlock valueText = new()
        {
            Text = value,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(valueText, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("170,*"),
            Children = { labelText, valueText }
        };
    }
}
