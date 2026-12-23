using System.Globalization;
using System.Runtime.CompilerServices;

namespace Curio.App.Tests;

/// <summary>
/// Runs these tests with US number formats on every machine: many compare shown texts such as "12,000 files", which the app
/// writes in the user's regional format. A test about another format sets <see cref="CultureInfo.CurrentCulture"/> itself.
/// </summary>
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void UseUsFormats()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;
    }
}
