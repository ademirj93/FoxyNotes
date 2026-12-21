using Avalonia.Controls;
using Avalonia.Input.Platform;
using FoxyNotes.Application.Abstractions;

namespace FoxyNotes.UI.Services;

public sealed class DesktopShareContentService : IShareContentService
{
    private Func<TopLevel?>? _topLevelProvider;

    public void AttachTopLevelProvider(Func<TopLevel?> provider) =>
        _topLevelProvider = provider;

    public async Task<bool> ShareNoteAsync(string title, string plainText, CancellationToken ct = default)
    {
        TopLevel? topLevel = _topLevelProvider?.Invoke();
        if (topLevel?.Clipboard is null)
        {
            return false;
        }

        string payload = string.IsNullOrWhiteSpace(title)
            ? plainText
            : $"{title.Trim()}{Environment.NewLine}{Environment.NewLine}{plainText}";

        await topLevel.Clipboard.SetTextAsync(payload);
        return true;
    }
}
