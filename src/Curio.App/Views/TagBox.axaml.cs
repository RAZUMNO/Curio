using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

public partial class TagBox : UserControl
{
    public TagBox()
    {
        InitializeComponent();
        TagText.AddHandler(KeyDownEvent, OnTagKeyDown, RoutingStrategies.Tunnel);
        // A focus that is given back (a dialog or menu closed, the window came back) has no navigation method.
        TagText.GotFocus += (_, e) => (DataContext as TagBoxViewModel)?.Focus(e.NavigationMethod != NavigationMethod.Unspecified);
        // A box that has the focus already gets no GotFocus when it is clicked.
        TagText.AddHandler(PointerPressedEvent, OnTagPressed, RoutingStrategies.Tunnel);
        TagText.LostFocus += (_, _) => (DataContext as TagBoxViewModel)?.Blur();
        TagText.PropertyChanged += (_, e) =>
        {
            // Posted: a change made while the box is still writing its text would not reach the screen.
            if (e.Property == TextBox.TextProperty && TagText.Text?.AsSpan().ContainsAny('\r', '\n') == true)
                Dispatcher.UIThread.Post(ShowOnOneLine);
        };
    }

    /// <summary>Whether an input method is composing in the box.</summary>
    internal static bool IsComposing(TextBox box) =>
        box.GetVisualDescendants().OfType<TextPresenter>().Any(p => !string.IsNullOrEmpty(p.PreeditText));

    // A pasted list has one tag a line; the box shows them on one, with commas.
    private void ShowOnOneLine()
    {
        if (TagText.Text is not { } text || !text.AsSpan().ContainsAny('\r', '\n')) return;
        var caret = OneLine(text[..Math.Clamp(TagText.CaretIndex, 0, text.Length)]).Length;
        TagText.Text = OneLine(text);
        TagText.CaretIndex = caret;

        static string OneLine(string lines) => lines.ReplaceLineEndings("\n").Replace("\n", ", ", StringComparison.Ordinal);
    }

    private void OnTagPressed(object? sender, PointerPressedEventArgs e)
    {
        if (TagText.IsFocused && DataContext is TagBoxViewModel { IsOpen: false } box && e.GetCurrentPoint(TagText).Properties.IsLeftButtonPressed)
            box.Focus();
    }

    private void OnTagKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TagBoxViewModel box || e.Key == Key.ImeProcessed) return;

        // While an input method composes, its keys are not ours. Enter and Esc are still swallowed, so that neither
        // breaks a line nor leaves the box.
        if (IsComposing(TagText))
        {
            e.Handled = e.Key is Key.Enter or Key.Escape;
            return;
        }

        if (e.Key == Key.Enter)
        {
            box.SubmitCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Down:
                e.Handled = box.Next();
                break;
            case Key.Up:
                e.Handled = box.Previous();
                break;
            // Tab picks only for a typed name; in the empty box, and once picked, it moves on as everywhere.
            case Key.Tab when box.IsOpen && box.SelectedIndex < 0 && !string.IsNullOrWhiteSpace(box.Text):
                e.Handled = box.Next();
                break;
            case Key.Escape:
                box.Escape();
                e.Handled = true;
                break;
        }
    }
}
