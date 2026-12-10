using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Xml;
using Chummer.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspaceRuleEnvironmentStartupTests
{
    [TestMethod]
    public async Task Unsupported_store_never_falls_back_to_unowned_rule_environment_operations()
    {
        var owners = new LocalOwnerContextAccessor();
        var store = DispatchProxy.Create<IWorkspaceStore, RefusingProxy>();
        var sources = DispatchProxy.Create<ICharacterSourceDataResolver, RefusingProxy>();
        var client = new WorkspaceRuleEnvironmentClient(store, owners, sources, new XmlCharacterFileQueries(new CharacterFileService()));
        var stamp = owners.Capture();
        var id = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => client.ExportAsync(stamp, id, CancellationToken.None));
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Unavailable, (await client.RecoverAsync(stamp, id, Guid.NewGuid(), "test-admission", CancellationToken.None)).Outcome);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed,
            (await client.ConfirmAsync(stamp, null!, true, CancellationToken.None)).Outcome);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => client.ExportAsync(stamp, id, canceled.Token));
    }

    [TestMethod]
    public void Export_disposal_clears_the_owned_private_byte_buffer()
    {
        byte[] bytes = [1, 2, 3, 4];
        var export = new WorkspaceRuleEnvironmentExport(null!, null!, bytes);
        Assert.AreEqual(nameof(WorkspaceRuleEnvironmentExport), export.ToString());
        export.Dispose();
        CollectionAssert.AreEqual(new byte[4], bytes);
        export.Dispose();
        CollectionAssert.AreEqual(new byte[4], bytes);
    }

    public class RefusingProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new AssertFailedException("Unsupported capability called an ambient dependency.");
    }
}
