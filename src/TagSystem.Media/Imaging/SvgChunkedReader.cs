namespace TagSystem.Media.Imaging;

/// <summary>
/// How <see cref="SvgPreScan"/> feeds <see cref="System.Xml.XmlReader"/> (fix round 4): the characters the markup check read
/// (<see cref="SvgMarkupCheck"/>), handed out at most <see cref="MaxChunk"/> at a time, with <c>checkpoint</c> (the scan's
/// clock and token, which throws to stop the scan) run on every call. Whatever makes <see cref="System.Xml.XmlReader"/> slow
/// while it consumes input, even inside one <c>Read()</c> (a token it rescans on every refill, as it did a whitespace run in a
/// tag or the leading zeros of a character reference), it is stopped at the scan's budget plus the work of one refill. What it
/// does with a token once the token is wholly buffered is bounded only by the markup check's caps on the decoded characters
/// (attributes per element, whitespace runs, reference length).
/// </summary>
internal sealed class SvgChunkedReader(char[] chars, int length, Action checkpoint) : TextReader
{
    /// <summary>The most characters one call hands out: about what <see cref="System.Xml.XmlReader"/> decodes per refill from a stream.</summary>
    internal const int MaxChunk = 4096;

    private int _position;

    public override int Peek() => _position < length ? chars[_position] : -1;

    public override int Read()
    {
        checkpoint();
        return _position < length ? chars[_position++] : -1;
    }

    public override int Read(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, buffer.Length - index);
        return Read(buffer.AsSpan(index, count));
    }

    public override int Read(Span<char> buffer)
    {
        checkpoint();
        var n = Math.Min(Math.Min(buffer.Length, MaxChunk), length - _position);
        chars.AsSpan(_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }
}
