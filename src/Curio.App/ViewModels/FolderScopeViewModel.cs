using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.Core.Search;
using Curio.Core.Text;

namespace Curio.App.ViewModels;

/// <summary>The open folder as the search bar shows it and searches in it: "in Fate". UI thread only.</summary>
public sealed partial class FolderScopeViewModel : ObservableObject
{
    private readonly FolderTreeViewModel _tree;

    public FolderScopeViewModel(long folder, FolderTreeViewModel tree, Action close)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(close);
        Folder = folder;
        _tree = tree;
        Name = "";
        CloseCommand = new RelayCommand(close);
        tree.PropertyChanged += OnTreeChanged;
    }

    public long Folder { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(CloseName))]
    public partial string Name { get; set; }

    public string Title => string.Format(CultureInfo.CurrentCulture, Strings.FoldersIn, DisplayText.SanitizeName(Name));

    public string CloseName => string.Format(CultureInfo.CurrentCulture, Strings.FoldersCloseScopeName, DisplayText.SanitizeName(Name));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersMyOrder))]
    public partial bool HasSubfolders { get; set; }

    public bool IncludeSubfolders
    {
        get => _tree.IncludeSubfolders;
        set => _tree.IncludeSubfolders = value;
    }

    /// <summary>"My order" is of one folder's own files.</summary>
    public bool OffersMyOrder => !IncludeSubfolders || !HasSubfolders;

    public FolderScope Scope => new(Folder, IncludeSubfolders);

    public ICommand CloseCommand { get; }

    /// <summary>The folder is closed: stops following the tree's setting.</summary>
    public void Detach() => _tree.PropertyChanged -= OnTreeChanged;

    private void OnTreeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FolderTreeViewModel.IncludeSubfolders)) return;
        OnPropertyChanged(nameof(IncludeSubfolders));
        OnPropertyChanged(nameof(OffersMyOrder));
    }
}
