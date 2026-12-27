using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Curio.App.Tests.TestAppBuilder))]

namespace Curio.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .With(Program.Fonts())
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
