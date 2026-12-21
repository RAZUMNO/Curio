using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Curio.App.ViewModels;

/// <summary>How loud a banner is: information, a warning, or an error that needs action.</summary>
public enum BannerTone { Info, Warning, Error }

/// <summary>One button of a banner: <see cref="Run"/> runs when it is pressed.</summary>
public sealed record BannerAction(string Label, Func<Task> Run)
{
    private IAsyncRelayCommand? _runCommand;

    /// <summary>The button's command (built on first use).</summary>
    public IAsyncRelayCommand RunCommand => _runCommand ??= new AsyncRelayCommand(RunSafely);

    private async Task RunSafely()
    {
        try
        {
            await Run();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The banner action '{Label}' failed: {e.Message}");
        }
    }
}

/// <summary>A banner above the grid: a sentence, optional action buttons and, for the dismissable ones, a Dismiss button.</summary>
public sealed partial class BannerViewModel : ObservableObject
{
    private readonly Action<BannerViewModel>? _onClose;

    public BannerViewModel(string text, IReadOnlyList<BannerAction> actions, bool dismissable, BannerTone tone,
        Action<BannerViewModel>? onClose = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(actions);
        Text = text;
        Actions = actions;
        Dismissable = dismissable;
        Tone = tone;
        _onClose = onClose;
    }

    public string Text { get; }

    public IReadOnlyList<BannerAction> Actions { get; }

    public bool Dismissable { get; }

    public BannerTone Tone { get; }

    public bool IsInfo => Tone == BannerTone.Info;

    public bool IsWarning => Tone == BannerTone.Warning;

    public bool IsError => Tone == BannerTone.Error;

    /// <summary>Removes the banner (the Dismiss button, or an action that resolved it).</summary>
    public void Close() => _onClose?.Invoke(this);

    [RelayCommand]
    private void Dismiss() => Close();
}
