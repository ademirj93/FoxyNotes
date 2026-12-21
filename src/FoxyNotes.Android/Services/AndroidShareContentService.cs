using Android.Content;
using FoxyNotes.Application.Abstractions;
using AndroidApp = Android.App.Application;

namespace FoxyNotes.Android.Services;

public sealed class AndroidShareContentService : IShareContentService
{
    public Task<bool> ShareNoteAsync(string title, string plainText, CancellationToken ct = default)
    {
        string text = string.IsNullOrWhiteSpace(title)
            ? plainText
            : $"{title.Trim()}{System.Environment.NewLine}{System.Environment.NewLine}{plainText}";

        using var sendIntent = new Intent(Intent.ActionSend);
        sendIntent.SetType("text/plain");
        if (!string.IsNullOrWhiteSpace(title))
        {
            sendIntent.PutExtra(Intent.ExtraSubject, title.Trim());
        }
        sendIntent.PutExtra(Intent.ExtraText, text);

        Intent chooser = Intent.CreateChooser(sendIntent, "Compartilhar nota do FoxyNotes")!;
        chooser.AddFlags(ActivityFlags.NewTask);
        AndroidApp.Context.StartActivity(chooser);
        return Task.FromResult(true);
    }
}
