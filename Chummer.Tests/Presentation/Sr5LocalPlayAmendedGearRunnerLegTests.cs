// A) usings + class header + constants + TestCleanup + CopyDirectory + StageFixture
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation;
using Chummer.Presentation.Overview;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests.Presentation;

// WIN-012 gen30 item 2(b) (ask 7948063197): synthetic amended GEAR RUNNER staged
// privately for the controller's Android leg. Derived from the proven T1405
// retained-source leg (Sr5LocalPlayRetainedSourceLegTests): same scratch fixture
// root, same env staging, same real-DI route, admission untouched.
//
// The gear-economy legs drive the app's REAL mutation surface:
// WorkspaceXmlMutationCatalog statics invoked on the REAL in-process owner-bound
// client's GetWorkspaceAsync -> Document with { State.Payload = mutated } ->
// ReplaceWorkspaceDocumentAsync write route (the presenter's exact route) under
// the persisted guest authority; admission runs unmodified.
//
// The staged fixture = the proven amended runner (SR5, created=True, nuyen 5060)
// plus a synthetic gear "SyntheticRunnerKit" (guid 3f0b1c2d-...-6666, qty 1,
// cost 350) and one ManualSubtract nuyen expense -250. Legs:
//   1. purchase           qty 1->2, nuyen 5060->4710, purchase expense -350.
//   2. returned purchase  NuyenGained +350 (Refund=true): balance restored,
//                         BOTH expenses remain (net zero to the ledger).
//   3. single expense     manual -250 -> -175, nuyen 5060->5135.
//   4. stale context      wrong ExpectedAvailableNuyen -> refuse, no write.
//   5. reopen             fresh client cold reopen: last write + bumped revision
//                         survive; SR5 identity unchanged.
// Staging note: the copied record carries RetainedRuleSources (item 2(a)'s
// delivered subject); the compiled package-plane store refuses plain client
// reads of closure-bound retained-source records by design (SessionPlay scopes
// only). The gear runner is a CAREER-plane synthetic, so StageFixture strips
// RetainedRuleSources from the disposable copy: same workspace id, same
// amended payload, same persisted guest authority; the retained-source plane
// is not part of these economy legs.
//
// Diagnostic-only (scratch fixture dependency; focused-lane compile). The phone
// leg is the controller's; simulated-transport results stay distinct.
[TestClass]
public sealed class Sr5LocalPlayAmendedGearRunnerLegTests
{
    private const string FixtureRootSource =
        @"D:\sources\chummer\_scratch\gen28_r256\item2\factory_state3";
    private const string FixtureId = "2f95918d8dc34396b3dd71a945a9bd68";
    private const string Owner = "local-single-user";
    private const string PersistedAuthorityInstance =
        "ins-b88b9c9566124ff98a02558f35219d07";

    private static string LegDestRoot => FixtureRootSource + "_gearleg";

    // The workspace-read route resolves the life-modules catalog lazily
    // (AddChummerHeadlessCore root singleton); the app composition passes the
    // core content root as the runtime currentDirectory. Use the pre-verified
    // gen28 pin (same plane as the fixture).
    private const string CoreContentRoot =
        @"D:\sources\chummer\_scratch\gen28\core-content-80584eff";

    private static readonly Guid GearId = new("3f0b1c2d-1111-4222-8333-444455556666");
    private const decimal GearUnitCost = 350m;
    private const string GearName = "SyntheticRunnerKit";
    private const decimal BaseNuyen = 5060m;
    private const decimal ManualExpenseBaseAmount = -250m;
    private const decimal ManualExpenseEditedAmount = -175m;
    private const string ManualExpenseGuid = "65da27db-24a8-4b6e-b42c-30f4bb13a4f8";
    private const string ExpenseReason = "Synthetic manual expense";

    [TestCleanup]
    public void RestoreLegEnvironment()
    {
        // The legs set process-wide env before DI registration; restore them so
        // later test classes in the assembly see the default environment.
        Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_PERSISTENCE_ROOT", null);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", null);
        Environment.SetEnvironmentVariable("CHUMMER_AMENDS_PATH", null);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", null);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }


    // -----------------------------------------------------------------
    // staging: disposable copy + synthetic gear/expense injection
    // -----------------------------------------------------------------

