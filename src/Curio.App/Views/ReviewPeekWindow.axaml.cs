using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The newcomer beside its match. Esc closes it, and so does the library closing.</summary>
public partial class ReviewPeekWindow : Window
{
    private ReviewPeekViewModel? _vm;

    public ReviewPeekWindow()
    {
        WindowFrame.Attach(this);
        InitializeComponent();
        EnterMark.Attach(this);
        CloseButton.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Veil.Cast(this);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Unfollow();
        _vm = DataContext as ReviewPeekViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnChanged;
        _vm.Closed += Close;
        Draw();
    }

    protected override void OnClosed(EventArgs e)
    {
        Veil.Lift(this);
        base.OnClosed(e);
        var vm = _vm;
        Unfollow();
        NewPicture.Source = null;
        MatchPicture.Source = null;
        vm?.Close();   // disposes the pictures
    }

    private void Unfollow()
    {
        if (_vm is null) return;
        _vm.PropertyChanged -= OnChanged;
        _vm.Closed -= Close;
        _vm = null;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReviewPeekViewModel.NewBitmap) or nameof(ReviewPeekViewModel.MatchBitmap)) Draw();
    }

    private void Draw()
    {
        NewPicture.Source = _vm?.NewBitmap;
        MatchPicture.Source = _vm?.MatchBitmap;
    }
}
