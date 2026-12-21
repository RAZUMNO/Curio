using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>One button of the toast on screen.</summary>
public sealed partial class ToastActionViewModel : ObservableObject
{
    private readonly ToastAction _action;
    private readonly ToastItemViewModel _owner;

    internal ToastActionViewModel(ToastAction action, ToastItemViewModel owner)
    {
        _action = action;
        _owner = owner;
    }

    public string Label => _action.Label;

    [RelayCommand]
    private Task RunAsync() => _owner.RunAsync(_action);
}

/// <summary>The toast on screen: its text, its actions and its close button.</summary>
public sealed partial class ToastItemViewModel : ObservableObject
{
    private readonly ToastMessage _message;
    private readonly ToastService _service;

    internal ToastItemViewModel(ToastMessage message, ToastService service)
    {
        _message = message;
        _service = service;
        Text = message.Text;
        Actions = [.. message.Actions.Select(a => new ToastActionViewModel(a, this))];
    }

    public string Text { get; }

    public IReadOnlyList<ToastActionViewModel> Actions { get; }

    public bool HasActions => Actions.Count > 0;

    internal ToastMessage Message => _message;

    internal Task RunAsync(ToastAction action) => _service.RunAsync(_message, action);

    [RelayCommand]
    private void Close() => _service.Close(_message);
}

/// <summary>
/// The bottom-right toast host of the main window. It shows what a <see cref="ToastService"/> holds: one toast at a time,
/// in the service's order (a plain toast hides after six seconds, one with actions stays until acted on). Nothing
/// here takes keyboard focus.
/// </summary>
public sealed partial class ToastHostViewModel : ObservableObject, IToastService, IToastTracker, IDisposable
{
    private readonly ToastService _service;

    public ToastHostViewModel(IUiDispatcher ui, Func<TimeSpan, CancellationToken, Task>? delay = null)
        : this(new ToastService(ui, delay))
    {
    }

    public ToastHostViewModel(ToastService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _service.Changed += OnChanged;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent))]
    public partial ToastItemViewModel? Current { get; private set; }

    public bool HasCurrent => Current is not null;

    /// <summary>Queues a toast (any thread).</summary>
    public void Show(ToastMessage toast) => _service.Show(toast);

    public bool IsPending(ToastMessage toast) => _service.IsPending(toast);

    public void Withdraw(ToastMessage toast) => _service.Withdraw(toast);

    public void Dispose() => _service.Changed -= OnChanged;

    private void OnChanged(ToastMessage? message)
    {
        try
        {
            if (message is not null && ReferenceEquals(Current?.Message, message)) return;
            Current = message is null ? null : new ToastItemViewModel(message, _service);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A toast could not be shown: {e.Message}");
        }
    }
}
