using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FoxyNotes.UI.ViewModels;

public sealed record LinkDialogResult(string Text, string Url);

public sealed partial class LinkDialogViewModel : ViewModelBase
{
    public LinkDialogViewModel(string initialText = "")
    {
        _text = initialText;
    }

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _url = "https://";

    [ObservableProperty]
    private string? _errorMessage;

    public event Action<LinkDialogResult?>? CloseRequested;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        string trimmedUrl = Url.Trim();
        if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != "mailto"))
        {
            ErrorMessage = "Informe uma URL válida iniciando com http://, https:// ou mailto:";
            return;
        }

        string display = string.IsNullOrWhiteSpace(Text) ? trimmedUrl : Text.Trim();
        CloseRequested?.Invoke(new LinkDialogResult(display, trimmedUrl));
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);

    private bool CanConfirm() => !string.IsNullOrWhiteSpace(Url);
}
