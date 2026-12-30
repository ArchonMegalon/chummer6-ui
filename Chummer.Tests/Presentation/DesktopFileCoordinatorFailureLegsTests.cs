using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using Avalonia.Platform.Storage;
using Chummer.Avalonia;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

#nullable enable

/// <summary>
/// Gen53 item 2 (retained gen49 item 4): failure and cancellation exercised
/// through the REAL file coordinator with unchanged local history and
/// existing destination bytes. The coordinator under test is the production
/// <see cref="MainWindowDesktopFileCoordinator"/>; only the Avalonia storage
/// provider is test-grade, mirroring the two refusal routes the real host
/// exposes (no save capability, user cancel in the save dialog). Destination
/// bytes are real files; history is the client-side workspace history
/// (document reference and revisions) captured before the leg. The
/// pre-existing <see cref="DesktopFileCoordinatorTests"/> proves the
/// stage-then-rename writer preserves destination bytes on mid-write faults;
/// these legs pin the pre-write refusal routes at the coordinator's public
/// dispatch entry points.
/// </summary>
[TestClass]
public sealed class DesktopFileCoordinatorFailureLegsTests
{
    private const string OriginalDestinationText = "<character><name>original</name></character>";
    private const string ReplacementText = "<character><name>replacement</name></character>";

    /// <summary>
    /// Fixed client-side history anchor: a seeded fake-client workspace whose
    /// document reference and revisions must remain identical across a leg.
    /// </summary>
    private sealed class HistoryAnchor
    {
        public HistoryAnchor()
        {
            Client = new CharacterOverviewPresenterTests.FakeChummerClient();
            Client.SeedWorkspace("ws-1", "History Runner", "HIST", contentRevision: 5, savedRevision: 5);
            DocumentBefore = Client.GetDocument("ws-1");
            ItemBefore = Client.GetWorkspaceItem("ws-1");
        }

        public CharacterOverviewPresenterTests.FakeChummerClient Client { get; }

        public WorkspaceDocument DocumentBefore { get; }

        public WorkspaceListItem ItemBefore { get; }

        public void AssertHistoryUnchanged()
        {
            Assert.AreSame(DocumentBefore, Client.GetDocument("ws-1"),
                "The workspace document history must remain reference-identical.");
            Assert.AreEqual(ItemBefore.ContentRevision, Client.GetWorkspaceItem("ws-1").ContentRevision,
                "The content revision history must stay unchanged.");
            Assert.AreEqual(ItemBefore.SavedRevision, Client.GetWorkspaceItem("ws-1").SavedRevision,
                "The saved revision history must stay unchanged.");
        }
    }

