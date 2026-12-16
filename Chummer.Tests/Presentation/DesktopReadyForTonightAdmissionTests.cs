using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Fonts.Inter;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Chummer.Avalonia;
using Chummer.Desktop.Runtime;
using Chummer.Presentation.Overview;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

[TestClass]
public sealed class DesktopReadyForTonightAdmissionTests
{
    [TestMethod]
    public void Real_buttons_recheck_online_preference_and_surface_failure()
    {
        lock (AvaloniaHeadlessSessionGate.SyncRoot)
        {
            string root = Path.Combine(Path.GetTempPath(), "ready-admission-" + Guid.NewGuid().ToString("N"));
            string? prior = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT");
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", root);
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(Bootstrap));
                session.Dispatch(() =>
                {
                    var launched = new List<string>();
                    bool launcherResult = true;
                    var window = new DesktopReadyForTonightWindow(null, uri => { launched.Add(uri); return launcherResult; });
                    window.Show();
                    try
                    {
                        var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
                        Button returnButton = buttons.Single(b => Equals(b.Content, "Open signed-in return path"));
                        Button controlButton = buttons.Single(b => Equals(b.Content, "Open Run Control"));
                        TextBlock feedback = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ReadyForTonightPortalFeedback");
                        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        DesktopPreferenceRuntime.SaveState("avalonia", DesktopPreferenceState.Default with { ShowOnlineCampaignRunSurfaces = false });
                        Click(returnButton); Click(controlButton);
                        Assert.AreEqual(0, launched.Count);
                        StringAssert.Contains(feedback.Text ?? "", "Online campaign and run features are off");
                        StringAssert.Contains(feedback.Text ?? "", "Local Play remains available offline");
                        DesktopPreferenceRuntime.SaveState("avalonia", DesktopPreferenceState.Default with { ShowOnlineCampaignRunSurfaces = true });
                        Click(returnButton); Click(controlButton);
                        Assert.AreEqual(2, launched.Count);
                        Assert.AreEqual("/account/runsites/open", new Uri(launched[0]).AbsolutePath);
                        Assert.AreEqual("/account/run-control", new Uri(launched[1]).AbsolutePath);
                        launcherResult = false;
                        Click(returnButton);
                        StringAssert.Contains(feedback.Text ?? "", "Could not open");
                        DesktopPreferenceRuntime.SaveState("avalonia", DesktopPreferenceState.Default with { ShowOnlineCampaignRunSurfaces = false });
                        feedback.Text = "";
                        Assert.IsTrue(returnButton.Focus());
                        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                        Assert.AreEqual(3, launched.Count, "Keyboard activation may not bypass admission.");
                        StringAssert.Contains(feedback.Text ?? "", "Online campaign and run features are off", "Keyboard must actually invoke the button.");
                    }
                    finally { window.Close(); }
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                try { session?.Dispose(); } catch (NullReferenceException) { }
                Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", prior);
                Directory.Delete(root, true);
            }
        }
    }

    private sealed class Bootstrap
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .ConfigureFonts(static fonts => fonts.AddFontCollection(new InterFontCollection()))
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" }).WithInterFont();
    }
}