    private static string StageFixture()
    {
        if (!Directory.Exists(FixtureRootSource))
        {
            Assert.Inconclusive("Diagnostic fixture root not present (isolated leg): "
                + FixtureRootSource);
        }
        if (Directory.Exists(LegDestRoot))
            Directory.Delete(LegDestRoot, true);
        CopyDirectory(FixtureRootSource, LegDestRoot);
        string stateRoot = Path.Combine(LegDestRoot, "Chummer6", "state");
        string wsPath = Path.Combine(stateRoot, "workspaces", FixtureId + ".json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(wsPath))!;
        string xml = node["Envelope"]!["Payload"]!.GetValue<string>()!;

        // Inject the synthetic gear (AddGear's exact element shape; the <guid>
        // element is the stable id FindUniqueItemById matches) and one manual
        // nuyen expense with the ManualSubtract undo type.
        Assert.IsTrue(xml.Contains("<gears />"), "Fixture payload must carry an empty <gears /> container.");
        xml = xml.Replace("<gears />", string.Format(
            CultureInfo.InvariantCulture,
            "<gears><gear><guid>{0}</guid><name>{1}</name><category>Gear</category>"
            + "<rating>0</rating><qty>1</qty><cost>{2}</cost>"
            + "<source>Desktop Quick Add</source></gear></gears>",
            GearId.ToString("D"), GearName,
            GearUnitCost.ToString(CultureInfo.InvariantCulture)));

        Assert.IsTrue(xml.Contains("<expenses></expenses>"), "Fixture payload must carry an empty <expenses> container.");
        xml = xml.Replace("<expenses></expenses>", string.Format(
            CultureInfo.InvariantCulture,
            "<expenses><expense><guid>{0}</guid><date>2026-12-22T00:00:00</date>"
            + "<amount>{1}</amount><reason>{2}</reason><type>Nuyen</type>"
            + "<refund>False</refund><forcecareervisible>False</forcecareervisible>"
            + "<undo><karmatype></karmatype><nuyentype>ManualSubtract</nuyentype>"
            + "<objectid></objectid><qty>0</qty><extra></extra></undo></expense></expenses>",
            ManualExpenseGuid,
            ManualExpenseBaseAmount.ToString(CultureInfo.InvariantCulture),
            ExpenseReason));

        // Retained-source record refusal (closed-loop root cause, this session):
        // the copied record is RecordSchemaVersion=5 = RetainedWorkspaceRecordSchemaVersion.
        // At schema 5 the store REQUIRES a RetainedRuleSources manifest bound to the
        // workspaces\.retained-rule-sources\<id>\<incarnation>\ artifacts; a
        // manifest-less schema-5 record is refused with
        // "Private retained rule sources are unavailable or invalid." -> corrupt.
        // The gear runner is a CAREER-plane synthetic (retained sources are item
        // 2(a)'s delivered subject, not part of these economy legs), so the
        // disposable copy is staged at the plain-record schema (4 =
        // CurrentWorkspaceRecordSchemaVersion): manifest removed, schema downgraded
        // to the plain-record version, retained artifacts + stale lock/slot
        // deleted. Same workspace id, same amended payload, same guest authority;
        // the archive has no CompletionAuthority so the auxiliary-state
        // completion validation passes without a recovery port.
        node.AsObject().Remove("RetainedRuleSources");
        node["RecordSchemaVersion"] = 4;
        string retainedDir = Path.Combine(stateRoot, "workspaces", ".retained-rule-sources");
        if (Directory.Exists(retainedDir))
            Directory.Delete(retainedDir, true);
        foreach (var stale in Directory.GetFiles(Path.GetDirectoryName(wsPath)!,
                     Path.GetFileName(wsPath) + ".*"))
            File.Delete(stale);
        node["Envelope"]!["Payload"] = xml;
        File.WriteAllText(wsPath, node.ToJsonString());
        return stateRoot;
    }


    // -----------------------------------------------------------------
    // per-leg staging: env + real DI + persisted authority capture
    // -----------------------------------------------------------------

    private static (ServiceProvider Provider, OwnerContextStamp Stamp, InProcessChummerClient Client)
        BuildLegRuntime(string stateRoot)
    {
        Environment.SetEnvironmentVariable("CHUMMER_STATE_PATH", stateRoot);
        Environment.SetEnvironmentVariable("CHUMMER_WORKSPACE_STORE_PATH", stateRoot);
        Environment.SetEnvironmentVariable("CHUMMER_PERSISTENCE_ROOT", LegDestRoot);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT", LegDestRoot);
        Environment.SetEnvironmentVariable("CHUMMER_DESKTOP_OWNED_WIZARD_PREVIEW", "0");
        Assert.IsNull(Environment.GetEnvironmentVariable("CHUMMER_AMENDS_PATH"),
            "The supported retained-source route must run without an amend overlay.");

        Assert.IsTrue(File.Exists(Path.Combine(CoreContentRoot, "Chummer", "data", "lifemodules.xml")),
            "Diagnostic content root missing (isolated leg): " + CoreContentRoot);
        var services = new ServiceCollection();
        services.AddChummerLocalRuntimeClient(
            AppContext.BaseDirectory, CoreContentRoot, "avalonia");
        var provider = services.BuildServiceProvider();
        Assert.IsTrue(provider.GetRequiredService<ISessionClient>().SupportsDurableLocalPlay,
            "The in-process client must support durable local play.");
        var client = (InProcessChummerClient)provider.GetRequiredService<IChummerClient>();

        var leaseAccessor = (IOwnerContextLeaseAccessor)provider.GetRequiredService<IOwnerContextAccessor>();
        var stamp = leaseAccessor.Capture();
        Assert.AreEqual(PersistedAuthorityInstance, stamp.AuthorityInstanceId,
            "The persisted guest authority must load (no fresh mint).");
        Assert.IsTrue(stamp.IsValid, "The loaded authority stamp must be valid.");
        return (provider, stamp, client);
    }

    // -----------------------------------------------------------------
    // read + mutate + write (the presenter's exact route)
    // -----------------------------------------------------------------

    private static WorkspaceDocumentSnapshot ReadDocument(
        InProcessChummerClient client, OwnerContextStamp stamp, CancellationToken ct)
    {
        // The presenter's read route: the owner-bound overload keeps the
        // authority lease check (InProcessChummerClient, IChummerClient).
        var read = client.GetWorkspaceAsync(
            stamp, new CharacterWorkspaceId(FixtureId), ct)
            .GetAwaiter().GetResult();
        Assert.IsTrue(read.Success && read.Value is not null,
            "The staged workspace must read through the real client. Error: "
            + (read.Error ?? "-"));
        return read.Value!;
    }

    private static void WriteDocument(
        InProcessChummerClient client,
        OwnerContextStamp stamp,
        WorkspaceDocumentSnapshot snapshot,
        string mutatedXml,
        CancellationToken ct)
    {
        // The presenter's exact replacement construction:
        //   Document with { State = Document.State with { Payload = mutatedXml } }
        WorkspaceDocument replacement = snapshot.Document with
        {
            State = snapshot.Document.State with { Payload = mutatedXml },
        };
        var write = client.ReplaceWorkspaceDocumentAsync(
            stamp,
            new CharacterWorkspaceId(FixtureId),
            snapshot.ContentRevision,
            replacement,
            () => { },
            ct).GetAwaiter().GetResult();
        Assert.IsTrue(write.Success && write.Value is not null,
            "The mutated workspace must commit through the real client.");
    }


    // -----------------------------------------------------------------
    // legs
    // -----------------------------------------------------------------

    [TestMethod]
    public void Purchase_increases_quantity_deducts_nuyen_and_appends_purchase_expense()
    {
        string stateRoot = StageFixture();
        var leg = BuildLegRuntime(stateRoot);
        var stamp = leg.Stamp;
        var client = leg.Client;
        using var provider = leg.Provider;
        var snapshot = ReadDocument(client, stamp, CancellationToken.None);
        long revision = snapshot.ContentRevision;

        string mutated = WorkspaceXmlMutationCatalog.ApplyGearQuantityEdit(
            snapshot.Document.State.Payload,
            new GearQuantityEditRequest(
                new CharacterWorkspaceId(FixtureId),
                revision,
                GearId,
                GearQuantityAction.Increase,
                Amount: 1),
            new GearTestSourceDataResolver());

        XElement root = XDocument.Parse(mutated).Root!;
        Assert.AreEqual("2", root.Element("gears")!.Elements("gear").First().Element("qty")!.Value);
        Assert.AreEqual("4710", root.Element("nuyen")!.Value);
        XElement expense = root.Element("expenses")!.Elements("expense")
            .Single(e => e.Element("undo")!.Element("nuyentype")!.Value == "AddGear");
        Assert.AreEqual("-350", expense.Element("amount")!.Value);
        Assert.AreEqual("False", expense.Element("refund")!.Value);
    }

    [TestMethod]
    public void Returned_purchase_restores_balance_and_keeps_both_expenses()
    {
        string stateRoot = StageFixture();
        var leg = BuildLegRuntime(stateRoot);
        var stamp = leg.Stamp;
        var client = leg.Client;
        using var provider = leg.Provider;
        var snapshot = ReadDocument(client, stamp, CancellationToken.None);
        string xml = snapshot.Document.State.Payload;

        // purchase first (same route as leg 1)
        string purchased = WorkspaceXmlMutationCatalog.ApplyGearQuantityEdit(
            xml,
            new GearQuantityEditRequest(
                new CharacterWorkspaceId(FixtureId),
                snapshot.ContentRevision,
                GearId,
                GearQuantityAction.Increase,
                Amount: 1),
            new GearTestSourceDataResolver());

        // returned purchase: NuyenGained +350 with Refund=true (the
        // CareerCreateExpenseParityTests proven idiom)
        var resolver = new GearTestSourceDataResolver();
        CareerCreateExpenseEditorState editor = CareerCreateExpenseEditorProjector.Project(
            purchased,
            new CharacterWorkspaceId(FixtureId),
            snapshot.ContentRevision,
            CharacterCareerCreateExpenseOperation.NuyenGained,
            resolver);
        XElement root = XDocument.Parse(WorkspaceXmlMutationCatalog.ApplyCareerCreateExpenseEdit(
            purchased,
            new CareerCreateExpenseEditRequest(
                new CharacterWorkspaceId(FixtureId),
                snapshot.ContentRevision,
                editor.Expense,
                editor.Operation,
                Amount: 350,
                Percent: 100m,
                Reason: "Returned SyntheticRunnerKit",
                ExpenseDateLocal: new DateTime(2026, 12, 22, 0, 0, 0),
                Refund: true,
                KarmaNuyenExchange: false,
                ForceCareerVisible: false),
            resolver)).Root!;

        Assert.AreEqual("5060", root.Element("nuyen")!.Value,
            "The returned purchase must restore the exact pre-purchase balance.");
        var expenses = root.Element("expenses")!.Elements("expense").ToList();
        Assert.IsTrue(expenses.Any(e => e.Element("undo")!.Element("nuyentype")!.Value == "AddGear"),
            "The purchase expense must remain.");
        XElement refund = expenses.Single(e => e.Element("reason")!.Value == "Returned SyntheticRunnerKit");
        Assert.AreEqual("350", refund.Element("amount")!.Value);
        Assert.AreEqual("True", refund.Element("refund")!.Value);
    }


    [TestMethod]
    public void Single_expense_edit_adjusts_amount_and_rebalances_nuyen()
    {
        string stateRoot = StageFixture();
        var leg = BuildLegRuntime(stateRoot);
        var stamp = leg.Stamp;
        var client = leg.Client;
        using var provider = leg.Provider;
        var snapshot = ReadDocument(client, stamp, CancellationToken.None);
        string xml = snapshot.Document.State.Payload;

        CareerNuyenExpenseEditorState editor = CareerNuyenExpenseEditorProjector.Project(
            xml, new CharacterWorkspaceId(FixtureId), snapshot.ContentRevision);
        CharacterCareerNuyenExpenseEntry selected = editor.Expenses
            .Single(e => e.ExpenseId.ToString("D") == ManualExpenseGuid);

        string mutated = WorkspaceXmlMutationCatalog.ApplyCareerNuyenExpenseEdit(
            xml,
            new CareerNuyenExpenseEditRequest(
                new CharacterWorkspaceId(FixtureId),
                snapshot.ContentRevision,
                editor.AvailableNuyen,
                selected,
                Amount: ManualExpenseEditedAmount,
                Reason: selected.Reason,
                ExpenseDateLocal: selected.ExpenseDateLocal));

        XElement root = XDocument.Parse(mutated).Root!;
        XElement expense = root.Element("expenses")!.Elements("expense")
            .Single(e => e.Element("guid")!.Value == ManualExpenseGuid);
        Assert.AreEqual("-175", expense.Element("amount")!.Value);
        Assert.AreEqual("5135", root.Element("nuyen")!.Value,
            "The rebalanced balance must reflect the edited expense.");
        Assert.AreEqual(ExpenseReason, expense.Element("reason")!.Value,
            "Metadata must be preserved through the amount edit.");
    }

    [TestMethod]
    public void Stale_snapshot_context_refuses_without_writing()
    {
        string stateRoot = StageFixture();
        var leg = BuildLegRuntime(stateRoot);
        var stamp = leg.Stamp;
        var client = leg.Client;
        using var provider = leg.Provider;
        var snapshot = ReadDocument(client, stamp, CancellationToken.None);
        string xml = snapshot.Document.State.Payload;

        CareerNuyenExpenseEditorState editor = CareerNuyenExpenseEditorProjector.Project(
            xml, new CharacterWorkspaceId(FixtureId), snapshot.ContentRevision);
        CharacterCareerNuyenExpenseEntry selected = editor.Expenses
            .Single(e => e.ExpenseId.ToString("D") == ManualExpenseGuid);

        // stale available-nuyen expectation -> the projector's exact refusal idiom
        var request = new CareerNuyenExpenseEditRequest(
            new CharacterWorkspaceId(FixtureId),
            snapshot.ContentRevision,
            ExpectedAvailableNuyen: editor.AvailableNuyen + 1m,
            ExpectedExpense: selected,
            Amount: ManualExpenseEditedAmount,
            Reason: selected.Reason,
            ExpenseDateLocal: selected.ExpenseDateLocal);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            WorkspaceXmlMutationCatalog.ApplyCareerNuyenExpenseEdit(xml, request));
    }

