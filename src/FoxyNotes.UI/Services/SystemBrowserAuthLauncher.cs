using System.Diagnostics;
using FoxyNotes.Application.Abstractions;

namespace FoxyNotes.UI.Services;

public sealed class SystemBrowserAuthLauncher : IBrowserAuthLauncher
{
    public Task OpenSystemBrowserAsync(Uri authorizationUri, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(authorizationUri);
        if (authorizationUri.Scheme != Uri.UriSchemeHttps && authorizationUri.Scheme != Uri.UriSchemeHttp)
        {
            throw new InvalidOperationException("Unsupported authorization URI scheme.");
        }

        Process.Start(new ProcessStartInfo(authorizationUri.AbsoluteUri) { UseShellExecute = true });
        return Task.CompletedTask;
    }
}
