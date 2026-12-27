using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Platform.Storage;
using Chummer.Desktop.Runtime;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Printing;

namespace Chummer.Avalonia;

internal static class MainWindowDesktopFileCoordinator
{
    private const string BundledDemoRelativePath = "Samples/Legacy/Soma-Career.chum5";
    private const string BundledDemoOverrideEnvironmentVariable = "CHUMMER_BUNDLED_DEMO_RUNNER_PATH";
    internal static Func<IStorageProvider, string, CancellationToken, Task<DesktopImportFileResult>>? OpenImportFileOverride { get; set; }
    internal static Func<IStorageProvider, string, CancellationToken, Task<string?>>? OpenFolderPickerOverride { get; set; }
    internal static Func<IStorageProvider, PendingDownloadDispatchRequest, CancellationToken, Task<DesktopDownloadSaveResult>>? SaveDownloadOverride { get; set; }
    internal static Func<IStorageProvider, PendingExportDispatchRequest, CancellationToken, Task<DesktopDownloadSaveResult>>? SaveExportOverride { get; set; }
    internal static Func<IStorageProvider, PendingPrintDispatchRequest, CancellationToken, Task<DesktopDownloadSaveResult>>? SavePrintOverride { get; set; }

    public static async Task<DesktopImportFileResult> OpenImportFileAsync(
        IStorageProvider storageProvider,
        string title,
        CancellationToken ct)
    {
        if (OpenImportFileOverride is not null)
        {
            return await OpenImportFileOverride(storageProvider, title, ct);
        }

        if (!storageProvider.CanOpen)
        {
            return new DesktopImportFileResult(DesktopFileOperationOutcome.Unavailable, Payload: null, SourceLabel: null);
        }

        IReadOnlyList<IStorageFile> files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Chummer Character Files")
                {
                    Patterns = ["*.chum5", "*.xml"]
                }
            ]
        });

        IStorageFile? file = files.FirstOrDefault();
        if (file is null)
        {
            return new DesktopImportFileResult(DesktopFileOperationOutcome.Cancelled, Payload: null, SourceLabel: null);
        }

        await using Stream stream = await file.OpenReadAsync();
        using MemoryStream memory = new();
        await stream.CopyToAsync(memory, ct);
        return new DesktopImportFileResult(DesktopFileOperationOutcome.Completed, memory.ToArray(), file.Name);
    }

    public static async Task<DesktopImportFileResult> OpenBundledDemoRunnerAsync(CancellationToken ct)
    {
        string? samplePath = ResolveBundledDemoRunnerPath();
        if (samplePath is null)
        {
            return new DesktopImportFileResult(DesktopFileOperationOutcome.Unavailable, Payload: null, SourceLabel: BundledDemoRelativePath);
        }

        byte[] payload = await File.ReadAllBytesAsync(samplePath, ct);
        return new DesktopImportFileResult(
            DesktopFileOperationOutcome.Completed,
            payload,
            "Samples/Legacy/Soma-Career.chum5");
    }

    private static string? ResolveBundledDemoRunnerPath()
    {
        string? overridePath = Environment.GetEnvironmentVariable(BundledDemoOverrideEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            string normalizedOverridePath = Path.GetFullPath(overridePath);
            if (File.Exists(normalizedOverridePath))
            {
                return normalizedOverridePath;
            }
        }

        IEnumerable<string> workingDirectories = EnumerateWorkingDirectories();
        string? repoRoot = DesktopRepoRootLocator.TryResolveChummerPresentationRepoRoot(
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory());
        IEnumerable<string> repoRootCandidates = string.IsNullOrWhiteSpace(repoRoot)
            ? Array.Empty<string>()
            : [repoRoot];
        IEnumerable<string> candidates =
        [
            .. workingDirectories.Select(path => Path.Combine(path, BundledDemoRelativePath)),
            .. workingDirectories.Select(path => Path.Combine(path, "Chummer.Avalonia", BundledDemoRelativePath)),
            .. repoRootCandidates.Select(path => Path.Combine(path, "Chummer.Avalonia", BundledDemoRelativePath))
        ];

        return candidates
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .FirstOrDefault(File.Exists);
    }

    private static IEnumerable<string> EnumerateWorkingDirectories()
    {
        yield return AppContext.BaseDirectory;
        yield return Path.Combine(AppContext.BaseDirectory, "..");
        yield return Path.Combine(AppContext.BaseDirectory, "..", "..");
        yield return Directory.GetCurrentDirectory();
    }

    public static async Task<string?> OpenFolderAsync(
        IStorageProvider storageProvider,
        string title,
        CancellationToken ct)
    {
        if (OpenFolderPickerOverride is not null)
        {
            return await OpenFolderPickerOverride(storageProvider, title, ct);
        }

        if (!storageProvider.CanPickFolder)
        {
            return null;
        }

        IReadOnlyList<IStorageFolder> folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<DesktopDownloadSaveResult> SaveDownloadAsync(
        IStorageProvider storageProvider,
        PendingDownloadDispatchRequest request,
        CancellationToken ct)
    {
        if (SaveDownloadOverride is not null)
        {
            return await SaveDownloadOverride(storageProvider, request, ct);
        }

        if (!storageProvider.CanSave)
        {
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Unavailable, Notice: null);
        }

        IReadOnlyList<FilePickerFileType> fileTypes =
            request.Download.Format == WorkspaceDocumentFormat.Json
                ? [
                    new FilePickerFileType("JSON Files")
                    {
                        Patterns = ["*.json"],
                        MimeTypes = ["application/json"]
                    }
                ]
                : [
                    new FilePickerFileType("Chummer Character Files")
                    {
                        Patterns = ["*.chum5", "*.xml"],
                        MimeTypes = ["application/xml"]
                    }
                ];

        string pickerTitle = request.Download.Format == WorkspaceDocumentFormat.Json
            ? "Download Export Bundle"
            : "Save Character As";

        IStorageFile? targetFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = pickerTitle,
            SuggestedFileName = request.Download.FileName,
            FileTypeChoices = fileTypes,
            ShowOverwritePrompt = true
        });

        if (targetFile is null)
        {
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Cancelled, Notice: null);
        }

        byte[] payloadBytes = Convert.FromBase64String(request.Download.ContentBase64);
        if (await TrySaveSelectedFileAsync(targetFile, payloadBytes, ct) is { } failure)
        {
            return failure;
        }
        return new DesktopDownloadSaveResult(
            DesktopFileOperationOutcome.Completed,
            BuildSavedFileNotice("Downloaded", request.Download.FileName, targetFile.Name));
    }

    public static async Task<DesktopDownloadSaveResult> SaveExportAsync(
        IStorageProvider storageProvider,
        PendingExportDispatchRequest request,
        CancellationToken ct)
    {
        if (SaveExportOverride is not null)
        {
            return await SaveExportOverride(storageProvider, request, ct);
        }

        return await SaveBase64PayloadAsync(
            storageProvider,
            pickerTitle: "Save Export Bundle",
            suggestedFileName: request.Export.FileName,
            contentBase64: request.Export.ContentBase64,
            noticePrefix: "exported",
            fileTypes:
            [
                new FilePickerFileType("JSON Files")
                {
                    Patterns = ["*.json"],
                    MimeTypes = ["application/json"]
                }
            ],
            ct);
    }

    public static async Task<DesktopDownloadSaveResult> SavePrintAsync(
        IStorageProvider storageProvider,
        PendingPrintDispatchRequest request,
        CancellationToken ct)
    {
        if (SavePrintOverride is not null)
        {
            return await SavePrintOverride(storageProvider, request, ct);
        }

        return await SavePrintPayloadAsync(
            storageProvider,
            pickerTitle: "Save Print Preview",
            suggestedFileName: request.Print.FileName,
            contentBase64: request.Print.ContentBase64,
            noticePrefix: "saved print preview",
            ct);
    }

    private static async Task<DesktopDownloadSaveResult> SaveBase64PayloadAsync(
        IStorageProvider storageProvider,
        string pickerTitle,
        string suggestedFileName,
        string contentBase64,
        string noticePrefix,
        IReadOnlyList<FilePickerFileType> fileTypes,
        CancellationToken ct)
    {
        if (!storageProvider.CanSave)
        {
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Unavailable, Notice: null);
        }

        IStorageFile? targetFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = pickerTitle,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices = fileTypes,
            ShowOverwritePrompt = true
        });

        if (targetFile is null)
        {
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Cancelled, Notice: null);
        }

        byte[] payloadBytes = Convert.FromBase64String(contentBase64);
        if (await TrySaveSelectedFileAsync(targetFile, payloadBytes, ct) is { } failure)
        {
            return failure;
        }
        return new DesktopDownloadSaveResult(
            DesktopFileOperationOutcome.Completed,
            BuildSavedFileNotice(CapitalizeNoticePrefix(noticePrefix), suggestedFileName, targetFile.Name));
    }

    /// <summary>Saves a print receipt as a real PDF document composed from the print
    /// HTML; HTML remains selectable in the picker. UX-02: PDF composition is
    /// decided BEFORE the native Save dialog opens — when composition fails, the
    /// picker offers HTML only (with an .html suggested filename), and a .pdf
    /// destination is refused BEFORE the file is opened or truncated, so an
    /// existing PDF is preserved exactly and PDF success is never reported for
    /// HTML bytes.</summary>
    private static async Task<DesktopDownloadSaveResult> SavePrintPayloadAsync(
        IStorageProvider storageProvider,
        string pickerTitle,
        string suggestedFileName,
        string contentBase64,
        string noticePrefix,
        CancellationToken ct)
    {
        if (!storageProvider.CanSave)
        {
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Unavailable, Notice: null);
        }

        // UX-02: decide the format BEFORE any destination is opened. Compose
        // (or fail to compose) the PDF first; the failure reason travels to the
        // user rather than being discovered after the destination file has
        // already been truncated.
        string html = Encoding.UTF8.GetString(Convert.FromBase64String(contentBase64));
        bool pdfReady = WorkspacePrintPdfComposer.TryCompose(html, out byte[] pdfBytes, out string? composeError);

        string baseName = suggestedFileName;
        if (baseName.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || baseName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
        {
            baseName = Path.GetFileNameWithoutExtension(baseName);
        }

        List<FilePickerFileType> choices = [];
        if (pdfReady)
        {
            choices.Add(new FilePickerFileType("PDF Files")
            {
                Patterns = ["*.pdf"],
                MimeTypes = ["application/pdf"]
            });
        }

        choices.Add(new FilePickerFileType("HTML Files")
        {
            Patterns = ["*.html", "*.htm"],
            MimeTypes = ["text/html"]
        });

        // WIN-008 journey seam (gen24, gen2-containment): when the
        // mouse-first journey EXPLICITLY requests a native PDF save
        // (CHUMMER_DESKTOP_MOUSE_FIRST_JOURNEY_PDF_SAVE=1, i.e.
        // DesktopMouseFirstJourneyRuntime.PdfSaveRequested) AND supplies a
        // target path, point the REAL modal save dialog at the exact
        // target directory and filename so the journey drives ONLY the
        // Save commit (external UIA InvokePattern needs no foreground in
        // headless sessions). The target override alone does nothing: a
        // stray PDF_SAVE_TARGET in the environment of any ordinary (non-
        // journey) run must NOT alter the user's real save dialog.
        global::Avalonia.Platform.Storage.IStorageFolder? journeyStartFolder = null;
        string? journeyPdfTarget = Environment.GetEnvironmentVariable(DesktopMouseFirstJourneyRuntime.PdfSaveTargetEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(journeyPdfTarget) && DesktopMouseFirstJourneyRuntime.PdfSaveRequested)
        {
            string? journeyDirectory = Path.GetDirectoryName(journeyPdfTarget);
            if (!string.IsNullOrEmpty(journeyDirectory))
            {
                journeyStartFolder = await storageProvider.TryGetFolderFromPathAsync(journeyDirectory);
            }
            baseName = Path.GetFileNameWithoutExtension(journeyPdfTarget);
        }

        IStorageFile? targetFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = pickerTitle,
            SuggestedFileName = pdfReady ? baseName + WorkspacePrintPdfComposer.PdfFileExtension : baseName + ".html",
            FileTypeChoices = choices,
            ShowOverwritePrompt = true,
            SuggestedStartLocation = journeyStartFolder
        });

        if (targetFile is null)
        {
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Cancelled, Notice: null);
        }

        string targetName = targetFile.Name;
        bool targetIsPdf = targetName.EndsWith(WorkspacePrintPdfComposer.PdfFileExtension, StringComparison.OrdinalIgnoreCase);

        // UX-02: a .pdf destination while PDF composition failed is refused
        // BEFORE the destination file is opened or truncated. The existing
        // file (if any) is preserved exactly, no HTML bytes are written under
        // a .pdf name, and the compose failure reason is surfaced to the user.
        if (targetIsPdf && !pdfReady)
        {
            string refusal = $"{CapitalizeNoticePrefix(noticePrefix)} was cancelled: PDF composition failed ({composeError}) and a .pdf destination was selected. The existing file was left unchanged. Save as HTML instead for a readable document.";
            return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Cancelled, refusal);
        }

        byte[] payloadBytes = targetIsPdf
            ? pdfBytes
            : Convert.FromBase64String(contentBase64);

        if (await TrySaveSelectedFileAsync(targetFile, payloadBytes, ct) is { } failure)
        {
            return failure;
        }

        // UX-02: the notice always reflects the bytes actually written. PDF
        // success is only reported for real PDF payloads.
        string notice = targetIsPdf
            ? $"{CapitalizeNoticePrefix(noticePrefix)} as PDF document {targetName}."
            : BuildSavedFileNotice(CapitalizeNoticePrefix(noticePrefix), baseName + ".html", targetName);

        if (!targetIsPdf && !pdfReady)
        {
            notice += $" (PDF composition unavailable: {composeError}; saved as HTML.)";
        }

        return new DesktopDownloadSaveResult(DesktopFileOperationOutcome.Completed, notice);
    }

    private static async Task<DesktopDownloadSaveResult?> TrySaveSelectedFileAsync(
        IStorageFile target, byte[] payload, CancellationToken ct)
    {
        try
        {
            // A provider stream can truncate on open. Without a local path there
            // is no portable way to stage and atomically replace its contents.
            string? path = target.TryGetLocalPath();
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            {
                return new(DesktopFileOperationOutcome.Cancelled,
                    "This location does not support safe replacement. Choose a new file in a local folder.");
            }

            await WriteVerifiedFileAsync(path, payload, ct);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(DesktopFileOperationOutcome.Cancelled, "Save cancelled.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(DesktopFileOperationOutcome.Cancelled,
                "Could not safely save the file. Check available space and permissions or choose another local file.");
        }
    }

    internal static async Task WriteVerifiedFileAsync(
        string path, ReadOnlyMemory<byte> payload, CancellationToken ct,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task>? writeStage = null)
    {
        ct.ThrowIfCancellationRequested();
        if (payload.IsEmpty || !Path.IsPathFullyQualified(path) || Path.GetDirectoryName(path) is not { } folder)
        {
            throw new IOException("Missing file contents or destination.");
        }

        FileInfo destination = new(path);
        bool replace = destination.Exists;
        if (destination.LinkTarget is not null || (replace && destination.IsReadOnly))
        {
            throw new IOException("Choose a writable regular file.");
        }

        long originalLength = replace ? destination.Length : 0;
        DateTime originalWrite = destination.LastWriteTimeUtc;
        // Same directory keeps the final rename on one filesystem. Never open
        // the selected destination for writing, even when it does not yet exist.
        string stage = Path.Combine(folder, ".chummer-" + Guid.NewGuid().ToString("N") + ".tmp");
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        bool created = false;
        try
        {
            await using (FileStream output = new(stage, options))
            {
                created = true;
                if (writeStage is null)
                {
                    await output.WriteAsync(payload, ct).ConfigureAwait(false);
                }
                else
                {
                    await writeStage(output, payload, ct).ConfigureAwait(false);
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                if (output.Length != payload.Length)
                {
                    throw new IOException("Incomplete staged file.");
                }

                output.Position = 0;
                byte[] buffer = new byte[Math.Min(payload.Length, 64 * 1024)];
                for (int offset = 0; offset < payload.Length;)
                {
                    int count = Math.Min(payload.Length - offset, buffer.Length);
                    await output.ReadExactlyAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    if (!payload.Span.Slice(offset, count).SequenceEqual(buffer.AsSpan(0, count)))
                    {
                        throw new IOException("Staged file verification failed.");
                    }
                    offset += count;
                }
            }

            ct.ThrowIfCancellationRequested();
            if (replace)
            {
                // Refuse an observed competing save, including a change to a link
                // or read-only file. The final same-volume replace stays atomic.
                destination.Refresh();
                if (!destination.Exists || destination.LinkTarget is not null || destination.IsReadOnly
                    || destination.Length != originalLength || destination.LastWriteTimeUtc != originalWrite)
                {
                    throw new IOException("Destination changed during the save.");
                }
                ct.ThrowIfCancellationRequested();
                File.Replace(stage, path, destinationBackupFileName: null);
            }
            else
            {
                // Refuse to overwrite a file created while staging.
                File.Move(stage, path);
            }
            created = false;
        }
        finally
        {
            if (created)
            {
                File.Delete(stage);
            }
        }
    }

    private static string BuildSavedFileNotice(string action, string sourceName, string targetName)
        => $"{action} {sourceName} to {targetName}.";

    private static string CapitalizeNoticePrefix(string noticePrefix)
        => string.IsNullOrWhiteSpace(noticePrefix)
            ? "Saved"
            : char.ToUpperInvariant(noticePrefix[0]) + noticePrefix[1..];
}

internal enum DesktopFileOperationOutcome
{
    Unavailable,
    Cancelled,
    Completed
}

internal sealed record DesktopImportFileResult(
    DesktopFileOperationOutcome Outcome,
    byte[]? Payload,
    string? SourceLabel);

internal sealed record DesktopDownloadSaveResult(
    DesktopFileOperationOutcome Outcome,
    string? Notice);
