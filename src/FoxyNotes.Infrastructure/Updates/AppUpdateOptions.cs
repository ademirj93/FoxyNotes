using FoxyNotes.Application.Models;

namespace FoxyNotes.Infrastructure.Updates;

public sealed class AppUpdateOptions
{
    public string? DefaultManifestUrl { get; set; }
    public string? InstalledVersionOverride { get; set; }
    public bool AllowInsecureLoopbackHttpForTesting { get; set; }
    public bool DisableExternalProcessLaunchForTesting { get; set; }
    public UpdatePlatformKind? SimulatedPlatformOverride { get; set; }
    public string? SimulatedArchitectureOverride { get; set; }
}
