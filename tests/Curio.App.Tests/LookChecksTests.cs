using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Curio.App.Controls;
using Xunit;

namespace Curio.App.Tests;

// What the yellow check of the light mode finds, and what it lets stand.
public sealed class LookChecksTests
{
    private static readonly IBrush Yellow = new SolidColorBrush(Color.Parse("#FFFFF500"));

    public static TheoryData<string, bool> Cases => new()
    {
        { "border", true }, { "rectangle", true }, { "path", true }, { "word", true }, { "word-on-white-on-yellow", true },
        { "mark-on-white-on-yellow", true }, { "word-on-yellow", false }, { "mark-on-yellow", false }, { "button-fill", false },
        { "heading-bar", false }, { "part-of-a-drawing", false }, { "surface-with-a-word", false },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void Yellow_marks_and_words_on_light_are_found(string what, bool found)
    {
        var window = new Window { Width = 300, Height = 200, Background = Brushes.White, Content = Build(what) };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var findings = new List<LookFinding>();

            LookChecks.Yellow("test", "300x200", window, findings);

            Assert.Equal(found ? 1 : 0, findings.Count);
        }
        finally
        {
            window.Close();
        }
    }

    private static Control Build(string what)
    {
        Border Mark(string? name = null) => new() { Name = name, Width = 6, Height = 20, Background = Yellow };
        Border On(IBrush under, Control child) => new() { Width = 100, Height = 100, Background = under, Child = child };
        TextBlock Word() => new() { Text = "word", Foreground = Yellow };
        return what switch
        {
            "border" => Mark(),
            "rectangle" => new Rectangle { Width = 8, Height = 8, Fill = Yellow },
            "path" => new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0,0 L8,0 L4,8 Z"), Fill = Yellow },
            "word" => Word(),
            "word-on-white-on-yellow" => On(Yellow, On(Brushes.White, Word())),
            "mark-on-white-on-yellow" => On(Yellow, On(Brushes.White, Mark())),
            "word-on-yellow" => On(Yellow, Word()),
            "mark-on-yellow" => On(Yellow, Mark()),
            "button-fill" => new Border { Width = 120, Height = 36, Background = Yellow },
            "heading-bar" => Mark("HeadingBar"),
            "part-of-a-drawing" => new Canvas { Width = 40, Height = 40, Children = { Mark() } },
            "surface-with-a-word" => new Border
            {
                Width = 30, Height = 20, Background = Yellow, Child = new TextBlock { Text = "3", Foreground = Brushes.Black },
            },
            _ => throw new ArgumentOutOfRangeException(nameof(what)),
        };
    }
}
