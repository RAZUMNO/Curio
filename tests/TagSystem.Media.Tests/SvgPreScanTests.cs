using System.Diagnostics;
using System.Globalization;
using System.Text;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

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

    private static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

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

    // Spec §9.3 hardening: any entity declaration is refused, used or not, general or parameter entity.
    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY a \"b\">]>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY a \"b\"><!ENTITY c \"&a;&a;\">]>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY % p \"x\">]>")]
    [InlineData("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\" [<!ENTITY a \"b\">]>")]
    public void Entity_declaration_is_refused(string doctype) => Refused(SvgPreScan.Entity, Svg("<rect width=\"1\" height=\"1\"/>", doctype));

    [Fact]
    public void Billion_laughs_is_refused()
    {
        var sb = new StringBuilder("<!DOCTYPE svg [<!ENTITY l0 \"ha\">");
        for (var i = 1; i < 10; i++) sb.Append(CultureInfo.InvariantCulture, $"<!ENTITY l{i} \"{Repeat($"&l{i - 1};", 10)}\">");
        sb.Append("]>");
        Refused(SvgPreScan.Entity, Svg("<text>&l9;</text>", sb.ToString()));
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

    [Fact]
    public void Internal_subset_without_entities_or_attribute_declarations_passes() =>
        Passes(Svg("<rect width=\"1\" height=\"1\"/>", "<!DOCTYPE svg [<!ELEMENT svg ANY><!-- a comment --><!NOTATION n SYSTEM \"n\">]>"));

    // Fix round 2: XmlReader adds every attribute default an internal subset declares to every element of that name, so its
    // work is declarations x elements (measured: 4,000 declarations and 1,000 elements 5.4 s). Any <!ATTLIST is refused
    // before the first element is read.
    [Theory]
    [InlineData("<!DOCTYPE svg [<!ATTLIST svg version CDATA \"1.1\">]>")]
    [InlineData("<!DOCTYPE svg [<!ATTLIST rect filter CDATA #IMPLIED>]>")]
    [InlineData("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\" [<!ATTLIST svg a CDATA \"b\">]>")]
    public void Attribute_declaration_is_refused(string doctype) =>
        Refused(SvgPreScan.AttributeDeclaration, Svg("<rect width=\"1\" height=\"1\"/>", doctype));

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\"")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><g></svg>")]
    [InlineData("not an svg at all")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><text>&undeclared;</text></svg>")]
    [InlineData("")]
    public void Malformed_xml_is_refused(string text) => Refused(SvgPreScan.Malformed, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Gzipped_svg_is_refused_as_malformed() =>
        Refused(SvgPreScan.Malformed, [0x1f, 0x8b, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03]);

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
        Passes(Svg(Repeat("<g/>", cap - 1)));
        Refused(SvgPreScan.Elements, Svg(Repeat("<g/>", cap)));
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
        var svg = Svg($"<text x=\"0\" y=\"20\">{new string('x', chars)}</text>");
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
        var body = string.Concat(Enumerable.Range(0, 10).Select(i => $"<filter id=\"f{i}\"><feOffset/></filter><rect filter=\"url(#f{i})\"/>"));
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
    // under a second here; the assertions are generous against a slow runner, and the time of an eighth of the file bounds
    // the growth (a quadratic scan takes 64 times as long for 8 times the file).
    public static TheoryData<string> CraftedKinds => new()
    {
        "filter_url_attribute", "filter_url_style", "style_filter_words", "duplicate_id_uses", "duplicate_id_filters", "attribute_defaults",
    };

    /// <summary>A crafted file of <paramref name="units"/> repeated pieces; the full size is about 4 MB (2.7 MB to 3.5 MB for the id cases).</summary>
    private static byte[] Crafted(string kind, int units) => kind switch
    {
        "filter_url_attribute" => Svg("<rect filter=\"" + Repeat("url(", units) + "\"/>"),
        "filter_url_style" => Svg("<rect style=\"filter:" + Repeat("url(", units) + "\"/>"),
        "style_filter_words" => Svg("<rect style=\"" + Repeat("filter", units) + "\"/>"),
        "duplicate_id_uses" => Svg(Repeat("<g id=\"x\"/>", units) + Repeat("<use href=\"#x\"/>", units)),
        "duplicate_id_filters" => Svg(Repeat("<g id=\"x\"/>", units) + Repeat("<rect filter=\"url(#x)\"/>", units)),
        _ => Svg(Repeat("<rect/>", units / 4),
            "<!DOCTYPE svg [" + string.Concat(Enumerable.Range(0, units).Select(i => $"<!ATTLIST rect a{i} CDATA \"v\">")) + "]>"),
    };

    private static int FullUnits(string kind) => kind switch
    {
        "filter_url_attribute" or "filter_url_style" => 1_000_000,
        "style_filter_words" => 650_000,
        "duplicate_id_uses" or "duplicate_id_filters" => 99_999,
        _ => 8_000,
    };

    /// <summary>The scan's own time, best of three; its time budget is raised so that it measures the scan, not the budget.</summary>
    private static TimeSpan ScanTime(byte[] svg)
    {
        var limits = SvgScanLimits.Default with { MaxScanTime = TimeSpan.FromSeconds(10) };
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            Assert.NotEqual(SvgPreScan.ScanTooSlow, Scan(svg, limits).Refusal);
            best = sw.Elapsed < best ? sw.Elapsed : best;
        }

        return best;
    }

    [Theory]
    [MemberData(nameof(CraftedKinds))]
    public void Crafted_files_scan_in_linear_time(string kind)
    {
        var full = Crafted(kind, FullUnits(kind));
        var eighth = Crafted(kind, FullUnits(kind) / 8);
        Scan(eighth);   // warm up

        var fullTime = ScanTime(full);
        var eighthTime = ScanTime(eighth);

        Assert.True(fullTime < TimeSpan.FromSeconds(3), $"{full.Length:N0} bytes took {fullTime}");
        Assert.True(fullTime < eighthTime * 20 + TimeSpan.FromMilliseconds(250), $"full {fullTime}, an eighth {eighthTime}");
    }

    [Fact]
    public void Crafted_files_keep_their_refusals()
    {
        Assert.Equal(SvgPreScan.AttributeDeclaration, Scan(Crafted("attribute_defaults", 8_000)).Refusal);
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

    [Fact]
    public void A_cancelled_token_stops_the_scan()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgPreScan.Scan(Svg("<rect/>"), SvgScanLimits.Default, cancelled.Token));

        // 3,000,000 elements under no caps: the scan runs for a while, and a cancellation stops it promptly.
        var big = Svg(Repeat("<g/>", 3_000_000));
        using var later = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();
        later.CancelAfter(TimeSpan.FromMilliseconds(20));
        Assert.Throws<OperationCanceledException>(() => SvgPreScan.Scan(big, SvgScanLimits.None with { MaxScanTime = TimeSpan.MaxValue }, later.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");
    }
}
