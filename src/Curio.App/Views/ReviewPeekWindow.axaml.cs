using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Curio.App.ViewModels;
using Curio.Core.Thumbs;

namespace Curio.App.Views;

/// <summary>The newcomer beside its match. Esc closes it, and so does the library closing.</summary>
public partial class ReviewPeekWindow : Window
{
    private ReviewPeekViewModel? _vm;

    public ReviewPeekWindow()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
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
        base.OnClosed(e);
        var vm = _vm;
        Unfollow();
        vm?.Close();
        (NewPicture.Source as Bitmap)?.Dispose();
        (MatchPicture.Source as Bitmap)?.Dispose();
        NewPicture.Source = null;
        MatchPicture.Source = null;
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
        if (e.PropertyName is nameof(ReviewPeekViewModel.NewImage) or nameof(ReviewPeekViewModel.MatchImage)) Draw();
    }

    // Our own encoder's WebP, at most 768 px: decoding it here is quick.
    private void Draw()
    {
        Set(NewPicture, _vm?.NewImage);
        Set(MatchPicture, _vm?.MatchImage);
    }

    private static void Set(Image picture, EncodedThumb? thumb)
    {
        if (thumb is null || picture.Source is not null) return;
        using var bytes = new MemoryStream(thumb.Data, writable: false);
        picture.Source = new Bitmap(bytes);
    }
}
