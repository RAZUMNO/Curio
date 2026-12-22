using System.Xml;

namespace Curio.Media.Imaging;

/// <summary>The caps <see cref="SvgPreScan"/> applies; <see cref="Default"/> holds the measured ones (tests use smaller caps).</summary>
internal sealed record SvgScanLimits(int MaxDepth, int MaxElements, long MaxUseDrawn, int MaxTextRun, long MaxTextChars, long MaxTextWork,
    int MaxFilterPrimitives, long MaxFilterWork, double MaxPredictedSeconds)
{
    /// <summary>How long the scan itself may run before the file is refused (<see cref="SvgPreScan.ScanTooSlow"/>).</summary>
    public TimeSpan MaxScanTime { get; init; } = SvgPreScan.MaxScanTime;

    /// <summary>The most pixels one embedded picture may have: the library's pixel limit.</summary>
    public long MaxImagePixels { get; init; } = SvgPreScan.MaxImagePixels;

    /// <summary>The most embedded pictures (<see cref="SvgPreScan.MaxImages"/>).</summary>
    public int MaxImages { get; init; } = SvgPreScan.MaxImages;

    public static SvgScanLimits Default { get; } = new(SvgPreScan.MaxDepth, SvgPreScan.MaxElements, SvgPreScan.MaxUseDrawn, SvgPreScan.MaxTextRun,
        SvgPreScan.MaxTextChars, SvgPreScan.MaxTextWork, SvgPreScan.MaxFilterPrimitives, SvgPreScan.MaxFilterWork, SvgPreScan.MaxPredictedSeconds);

    /// <summary>
    /// Caps no file reaches: only malformed XML, use cycles and what <see cref="SvgMarkupCheck"/> refuses (an internal DTD subset,
    /// an unchecked encoding, a long whitespace run, too many attributes on one element) are refused (tests of slow renders).
    /// The scan's own time budget stays <see cref="SvgPreScan.MaxScanTime"/>, and the rules on references (XInclude, anything
    /// but a picture in a <c>data:</c> URL, <see cref="SvgReferences"/>) and on an embedded picture's size stay.
    /// </summary>
    public static SvgScanLimits None { get; } = new(int.MaxValue, int.MaxValue, long.MaxValue, int.MaxValue, long.MaxValue, long.MaxValue,
        int.MaxValue, long.MaxValue, double.PositiveInfinity);
}

/// <summary>
/// What <see cref="SvgPreScan"/> found: <see cref="Refusal"/> names the rule a refused SVG broke (null when it passed); the
/// counts weigh the render's gate estimate (<see cref="SvgRenderer.EstimateBytes"/>). Counts that follow <c>&lt;use&gt;</c>
/// (<see cref="UseDrawn"/>, <see cref="TextChars"/>, <see cref="TextWork"/>, <see cref="FilterWork"/>) count each use's
/// whole target again, so they are upper bounds: uses inside <c>&lt;defs&gt;</c> count as if drawn. <see cref="PredictedSeconds"/>
/// is the render time the counts predict on the development container (<see cref="SvgPreScan.MaxPredictedSeconds"/>).
/// </summary>
internal sealed record SvgScan(string? Refusal, long Elements = 0, int Depth = 0, long UseDrawn = 0, long TextChars = 0, int LongestTextRun = 0,
    long TextWork = 0, int FilterPrimitives = 0, long FilterWork = 0, double PredictedSeconds = 0, int Images = 0, long ImagePixels = 0);

