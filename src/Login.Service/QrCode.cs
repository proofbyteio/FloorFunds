using System.Text;

namespace Login.Service;

/// <summary>
/// A QR code for the authenticator set-up link, drawn as SVG. Byte mode, error correction level M,
/// versions 1 to 15 (up to 412 bytes), which is far more than an otpauth link needs.
/// Written here so the login service takes no extra package for one picture.
/// </summary>
public sealed class QrCode
{
    public int Version { get; }
    public int Size { get; }
    public int Mask { get; private set; }
    readonly bool[,] _dark;      // [row, column]
    readonly bool[,] _function;  // modules that are not data: finders, timing, format, version

    // Level M, by version (index 0 unused).
    static readonly int[] EccPerBlock = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24];
    static readonly int[] BlockCount = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10];
    static readonly int[][] AlignmentCentres =
    [
        [], [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
        [6, 30, 54], [6, 32, 58], [6, 34, 62], [6, 26, 46, 66], [6, 26, 48, 70],
    ];
    public const int MaxVersion = 15;

    public bool IsDark(int row, int column) => _dark[row, column];

    static int RawModules(int version)
    {
        int result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            int align = version / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (version >= 7) result -= 36;
        }
        return result;
    }

    static int DataCodewords(int version) => RawModules(version) / 8 - EccPerBlock[version] * BlockCount[version];

    /// <summary>The largest text, in bytes, that fits.</summary>
    public static int Capacity(int version) => DataCodewords(version) - (version < 10 ? 2 : 3);

    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        int version = 1;
        while (version <= MaxVersion && Capacity(version) < data.Length) version++;
        if (version > MaxVersion) throw new ArgumentException("text is too long for a QR code", nameof(text));

        // Mode 0100 (bytes), the length, the bytes, a terminator, then padding to the data size.
        var bits = new List<bool>();
        void Append(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        Append(0b0100, 4);
        Append(data.Length, version < 10 ? 8 : 16);
        foreach (var b in data) Append(b, 8);
        int capacityBits = DataCodewords(version) * 8;
        Append(0, Math.Min(4, capacityBits - bits.Count));
        Append(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < capacityBits; pad ^= 0xEC ^ 0x11) Append(pad, 8);
        var codewords = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        var qr = new QrCode(version);
        qr.DrawFunctionPatterns();
        qr.DrawCodewords(AddErrorCorrection(codewords, version));
        // Every mask reads correctly; the one with the lowest penalty is the easiest for a camera.
        int best = 0, bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            qr.ApplyMask(mask);
            qr.DrawFormat(mask);
            int penalty = qr.Penalty();
            if (penalty < bestPenalty) { best = mask; bestPenalty = penalty; }
            qr.ApplyMask(mask); // the same mask again undoes it
        }
        qr.ApplyMask(best);
        qr.DrawFormat(best);
        qr.Mask = best;
        return qr;
    }

    QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _dark = new bool[Size, Size];
        _function = new bool[Size, Size];
    }

    void SetFunction(int column, int row, bool dark)
    {
        _dark[row, column] = dark;
        _function[row, column] = true;
    }

    void DrawFunctionPatterns()
    {
        for (int i = 0; i < Size; i++)
        {
            SetFunction(6, i, i % 2 == 0);
            SetFunction(i, 6, i % 2 == 0);
        }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);
        var centres = AlignmentCentres[Version];
        int n = centres.Length;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                if (!((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)))
                    DrawAlignment(centres[i], centres[j]);
        DrawFormat(0);
        DrawVersion();
    }

    void DrawFinder(int x, int y)
    {
        for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && xx < Size && yy >= 0 && yy < Size) SetFunction(xx, yy, dist != 2 && dist != 4);
            }
    }

    void DrawAlignment(int x, int y)
    {
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                SetFunction(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    // 15 bits: level M (00) and the mask, with a BCH check, drawn twice.
    void DrawFormat(int mask)
    {
        int data = mask; // level M is 00 in the top two bits
        int rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        for (int i = 0; i <= 5; i++) SetFunction(8, i, Bit(i));
        SetFunction(8, 7, Bit(6));
        SetFunction(8, 8, Bit(7));
        SetFunction(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) SetFunction(14 - i, 8, Bit(i));

        for (int i = 0; i < 8; i++) SetFunction(Size - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) SetFunction(8, Size - 15 + i, Bit(i));
        SetFunction(8, Size - 8, true);
    }

    // Versions 7 and up carry their version number, with a BCH check, drawn twice.
    void DrawVersion()
    {
        if (Version < 7) return;
        int rem = Version;
        for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        int bits = (Version << 12) | rem;
        for (int i = 0; i < 18; i++)
        {
            bool bit = ((bits >> i) & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            SetFunction(a, b, bit);
            SetFunction(b, a, bit);
        }
    }

    static byte[] AddErrorCorrection(byte[] data, int version)
    {
        int blocks = BlockCount[version], eccLen = EccPerBlock[version];
        int raw = RawModules(version) / 8;
        int shortBlocks = blocks - raw % blocks;
        int shortLen = raw / blocks;
        var divisor = ReedSolomonDivisor(eccLen);
        var all = new byte[blocks][];
        for (int i = 0, k = 0; i < blocks; i++)
        {
            int dataLen = shortLen - eccLen + (i < shortBlocks ? 0 : 1);
            var block = new byte[shortLen + 1];
            Array.Copy(data, k, block, 0, dataLen);
            k += dataLen;
            var ecc = ReedSolomonRemainder(block.AsSpan(0, dataLen), divisor);
            Array.Copy(ecc, 0, block, block.Length - eccLen, eccLen);
            all[i] = block;
        }
        // Interleave: byte 0 of every block, byte 1 of every block, and so on. A short block has no
        // byte at the last data position.
        var result = new byte[raw];
        for (int i = 0, k = 0; i < shortLen + 1; i++)
            for (int j = 0; j < blocks; j++)
                if (i != shortLen - eccLen || j >= shortBlocks)
                    result[k++] = all[j][i];
        return result;
    }

    static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 2);
        }
        return result;
    }

    static byte[] ReedSolomonRemainder(ReadOnlySpan<byte> data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            int factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    // Multiplication in GF(2^8) with the QR polynomial 0x11D.
    static byte Multiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    // The data runs in two-module columns from the right edge, going up then down, skipping the
    // timing column and every function module.
    void DrawCodewords(byte[] data)
    {
        int i = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < Size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? Size - 1 - vert : vert;
                    if (!_function[y, x] && i < data.Length * 8)
                    {
                        _dark[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                        i++;
                    }
                }
        }
    }

    void ApplyMask(int mask)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (invert && !_function[y, x]) _dark[y, x] = !_dark[y, x];
            }
    }

    // The standard's four penalties: long runs, 2x2 blocks, finder look-alikes, and dark/light balance.
    int Penalty()
    {
        int result = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int a = 0; a < Size; a++)
            {
                bool colour = false;
                int run = 0;
                int history = 0; // the last 11 modules, as bits
                for (int b = 0; b < Size; b++)
                {
                    bool dark = pass == 0 ? _dark[a, b] : _dark[b, a];
                    if (b > 0 && dark == colour)
                    {
                        run++;
                        if (run == 5) result += 3;
                        else if (run > 5) result++;
                    }
                    else { colour = dark; run = 1; }
                    history = ((history << 1) | (dark ? 1 : 0)) & 0x7FF;
                    if (b >= 10 && (history == 0b10111010000 || history == 0b00001011101)) result += 40;
                }
            }
        for (int y = 0; y < Size - 1; y++)
            for (int x = 0; x < Size - 1; x++)
            {
                bool c = _dark[y, x];
                if (c == _dark[y, x + 1] && c == _dark[y + 1, x] && c == _dark[y + 1, x + 1]) result += 3;
            }
        int darkCount = 0;
        foreach (var d in _dark) if (d) darkCount++;
        int total = Size * Size;
        result += Math.Abs(darkCount * 20 - total * 10) / total * 10;
        return result;
    }

    /// <summary>
    /// The code as an SVG picture with the four-module quiet border a camera needs. No style
    /// attributes are used, so it can sit in a page whose policy forbids inline styles.
    /// </summary>
    public string ToSvg(int pixels, string title)
    {
        const int border = 4;
        int full = Size + border * 2;
        var path = new StringBuilder();
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                if (!_dark[y, x]) continue;
                int run = 1;
                while (x + run < Size && _dark[y, x + run]) run++;
                path.Append('M').Append(x + border).Append(' ').Append(y + border).Append('h').Append(run).Append("v1h-").Append(run).Append('z');
                x += run - 1;
            }
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" class=\"qr\" role=\"img\" aria-label=\"{System.Net.WebUtility.HtmlEncode(title)}\" width=\"{pixels}\" height=\"{pixels}\" viewBox=\"0 0 {full} {full}\" shape-rendering=\"crispEdges\">"
             + $"<rect width=\"{full}\" height=\"{full}\" fill=\"#ffffff\"/><path d=\"{path}\" fill=\"#000000\"/></svg>";
    }
}
