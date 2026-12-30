using Avalonia.Controls;
using Curio.App.Controls;

namespace Curio.App.Views;

public partial class StartPage : UserControl
{
    public StartPage()
    {
        InitializeComponent();
        EnterMark.Attach(this);
        WindowHeight.Follow(this, Behind);
        Behind.FollowWords(StartColumn);
        FocusPair.Keep(CheckButton, RestartButton);
    }
}