/// <summary>
/// The managed pre-scan every SVG passes before librsvg sees it (user decision 2026-12-19, "Pre-scan, then draw in app"):
/// first <see cref="SvgMarkupCheck"/>, which decodes the bytes once, strictly (fix round 4), and makes one linear pass over those
/// characters that refuses an internal DTD subset, an encoding it cannot check or bytes it cannot decode, a whitespace run over
/// <see cref="MaxWhitespaceRun"/>, more than <see cref="MaxAttributes"/> attributes on one element (fix round 3) and a reference
/// longer than <see cref="MaxReferenceLength"/> (fix round 4); then one streaming <see cref="XmlReader"/> pass over the same
/// characters, fed by <see cref="SvgChunkedReader"/> (the budget and the token looked at on every refill), that never processes a DTD
/// (<see cref="DtdProcessing.Ignore"/>), never resolves anything (<see cref="XmlReaderSettings.XmlResolver"/> null) and touches
/// neither the disk nor the network. It refuses the shapes that were measured to take librsvg far past the render's time or
/// memory: malformed XML, deep nesting, too many elements, too much drawn through <c>&lt;use&gt;</c>, long text runs, too
/// much text, too many filter primitives or filter applications; and the references librsvg follows without a base URI,
/// XInclude and anything but a picture in a <c>data:</c> URL (<see cref="SvgReferences"/>). A refused SVG is unsupported and is never parsed by native
/// code. The scan's own time is linear in the file (fix rounds 2 and 3) and bounded by <see cref="SvgScanLimits.MaxScanTime"/>.
/// <para>It narrows the crash risk; it does not remove it. Shapes it does not follow (markers drawn at every vertex,
/// patterns, one costly primitive such as a huge blur, the font a run falls back to) can still make a render slow, which
/// is then abandoned at <see cref="SvgRenderer.Timeout"/>, or large, which can still end the process.</para>
/// <para>Each cap below gives its measurement, with libvips 8.18.8 and librsvg 2.63.4 at 1,024 px on the 4-core
/// development container (one memory-capped process per case, peak resident memory; an empty render takes 45 MiB and
/// 0.03 s). On top of them, the counts share one budget of predicted time (<see cref="MaxPredictedSeconds"/>).</para>
/// </summary>
internal static class SvgPreScan
{
    /// <summary>
    /// The version of the refusal rules and caps below (and of <see cref="SvgMarkupCheck"/>'s), part of
    /// <see cref="MediaAnalyzer.Capability"/>: SVGs the scan refused are stored <c>unsupported</c>, and the background
    /// re-analysis (plan Task 6b) looks at them again only when the capability changes. Bump it with every change to a
    /// refusal rule, a cap, a cost rate, <see cref="MaxPredictedSeconds"/> or the scan's time limit.
    /// </summary>
    internal const int RulesVersion = 2;

    /// <summary>
    /// Element nesting, the root being level 1. Measured at 64 levels: plain groups 0.04 s / 45 MiB, group opacity 0.22 s /
    /// 50 MiB, masks 0.68 s / 63 MiB, filters 0.29 s / 59 MiB, clip paths with opacity 0.34 s / 50 MiB; masks at 250 levels
    /// 2.8 s. libxml2 itself stops at 256.
    /// </summary>
    internal const int MaxDepth = 64;

    /// <summary>Elements in the document. Measured: 200,000 <c>&lt;rect&gt;</c> 2.5 s / 466 MiB (estimate 830 MiB).</summary>
    internal const int MaxElements = 200_000;

    /// <summary>
    /// Elements drawn again through <c>&lt;use&gt;</c>, uses of uses multiplied. Measured: 100,000 uses of one rect 1.6 s /
    /// 232 MiB; a chain of five levels of ten uses (111,110 drawn) 3.9 s / 45 MiB; six levels ran into librsvg's own
    /// limit after 17 s.
    /// </summary>
    internal const long MaxUseDrawn = 100_000;

    /// <summary>
    /// Characters of one text run: the character data a text element holds between two element boundaries (comments do not
    /// split it), which librsvg shapes as one piece, in time that grows faster than its square. Measured with one run of
    /// <c>x</c>: 2,000 0.34 s / 57 MiB, 4,000 2.0 s / 70 MiB, 10,000 24 s / 105 MiB; of words: 10,000 2.1 s, 20,000 14 s.
    /// Round 0 saw 100,000 take more than 100 s and 5,000,000 run 16 GB out.
    /// </summary>
    internal const int MaxTextRun = 2_000;

    /// <summary>Characters in all text runs. Measured: 100,000 in runs of 20 characters 1.3 s / 59 MiB.</summary>
    internal const long MaxTextChars = 100_000;

    /// <summary>
    /// The sum of every run's length squared: four full runs. Measured: 50 runs of 2,000 <c>x</c> took 16.7 s (0.33 s each),
    /// so four take about 1.3 s.
    /// </summary>
    internal const long MaxTextWork = 4L * MaxTextRun * MaxTextRun;

    /// <summary>
    /// Filter primitives (the children of every <c>&lt;filter&gt;</c>). Each holds a result as large as the canvas while its
    /// filter runs: 64 named offsets kept for one merge took 319 MiB (4.1 MiB each) and 6.0 s, 16 took 1.7 s; 16 chained
    /// full-canvas blurs 1.5 s, 64 5.5 s.
    /// </summary>
    internal const int MaxFilterPrimitives = 32;

