using System.Diagnostics;
using System.Globalization;
using System.Text;
using Curio.Media.Imaging;

namespace Curio.Media.Tests;

/// <summary>
/// The managed pre-scan that refuses hostile SVG shapes before librsvg sees them (fix round 1, C1; user decision
/// 2026-12-19 "Pre-scan, then draw in app"). Every test here is managed code only: nothing is rendered.
/// </summary>
public sealed class SvgPreScanTests : IDisposable
{
    private const string Open = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"100\" height=\"100\">";
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-svgscan-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static byte[] Svg(string body, string prolog = "") => Encoding.UTF8.GetBytes(prolog + Open + body + "</svg>");

    private static string Repeat(string s, int n) => TestText.Repeat(s, n);

    private static SvgScan Scan(byte[] svg, SvgScanLimits? limits = null) => SvgPreScan.Scan(svg, limits ?? SvgScanLimits.Default, TestContext.Current.CancellationToken);

    private static void Passes(byte[] svg, SvgScanLimits? limits = null)
    {
        var scan = Scan(svg, limits);
        Assert.Null(scan.Refusal);
    }

    private static void Refused(string rule, byte[] svg, SvgScanLimits? limits = null) => Assert.Equal(rule, Scan(svg, limits).Refusal);

    [Fact]
    public void Plain_svg_passes_with_its_counts()
    {
        var scan = Scan(Svg("<g><rect width=\"5\" height=\"5\"/><text x=\"0\" y=\"9\">hello</text></g>"));

        Assert.Null(scan.Refusal);
        Assert.Equal(4, scan.Elements);
        Assert.Equal(3, scan.Depth);
        Assert.Equal(5, scan.TextChars);
        Assert.Equal(5, scan.LongestTextRun);
        Assert.Equal(25, scan.TextWork);
        Assert.Equal(0, scan.UseDrawn);
        Assert.Equal(0, scan.FilterPrimitives);
    }

