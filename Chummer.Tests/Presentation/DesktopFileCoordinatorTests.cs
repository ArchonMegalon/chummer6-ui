using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Avalonia;
using Chummer.Desktop.Runtime;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

#nullable enable

[TestClass]
public sealed class DesktopFileCoordinatorTests
{
    [TestMethod]
    [DataRow("cancel")]
    [DataRow("write")]
    [DataRow("flush")]
    [DataRow("short")]
    [DataRow("corrupt")]
    public async Task Interrupted_export_preserves_original_and_removes_only_the_stage(string fault)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-atomic-save-");
        try
        {
            string target = Path.Combine(folder.FullName, "runner.chum5");
            byte[] original = "<character><name>original</name></character>"u8.ToArray();
            await File.WriteAllBytesAsync(target, original);
            using CancellationTokenSource cancellation = new();
            byte[] replacement = new byte[65537];
            replacement[^1] = 92;

            async Task WriteStage(Stream stage, ReadOnlyMemory<byte> data, CancellationToken token)
            {
                await stage.WriteAsync(data[..^1], token);
                CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(target, token));
                switch (fault)
                {
                    case "cancel":
                        await stage.WriteAsync(data[^1..], token);
                        cancellation.Cancel();
                        break;
                    case "write":
                        throw new IOException("Injected partial write");
                    case "flush":
                        await stage.WriteAsync(data[^1..], token);
                        await stage.DisposeAsync();
                        break;
                    case "corrupt":
                        stage.WriteByte(0);
                        break;
                    case "short":
                        break;
                    default:
                        Assert.Fail("Unexpected test case.");
                        break;
                }
            }

            Task Save() => MainWindowDesktopFileCoordinator.WriteVerifiedFileAsync(
                target, replacement, cancellation.Token, WriteStage);
            if (fault == "cancel")
                await Assert.ThrowsAsync<OperationCanceledException>(Save);
            else if (fault == "flush")
                await Assert.ThrowsAsync<ObjectDisposedException>(Save);
            else
                await Assert.ThrowsAsync<IOException>(Save);

            CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(target));
            CollectionAssert.AreEqual(new[] { target }, Directory.GetFileSystemEntries(folder.FullName));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Verified_export_creates_and_replaces_exactly_and_respects_a_concurrent_create()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("chummer-atomic-save-");
        try
        {
            string target = Path.Combine(folder.FullName, "runner.pdf");
            byte[] original = "%PDF-original"u8.ToArray();
            byte[] replacement = "%PDF-new"u8.ToArray();
            await MainWindowDesktopFileCoordinator.WriteVerifiedFileAsync(target, original, CancellationToken.None);
            CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(target));
            await MainWindowDesktopFileCoordinator.WriteVerifiedFileAsync(target, replacement, CancellationToken.None);
            CollectionAssert.AreEqual(replacement, await File.ReadAllBytesAsync(target));

            string bundle = Path.Combine(folder.FullName, "runner.json");
            await Assert.ThrowsAsync<IOException>(() => MainWindowDesktopFileCoordinator.WriteVerifiedFileAsync(
                bundle, replacement, CancellationToken.None, async (stage, data, token) =>
                {
                    await stage.WriteAsync(data, token);
                    await File.WriteAllBytesAsync(bundle, original, token);
                }));
            CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(bundle));
            byte[] competing = "%PDF-independent-edit"u8.ToArray();
            await Assert.ThrowsAsync<IOException>(() => MainWindowDesktopFileCoordinator.WriteVerifiedFileAsync(
                target, replacement, CancellationToken.None, async (stage, data, token) =>
                {
                    await stage.WriteAsync(data, token);
                    await File.WriteAllBytesAsync(target, competing, token);
                }));
            CollectionAssert.AreEqual(competing, await File.ReadAllBytesAsync(target));
            Assert.AreEqual(2, Directory.GetFileSystemEntries(folder.FullName).Length);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task OpenBundledDemoRunnerAsync_prefers_explicit_override_path()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), "chummer-demo-runner-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        string samplePath = Path.Combine(tempDirectory, "Soma-Career.chum5");
        byte[] expectedPayload = [0x43, 0x48, 0x55, 0x4D];
        string? previousOverride = Environment.GetEnvironmentVariable("CHUMMER_BUNDLED_DEMO_RUNNER_PATH");

        try
        {
            await File.WriteAllBytesAsync(samplePath, expectedPayload);
            Environment.SetEnvironmentVariable("CHUMMER_BUNDLED_DEMO_RUNNER_PATH", samplePath);

            DesktopImportFileResult result = await MainWindowDesktopFileCoordinator.OpenBundledDemoRunnerAsync(CancellationToken.None);

            Assert.AreEqual(DesktopFileOperationOutcome.Completed, result.Outcome);
            CollectionAssert.AreEqual(expectedPayload, result.Payload);
            Assert.AreEqual("Samples/Legacy/Soma-Career.chum5", result.SourceLabel);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CHUMMER_BUNDLED_DEMO_RUNNER_PATH", previousOverride);
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [TestMethod]
    public void Bundled_demo_runner_resolution_does_not_hardcode_the_old_repo_checkout_path()
    {
        string sourcePath = Path.Combine(FindRepoRoot(), "Chummer.Avalonia", "MainWindow.DesktopFileCoordinator.cs");
        string sourceText = File.ReadAllText(sourcePath);

        Assert.IsFalse(
            sourceText.Contains("/docker/chummercomplete/chummer-presentation/Chummer.Avalonia", StringComparison.Ordinal),
            "Bundled demo-runner resolution should not depend on a single repo checkout path.");
        StringAssert.Contains(sourceText, "CHUMMER_BUNDLED_DEMO_RUNNER_PATH", StringComparison.Ordinal);
        StringAssert.Contains(sourceText, "DesktopRepoRootLocator", StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        string directory = AppContext.BaseDirectory;
        while (!string.IsNullOrWhiteSpace(directory))
        {
            if (File.Exists(Path.Combine(directory, "Chummer.sln")))
            {
                return directory;
            }

            directory = Directory.GetParent(directory)?.FullName ?? string.Empty;
        }

        throw new InvalidOperationException("Could not locate repository root.");
    }
}