    /// <summary>
    /// Filter work: every filtered element runs the filter it names again, and each run costs the sum of its primitives'
    /// weights (<see cref="PrimitiveWeight"/>, one unit being about 0.1 s on a full canvas; a filter function weighs
    /// <see cref="FilterFunctionWeight"/>). Measured: 32 runs of a full-canvas blur 3.0 s, 48 4.6 s; with small elements far
    /// less (128 rectangles of 50 units through a blur and a dilation, 4,352 units, 2.5 s).
    /// </summary>
    internal const long MaxFilterWork = 48;

    /// <summary>
    /// The caps share one budget: the render time the counts predict on the development container, from the rates below.
    /// Measured: one file at every cap at once took 22.6 s.
    /// </summary>
    internal const double MaxPredictedSeconds = 5.0;

    // Seconds each counted thing took, from the measurements above: 200,000 rects 2.5 s; 111,110 drawn by a use chain 3.9 s;
    // 100,000 text characters in short runs 1.3 s; 50 runs of 2,000 characters (2 x 10^8 squared) 16.7 s; a filter unit 0.1 s.
    private const double SecondsPerElement = 12.5e-6;
    private const double SecondsPerUseDrawn = 35e-6;
    private const double SecondsPerTextChar = 13e-6;
    private const double SecondsPerTextWork = 8.4e-8;
    private const double SecondsPerFilterUnit = 0.1;

    /// <summary>A CSS filter function (<c>blur()</c>, <c>drop-shadow()</c>): about a blur and an offset.</summary>
    internal const int FilterFunctionWeight = 3;

    /// <summary>
    /// A primitive's weight, from one run of each on a full 1,024 px canvas (time above an empty render): feOffset, feFlood,
    /// feTile and feImage about nothing; feColorMatrix, feComponentTransfer, the lighting primitives 0.13 s; feBlend,
    /// feComposite, feGaussianBlur 0.17 to 0.19 s; feDropShadow and feMerge 0.26 s; feConvolveMatrix 0.36 s; feTurbulence
    /// 0.5 s; feDisplacementMap 0.9 s; feMorphology 0.2 s at radius 1 and 3.0 s at radius 10 or more. Unknown ones weigh the most.
    /// </summary>
    internal static int PrimitiveWeight(string localName) => localName switch
    {
        "feOffset" or "feFlood" or "feTile" or "feImage" => 1,
        "feColorMatrix" or "feComponentTransfer" or "feDiffuseLighting" or "feSpecularLighting" or "feBlend" or "feComposite"
            or "feGaussianBlur" => 2,
        "feDropShadow" or "feMerge" => 3,
        "feConvolveMatrix" => 4,
        "feTurbulence" => 6,
        "feDisplacementMap" => 10,
        _ => 32,
    };

    /// <summary>The default most pixels of one embedded picture: the default pixel limit of a library (spec §15).</summary>
    internal const long MaxImagePixels = 268_000_000;

    /// <summary>Embedded pictures in one SVG. Their memory is bounded by their pixels; this bounds the decodes.</summary>
    internal const int MaxImages = 1_000;

    private const string XIncludeNs = "http://www.w3.org/2001/XInclude";
    private const string SvgNs = "http://www.w3.org/2000/svg";

    // Refusal rules (SvgScan.Refusal), stable strings for traces and tests.
    internal const string Malformed = "malformed_xml";
    internal const string Depth = "nesting_too_deep";
    internal const string Elements = "too_many_elements";
    internal const string UseDrawn = "too_much_drawn_by_use";
    internal const string UseCycle = "use_cycle";
    internal const string TextRun = "text_run_too_long";
    internal const string TextChars = "too_much_text";
    internal const string TextWork = "too_much_text_work";
    internal const string FilterPrimitives = "too_many_filter_primitives";
    internal const string FilterWork = "too_much_filter_work";
    internal const string TooSlow = "predicted_too_slow";
    internal const string ScanTooSlow = "scan_too_slow";
    internal const string InternalSubset = "internal_subset";
    internal const string UncheckedEncoding = "unchecked_encoding";
    internal const string WhitespaceRun = "whitespace_run_too_long";
    internal const string Attributes = "too_many_attributes";
    internal const string TooLarge = "too_large";
    internal const string OutOfResources = "scan_out_of_resources";
    internal const string Undecodable = "undecodable_bytes";
    internal const string ReferenceTooLong = "reference_too_long";
    internal const string XInclude = "xinclude";
    internal const string DataNotRaster = "data_not_a_picture";
    internal const string DataUnreadable = "data_unreadable";
    internal const string ImageTooLarge = "embedded_picture_too_large";
    internal const string TooManyImages = "too_many_embedded_pictures";
    internal const string StylesheetData = "stylesheet_instruction_data";

