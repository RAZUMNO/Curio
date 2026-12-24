using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.ViewModels;

namespace Curio.App.Views;

public partial class SearchBar : UserControl
{
    private readonly ComboBoxItem _myOrder = new() { Content = Strings.SearchSortMyOrder };
    private SearchBarViewModel? _bar;

    public SearchBar()
    {
        InitializeComponent();
        // A fix takes the chip away: the caret goes back to the text rather than nowhere.
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button button && button.Classes.Contains("fix"))
                Dispatcher.UIThread.Post(() => (DataContext as SearchBarViewModel)?.RequestTextFocus());
        });
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_bar is not null) _bar.PropertyChanged -= OnBarChanged;
        _bar = DataContext as SearchBarViewModel;
        if (_bar is not null) _bar.PropertyChanged += OnBarChanged;
        OfferMyOrder();
    }

    private void OnBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchBarViewModel.OffersMyOrder)) OfferMyOrder();
    }

    // "My order" is in the list only while it can be chosen; the last one, as in SortKey.
    private void OfferMyOrder()
    {
        var offered = _bar?.OffersMyOrder == true;
        if (offered == SortPicker.Items.Contains(_myOrder)) return;
        if (offered) SortPicker.Items.Add(_myOrder);
        else SortPicker.Items.Remove(_myOrder);
        if (offered && _bar is not null) SortPicker.SelectedIndex = _bar.SortIndex;
    }
}
