namespace FoxyNotes.UI.Services;

public interface IUiDispatcher
{
    Task InvokeAsync(Func<Task> action);
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public Task InvokeAsync(Func<Task> action) =>
        global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(action);
}