    // Fix round 3 (C1-r3): every internal DTD subset is refused before XmlReader runs, whatever it declares. Entity
    // declarations (spec §9.3: refused used or not, general or parameter), attribute declarations (round 2: XmlReader adds each
    // default to every element) and element declarations (round 3: content models that take XmlReader quadratic time and
    // memory, or overflow its stack) all live in the subset; librsvg's libxml2 would apply what XmlReader does not see.
    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY a \"b\">]>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY a \"b\"><!ENTITY c \"&a;&a;\">]>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY % p \"x\">]>")]
    [InlineData("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\" [<!ENTITY a \"b\">]>")]
    [InlineData("<!DOCTYPE svg [<!ATTLIST svg version CDATA \"1.1\">]>")]
    [InlineData("<!DOCTYPE svg [<!ATTLIST rect filter CDATA #IMPLIED>]>")]
    [InlineData("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\" [<!ATTLIST svg a CDATA \"b\">]>")]
    [InlineData("<!DOCTYPE svg [<!ELEMENT svg ANY><!-- a comment --><!NOTATION n SYSTEM \"n\">]>")]
    [InlineData("<!DOCTYPE svg []>")]
    [InlineData("<!DOCTYPE svg[]>")]
    [InlineData("<!DOCTYPE svg SYSTEM \"x.dtd\"[]>")]
    [InlineData("<!DOCTYPE svg SYSTEM 'x.dtd' \n [ ]>")]
    [InlineData("<?xml version=\"1.0\"?><!-- c --><?pi x?>\n<!DOCTYPE svg [<!ELEMENT svg ANY>]>")]
    public void Every_internal_subset_is_refused(string doctype) => Refused(SvgPreScan.InternalSubset, Svg("<rect width=\"1\" height=\"1\"/>", doctype));

    [Fact]
    public void Billion_laughs_is_refused()
    {
        var sb = new StringBuilder("<!DOCTYPE svg [<!ENTITY l0 \"ha\">");
        for (var i = 1; i < 10; i++) sb.Append(CultureInfo.InvariantCulture, $"<!ENTITY l{i} \"{Repeat($"&l{i - 1};", 10)}\">");
        sb.Append("]>");
        Refused(SvgPreScan.InternalSubset, Svg("<text>&l9;</text>", sb.ToString()));
    }

    // Illustrator writes a public DOCTYPE without an internal subset: it passes, and its DTD is not fetched.
    [Fact]
    public void Plain_public_doctype_passes()
    {
        var sw = Stopwatch.StartNew();
        Passes(Svg("<rect width=\"1\" height=\"1\"/>",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><!-- Generator: Adobe Illustrator -->"
            + "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\">"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
    }

    // The DOCTYPE's quoted identifiers are read as literals: a "[" (or the other quote) inside one is no internal subset.
    [Theory]
    [InlineData("<!DOCTYPE svg PUBLIC \"-//X//DTD [odd]//EN\" \"http://example.invalid/a[1].dtd\">")]
    [InlineData("<!DOCTYPE svg PUBLIC '-//X//DTD \"[\"//EN' 'b[.dtd'>")]
    [InlineData("<!DOCTYPE svg SYSTEM \"[\">")]
    [InlineData("<!DOCTYPE svg>")]
    [InlineData("<!DOCTYPE  svg  SYSTEM  \"s.dtd\"  >")]
    [InlineData("<!-- <!DOCTYPE svg [<!ENTITY a \"b\">]> --><!DOCTYPE svg>")]
    public void Bracket_inside_a_quoted_identifier_is_no_internal_subset(string doctype) => Passes(Svg("<rect width=\"1\" height=\"1\"/>", doctype));

    // A DOCTYPE the scan cannot read strictly as name and identifiers, or one in the wrong place, is refused before XmlReader.
    [Theory]
    [InlineData("<!DOCTYPE svg PUBLIC \"only-public\">")]
    [InlineData("<!DOCTYPE svg SYSTEM \"unterminated>")]
    [InlineData("<!DOCTYPE svg SYSTEM \"s\" junk>")]
    [InlineData("<!DOCTYPE>")]
    [InlineData("<!DOCTYPE sv'g [<!ENTITY a \"b\">]>")]
    [InlineData("<!DOCTYPE svg><!DOCTYPE svg>")]
    [InlineData("<!doctype svg [<!ENTITY a \"b\">]>")]
    [InlineData("<!DOCTYPE svg")]
    public void Unreadable_or_misplaced_doctype_is_refused(string doctype)
    {
        var scan = Scan(Svg("<rect width=\"1\" height=\"1\"/>", doctype));
        Assert.Contains(scan.Refusal, new[] { SvgPreScan.Malformed, SvgPreScan.InternalSubset });
    }

    [Fact]
    public void Doctype_after_the_root_element_is_refused() =>
        Refused(SvgPreScan.Malformed, Encoding.UTF8.GetBytes(Open + "</svg><!DOCTYPE svg [<!ENTITY a \"b\">]>"));

    // The reviewer's round-3 cases: content models in an internal subset that took XmlReader's DTD parser quadratic time and
    // memory (129 KB 3.9 s; 549 KB 65.7 s and 1.1 GB; a 1.49 MB sequence ran out of memory) or overflowed its stack (nested
    // groups: 32 KB on a 1 MiB stack). They are refused when the scan reaches the "[", before XmlReader starts. Scaled down to
    // sizes DTD parsing takes 0.05 to 2 s for here (nested groups 4 KB), so that a regression fails the assertion instead of
    // running for minutes or ending the test host; Reader_never_processes_a_dtd guards the setting itself.
    public static TheoryData<string, int> DtdModels => new()
    {
        { "choice", 58_000 }, { "optional_sequence", 34_000 }, { "sequence", 59_000 }, { "nested_groups", 4_000 },
    };

    private static byte[] DtdModel(string kind, int bytes)
    {
        var model = new StringBuilder("<!DOCTYPE svg [<!ELEMENT svg ");
        var n = 0;
        switch (kind)
        {
            case "choice":
                model.Append('(');
                while (model.Length < bytes) model.Append(CultureInfo.InvariantCulture, $"e{n++}|");
                model.Append("z)*");
                break;
            case "optional_sequence":
                model.Append('(');
                while (model.Length < bytes) model.Append(CultureInfo.InvariantCulture, $"e{n++}?,");
                model.Append("z)*");
                break;
            case "sequence":
                model.Append('(');
                while (model.Length < bytes) model.Append(CultureInfo.InvariantCulture, $"e{n++},");
                model.Append("z)");
                break;
            default:
                while (model.Length < bytes) model.Append(CultureInfo.InvariantCulture, $"(e{n}{(n++ % 2 == 0 ? '|' : ',')}");
                model.Append('z').Append(')', n);
                break;
        }

        return Svg("<rect/>", model.Append(">]>").ToString());
    }

    [Theory]
    [MemberData(nameof(DtdModels))]
    public void Dtd_content_models_are_refused_before_xml_reader_runs(string kind, int bytes)
    {
        var svg = DtdModel(kind, bytes);
        var sw = Stopwatch.StartNew();
        Refused(SvgPreScan.InternalSubset, svg);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"{svg.Length:N0} bytes took {sw.Elapsed}");
    }

    // XmlReader never parses a DTD (round 3): with DtdProcessing.Parse its DTD parser ran inside one Read(), out of reach of
    // the budget and the token, and could overflow the stack. It never reads more characters than the renderer accepts bytes.
    [Fact]
    public void Reader_never_processes_a_dtd()
    {
        Assert.Equal(System.Xml.DtdProcessing.Ignore, SvgPreScan.ReaderSettings.DtdProcessing);
        Assert.Equal(SvgRenderer.MaxBytes, SvgPreScan.ReaderSettings.MaxCharactersInDocument);
    }

    [Fact]
    public void A_file_over_the_renderer_byte_cap_is_refused_unread()
    {
        var sw = Stopwatch.StartNew();
        Refused(SvgPreScan.TooLarge, new byte[SvgRenderer.MaxBytes + 1]);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
    }

    // The scan decodes the bytes as XmlReader and libxml2 will, so an internal subset cannot hide behind an encoding: UTF-8
    // (with or without a byte order mark), UTF-16 with a byte order mark, and declared US-ASCII or ISO-8859-1 are read; any
    // other encoding is refused unread.
    private static byte[] Encoded(Encoding encoding, string text, bool bom) => [.. bom ? encoding.GetPreamble() : [], .. encoding.GetBytes(text)];

    public static TheoryData<string> Utf16Kinds => new() { "le", "be" };

    private static Encoding Utf16(string kind) => kind == "le" ? Encoding.Unicode : Encoding.BigEndianUnicode;

    [Theory]
    [MemberData(nameof(Utf16Kinds))]
    public void Utf16_svg_with_an_internal_subset_is_refused_and_without_one_passes(string kind)
    {
        const string Body = "<rect width=\"1\" height=\"1\"/></svg>";
        Refused(SvgPreScan.InternalSubset, Encoded(Utf16(kind), "<?xml version=\"1.0\" encoding=\"UTF-16\"?><!DOCTYPE svg [<!ENTITY a \"b\">]>" + Open + Body, bom: true));
        Refused(SvgPreScan.InternalSubset, Encoded(Utf16(kind), "<!DOCTYPE svg [<!ELEMENT svg ANY>]>" + Open + Body, bom: true));
        Passes(Encoded(Utf16(kind), "<?xml version=\"1.0\" encoding=\"utf-16\"?><!DOCTYPE svg PUBLIC \"p\" \"s[\">" + Open + Body, bom: true));
        Passes(Encoded(Utf16(kind), Open + Body, bom: true));
    }

    [Theory]
    [InlineData("utf16_no_bom")]
    [InlineData("utf16be_no_bom")]
    [InlineData("utf32le")]
    [InlineData("utf32be")]
    [InlineData("ebcdic")]
    [InlineData("declared_shift_jis")]
    [InlineData("declared_utf7")]
    [InlineData("declared_windows_1252")]
    [InlineData("utf8_bom_declares_latin1")]
    [InlineData("utf16_bom_declares_utf8")]
    [InlineData("8bit_declares_utf16")]
    public void Encodings_the_scan_cannot_check_are_refused(string kind)
    {
        const string Doc = "<!DOCTYPE svg [<!ENTITY a \"b\">]>" + Open + "<rect/></svg>";
        static string Decl(string e) => $"<?xml version=\"1.0\" encoding=\"{e}\"?>";
        byte[] svg = kind switch
        {
            "utf16_no_bom" => Encoded(Encoding.Unicode, "<?xml version=\"1.0\"?>" + Doc, bom: false),
            "utf16be_no_bom" => Encoded(Encoding.BigEndianUnicode, "<?xml version=\"1.0\"?>" + Doc, bom: false),
            "utf32le" => Encoded(new UTF32Encoding(bigEndian: false, byteOrderMark: true), Doc, bom: true),
            "utf32be" => Encoded(new UTF32Encoding(bigEndian: true, byteOrderMark: true), Doc, bom: true),
            "ebcdic" => [0x4C, 0x6F, 0xA7, 0x94, 0x93, 0x40],
            "declared_shift_jis" => Encoding.ASCII.GetBytes(Decl("Shift_JIS") + Doc),
            "declared_utf7" => Encoding.ASCII.GetBytes(Decl("UTF-7") + Doc),
            "declared_windows_1252" => Encoding.ASCII.GetBytes(Decl("windows-1252") + Doc),
            "utf8_bom_declares_latin1" => Encoded(new UTF8Encoding(true), Decl("ISO-8859-1") + Doc, bom: true),
            "utf16_bom_declares_utf8" => Encoded(Encoding.Unicode, Decl("UTF-8") + Doc, bom: true),
            _ => Encoding.ASCII.GetBytes(Decl("UTF-16") + Doc),
        };
        Refused(SvgPreScan.UncheckedEncoding, svg);
    }

    [Theory]
    [InlineData("UTF-8", true)]
    [InlineData("utf-8", false)]
    [InlineData("US-ASCII", false)]
    [InlineData("ISO-8859-1", false)]
    [InlineData("iso-8859-1", false)]
    public void Encodings_the_scan_checks_pass_without_a_subset_and_are_refused_with_one(string encoding, bool bom)
    {
        var decl = $"<?xml version=\"1.0\" encoding=\"{encoding}\" standalone=\"no\"?>";
        Passes(Encoded(new UTF8Encoding(false), decl + Open + "<rect/></svg>", bom));
        Refused(SvgPreScan.InternalSubset, Encoded(new UTF8Encoding(false), decl + "<!DOCTYPE svg [<!ATTLIST rect filter CDATA \"url(#f)\">]>" + Open + "<rect/></svg>", bom));
    }

    // XmlReader with no DTD (round 3 audit): a run of whitespace inside one tag is rescanned on every buffer refill (measured
    // in its own process: 2 MB 1.3 s, 4 MB 5.4 s, 16 MB over 60 s), and every attribute of one element is held at once
    // (2,000,000 attributes 774 MiB). Both are capped before XmlReader runs.
    [Theory]
    [InlineData("start_tag")]
    [InlineData("before_attribute")]
    [InlineData("end_tag")]
    [InlineData("text")]
    public void Whitespace_run_over_the_cap_is_refused_and_at_the_cap_passes(string where)
    {
        string Doc(int n) => where switch
        {
            "start_tag" => Open + "<rect" + new string(' ', n) + "/></svg>",
            "before_attribute" => Open + "<rect" + new string('\n', n) + "width=\"1\"/></svg>",
            "end_tag" => Open + "<g></g" + new string('\t', n) + "></svg>",
            _ => Open + "<desc>" + new string(' ', n - 1) + "\r</desc></svg>",
        };
        Passes(Encoding.UTF8.GetBytes(Doc(SvgPreScan.MaxWhitespaceRun)));
        Refused(SvgPreScan.WhitespaceRun, Encoding.UTF8.GetBytes(Doc(SvgPreScan.MaxWhitespaceRun + 1)));
    }

    [Fact]
    public void Whitespace_runs_split_by_attributes_or_inside_values_pass()
    {
        var cap = SvgPreScan.MaxWhitespaceRun;
        Passes(Encoding.UTF8.GetBytes(Open + "<rect" + TestText.Join(8, i => new string(' ', cap) + $"a{i}=\"1\"") + "/></svg>"));
        Passes(Encoding.UTF8.GetBytes(Open + "<rect d=\"" + new string(' ', cap * 2) + "\"/></svg>"));
        Passes(Encoding.UTF8.GetBytes(Open + "<!--" + new string(' ', cap * 2) + "--><style><![CDATA[" + new string(' ', cap * 2) + "]]></style></svg>"));
    }

    [Fact]
    public void Whitespace_run_in_a_tag_is_refused_quickly()
    {
        var svg = Encoding.UTF8.GetBytes(Open + "<rect" + new string(' ', 4_000_000) + "/></svg>");   // 5.4 s inside XmlReader
        var sw = Stopwatch.StartNew();
        Refused(SvgPreScan.WhitespaceRun, svg);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
    }

    [Fact]
    public void Attributes_over_the_cap_on_one_element_are_refused_and_at_the_cap_pass()
    {
        string Rect(int n) => "<rect " + TestText.Join(n, i => $"a{i}=\"v\" ") + "/>";
        Passes(Svg(Rect(SvgPreScan.MaxAttributes)));
        Passes(Svg(Repeat(Rect(SvgPreScan.MaxAttributes), 4)));
        Refused(SvgPreScan.Attributes, Svg(Rect(SvgPreScan.MaxAttributes + 1)));
        // The root's own namespace declarations count too.
        Refused(SvgPreScan.Attributes, Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" "
            + TestText.Join(SvgPreScan.MaxAttributes, i => $"xmlns:p{i}=\"urn:{i}\" ") + "/>"));
    }

    // "=" and ">" inside a quoted value are part of it: they neither count as attributes nor end the tag.
    [Fact]
    public void Equals_and_angle_brackets_inside_values_are_not_markup()
    {
        Passes(Svg("<rect style=\"" + Repeat("a=b;", SvgPreScan.MaxAttributes * 2) + "\" title='x > y = z'/>"));
        Passes(Svg("<desc>" + Repeat("a=b ", SvgPreScan.MaxAttributes * 2) + "&gt; > </desc>"));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\"")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><g></svg>")]
    [InlineData("not an svg at all")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><text>&undeclared;</text></svg>")]
    [InlineData("")]
    public void Malformed_xml_is_refused(string text) => Refused(SvgPreScan.Malformed, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Gzipped_svg_is_refused_as_undecodable() =>   // round 4: its bytes are no UTF-8 (rounds 1-3: malformed)
        Refused(SvgPreScan.Undecodable, [0x1f, 0x8b, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03]);

    // The scan reads only the bytes it is given: an external DTD (a file that exists, a URL) is never loaded. A loaded DTD
    // would declare the entity the body uses and the document would pass; unloaded, the entity is undeclared.
    [Fact]
    public void Scan_never_loads_an_external_dtd_from_disk_or_network()
    {
        var dtd = Path.Combine(_dir, "ext.dtd");
        File.WriteAllText(dtd, "<!ENTITY e \"from disk\">");
        var body = "<text>&e;</text>";

        Refused(SvgPreScan.Malformed, Svg(body, $"<!DOCTYPE svg SYSTEM \"{new Uri(dtd).AbsoluteUri}\">"));
        Refused(SvgPreScan.Malformed, Svg(body, $"<!DOCTYPE svg SYSTEM \"{dtd}\">"));
        var sw = Stopwatch.StartNew();
        Refused(SvgPreScan.Malformed, Svg(body, "<!DOCTYPE svg SYSTEM \"http://127.0.0.1:9/ext.dtd\">"));
        Passes(Svg("<rect/>", $"<!DOCTYPE svg SYSTEM \"{Path.Combine(_dir, "missing.dtd")}\">"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"took {sw.Elapsed}");
    }

    [Fact]
    public void Nesting_at_the_cap_passes_and_one_deeper_is_refused()
    {
        // The <svg> root is level 1.
        var cap = SvgPreScan.MaxDepth;
        Passes(Svg(Repeat("<g>", cap - 1) + Repeat("</g>", cap - 1)));
        Refused(SvgPreScan.Depth, Svg(Repeat("<g>", cap) + Repeat("</g>", cap)));
        Refused(SvgPreScan.Depth, Svg(Repeat("<g>", cap - 1) + "<g/>" + Repeat("</g>", cap - 1)));
    }

    [Fact]
    public void Elements_at_the_cap_pass_and_one_more_is_refused()
    {
        var cap = SvgPreScan.MaxElements;
        var limits = SvgScanLimits.Default with { MaxScanTime = TimeSpan.MaxValue };   // a busy machine must not refuse it first
        Passes(Svg(Repeat("<g/>", cap - 1)), limits);
        Refused(SvgPreScan.Elements, Svg(Repeat("<g/>", cap)), limits);
    }

    [Fact]
    public void Text_run_at_the_cap_passes_and_one_longer_is_refused()
    {
        var cap = SvgPreScan.MaxTextRun;
        Passes(Svg($"<text>{new string('x', cap)}</text>"));
        Refused(SvgPreScan.TextRun, Svg($"<text>{new string('x', cap + 1)}</text>"));
        Refused(SvgPreScan.TextRun, Svg($"<text><tspan>{new string('x', cap + 1)}</tspan></text>"));
        Refused(SvgPreScan.TextRun, Svg($"<textPath>{new string('x', cap + 1)}</textPath>"));
        Refused(SvgPreScan.TextRun, Svg($"<text><![CDATA[{new string('x', cap + 1)}]]></text>"));
    }

    // librsvg lays out the character data between two element boundaries as one run: a comment does not split it (measured:
    // ten runs of 1,000 split by comments took as long as one run of 10,000), an element does.
    [Fact]
    public void Comments_do_not_split_a_text_run_but_elements_do()
    {
        var half = new string('x', SvgPreScan.MaxTextRun / 2 + 1);
        Refused(SvgPreScan.TextRun, Svg($"<text>{half}<!-- -->{half}</text>"));
        var scan = Scan(Svg($"<text>{half}<tspan>y</tspan>{half}</text>"));
        Assert.Null(scan.Refusal);
        Assert.Equal(half.Length, scan.LongestTextRun);
    }

    [Fact]
    public void Character_data_outside_text_elements_is_not_text()
    {
        var scan = Scan(Svg($"<desc>{new string('x', 50_000)}</desc><title>{new string('y', 50_000)}</title>"));
        Assert.Null(scan.Refusal);
        Assert.Equal(0, scan.TextChars);
    }

    [Fact]
    public void Text_characters_over_the_cap_are_refused()
    {
        var limits = SvgScanLimits.Default with { MaxTextChars = 100 };
        Passes(Svg(Repeat("<text>0123456789</text>", 10)), limits);
        Refused(SvgPreScan.TextChars, Svg(Repeat("<text>0123456789</text>", 10) + "<text>x</text>"), limits);
    }

    // Time grows with the square of a run's length (measured: 2,000 'x' 0.3 s, 4,000 2.0 s), so the runs' squares are capped.
    [Fact]
    public void Text_work_over_the_cap_is_refused()
    {
        var run = new string('x', SvgPreScan.MaxTextRun);
        var full = (int)(SvgPreScan.MaxTextWork / ((long)run.Length * run.Length));
        Passes(Svg(Repeat($"<text>{run}</text>", full)));
        Refused(SvgPreScan.TextWork, Svg(Repeat($"<text>{run}</text>", full) + "<text>x</text>"));
    }

    // The two worst cases measured in round 0: one <text> of 5M characters ran a 16 GB machine out of memory, one of 100k
    // characters took more than 100 s.
    [Theory]
    [InlineData(5_000_000)]
    [InlineData(100_000)]
    public void Measured_worst_text_cases_are_refused(int chars)
    {
        var svg = Svg("<text x=\"0\" y=\"20\">" + new string('x', chars) + "</text>");
        Assert.NotNull(Scan(svg).Refusal);
    }

    [Fact]
    public void Filter_primitives_at_the_cap_pass_and_one_more_is_refused()
    {
        var cap = SvgPreScan.MaxFilterPrimitives;
        Passes(Svg($"<filter id=\"f\">{Repeat("<feOffset dx=\"1\"/>", cap)}</filter>"));
        Refused(SvgPreScan.FilterPrimitives, Svg($"<filter id=\"f\">{Repeat("<feOffset dx=\"1\"/>", cap + 1)}</filter>"));
        Refused(SvgPreScan.FilterPrimitives,
            Svg($"<filter id=\"f\">{Repeat("<feOffset/>", cap / 2)}</filter><filter id=\"g\">{Repeat("<feOffset/>", cap / 2 + 1)}</filter>"));
    }

    [Fact]
    public void Only_children_of_a_filter_are_primitives()
    {
        var scan = Scan(Svg("<filter id=\"f\"><feMerge><feMergeNode/><feMergeNode/></feMerge>"
                            + "<feComponentTransfer><feFuncR type=\"identity\"/></feComponentTransfer></filter>"));
        Assert.Equal(2, scan.FilterPrimitives);
    }

    // Each filtered element runs its filter again (measured: 200 small rectangles through one 2-primitive filter, 4.2 s), so
    // the work of every filtered element is capped: the weights of the primitives of the filter it names (feOffset 1), and
    // a filter function 3.
    [Fact]
    public void Filter_work_over_the_cap_is_refused()
    {
        var limits = SvgScanLimits.Default with { MaxFilterWork = 10 };
        const string F = "<filter id=\"f\"><feOffset/><feOffset/></filter>";
        Passes(Svg(F + Repeat("<rect filter=\"url(#f)\"/>", 5)), limits);
        Refused(SvgPreScan.FilterWork, Svg(F + Repeat("<rect filter=\"url(#f)\"/>", 6)), limits);
        Refused(SvgPreScan.FilterWork, Svg(F + Repeat("<rect style=\"fill:red; filter: url('#f')\"/>", 6)), limits);
        Refused(SvgPreScan.FilterWork, Svg(Repeat("<rect filter=\"url(#f)\"/>", 6) + F), limits);   // named before it is defined
        Passes(Svg(Repeat("<rect filter=\"blur(5)\"/>", 3)), limits);
        Refused(SvgPreScan.FilterWork, Svg(Repeat("<rect filter=\"blur(5)\"/>", 4)), limits);
        Passes(Svg(F + Repeat("<rect filter=\"none\"/>", 50)), limits);
        Passes(Svg("<linearGradient id=\"g\"/>" + Repeat("<rect filter=\"url(#g)\" style=\"fill:url(#g)\"/>", 50)), limits);   // not a filter
    }

    // Measured once each on a full canvas, a primitive costs from nothing (feOffset) to 3 s (feMorphology of radius 10 or more).
    [Theory]
    [InlineData("<feOffset/>", 1)]
    [InlineData("<feGaussianBlur stdDeviation=\"2\"/>", 2)]
    [InlineData("<feMerge><feMergeNode/></feMerge>", 3)]
    [InlineData("<feTurbulence/>", 6)]
    [InlineData("<feDisplacementMap/>", 10)]
    [InlineData("<feMorphology radius=\"1\"/>", 32)]
    [InlineData("<feSomethingNew/>", 32)]
    public void Primitives_weigh_what_they_were_measured_to_cost(string primitive, int weight)
    {
        var scan = Scan(Svg($"<filter id=\"f\">{primitive}</filter><rect filter=\"url(#f)\"/>"));
        Assert.Equal(weight, scan.FilterWork);
    }

    // Each element runs only the filter it names, so many filters used once each stay cheap.
    [Fact]
    public void An_element_counts_only_the_filter_it_names()
    {
        var limits = SvgScanLimits.Default with { MaxFilterWork = 10 };
        var body = TestText.Join(10, i => $"<filter id=\"f{i}\"><feOffset/></filter><rect filter=\"url(#f{i})\"/>");
        Assert.Equal(10, Scan(Svg(body), limits).FilterWork);
        Passes(Svg(body), limits);
    }

    // Every cap holds a render to a few seconds on its own; together they share one budget of predicted time, so a file near
    // several caps at once is refused (measured: one at every cap took 22.6 s).
    [Fact]
    public void Several_caps_at_once_are_refused_on_their_predicted_time()
    {
        var elements = Repeat("<g/>", 150_000);
        var filter = $"<filter id=\"f\">{Repeat("<feGaussianBlur stdDeviation=\"20\"/>", 24)}</filter><rect filter=\"url(#f)\"/>";
        Passes(Svg(elements));
        Passes(Svg(filter));
        var both = Scan(Svg(elements + filter));
        Assert.Equal(SvgPreScan.TooSlow, both.Refusal);
        Assert.True(both.PredictedSeconds > SvgPreScan.MaxPredictedSeconds);
    }

    // A style sheet that sets filters may apply them to any element, so every element counts as filtered then.
    [Fact]
    public void A_style_sheet_with_filters_makes_every_element_filtered()
    {
        var limits = SvgScanLimits.Default with { MaxFilterWork = 10 };
        const string F = "<filter id=\"f\"><feOffset/><feOffset/></filter>";
        Passes(Svg("<style>rect { fill: red }</style>" + F + Repeat("<rect/>", 20)), limits);
        Refused(SvgPreScan.FilterWork, Svg("<style>rect { filter: url(#f) }</style>" + F + Repeat("<rect/>", 20)), limits);
        Refused(SvgPreScan.FilterWork, Svg("<style>rect { fil<![CDATA[ter]]>: url(#f) }</style>" + F + Repeat("<rect/>", 20)), limits);
    }

    // A <use> draws its target's whole subtree again, and uses of uses multiply: five levels of ten draw 100,000 elements
    // with only 51 <use> elements (measured 3.9 s). The scan counts what the uses draw, not the <use> elements.
    [Fact]
    public void Use_chains_count_what_they_draw()
    {
        static string Chain(int levels)
        {
            var sb = new StringBuilder("<defs><g id=\"l0\">" + Repeat("<rect width=\"1\" height=\"1\"/>", 10) + "</g>");
            for (var k = 1; k <= levels; k++)
                sb.Append(CultureInfo.InvariantCulture, $"<g id=\"l{k}\">").Append(Repeat($"<use href=\"#l{k - 1}\"/>", 10)).Append("</g>");
            return sb.Append(CultureInfo.InvariantCulture, $"</defs><use xlink:href=\"#l{levels}\"/>").ToString();
        }

        var three = Scan(Svg(Chain(3)));
        Assert.Null(three.Refusal);
        // Each use counts its target's whole subtree, uses inside included: l0 has 11 elements, l1 121, l2 1,221, l3 12,221.
        // Uses inside <defs> count as if drawn (an upper bound): 10 x 11 + 10 x 121 + 10 x 1,221 + 12,221.
        Assert.Equal(110 + 1_210 + 12_210 + 12_221, three.UseDrawn);
        Refused(SvgPreScan.UseDrawn, Svg(Chain(5)));
    }

    [Fact]
    public void Use_draws_over_the_cap_are_refused_and_many_small_uses_pass()
    {
        var limits = SvgScanLimits.Default with { MaxUseDrawn = 50 };
        Passes(Svg("<defs><path id=\"g\" d=\"M0 0\"/></defs>" + Repeat("<use href=\"#g\"/>", 50)), limits);   // each use draws its path
        Refused(SvgPreScan.UseDrawn, Svg("<defs><path id=\"g\" d=\"M0 0\"/></defs>" + Repeat("<use href=\"#g\"/>", 51)), limits);
        Passes(Svg(Repeat("<use href=\"other.svg#g\"/>", 500)), limits);   // nothing outside the document is drawn
    }

    [Fact]
    public void Use_multiplies_the_text_and_filter_work_of_what_it_draws()
    {
        var run = new string('x', 1000);
        Refused(SvgPreScan.TextWork, Svg($"<defs><text id=\"t\">{run}</text></defs>" + Repeat("<use href=\"#t\"/>", 20)));
        var limits = SvgScanLimits.Default with { MaxFilterWork = 10 };
        Refused(SvgPreScan.FilterWork,
            Svg("<filter id=\"f\"><feOffset/></filter><defs><rect id=\"r\" filter=\"url(#f)\"/></defs>" + Repeat("<use href=\"#r\"/>", 10)), limits);   // 11 x 1
    }

    [Theory]
    [InlineData("<g id=\"a\"><use href=\"#a\"/></g>")]
    [InlineData("<g id=\"a\"><use href=\"#b\"/></g><g id=\"b\"><use href=\"#a\"/></g>")]
    public void Use_cycles_are_refused(string body) => Refused(SvgPreScan.UseCycle, Svg(body));

    // Two elements with one id: the heavier one counts, whichever librsvg picks.
    [Fact]
    public void A_duplicate_id_counts_its_heaviest_element()
    {
        var limits = SvgScanLimits.Default with { MaxUseDrawn = 100 };
        Refused(SvgPreScan.UseDrawn,
            Svg("<g id=\"x\"/><g id=\"x\">" + Repeat("<rect/>", 60) + "</g><use href=\"#x\"/><use href=\"#x\"/>"), limits);
    }

    // Fix round 2 (C1-r2): the scan's own run time is linear in the file. Round 1 searched the rest of a filter value for
    // every "url(" and walked every element of a duplicate id once per <use> or filtered element; the reviewer measured
    // 49.7 s for 1 MB of "url(" and 66 s for 99,999 duplicate ids used 99,999 times. Each crafted file below scans in well
    // under a second here; the assertions are generous against a slow runner, and the time of eight scans of an eighth of the file
    // bounds the growth (a quadratic scan of the whole takes 8 times as long as those).
    public static TheoryData<string> CraftedKinds => new()
    {
        "filter_url_attribute", "filter_url_style", "style_filter_words", "duplicate_id_uses", "duplicate_id_filters", "whitespace_runs",
    };

    /// <summary>A crafted file of <paramref name="units"/> repeated pieces; the full size is about 4 MB (2.7 MB to 3.5 MB for the id cases).</summary>
    private static byte[] Crafted(string kind, int units) => kind switch
    {
        "filter_url_attribute" => Svg("<rect filter=\"" + Repeat("url(", units) + "\"/>"),
        "filter_url_style" => Svg("<rect style=\"filter:" + Repeat("url(", units) + "\"/>"),
        "style_filter_words" => Svg("<rect style=\"" + Repeat("filter", units) + "\"/>"),
        "duplicate_id_uses" => Svg(Repeat("<g id=\"x\"/>", units) + Repeat("<use href=\"#x\"/>", units)),
        "duplicate_id_filters" => Svg(Repeat("<g id=\"x\"/>", units) + Repeat("<rect filter=\"url(#x)\"/>", units)),
        _ => Svg(Repeat("<rect" + new string(' ', 60_000) + "/>", units)),
    };

    private static int FullUnits(string kind) => kind switch
    {
        "filter_url_attribute" or "filter_url_style" => 1_000_000,
        "style_filter_words" => 650_000,
        "duplicate_id_uses" or "duplicate_id_filters" => 99_999,
        _ => 64,
    };

    /// <summary>Time of <paramref name="times"/> scans; the time budget is raised so that it measures the scan, not the budget.</summary>
    private static TimeSpan TimeScans(byte[] svg, int times)
    {
        var limits = SvgScanLimits.Default with { MaxScanTime = TimeSpan.FromSeconds(10) };
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < times; i++) Assert.NotEqual(SvgPreScan.ScanTooSlow, Scan(svg, limits).Refusal);
        return sw.Elapsed;
    }

    // ts-ahp.33: the first version timed the whole file and its eighth in turn (three runs of the one, then three of the
    // other) and bounded the first by 20 times the second. On a loaded machine (CI runs four test assemblies at once on four
    // cores) the load changes between the two measurements, and a scan of an eighth is short enough to find a quiet moment
    // that the whole one, eight times as long, does not; that failed now and then.
    // Now each sample is the same amount of work: eight scans of an eighth against one scan of the whole file. Linear means
    // the same time (measured 0.8 to 1.1), quadratic eight times as long. The two are taken one after the other, five times
    // over, and the best of each is compared, so a stall must cover every sample to move the result.
    private const int Eighths = 8, Samples = 5;

    [Theory]
    [MemberData(nameof(CraftedKinds))]
    public void Crafted_files_scan_in_linear_time(string kind)
    {
        var full = Crafted(kind, FullUnits(kind));
        var eighth = Crafted(kind, FullUnits(kind) / Eighths);
        TimeScans(eighth, 1);   // warm up
        TimeScans(full, 1);

        var bestFull = TimeSpan.MaxValue;
        var bestEighths = TimeSpan.MaxValue;
        for (var i = 0; i < Samples; i++)
        {
            var eighths = TimeScans(eighth, Eighths);
            var whole = TimeScans(full, 1);
            bestEighths = eighths < bestEighths ? eighths : bestEighths;
            bestFull = whole < bestFull ? whole : bestFull;
        }

        Assert.True(bestFull < TimeSpan.FromSeconds(3), $"{full.Length:N0} bytes took {bestFull}");
        Assert.True(bestFull < bestEighths * 4 + TimeSpan.FromMilliseconds(100), $"full {bestFull}, {Eighths} scans of an eighth {bestEighths}");
    }

    [Fact]
    public void Crafted_files_keep_their_refusals()
    {
        Assert.Equal(SvgPreScan.InternalSubset, Scan(DtdModel("choice", 58_000)).Refusal);
        Assert.Equal(SvgPreScan.TooSlow, Scan(Crafted("duplicate_id_uses", 99_999)).Refusal);   // 99,999 drawn by uses, 200,000 elements
    }

    // A style attribute is searched for every "filter" in each of its declarations, so a filter declaration after a word
    // that contains "filter" (an id, a comment) still counts. Round 1 looked only at the first "filter" of the whole value.
    [Fact]
    public void Every_filter_declaration_of_a_style_attribute_counts()
    {
        var limits = SvgScanLimits.Default with { MaxFilterWork = 10 };
        const string Heavy = "<filter id=\"heavy\"><feMorphology radius=\"20\"/></filter>";
        Refused(SvgPreScan.FilterWork, Svg(Heavy + "<rect style=\"fill:url(#filterX);filter:url(#heavy)\"/>"), limits);
        Refused(SvgPreScan.FilterWork, Svg(Heavy + "<rect style=\"/*a;b:c*/filter:url(#heavy)\"/>"), limits);
        Passes(Svg(Heavy + "<rect style=\"fill:url(#filterX)\"/>"), limits);
    }

    // The scan is bounded whatever the file: it stops at SvgScanLimits.MaxScanTime (the file is then refused) and honours
    // cancellation between nodes.
    [Fact]
    public void A_scan_over_its_time_budget_is_refused()
    {
        Assert.True(SvgPreScan.MaxScanTime > TimeSpan.Zero && SvgPreScan.MaxScanTime <= TimeSpan.FromSeconds(2));
        Assert.Equal(SvgPreScan.MaxScanTime, SvgScanLimits.Default.MaxScanTime);
        Assert.Equal(SvgPreScan.MaxScanTime, SvgScanLimits.None.MaxScanTime);
        Refused(SvgPreScan.ScanTooSlow, Svg("<rect/>"), SvgScanLimits.Default with { MaxScanTime = TimeSpan.Zero });
    }

    // The markup check before XmlReader is bounded too: 200,000 empty comments before an internal subset are walked with the
    // budget and the token looked at, so the scan stops there instead of reaching the subset.
    [Fact]
    public void The_markup_check_honours_the_budget_and_the_token()
    {
        var svg = Svg("<rect/>", Repeat("<!---->", 200_000) + "<!DOCTYPE svg [<!ELEMENT svg ANY>]>");
        Refused(SvgPreScan.InternalSubset, svg);
        Refused(SvgPreScan.ScanTooSlow, svg, SvgScanLimits.Default with { MaxScanTime = TimeSpan.Zero });
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgPreScan.Scan(svg, SvgScanLimits.Default, cancelled.Token));
    }

    [Fact]
    public void A_cancelled_token_stops_the_scan()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgPreScan.Scan(Svg("<rect/>"), SvgScanLimits.Default, cancelled.Token));

        // Cancelled between two elements, by the clock that the scan reads there and not by a timer: on a busy machine the
        // timer came after the scan's end. The scan looks at the token before the clock, so the next look is the last.
        const int CancelAt = 5_000;
        using var later = new CancellationTokenSource();
        var clock = new SteppingClock(TimeSpan.Zero, read => { if (read == CancelAt) later.Cancel(); });
        Assert.Throws<OperationCanceledException>(() => SvgPreScan.Scan(Svg(Repeat("<g/>", 20_000)), SvgScanLimits.None, later.Token, clock));
        Assert.Equal(CancelAt, clock.Reads);
    }

    // Fix round 4 (C1-r4a): the scan decodes the bytes once, itself, with a strict decoder, and both the markup check and
    // XmlReader read those characters, so the two cannot disagree. Round 3's check read the raw bytes and took every byte at or
    // above 0x80 for "not markup", while .NET's ASCII decoder (the one XmlReader used for a declared US-ASCII) turned each into
    // "?": "<?a \x80>" closed a processing instruction for XmlReader but not for the check, which then hid an internal subset
    // (12 MB passed), an uncapped whitespace run in a tag (8 MB 22.5 s inside one Read) and 2,000,000 attributes (627 MiB).
    private static byte[] Bytes(params object[] parts)
    {
        var all = new List<byte>();
        foreach (var part in parts) all.AddRange(part is string text ? Encoding.UTF8.GetBytes(text) : (byte[])part);
        return [.. all];
    }

    private const string AsciiDecl = "<?xml version=\"1.0\" encoding=\"US-ASCII\"?>";

    public static TheoryData<string> AsciiHighByteCases => new() { "internal_subset", "whitespace_run_in_a_tag", "attributes" };

    [Theory]
    [MemberData(nameof(AsciiHighByteCases))]
    public void Declared_us_ascii_with_a_high_byte_is_refused_quickly(string kind)
    {
        // The reviewer's round-4 files: a "<?a \x80>" before what round 3's check then missed.
        var hidden = kind switch
        {
            "internal_subset" => "<!DOCTYPE svg [<!ELEMENT svg (" + TestText.Join(200_000, i => $"e{i}|") + "z)*>]>" + Open + "<rect/></svg>",
            "whitespace_run_in_a_tag" => Open + "<rect" + new string(' ', 4_000_000) + "/></svg>",
            _ => Open + "<rect " + TestText.Join(200_000, i => $"a{i}=\"\" ") + "/></svg>",
        };
        var svg = Bytes(AsciiDecl, "<?a ", new byte[] { 0x80 }, ">", hidden);
        var sw = Stopwatch.StartNew();
        Refused(SvgPreScan.Undecodable, svg);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"{svg.Length:N0} bytes took {sw.Elapsed}");
    }

    [Fact]
    public void Declared_us_ascii_passes_only_without_high_bytes()
    {
        Passes(Bytes(AsciiDecl, Open, "<desc>plain</desc></svg>"));
        Refused(SvgPreScan.Undecodable, Bytes(AsciiDecl, Open, "<desc>", new byte[] { 0xE9 }, "</desc></svg>"));
    }

    // ISO-8859-1 maps every byte to one character, so high bytes are Latin-1 letters and the markup around them is still
    // checked: a "<?a \x80\xe9>" before an internal subset closes where XmlReader and libxml2 close it, and the subset is found.
    [Fact]
    public void Declared_iso_8859_1_is_decoded_as_latin_1_and_still_checked()
    {
        const string Latin1Decl = "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>";
        Refused(SvgPreScan.InternalSubset, Bytes(Latin1Decl, "<?a ", new byte[] { 0x80, 0xE9 }, "?>", "<!DOCTYPE svg [<!ENTITY a \"b\">]>", Open, "<rect/></svg>"));
        Refused(SvgPreScan.WhitespaceRun, Bytes(Latin1Decl, "<?a ", new byte[] { 0x80 }, "?>", Open, "<rect" + new string(' ', SvgPreScan.MaxWhitespaceRun + 1) + "/></svg>"));
        // "\x80>" is no "?>" in Latin-1 (it was for .NET's ASCII decoder): the instruction runs on, and the file is malformed.
        Refused(SvgPreScan.Malformed, Bytes(Latin1Decl, "<?a ", new byte[] { 0x80 }, ">", "<!DOCTYPE svg [<!ENTITY a \"b\">]>", Open, "<rect/></svg>"));

        // Five Latin-1 bytes are five text characters (as UTF-8 they would be invalid).
        var scan = Scan(Bytes(Latin1Decl, Open, "<text>", new byte[] { 0xE9, 0xE8, 0xE0, 0xFC, 0xF6 }, "</text></svg>"));
        Assert.Null(scan.Refusal);
        Assert.Equal(5, scan.TextChars);
    }

    // The check takes its encoding only from an XML declaration at the very start, spelled "<?xml" and followed by whitespace,
    // as XmlReader and libxml2 do. Anything else that looks like one is refused by XmlReader, so no encoding can be named where
    // the check does not read it.
    [Theory]
    [InlineData("<?XML version=\"1.0\" encoding=\"windows-1252\"?>")]
    [InlineData("<?Xml version=\"1.0\" encoding=\"ISO-8859-1\"?>")]
    [InlineData(" <?xml version=\"1.0\" encoding=\"windows-1252\"?>")]
    [InlineData("<!-- c --><?xml version=\"1.0\" encoding=\"windows-1252\"?>")]
    [InlineData("<?xml encoding=\"UTF-8\"?>")]
    public void A_declaration_the_check_does_not_read_is_malformed(string prolog) =>
        Refused(SvgPreScan.Malformed, Encoding.UTF8.GetBytes(prolog + Open + "<rect/></svg>"));

    [Fact]
    public void Utf8_text_counts_characters_not_bytes()
    {
        var scan = Scan(Svg("<text>\u00e9\u00e8\u20ac</text>"));
        Assert.Null(scan.Refusal);
        Assert.Equal(3, scan.TextChars);
    }

    public static TheoryData<string> InvalidSequences => new()
    {
        "lone_continuation", "overlong", "truncated_at_end", "encoded_surrogate", "above_u10ffff", "utf16_lone_surrogate", "utf16_odd_byte",
    };

    [Theory]
    [MemberData(nameof(InvalidSequences))]
    public void Invalid_byte_sequences_are_refused(string kind)
    {
        byte[] svg = kind switch
        {
            "lone_continuation" => Bytes(Open, "<desc>", new byte[] { 0x80 }, "</desc></svg>"),
            "overlong" => Bytes(Open, "<desc>", new byte[] { 0xC0, 0xBC }, "</desc></svg>"),   // an overlong "<"
            "truncated_at_end" => Bytes(Open, "</svg>", new byte[] { 0xE2, 0x82 }),
            "encoded_surrogate" => Bytes(Open, "<desc>", new byte[] { 0xED, 0xA0, 0x80 }, "</desc></svg>"),
            "above_u10ffff" => Bytes(Open, "<desc>", new byte[] { 0xF4, 0x90, 0x80, 0x80 }, "</desc></svg>"),
            "utf16_lone_surrogate" => Encoded(Encoding.Unicode, Open + "<desc>", bom: true).Concat(new byte[] { 0x00, 0xD8 }).Concat(Encoding.Unicode.GetBytes("</desc></svg>")).ToArray(),
            _ => Encoded(Encoding.Unicode, Open + "</svg>", bom: true).Concat(new byte[] { 0x20 }).ToArray(),
        };
        Refused(SvgPreScan.Undecodable, svg);
    }

    // Fix round 4 (C1-r4b): a numeric character reference with many leading zeros is quadratic inside one XmlReader.Read()
    // (reviewer, plain UTF-8: 4 MB 1.7 s, 8 MB 6.0 s, 16 MB 25.1 s; an attribute value 5.1 s at 8 MB). Every reference, in
    // text and in attribute values, may hold at most MaxReferenceLength characters between "&" and ";".
    public static TheoryData<string> ReferencePlaces => new() { "text_decimal", "attribute_hex", "text_entity_name" };

    private static byte[] WithReference(string place, int length) => place switch
    {
        "text_decimal" => Svg("<desc>&#" + new string('0', length - 3) + "65;</desc>"),
        "attribute_hex" => Svg("<rect id=\"&#x" + new string('0', length - 4) + "41;\"/>"),
        _ => Svg("<desc>&" + new string('a', length - 3) + "amp;</desc>"),   // the length between "&" and ";"
    };

    [Theory]
    [MemberData(nameof(ReferencePlaces))]
    public void A_reference_over_the_cap_is_refused_and_at_the_cap_passes_the_check(string place)
    {
        Assert.Equal(SvgPreScan.ReferenceTooLong, Scan(WithReference(place, SvgPreScan.MaxReferenceLength + 1)).Refusal);
        var atCap = Scan(WithReference(place, SvgPreScan.MaxReferenceLength)).Refusal;
        Assert.True(place == "text_entity_name" ? atCap == SvgPreScan.Malformed : atCap is null, $"{place}: {atCap}");   // an undeclared entity is malformed
    }

    [Theory]
    [InlineData("text_decimal")]
    [InlineData("attribute_hex")]
    public void Leading_zero_references_are_refused_quickly(string place)
    {
        // 4 MB took XmlReader 1.7 s in one Read(); a regression shows as a slow or a scan_too_slow result here.
        var svg = WithReference(place, 4_000_000);
        var sw = Stopwatch.StartNew();
        Refused(SvgPreScan.ReferenceTooLong, svg);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
    }

    // "&" is plain text in comments, processing instructions, CDATA sections and DOCTYPE literals: nothing there is counted.
    [Fact]
    public void Ampersands_outside_text_and_attribute_values_are_not_references()
    {
        var run = "&" + new string('0', SvgPreScan.MaxReferenceLength * 4);
        Passes(Svg("<!--" + run + "--><?pi " + run + "?><style><![CDATA[" + run + "]]></style>", $"<!DOCTYPE svg SYSTEM \"{run}\">"));
        Passes(Svg("<desc>&amp;&lt;&#x1F600;&#128512;</desc><rect id=\"a&amp;b&#65;\"/>"));
    }

    // Fix round 4: XmlReader reads through a reader that hands out at most SvgChunkedReader.MaxChunk characters per call and
    // looks at the clock and the token on every call. Whatever shape makes XmlReader slow while it consumes input, it is then
    // stopped at the budget plus the work of one refill.
    [Fact]
    public void The_chunked_reader_hands_out_small_chunks_and_checks_on_every_call()
    {
        var text = new string('x', 3 * SvgChunkedReader.MaxChunk + 5).ToCharArray();
        var checks = 0;
        using var reader = new SvgChunkedReader(text, text.Length, () => checks++);
        var buffer = new char[text.Length * 2];
        var total = 0;
        int n;
        while ((n = reader.Read(buffer, total, buffer.Length - total)) > 0)
        {
            Assert.True(n <= SvgChunkedReader.MaxChunk, $"{n} characters in one call");
            total += n;
        }

        Assert.Equal(text.Length, total);
        Assert.Equal(new string(text), new string(buffer, 0, total));
        Assert.Equal(5, checks);   // four chunks and the call that found the end
        Assert.Equal(-1, reader.Read());
        Assert.Equal(6, checks);
    }

    // XmlReader stays inside one Read() for a whole comment (comments are skipped), and the checkpoint still stops it there.
    [Fact]
    public void The_chunked_reader_stops_xml_reader_inside_one_read()
    {
        var text = (Open + "<!--" + new string('x', 1_000_000) + "--></svg>").ToCharArray();
        var checks = 0;
        using var reader = new SvgChunkedReader(text, text.Length, () =>
        {
            if (++checks > 10) throw new TimeoutException("stopped");
        });
        using var xml = System.Xml.XmlReader.Create(reader, SvgPreScan.ReaderSettings);
        Assert.True(xml.Read());   // the root element
        Assert.Throws<TimeoutException>(() => xml.Read());
        Assert.Equal(11, checks);
    }

    /// <summary>A clock that moves on by <paramref name="step"/> every time it is read, and runs <paramref name="onRead"/>.</summary>
    private sealed class SteppingClock(TimeSpan step, Action<int>? onRead = null) : TimeProvider
    {
        private long _now;

        public int Reads { get; private set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            Reads++;
            onRead?.Invoke(Reads);
            return _now += step.Ticks;
        }
    }

    /// <summary>
    /// One 2 MiB comment: the markup check walks it with a checkpoint every 64 Ki characters, XmlReader in 512 refills; about
    /// 555 clock reads in all, about 45 of them before XmlReader starts. Small on purpose (fix round 5): the size only has to
    /// leave room for a stop well inside the comment, and an 8 MB comment put about 121 MiB on the shared test-process heap.
    /// </summary>
    private static byte[] OneLongComment() => Svg("<!--" + new string('x', 2 << 20) + "-->");

    [Fact]
    public void A_scan_stops_mid_token_once_the_clock_passes_the_budget()
    {
        var svg = OneLongComment();
        var clock = new SteppingClock(TimeSpan.FromMilliseconds(1));
        var limits = SvgScanLimits.None with { MaxScanTime = TimeSpan.FromMilliseconds(250) };

        Assert.Equal(SvgPreScan.ScanTooSlow, SvgPreScan.Scan(svg, limits, TestContext.Current.CancellationToken, clock).Refusal);

        // The markup check took about 45 reads; XmlReader then stopped at the first refill past the budget, about 205
        // refills into the comment's 512.
        Assert.InRange(clock.Reads, 250, 253);
    }

    [Fact]
    public void A_cancelled_token_stops_a_scan_mid_token()
    {
        var svg = OneLongComment();
        using var cts = new CancellationTokenSource();
        var clock = new SteppingClock(TimeSpan.Zero, reads =>
        {
            if (reads == 300) cts.Cancel();   // about 255 refills into the comment's 512
        });

        Assert.Throws<OperationCanceledException>(() => SvgPreScan.Scan(svg, SvgScanLimits.None with { MaxScanTime = TimeSpan.MaxValue }, cts.Token, clock));
        Assert.InRange(clock.Reads, 300, 301);
    }
}