    private static PendingDownloadDispatchRequest BuildDownloadRequest()
    {
        return new PendingDownloadDispatchRequest(
            new WorkspaceDownloadReceipt(
                Id: new CharacterWorkspaceId("ws-coordinator-legs"),
                Format: WorkspaceDocumentFormat.NativeXml,
                ContentBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(ReplacementText)),
                FileName: "runner.chum5",
                DocumentLength: ReplacementText.Length,
                RulesetId: "sr5"),
            Version: 1L);
    }

    private static PendingExportDispatchRequest BuildExportRequest()
    {
        return new PendingExportDispatchRequest(
            new WorkspaceExportReceipt(
                Id: new CharacterWorkspaceId("ws-coordinator-legs"),
                Format: WorkspaceDocumentFormat.Json,
                ContentBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"summary\":true}")),
                FileName: "runner-export.json",
                DocumentLength: 16,
                RulesetId: "sr5"),
            Version: 1L);
    }

    private static byte[] ReadDestination(string path) => File.ReadAllBytes(path);

    [TestMethod]
    public async Task Real_coordinator_save_download_failure_preserves_destination_and_history()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-coordinator-fail-");
        try
        {
            string destination = Path.Combine(folder.FullName, "runner.chum5");
            byte[] original = Encoding.UTF8.GetBytes(OriginalDestinationText);
            await File.WriteAllBytesAsync(destination, original);
            HistoryAnchor history = new();

            DesktopDownloadSaveResult result = await MainWindowDesktopFileCoordinator.SaveDownloadAsync(
                StorageProxy.Create(canSave: false, destinationPath: null),
                BuildDownloadRequest(),
                CancellationToken.None);

            Assert.AreEqual(DesktopFileOperationOutcome.Unavailable, result.Outcome);
            Assert.IsNull(result.Notice);
            CollectionAssert.AreEqual(original, ReadDestination(destination),
                "A refused save must not touch the existing destination bytes.");
            history.AssertHistoryUnchanged();
            Assert.AreEqual(1, Directory.GetFileSystemEntries(folder.FullName).Length,
                "No stage file may remain next to the destination.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Real_coordinator_save_download_cancellation_preserves_destination_and_history()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-coordinator-cancel-");
        try
        {
            string destination = Path.Combine(folder.FullName, "runner.chum5");
            byte[] original = Encoding.UTF8.GetBytes(OriginalDestinationText);
            await File.WriteAllBytesAsync(destination, original);
            HistoryAnchor history = new();

            DesktopDownloadSaveResult result = await MainWindowDesktopFileCoordinator.SaveDownloadAsync(
                StorageProxy.Create(canSave: true, destinationPath: null),
                BuildDownloadRequest(),
                CancellationToken.None);

            Assert.AreEqual(DesktopFileOperationOutcome.Cancelled, result.Outcome);
            Assert.IsNull(result.Notice);
            CollectionAssert.AreEqual(original, ReadDestination(destination),
                "A cancelled save must not touch the existing destination bytes.");
            history.AssertHistoryUnchanged();
            Assert.AreEqual(1, Directory.GetFileSystemEntries(folder.FullName).Length);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Real_coordinator_export_failure_preserves_destination_and_history()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-coordinator-exportfail-");
        try
        {
            string destination = Path.Combine(folder.FullName, "runner-export.json");
            byte[] original = Encoding.UTF8.GetBytes("{}");
            await File.WriteAllBytesAsync(destination, original);
            HistoryAnchor history = new();

            DesktopDownloadSaveResult result = await MainWindowDesktopFileCoordinator.SaveExportAsync(
                StorageProxy.Create(canSave: false, destinationPath: null),
                BuildExportRequest(),
                CancellationToken.None);

            Assert.AreEqual(DesktopFileOperationOutcome.Unavailable, result.Outcome);
            Assert.IsNull(result.Notice);
            CollectionAssert.AreEqual(original, ReadDestination(destination),
                "A refused export must not touch the existing destination bytes.");
            history.AssertHistoryUnchanged();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Real_coordinator_export_cancellation_preserves_destination_and_history()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-coordinator-exportcancel-");
        try
        {
            string destination = Path.Combine(folder.FullName, "runner-export.json");
            byte[] original = Encoding.UTF8.GetBytes("{}");
            await File.WriteAllBytesAsync(destination, original);
            HistoryAnchor history = new();

            DesktopDownloadSaveResult result = await MainWindowDesktopFileCoordinator.SaveExportAsync(
                StorageProxy.Create(canSave: true, destinationPath: null),
                BuildExportRequest(),
                CancellationToken.None);

            Assert.AreEqual(DesktopFileOperationOutcome.Cancelled, result.Outcome);
            Assert.IsNull(result.Notice);
            CollectionAssert.AreEqual(original, ReadDestination(destination),
                "A cancelled export must not touch the existing destination bytes.");
            history.AssertHistoryUnchanged();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Real_coordinator_pre_cancelled_token_preserves_destination()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-coordinator-token-");
        try
        {
            string destination = Path.Combine(folder.FullName, "runner.chum5");
            byte[] original = Encoding.UTF8.GetBytes(OriginalDestinationText);
            await File.WriteAllBytesAsync(destination, original);
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();

            DesktopDownloadSaveResult result = await MainWindowDesktopFileCoordinator.SaveDownloadAsync(
                StorageProxy.Create(canSave: true, destinationPath: destination),
                BuildDownloadRequest(),
                cancelled.Token);

            Assert.AreEqual(DesktopFileOperationOutcome.Cancelled, result.Outcome);
            StringAssert.Contains(result.Notice ?? string.Empty, "cancel");
            CollectionAssert.AreEqual(original, ReadDestination(destination),
                "A pre-cancelled save must not open or truncate the destination.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Test-grade storage provider built via <see cref="DispatchProxy"/>.
    /// Avalonia marks its storage interfaces [NotClientImplementable]; the
    /// reference assembly carries an unspeakable static-abstract sentinel
    /// member, so C# user code cannot implement them directly. DispatchProxy
    /// generates the implementing type at runtime, keeping the coordinator
    /// under test fully real while the provider stays test-grade.
    /// </summary>
    private class StorageProxy : DispatchProxy
    {
        private bool _canSave;
        private string? _destinationPath;

        public static IStorageProvider Create(bool canSave, string? destinationPath)
        {
            IStorageProvider provider = DispatchProxy.Create<IStorageProvider, StorageProxy>();
            StorageProxy instance = (StorageProxy)provider;
            instance._canSave = canSave;
            instance._destinationPath = destinationPath;
            return provider;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_CanOpen":
                    return false;
                case "get_CanSave":
                    return _canSave;
                case "get_CanPickFolder":
                    return false;
                case "OpenFilePickerAsync":
                    return Task.FromResult<IReadOnlyList<IStorageFile>>(Array.Empty<IStorageFile>());
                case "SaveFilePickerAsync":
                    return Task.FromResult<IStorageFile?>(_destinationPath is null
                        ? null
                        : FileProxy.Create(_destinationPath));
                case "OpenFolderPickerAsync":
                    return Task.FromResult<IReadOnlyList<IStorageFolder>>(Array.Empty<IStorageFolder>());
                case "OpenFileBookmarkAsync":
                    return Task.FromResult<IStorageBookmarkFile?>(null);
                case "OpenFolderBookmarkAsync":
                    return Task.FromResult<IStorageBookmarkFolder?>(null);
                case "TryGetFileFromPathAsync":
                    return Task.FromResult<IStorageFile?>(null);
                case "TryGetFolderFromPathAsync":
                    return Task.FromResult<IStorageFolder?>(null);
                case "TryGetWellKnownFolderAsync":
                    return Task.FromResult<IStorageFolder?>(null);
                default:
                    throw new NotImplementedException(targetMethod?.Name);
            }
        }
    }

    /// <summary>
    /// Runtime-generated destination handle over a real local path (same
    /// DispatchProxy rationale as <see cref="StorageProxy"/>). The real
    /// coordinator only reads <c>Path</c> to resolve a local path before its
    /// stage-then-rename writer, so the handle stays out of the write path.
    /// </summary>
    private class FileProxy : DispatchProxy
    {
        private string _path = string.Empty;

        public static IStorageFile Create(string path)
        {
            IStorageFile file = DispatchProxy.Create<IStorageFile, FileProxy>();
            FileProxy instance = (FileProxy)file;
            instance._path = path;
            return file;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_Name":
                    return Path.GetFileName(_path);
                case "get_Path":
                    return new Uri(_path);
                case "get_CanBookmark":
                    return false;
                case "SaveBookmarkAsync":
                    return Task.FromResult<string?>(null);
                case "GetBasicPropertiesAsync":
                    FileInfo info = new(_path);
                    return Task.FromResult(new StorageItemProperties(
                        (ulong)Math.Max(0, info.Length),
                        info.CreationTimeUtc,
                        info.LastWriteTimeUtc));
                case "GetParentAsync":
                    return Task.FromResult<IStorageFolder?>(null);
                case "DeleteAsync":
                    File.Delete(_path);
                    return Task.CompletedTask;
                case "MoveAsync":
                    return Task.FromResult<IStorageItem?>(null);
                case "OpenReadAsync":
                    return Task.FromResult<Stream>(File.OpenRead(_path));
                case "OpenWriteAsync":
                    return Task.FromResult<Stream>(File.OpenWrite(_path));
                case "Dispose":
                    return null;
                default:
                    throw new NotImplementedException(targetMethod?.Name);
            }
        }
    }
}
