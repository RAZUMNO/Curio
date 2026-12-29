using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Controls;
using Xunit;

namespace Curio.App.Tests;

public sealed class WordRectsTests
{
    // A drawn lettering is one of the words by its class, whatever it is called.
    [AvaloniaTheory]
    [InlineData("lettering", "Anything", 1)]
    [InlineData(null, "StartLogo", 0)]
    public void A_lettering_counts_by_its_class(string? mark, string name, int count)
    {
        var lettering = new ContentControl { Name = name, Width = 100, Height = 20 };
        if (mark is not null) lettering.Classes.Add(mark);
        var column = new StackPanel { Children = { lettering } };
        var window = new Window { Width = 300, Height = 200, Content = column };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(count, WordRects.Of(column, window).Count);
        }
        finally
        {
            window.Close();
        }
    }
}
