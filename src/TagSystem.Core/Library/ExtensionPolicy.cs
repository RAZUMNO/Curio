namespace TagSystem.Core.Library;

/// <summary>On-disk extension rules (spec §5 step 3, ST-M1-10).</summary>
public static class ExtensionPolicy
{
    private const int MaxExtensionLength = 10;

    // Microsoft's "Blocked attachments in Outlook" list
    // (https://support.microsoft.com/en-us/outlook/blocked-attachments-in-outlook, checked 2026-12),
    // plus further types Windows 11 executes or handles specially (dll, ocx, sys, vxd, msix, psm1,
    // appxbundle, msixbundle, appinstaller, themepack, deskthemepack, rdp, searchconnector-ms).
    // Hyphenated and long names stay listed although ForStorage already maps them to "bin",
    // because IsDangerous is also used on its own (M3: Open with never launches these).
    private static readonly HashSet<string> Dangerous = new(StringComparer.OrdinalIgnoreCase)
    {
        "ade", "adp", "apk", "app", "appcontent-ms", "appinstaller", "application", "appref-ms", "appx", "appxbundle", "asp",
        "aspx", "asx", "bas", "bat", "bgi", "cab", "cdxml", "cer", "chm", "cmd", "cnt", "com", "cpl", "crt",
        "csh", "der", "deskthemepack", "diagcab", "dll", "exe", "fxp", "gadget", "grp", "hlp", "hpj", "hta",
        "htc", "img", "inf", "ins", "iso", "isp", "its", "jar", "jnlp", "js", "jse", "ksh", "library-ms",
        "lnk", "mad", "maf", "mag", "mam", "maq", "mar", "mas", "mat", "mau", "mav", "maw", "mcf", "mda",
        "mdb", "mde", "mdt", "mdw", "mdz", "mht", "mhtml", "msc", "msh", "msh1", "msh1xml", "msh2", "msh2xml",
        "mshxml", "msi", "msix", "msixbundle", "msp", "mst", "msu", "ocx", "ops", "osd", "pcd", "pif", "pl",
        "plg", "prf", "prg", "ps1", "ps1xml", "ps2", "ps2xml", "psc1", "psc2", "psd1", "psdm1", "psm1",
        "printerexport", "pssc", "pst", "py", "pyc", "pyo", "pyw", "pyz", "pyzw", "rdp", "reg", "scf", "scr", "sct",
        "search-ms", "searchconnector-ms", "settingcontent-ms", "shb", "shs", "sys", "theme", "themepack",
        "tmp", "udl", "url", "vb", "vbe", "vbp", "vbs", "vhd", "vhdx", "vsmacros", "vsw", "vxd", "webpnp",
        "website", "ws", "wsb", "wsc", "wsf", "wsh", "xbap", "xll", "xnk",
    };

    public static bool IsDangerous(string ext) => Dangerous.Contains(ext);

    /// <summary>
    /// Lowercase extension of 1 to 10 ASCII letters or digits that is not dangerous; otherwise "bin".
    /// A sniffed (canonical) extension wins over the arrival name's.
    /// </summary>
    public static string ForStorage(string? sniffedExt, string arrivalName)
    {
        if (!string.IsNullOrEmpty(sniffedExt)) return Sanitize(sniffedExt);
        var dot = arrivalName.LastIndexOf('.');
        if (dot < 0 || dot == arrivalName.Length - 1) return "bin";
        return Sanitize(arrivalName[(dot + 1)..]);
    }

    /// <summary>True for a lowercase extension of 1 to 10 ASCII letters or digits (a safe path component).</summary>
    public static bool IsValidExtension(string? ext) =>
        !string.IsNullOrEmpty(ext) && ext.Length <= MaxExtensionLength
        && ext.All(c => char.IsAsciiLetterOrDigit(c) && !char.IsAsciiLetterUpper(c));

    private static string Sanitize(string ext)
    {
        var e = ext.ToLowerInvariant();
        return !IsValidExtension(e) || IsDangerous(e) ? "bin" : e;
    }
}