    /// <summary>
    /// Characters between the <c>&amp;</c> and the <c>;</c> of a character or entity reference, in text or an attribute value
    /// (fix round 4). XmlReader rescans a numeric reference's digits from its start on every buffer refill, so leading zeros take
    /// time that grows with their square inside one Read (reviewer, plain UTF-8: 4 MB 1.7 s, 8 MB 6.0 s, 16 MB 25.1 s). The
    /// longest real reference, <c>#x10FFFF</c>, has 8; with no DTD only the five predefined entities exist.
    /// </summary>
    internal const int MaxReferenceLength = 32;

    /// <summary>
    /// Whitespace characters in one run, in text or between the parts of a tag (fix round 3). Inside one tag, XmlReader scans a
    /// whitespace run again from its start on every buffer refill, in time that grows with the run's square: measured in its own
    /// process (no DTD), 1 MB 0.34 s, 2 MB 1.3 s, 4 MB 5.4 s, 16 MB over 60 s; 64 Ki 0.01 s. Runs split by attributes, and
    /// whitespace inside values, comments and CDATA sections, are read once (measured linear) and are not counted.
    /// </summary>
    internal const int MaxWhitespaceRun = 65_536;

    /// <summary>
    /// Attributes (namespace declarations included) of one element (fix round 3). XmlReader holds every attribute of an element at
    /// once, inside the one Read that returns it: measured 2,000,000 attributes (23 MB) 2.3 s and 774 MiB, 100,000 0.07 s and
    /// 74 MiB. Real SVGs use tens.
    /// </summary>
    internal const int MaxAttributes = 1_024;

    /// <summary>
    /// How long the scan may run (fix round 2). The scan is linear in the file: measured on the development container (one
    /// process per file), every crafted 2.7 to 4 MB file of the review (a million "url(" in a filter value or a style, 99,999
    /// duplicate ids used or filtered 99,999 times) scans in 0.05 to 0.15 s, where round 1 took 50 s to 66 s for 1 to 2.7 MB;
    /// 64 MB files (one path, one style sheet, character data) 0.3 to 0.7 s. Fix round 3 (no DTD processing, the markup check):
    /// every 60 MB shape tried (one token, comments, processing instructions, character references, 1,024 attributes on every
    /// element, 60,000-character whitespace runs) 0.2 to 1.2 s; the review's DTD content models are refused in 4 ms. The budget
    /// bounds the scan anyway, well inside <see cref="SvgRenderer.Timeout"/>, on a slower machine or a shape no measurement
    /// covered; a scan that runs past it refuses the file. Fix round 4: it is looked at on every refill of XmlReader too
    /// (<see cref="SvgChunkedReader"/>), so it also stops work inside one Read: with the whitespace, attribute and reference caps
    /// off, a 60 MB whitespace run in a tag or reference of leading zeros stopped at 2.01 s.
    /// </summary>
    internal static readonly TimeSpan MaxScanTime = TimeSpan.FromSeconds(2);

    private const string XlinkNs = "http://www.w3.org/1999/xlink";

    /// <summary>Entity text the reader may expand: with no DTD only the five predefined entities exist, so a little.</summary>
    private const int MaxEntityChars = 1024;

    /// <summary>A count that has grown past every cap; additions saturate here instead of overflowing.</summary>
    private const long Saturated = 1L << 60;

