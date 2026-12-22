using Curio.App.Resources;
using Curio.Core.Text;

namespace Curio.App.ViewModels;

/// <summary>A file name from elsewhere as the App shows it: every place that shows one goes through here.</summary>
internal static class NameText
{
    public static string Of(string name) =>
        DisplayText.SanitizeName(name) is { Length: > 0 } clean ? clean : Strings.CommonNoName;
}
