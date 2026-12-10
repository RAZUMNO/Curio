namespace TagSystem.Core.Library;

/// <summary>On-disk extension rules (spec §5 step 3, ST-M1-10).</summary>
public static class ExtensionPolicy
{
    // Windows executable / script / shortcut types (subset of the Attachment Manager list).
    private static readonly HashSet<string> Dangerous = new(StringComparer.OrdinalIgnoreCase)
    {
        "ade", "adp", "app", "appref-ms", "application", "bas", "bat", "chm", "cmd", "com", "cpl", "crt",
        "dll", "exe", "gadget", "hlp", "hta", "inf", "ins", "isp", "jar", "js", "jse", "lnk", "mde",
        "msc", "msh", "msi", "msix", "msp", "mst", "ocx", "pif", "ps1", "ps1xml", "ps2", "psc1", "psm1",
        "reg", "scf", "scr", "sct", "shb", "shs", "sys", "url", "vb", "vbe", "vbs", "vxd", "website",
        "ws", "wsc", "wsf", "wsh", "xbap", "library-ms", "settingcontent-ms", "search-ms", "diagcab",
    };

    public static bool IsDangerous(string ext) => Dangerous.Contains(ext);

    public static string ForStorage(string? sniffedExt, string arrivalName)
    {
        if (!string.IsNullOrEmpty(sniffedExt)) return sniffedExt;
        var dot = arrivalName.LastIndexOf('.');
        if (dot < 0 || dot == arrivalName.Length - 1) return "bin";
        var ext = arrivalName[(dot + 1)..].ToLowerInvariant();
        if (ext.Length > 10 || !ext.All(char.IsAsciiLetterOrDigit)) return "bin";
        return IsDangerous(ext) ? "bin" : ext;
    }
}
