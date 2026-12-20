using System;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Fonts.Inter;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

/// <summary>
///     Gen27 regression (aed082082): ClassicToolStrip uses the legacy
///     AvaloniaXamlLoader.Load(this) pattern, which populates the name scope but NOT the
///     generated x:Name fields. The single direct-field reference in SetState dereferenced
///     ClassicToolStripStartOriginButton and crashed the real EXE at startup (NRE inside
///     MainWindow..ctor, before any window could render). These tests pin the repair:
///     the strip resolves the origin button through the name scope, and the projection
///     helper itself tolerates a missing button.
/// </summary>
[TestClass]
public sealed class ClassicToolStripOriginAvailabilityTests
{
    private const string OriginButtonId = "ClassicToolStripStartOriginButton";

    [TestMethod]
    public void SetState_resolves_origin_button_through_name_scope_and_applies_availability()
    {
        RunHeadless(() =>
        {
            var control = new Chummer.Avalonia.Controls.ClassicToolStrip();
            Window host = new() { Content = control };
            host.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();

                // Name-scope lookup must succeed: this is the load pattern the strip
                // itself must use, since generated fields are not populated for
                // AvaloniaXamlLoader.Load(this) controls.
                Button? resolved = control.FindControl<Button>(OriginButtonId);
                Assert.IsNotNull(resolved, "name scope must expose the origin button after load");

                // The exact state shape that crashed at startup: ShowAiFeatures present
                // with a non-null disabled reason, so the projection reaches the
                // button.IsEnabled assignment on the (previously null) field.
                control.SetState(new Chummer.Avalonia.Controls.ToolStripState(
                    "gen27 origin availability",
                    ShowAiFeatures: true,
                    OriginDisabledReason: "origin dossier unavailable in this build"));
                Assert.IsFalse(resolved.IsEnabled, "disabled reason must disable the origin button");

                control.SetState(new Chummer.Avalonia.Controls.ToolStripState(
                    "gen27 origin availability cleared",
                    ShowAiFeatures: true,
                    OriginDisabledReason: null));
                Assert.IsTrue(resolved.IsEnabled, "cleared reason must enable the origin button");

                // Status-only update (ShowAiFeatures null): must preserve availability
                // and must not crash on any path.
                control.SetState(new Chummer.Avalonia.Controls.ToolStripState("status only"));
                Assert.IsTrue(resolved.IsEnabled, "status-only update preserves availability");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [TestMethod]
    public void Origin_availability_projection_tolerates_a_missing_strip_button()
    {
        RunHeadless(() =>
        {
            // Defense-in-depth companion: a strip surface without an origin button must
            // not crash when a full projection carries origin availability.
            Chummer.Avalonia.Controls.ToolStripState state = new(
                "no origin button",
                ShowAiFeatures: true,
                OriginDisabledReason: "unavailable");
            state.ApplyOriginAvailability(null);
        });
    }

    private static void RunHeadless(Action action)
    {
        lock (_gate)
        {
            HeadlessUnitTestSession? session = null;
            try
            {
                session = HeadlessUnitTestSession.StartNew(typeof(HeadlessBootstrap));
                session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    session?.Dispose();
                }
                catch (NullReferenceException)
                {
                    // Avalonia headless teardown can intermittently throw after a successful dispatch.
                }
            }
        }
    }

    private static readonly object _gate = new();

    private sealed class HeadlessBootstrap
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<global::Chummer.Avalonia.App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .ConfigureFonts(static fontManager => fontManager.AddFontCollection(new InterFontCollection()))
                .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
                .WithInterFont();
        }
    }
}