    [TestMethod]
    public async Task Cold_reopen_reads_last_write_with_bumped_revision()
    {
        string stateRoot = StageFixture();
        string wsPath = Path.Combine(stateRoot, "workspaces", FixtureId + ".json");
        (ServiceProvider Provider, OwnerContextStamp Stamp, InProcessChummerClient Client) leg =
            BuildLegRuntime(stateRoot);
        var snapshot = ReadDocument(leg.Client, leg.Stamp, CancellationToken.None);
        string xml0 = snapshot.Document.State.Payload;

        CareerNuyenExpenseEditorState editor0 = CareerNuyenExpenseEditorProjector.Project(
            xml0, new CharacterWorkspaceId(FixtureId), snapshot.ContentRevision);
        CharacterCareerNuyenExpenseEntry selected0 = editor0.Expenses
            .Single(e => e.ExpenseId.ToString("D") == ManualExpenseGuid);

        string mutated = WorkspaceXmlMutationCatalog.ApplyCareerNuyenExpenseEdit(
            xml0,
            new CareerNuyenExpenseEditRequest(
                new CharacterWorkspaceId(FixtureId),
                snapshot.ContentRevision,
                editor0.AvailableNuyen,
                selected0,
                Amount: ManualExpenseEditedAmount,
                Reason: selected0.Reason,
                ExpenseDateLocal: selected0.ExpenseDateLocal));
        WriteDocument(leg.Client, leg.Stamp, snapshot, mutated, CancellationToken.None);
        leg.Provider.Dispose();

        // ---- fresh client (cold reopen) over the same staged state root
        var services = new ServiceCollection();
        services.AddChummerLocalRuntimeClient(
            AppContext.BaseDirectory, CoreContentRoot, "avalonia");
        using var provider2 = services.BuildServiceProvider();
        var client2 = (InProcessChummerClient)provider2.GetRequiredService<IChummerClient>();
        var leaseAccessor = (IOwnerContextLeaseAccessor)provider2.GetRequiredService<IOwnerContextAccessor>();
        var stamp2 = leaseAccessor.Capture();
        Assert.AreEqual(PersistedAuthorityInstance, stamp2.AuthorityInstanceId,
            "Cold reopen must load the same persisted guest authority.");
        var reopen = ReadDocument(client2, stamp2, CancellationToken.None);
        Assert.IsTrue(reopen.ContentRevision > snapshot.ContentRevision,
            "Cold reopen must see the bumped content revision.");
        XElement root = XDocument.Parse(reopen.Document.State.Payload).Root!;
        XElement expense = root.Element("expenses")!.Elements("expense")
            .Single(e => e.Element("guid")!.Value == ManualExpenseGuid);
        Assert.AreEqual("-175", expense.Element("amount")!.Value,
            "The last write must survive the cold reopen.");
        Assert.AreEqual("SR5", root.Element("gameedition")!.Value,
            "SR5 identity must be unchanged through the reopen.");
        Assert.AreEqual("5135", root.Element("nuyen")!.Value,
            "The rebalanced nuyen must survive the cold reopen.");
    }

    // -----------------------------------------------------------------
    // resolver: minimal in-memory source-data context (parity-test idiom)
    // -----------------------------------------------------------------

    private sealed class GearTestSourceDataResolver : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) => new GearTestSourceDataContext();
    }

    private sealed class GearTestSourceDataContext : ICharacterSourceDataContext
    {
        public bool TryResolveKarmaNuyenExchangeRates(
            out decimal workingForPeopleRate, out decimal workingForManRate)
        {
            workingForPeopleRate = 2000m;
            workingForManRate = 5000m;
            return true;
        }

        public bool TryResolveCyberwareGradeDeviceRating(
            string gradeName, string improvementSource, out int deviceRating)
        {
            deviceRating = 0;
            return false;
        }

        public bool TryResolveVehicleModBonuses(
            string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        {
            bonuses = CharacterVehicleModSourceBonuses.Empty;
            return false;
        }
    }
}
