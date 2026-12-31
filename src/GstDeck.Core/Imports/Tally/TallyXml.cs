using System.Globalization;
using System.Text;
using System.Xml;

namespace GstDeck.Core.Imports.Tally;

/// <summary>One XML element. Only one voucher or master is held in memory at a time.</summary>
public sealed class Node(string name)
{
    public string Name { get; } = name;
    public string? NameAttribute { get; set; }
    public string? VoucherTypeAttribute { get; set; }
    public string Text { get; set; } = "";
    public List<Node> Children { get; } = [];

    /// <summary>The first child with one of these names that is not blank.</summary>
    public string Get(params string[] tags)
    {
        foreach (var t in tags)
            foreach (var c in Children)
                if (c.Name == t && c.Text.Length > 0) return c.Text;
        return "";
    }
    public IEnumerable<Node> All(string tag) => Children.Where(c => c.Name == tag);
    public IEnumerable<Node> Deep(string tag)
    {
        foreach (var c in Children)
        {
            if (c.Name == tag) yield return c;
            foreach (var d in c.Deep(tag)) yield return d;
        }
    }
}

/// <summary>
/// Streams a Tally export. Tally writes control characters and name prefixes that XML does not allow,
/// so the text is cleaned on the way through.
/// </summary>
public static class TallyXml
{
    static TallyXml() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Yields each element whose name is in <paramref name="wanted"/>. VOUCHER is skipped cheaply when not wanted.</summary>
    public static IEnumerable<Node> Read(string path, params string[] wanted)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        using var text = new CleanReader(new StreamReader(file, Detect(path), detectEncodingFromByteOrderMarks: true, 1 << 16));
        using var x = new XmlTextReader(text) { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, WhitespaceHandling = WhitespaceHandling.None };
        while (Next(x))
        {
            while (x.NodeType == XmlNodeType.Element)
            {
                if (wanted.Contains(x.Name) && (x.Name == "VOUCHER" || x.GetAttribute("NAME") is not null || x.Name == "SVCURRENTCOMPANY")) yield return Safe(x, Build); // leaves the reader on the next node
                else if (x.Name is "VOUCHER" or "STOCKITEM") Safe(x, r => { r.Skip(); return true; });
                else break;
            }
        }
    }

    private static bool Next(XmlTextReader x) => Safe(x, r => r.Read());

    private static T Safe<T>(XmlTextReader x, Func<XmlTextReader, T> f)
    {
        try { return f(x); }
        catch (XmlException e)
        {
            throw new ImportException($"The Tally XML is damaged or cut off near line {e.LineNumber}. Export it from Tally again.");
        }
    }

    private static Node Build(XmlTextReader x)
    {
        var n = new Node(x.Name) { NameAttribute = x.GetAttribute("NAME")?.Trim(), VoucherTypeAttribute = x.GetAttribute("VCHTYPE")?.Trim() };
        if (x.IsEmptyElement) { x.Read(); return n; }
        var depth = x.Depth;
        x.Read();
        while (x.Depth > depth || x.NodeType != XmlNodeType.EndElement)
        {
            if (x.EOF) throw new XmlException("Unexpected end", null, x.LineNumber, 0);
            switch (x.NodeType)
            {
                case XmlNodeType.Element: n.Children.Add(Build(x)); break;
                case XmlNodeType.Text or XmlNodeType.CDATA: n.Text += x.Value.Trim(); x.Read(); break;
                default: x.Read(); break;
            }
        }
        x.Read();
        return n;
    }

    /// <summary>Tally writes UTF-16 or UTF-8, with or without a marker; very old files use the Windows code page.</summary>
    private static Encoding Detect(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var buf = new byte[1 << 16];
        var n = f.ReadAtLeast(buf, 4, throwOnEndOfStream: false);
        if (n < 4) throw new ImportException("The file is empty.");
        if (buf[0] == 0xFF && buf[1] == 0xFE || buf[1] == 0) return Encoding.Unicode;
        if (buf[0] == 0xFE && buf[1] == 0xFF || buf[0] == 0) return Encoding.BigEndianUnicode;
        var strict = new UTF8Encoding(false, true).GetDecoder();
        var chars = new char[(1 << 16) + 4];
        try
        {
            do strict.GetChars(buf, 0, n, chars, 0, flush: false); while ((n = f.Read(buf)) > 0);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1252); }
    }

    /// <summary>Debit is negative in Tally. Foreign currency reads as "-$100 @ 83/$ = -8300.00".</summary>
    public static decimal Amount(string s)
    {
        var i = s.LastIndexOf('=');
        if (i >= 0) s = s[(i + 1)..];
        var start = 0;
        while (start < s.Length && !char.IsAsciiDigit(s[start]) && !(s[start] == '.' && start + 1 < s.Length && char.IsAsciiDigit(s[start + 1]))) start++;
        if (start == s.Length) return 0;
        var end = start;
        while (end < s.Length && (char.IsAsciiDigit(s[end]) || s[end] is ',' or '.')) end++;
        if (!decimal.TryParse(s[start..end].Replace(",", "").TrimEnd('.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v))
            throw new ImportException($"The Tally XML has an amount that cannot be read: \"{s}\".");
        return s.AsSpan(0, start).Contains('-') ? -v : v;
    }

    public static DateOnly? Date(string s) => DateOnly.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Drops characters XML does not allow, written raw or as a code such as &amp;#4;.</summary>
    private sealed class CleanReader(TextReader inner) : TextReader
    {
        private readonly char[] _in = new char[1 << 15];
        private int _pos, _len;
        private readonly StringBuilder _held = new(); // an entity being read, or kept text to hand out
        private int _heldPos;

        private int Raw()
        {
            if (_pos == _len) { _len = inner.Read(_in, 0, _in.Length); _pos = 0; if (_len <= 0) { _len = 0; return -1; } }
            return _in[_pos++];
        }

        private static bool Allowed(int c) => c is >= 32 or 9 or 10 or 13 && c is not (0xFFFE or 0xFFFF);

        public override int Read()
        {
            while (true)
            {
                if (_heldPos < _held.Length) return _held[_heldPos++];
                var c = Raw();
                if (c < 0) return -1;
                if (!Allowed(c)) continue;
                if (c != '&') return c;
                _held.Clear(); _heldPos = 0; _held.Append('&');
                // Read up to the semicolon; anything longer is not a character code.
                while (_held.Length < 12)
                {
                    c = Raw();
                    if (c < 0) break;
                    if (!Allowed(c)) continue;
                    _held.Append((char)c);
                    if (c == ';' || _held.Length == 2 && c != '#') break;
                }
                var e = _held.ToString();
                if (e.StartsWith("&#", StringComparison.Ordinal) && e.EndsWith(';'))
                {
                    var hex = e.Length > 3 && e[2] is 'x' or 'X';
                    if (int.TryParse(hex ? e[3..^1] : e[2..^1], hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var n) && !Allowed(n))
                        _held.Clear();
                }
            }
        }

        public override int Read(char[] buffer, int index, int count)
        {
            var n = 0;
            while (n < count)
            {
                if (_heldPos >= _held.Length && _pos < _len)
                {
                    // Fast path: copy a clean run.
                    var span = _in.AsSpan(_pos, Math.Min(count - n, _len - _pos));
                    var stop = 0;
                    while (stop < span.Length && span[stop] != '&' && (span[stop] >= 32 && span[stop] < 0xFFFE || span[stop] is '\n' or '\r' or '\t')) stop++;
                    if (stop > 0) { span[..stop].CopyTo(buffer.AsSpan(index + n)); n += stop; _pos += stop; continue; }
                }
                var c = Read();
                if (c < 0) break;
                buffer[index + n++] = (char)c;
            }
            return n;
        }

        public override int Peek() => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
