using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>What the search says about itself, under the title row: its terms, a hint and what was deleted.</summary>
public partial class SearchFeedback : UserControl
{
    public SearchFeedback()
    {
        InitializeComponent();
        // A fix takes the chip away: the caret goes back to the text rather than nowhere.
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button button && button.Classes.Contains("fix"))
                Dispatcher.UIThread.Post(() => (DataContext as SearchBarViewModel)?.RequestTextFocus());
        });
    }
}
