using System;
using System.IO;
using Chummer.Desktop.Runtime;

namespace Chummer.Desktop.Runtime.Tests;

/// <summary>Gen37 (item 3): the equal-ID control store gate must refuse
/// blank/absent/aliased/previously-used candidates BEFORE any real boundary
/// and admit ONLY a fresh isolated empty directory; the admitted path is
/// pinned for the process lifetime (no mid-run aliasing).</summary>
[TestClass]
public sealed class Sr6EqualControlStoreGateTests
{
    [TestInitialize]
    public void ResetGate()
    {
        DesktopMouseFirstJourneyRuntime.ResetSr6EqualControlGateForQa();
    }

    [TestMethod]
    public void Gate_refuses_blank_path()
    {
        (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate("");
        Assert.IsTrue(Refused);
        Assert.AreEqual("blank", Reason);
    }

    [TestMethod]
    public void Gate_refuses_relative_path()
    {
        (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate("relative\\dir");
        Assert.IsTrue(Refused);
        Assert.AreEqual("relative-path", Reason);
    }

    [TestMethod]
    public void Gate_refuses_absent_directory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t74_absent_" + Guid.NewGuid().ToString("N"));
        (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate(dir);
        Assert.IsTrue(Refused);
        Assert.AreEqual("absent", Reason);
    }

    [TestMethod]
    public void Gate_refuses_previously_used_directory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t74_used_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "stale.json"), "{}");
        try
        {
            (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate(dir);
            Assert.IsTrue(Refused);
            Assert.AreEqual("previously-used", Reason);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void Gate_admits_fresh_empty_directory_and_pins_it()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t74_fresh_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate(dir);
            Assert.IsFalse(Refused);
            Assert.AreEqual("admitted", Reason);
            string? admitted = DesktopMouseFirstJourneyRuntime.Sr6EqualControlAdmittedPathForQa;
            Assert.IsNotNull(admitted);

            // pinned: a DIFFERENT fresh path must now refuse
            string other = Path.Combine(Path.GetTempPath(), "t74_other_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(other);
            try
            {
                (bool Refused2, string Reason2) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate(other);
                Assert.IsTrue(Refused2);
                Assert.AreEqual("aliased-second-path", Reason2);
            }
            finally
            {
                Directory.Delete(other, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void Gate_refuses_aliased_parent_directory()
    {
        // Gen38 (item 3): a REAL EMPTY directory UNDER a junction parent -
        // the leaf reparse check alone would admit it; the ancestor walk refuses it.
        string target = Path.Combine(Path.GetTempPath(), "t79_ptarget_" + Guid.NewGuid().ToString("N"));
        string junction = Path.Combine(Path.GetTempPath(), "t79_pjunction_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        try
        {
            _ = DesktopMouseFirstJourneyRuntime.CreateSr6EqualControlJunctionForQa(junction, target);
            string child = Path.Combine(junction, "child");
            Directory.CreateDirectory(child);
            (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate(child);
            Assert.IsTrue(Refused);
            Assert.AreEqual("aliased-parent", Reason);
            // the refused candidate must SURVIVE the probe (the gate never deletes)
            Assert.IsTrue(Directory.Exists(child));
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction, recursive: false);
            }
            Directory.Delete(target, recursive: true);
        }
    }

    [TestMethod]
    public void Gate_refusal_preserves_preexisting_candidate()
    {
        // Gen38 (item 3): a refused pre-existing candidate is never deleted by the gate.
        string dir = Path.Combine(Path.GetTempPath(), "t79_used_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string marker = Path.Combine(dir, "stale-ledger.json");
        File.WriteAllText(marker, "{}");
        try
        {
            (bool Refused, string Reason) = DesktopMouseFirstJourneyRuntime.ProbeSr6EqualControlStoreGate(dir);
            Assert.IsTrue(Refused);
            Assert.AreEqual("previously-used", Reason);
            Assert.IsTrue(File.Exists(marker));
            Assert.IsTrue(Directory.Exists(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