    /// <summary>
    /// The reader's settings. It never processes a DTD (fix round 3): with <see cref="DtdProcessing.Parse"/>, an internal subset's
    /// content models took the DTD parser quadratic time and memory inside one Read (549 KB 66 s and 1.1 GB) or overflowed its
    /// stack (nested groups, 32 KB on a 1 MiB stack), out of reach of the budget and the token. <see cref="SvgMarkupCheck"/>
    /// refuses every internal subset before the reader starts, so the reader only ever skips a plain DOCTYPE.
    /// </summary>
    internal static XmlReaderSettings ReaderSettings { get; } = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = SvgRenderer.MaxBytes,
        MaxCharactersFromEntities = MaxEntityChars,
        IgnoreComments = true,
        IgnoreProcessingInstructions = false,
        IgnoreWhitespace = false,
        CloseInput = true,
    };

    /// <summary>
    /// Scans <paramref name="svg"/> under <paramref name="limits"/>. Managed code only, in time linear in the file and at most
    /// <see cref="SvgScanLimits.MaxScanTime"/> (then refused, <see cref="ScanTooSlow"/>); never throws for bad input. A file over
    /// <see cref="SvgRenderer.MaxBytes"/> is refused unread.
    /// </summary>
    /// <param name="clock">The clock of the budget (<see cref="TimeProvider.System"/> when null; tests pass their own).</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled (looked at every 1 MiB decoded, every
    /// 64 Ki characters of the markup check, between nodes and on every refill of XmlReader).</exception>
    public static SvgScan Scan(byte[] svg, SvgScanLimits limits, CancellationToken ct, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(svg);
        ArgumentNullException.ThrowIfNull(limits);
        if (svg.Length > SvgRenderer.MaxBytes) return new SvgScan(TooLarge);
        try
        {
            var scanner = new Scanner(limits, ct, clock ?? TimeProvider.System);
            return SvgMarkupCheck.Check(svg, scanner.Checkpoint, out var chars, out var length) is { } refusal
                ? new SvgScan(refusal)
                : scanner.Run(chars, length);
        }
        catch (XmlException)
        {
            return new SvgScan(Malformed);
        }
        catch (OverBudgetException)
        {
            return new SvgScan(ScanTooSlow);
        }
        catch (Exception e) when (e is OutOfMemoryException or InsufficientExecutionStackException)
        {
            // A last resort, not the defence: the markup check refuses every shape measured to need much memory or stack. Safe to
            // catch here: the scan's state is its own and is dropped, and nothing shared was being changed.
            return new SvgScan(OutOfResources);
        }
    }

    /// <summary>The scan ran past <see cref="SvgScanLimits.MaxScanTime"/>; caught in <see cref="Scan"/>.</summary>
    private sealed class OverBudgetException : Exception;

    /// <summary>Additive counts of one element, then of its subtree with what its uses draw.</summary>
    private struct Weight
    {
        public long Elements, TextChars, TextWork, FilterWork;

        public void Add(in Weight w)
        {
            Elements = Sat(Elements, w.Elements);
            TextChars = Sat(TextChars, w.TextChars);
            TextWork = Sat(TextWork, w.TextWork);
            FilterWork = Sat(FilterWork, w.FilterWork);
        }

        public static Weight Max(in Weight a, in Weight b) => new()
        {
            Elements = Math.Max(a.Elements, b.Elements),
            TextChars = Math.Max(a.TextChars, b.TextChars),
            TextWork = Math.Max(a.TextWork, b.TextWork),
            FilterWork = Math.Max(a.FilterWork, b.FilterWork),
        };

        private static long Sat(long a, long b) => a > Saturated - b ? Saturated : a + b;
    }

    /// <summary>
    /// One pass over the XML, then two passes over what it recorded, each linear: every element, id, use and filter reference
    /// is visited a bounded number of times (fix round 2). An id names a slot; the elements that share it are linked from the
    /// slot, and a use or filter reference resolves to the slot, whose weight (the heaviest of its elements) is computed once.
    /// </summary>
    private sealed class Scanner(SvgScanLimits limits, CancellationToken ct, TimeProvider clock)
    {
        /// <summary>Loop turns between two looks at the clock and the token in the passes after the XML.</summary>
        private const int CheckEvery = 1024;

        // One entry per element, in document order. Children are linked (first child, next sibling).
        private readonly List<Weight> _own = [];
        private readonly List<int> _firstChild = [];
        private readonly List<int> _nextSibling = [];
        private readonly List<string?> _useTarget = [];
        private readonly List<int> _nextSameId = [];                                   // the next element with this element's id
        private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);   // id -> slot
        private readonly List<int> _slotFirst = [];                                    // slot -> its last-seen element (list head)
        private readonly long _start = clock.GetTimestamp();
        private int _turns;
        private readonly Stack<(int Index, string Name)> _open = new();
        private readonly char[] _chunk = new char[4096];
        private readonly System.Text.StringBuilder _css = new();

        private readonly SvgReferences _references = new(limits, () =>
        {
            ct.ThrowIfCancellationRequested();
        });
        private int _styleAt = -1;         // the open style element whose text is a style sheet, -1 outside one

        private int _textDepth;            // open elements inside (and including) the outermost text element
        private long _run;                 // characters of the current text run
        private int _longestRun;
        private int _maxDepth;
        private int _primitives;
        private long _styleFilterCalls;    // a style sheet sets filters: every element may be filtered this many times
        private readonly Dictionary<int, long> _filterWeight = [];   // filter element -> the sum of its primitives' weights
        private readonly List<(int Index, List<string> Ids, int Functions)> _filtered = [];

        /// <summary>The XML pass over the characters the markup check read, fed in chunks that each run <see cref="Checkpoint"/>.</summary>
        public SvgScan Run(char[] chars, int length)
        {
            using var reader = XmlReader.Create(new SvgChunkedReader(chars, length, Checkpoint), ReaderSettings);
            while (Check() && reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (EndRun() is { } longRun) return longRun;
                        if (StartElement(reader) is { } refused) return refused;
                        break;
                    case XmlNodeType.EndElement:
                        if (EndRun() is { } longRun2) return longRun2;
                        if (EndElement() is { } refusedSheet) return refusedSheet;
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        if (reader.Name == "xml-stylesheet" && SvgReferences.StylesheetInstruction(reader.Value) is { } refusedSheetLink)
                            return new SvgScan(refusedSheetLink);
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (CharacterData(reader) is { } refusedText) return refusedText;
                        break;
                }
            }

            return Totals();
        }

        private SvgScan? StartElement(XmlReader reader)
        {
            var depth = reader.Depth + 1;
            _maxDepth = Math.Max(_maxDepth, depth);
            if (depth > limits.MaxDepth) return new SvgScan(Depth);
            if (_own.Count >= limits.MaxElements) return new SvgScan(Elements);

            var name = reader.LocalName;
            if (reader.NamespaceURI == XIncludeNs) return new SvgScan(XInclude);
            // The elements librsvg reads text as CSS in; a child of one is no sheet of its own.
            var isStyle = _styleAt < 0 && name == "style" && reader.NamespaceURI is "" or SvgNs;
            if (References(reader) is { } badReference) return new SvgScan(badReference);
            var index = _own.Count;
            (int Index, string Name) parent = _open.Count > 0 ? _open.Peek() : (-1, "");
            if (parent.Name == "filter" && name.StartsWith("fe", StringComparison.Ordinal))
            {
                if (++_primitives > limits.MaxFilterPrimitives) return new SvgScan(FilterPrimitives);
                _filterWeight[parent.Index] = _filterWeight.GetValueOrDefault(parent.Index) + PrimitiveWeight(name);
            }

            if (FilterValue(reader.GetAttribute("filter"), reader.GetAttribute("style")) is { } filter)
            {
                var (ids, functions) = ParseFilter(filter);
                _filtered.Add((index, ids, functions));
            }

            _own.Add(new Weight { Elements = 1 });
            _firstChild.Add(-1);
            _nextSibling.Add(-1);
            _useTarget.Add(name == "use" ? LocalTarget(reader.GetAttribute("href") ?? reader.GetAttribute("href", XlinkNs)) : null);
            if (parent.Index >= 0)
            {
                _nextSibling[index] = _firstChild[parent.Index];
                _firstChild[parent.Index] = index;
            }

            _nextSameId.Add(-1);
            if (reader.GetAttribute("id") is { Length: > 0 } id)
            {
                if (_ids.TryGetValue(id, out var slot))
                {
                    _nextSameId[index] = _slotFirst[slot];
                    _slotFirst[slot] = index;
                }
                else
                {
                    _ids[id] = _slotFirst.Count;
                    _slotFirst.Add(index);
                }
            }

            if (reader.IsEmptyElement) return null;
            if (isStyle) _styleAt = index;
            _open.Push((index, name));
            if (_textDepth > 0 || name is "text" or "tspan" or "textPath" or "tref") _textDepth++;
            return null;
        }

        /// <summary>The references in the attributes of the element the reader is on; it is left on the element.</summary>
        private string? References(XmlReader reader)
        {
            if (!reader.MoveToFirstAttribute()) return null;
            string? refused = null;
            do
            {
                var name = reader.LocalName;
                var own = reader.NamespaceURI.Length == 0;
                if (name == "href" || (own && name == "path")) refused = _references.Url(reader.Value);
                else if (own && SvgReferences.IsCssAttribute(name)) refused = _references.Css(reader.Value);
            }
            while (refused is null && reader.MoveToNextAttribute());

            reader.MoveToElement();
            return refused;
        }

        private SvgScan? EndElement()
        {
            var closed = _open.Pop();
            if (_textDepth > 0) _textDepth--;
            if (closed.Index != _styleAt) return null;
            _styleAt = -1;
            var css = _css.ToString();
            _css.Clear();
            if (_references.Css(css) is { } refused) return new SvgScan(refused);
            // A style sheet that sets filters may set them on any element.
            if (css.Contains("filter", StringComparison.OrdinalIgnoreCase))
                _styleFilterCalls = Math.Max(_styleFilterCalls, Math.Max(1, css.Count('(')));
            return null;
        }

        private SvgScan? CharacterData(XmlReader reader)
        {
            if (_styleAt >= 0)
            {
                // Text and CDATA pieces of one sheet, joined as librsvg joins them: what a child of the style element holds is
                // no part of it.
                if (_open.Peek().Index == _styleAt) _css.Append(reader.Value);
                return null;
            }

            if (_textDepth == 0) return null;
            int n;
            while ((n = reader.ReadValueChunk(_chunk, 0, _chunk.Length)) > 0)
            {
                _run += n;
                if (_run > limits.MaxTextRun) return new SvgScan(TextRun);
            }

            return null;
        }

        /// <summary>Ends the current text run at an element boundary and credits it to the innermost open element.</summary>
        private SvgScan? EndRun()
        {
            if (_run == 0) return null;
            var run = _run;
            _run = 0;
            if (run > limits.MaxTextRun) return new SvgScan(TextRun);
            _longestRun = Math.Max(_longestRun, (int)run);
            var top = _open.Peek().Index;
            var w = _own[top];
            w.TextChars += run;
            w.TextWork += run * run;
            _own[top] = w;
            return null;
        }

        private SvgScan Totals()
        {
            if (_own.Count == 0) return new SvgScan(Malformed);
            WeighFilteredElements();
            if (Expand() is not { } all) return new SvgScan(UseCycle);
            Check();

            long elements = _own.Count;
            var useDrawn = all.Elements - elements;
            var filterWork = all.FilterWork;
            if (_styleFilterCalls > 0)
            {
                // Any element may run the heaviest filter (or a filter function) once for every call the sheet holds.
                var perElement = _styleFilterCalls * Math.Max(FilterFunctionWeight, _filterWeight.Values.DefaultIfEmpty(0).Max());
                filterWork = Math.Min(Saturated, filterWork + Math.Min(Saturated / perElement, all.Elements) * perElement);
            }

            var seconds = elements * SecondsPerElement + useDrawn * SecondsPerUseDrawn + all.TextChars * SecondsPerTextChar
                          + all.TextWork * SecondsPerTextWork + filterWork * SecondsPerFilterUnit;
            var refusal = useDrawn > limits.MaxUseDrawn ? UseDrawn
                : all.TextChars > limits.MaxTextChars ? TextChars
                : all.TextWork > limits.MaxTextWork ? TextWork
                : filterWork > limits.MaxFilterWork ? FilterWork
                : seconds > limits.MaxPredictedSeconds ? TooSlow
                : null;
            return new SvgScan(refusal, elements, _maxDepth, useDrawn, all.TextChars, _longestRun, all.TextWork, _primitives, filterWork, seconds,
                _references.Images, _references.ImagePixels);
        }

        /// <summary>
        /// Each filtered element's own filter work, now that every filter is known (one may be named before it is defined):
        /// the weight of each filter it names (the heaviest element of a duplicate id, computed once per id; nothing for an id
        /// that is no filter) and <see cref="FilterFunctionWeight"/> for each filter function.
        /// </summary>
        private void WeighFilteredElements()
        {
            var slotWeight = new long[_slotFirst.Count];
            Array.Fill(slotWeight, -1);
            foreach (var (index, ids, functions) in _filtered)
            {
                long work = (long)functions * FilterFunctionWeight;
                foreach (var id in ids)
                {
                    Turn();
                    if (!_ids.TryGetValue(id, out var slot)) continue;
                    if (slotWeight[slot] < 0)
                    {
                        long heaviest = 0;
                        for (var e = _slotFirst[slot]; e >= 0; e = _nextSameId[e]) heaviest = Math.Max(heaviest, _filterWeight.GetValueOrDefault(e));
                        slotWeight[slot] = heaviest;
                    }

                    work = Math.Min(Saturated, work + slotWeight[slot]);
                }

                var w = _own[index];
                w.FilterWork = work;
                _own[index] = w;
            }
        }

        /// <summary>
        /// The root's weight with every use's target counted again (the heaviest element of a duplicate id), computed
        /// without recursion; null when a use reaches itself. The graph has a node per element (its children and its use's
        /// slot) and a node per id slot (its elements), so it has as many edges as elements plus uses, each followed once.
        /// </summary>
        private Weight? Expand()
        {
            var count = _own.Count;
            var useSlot = new int[count];
            for (var i = 0; i < count; i++)
            {
                Turn();
                useSlot[i] = _useTarget[i] is { } id && _ids.TryGetValue(id, out var slot) ? count + slot : -1;
            }

            var nodes = count + _slotFirst.Count;
            var state = new byte[nodes];            // 0 not seen, 1 open, 2 done
            var expanded = new Weight[nodes];
            var stack = new Stack<int>();
            stack.Push(0);
            while (stack.Count > 0)
            {
                Turn();
                var i = stack.Peek();
                if (state[i] == 0)
                {
                    state[i] = 1;
                    if (i < count)
                    {
                        for (var c = _firstChild[i]; c >= 0; c = _nextSibling[c])
                        {
                            if (!Push(c)) return null;
                        }

                        if (useSlot[i] >= 0 && !Push(useSlot[i])) return null;
                    }
                    else
                    {
                        for (var e = _slotFirst[i - count]; e >= 0; e = _nextSameId[e])
                        {
                            if (!Push(e)) return null;
                        }
                    }

                    continue;
                }

                stack.Pop();
                if (state[i] == 2) continue;
                Weight w;
                if (i < count)
                {
                    w = _own[i];
                    for (var c = _firstChild[i]; c >= 0; c = _nextSibling[c]) w.Add(expanded[c]);
                    if (useSlot[i] >= 0) w.Add(expanded[useSlot[i]]);
                }
                else
                {
                    w = default;
                    for (var e = _slotFirst[i - count]; e >= 0; e = _nextSameId[e]) w = Weight.Max(w, expanded[e]);
                }

                expanded[i] = w;
                state[i] = 2;
            }

            return expanded[0];

            // False when the node is open: it is on the path to this one, so a use reaches itself.
            bool Push(int node)
            {
                if (state[node] == 1) return false;
                if (state[node] == 0) stack.Push(node);
                return true;
            }
        }

        /// <summary>The checkpoint of the markup check and of every refill of the XML pass: <see cref="Check"/>.</summary>
        public void Checkpoint() => Check();

        /// <summary>Looks at the token and the clock between XML nodes; true to go on.</summary>
        private bool Check()
        {
            ct.ThrowIfCancellationRequested();
            return clock.GetElapsedTime(_start) < limits.MaxScanTime ? true : throw new OverBudgetException();
        }

        /// <summary>One turn of a loop after the XML pass: every <see cref="CheckEvery"/> turns, <see cref="Check"/>.</summary>
        private void Turn()
        {
            if (++_turns % CheckEvery == 0) Check();
        }

        /// <summary>An href's element id when it names one in this document (<c>#id</c>); librsvg loads nothing outside it.</summary>
        private static string? LocalTarget(string? href)
        {
            var h = href?.Trim();
            return h is { Length: > 1 } && h[0] == '#' ? h[1..] : null;
        }

        /// <summary>
        /// The element's filter value: its <c>filter</c> attribute and, for each declaration of its <c>style</c> attribute
        /// (split at <c>;</c>) that holds the word <c>filter</c>, what follows the first <c>filter</c> in it, joined; null when
        /// it sets none (or <c>none</c>). Every declaration counts, so one after a word that holds "filter" (an id, a comment)
        /// is not missed. One pass: each search starts where the last one ended.
        /// </summary>
        private static string? FilterValue(string? attribute, string? style)
        {
            var value = new System.Text.StringBuilder(attribute?.Trim() is { Length: > 0 } a && a != "none" ? a : "");
            if (style is not null)
            {
                for (var at = style.IndexOf("filter", StringComparison.OrdinalIgnoreCase); at >= 0;)
                {
                    var from = at + "filter".Length;
                    var end = style.IndexOf(';', from);
                    if (end < 0) end = style.Length;
                    value.Append(' ').Append(style.AsSpan(from, end - from).TrimStart(" :"));
                    at = end < style.Length ? style.IndexOf("filter", end, StringComparison.OrdinalIgnoreCase) : -1;
                }
            }

            return value.ToString().Trim() is { Length: > 0 } v && v != "none" ? v : null;
        }

        /// <summary>
        /// The ids a filter value names (<c>url(#id)</c>) and how many filter functions it holds besides, in one pass: a
        /// <c>url(</c> takes everything to its <c>)</c> (or to the end when none follows), and the pass goes on after it.
        /// </summary>
        private static (List<string> Ids, int Functions) ParseFilter(string value)
        {
            var ids = new List<string>();
            var functions = 0;
            var urls = 0;
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] != '(') continue;
                if (i < 3 || !value.AsSpan(i - 3, 3).Equals("url", StringComparison.OrdinalIgnoreCase))
                {
                    functions++;
                    continue;
                }

                urls++;
                var close = value.IndexOf(')', i + 1);
                var end = close < 0 ? value.Length : close;
                var target = value.AsSpan(i + 1, end - i - 1).Trim().Trim("\"'").Trim();
                if (target is { Length: > 1 } && target[0] == '#') ids.Add(target[1..].ToString());
                i = end;
            }

            return (ids, functions + (urls == 0 && functions == 0 ? 1 : 0));
        }
    }
}
