using Chummer.Infrastructure.Workspaces;
using Microsoft.Extensions.DependencyInjection;

namespace Chummer.Avalonia;

public partial class App
{
    // Public verification key shared with Android Internal. The Hub alone holds
    // the signing key and decides which linked installations may enroll.
    static partial void RegisterWorkspaceOrigin(IServiceCollection services)
    {
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton(new WorkspaceOriginTrustConfiguration(
                "chummer-run-workspace-origin-20261124",
                "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEUJK1i5dgyRrOKEHHNHtTCZKh+xM7fcsu+8Zzuv8gIMXWK/WcSEBbhpq2j/esQy696m7N2mpeQ262Ku5wIKLEwQ=="));
        }
    }
}
