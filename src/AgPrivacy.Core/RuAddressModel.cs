using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace AgPrivacy;

/// <summary>Offline AG-RuAddr detector. Coordinates are UTF-16 and refer to the input string.</summary>
public sealed partial class RuAddressModel
{
    private const int Size = 16384;
    private const int States = 5;
    private const int Outside = 0;
    private const int Begin = 1;
    private const int Inside = 2;
    private const int End = 3;
    private const int Single = 4;
    private const int StackCharacters = 384;
    private const byte Punctuation = 0;
    private const byte FirstLetterShape = 8;
    private static readonly string[] Shapes = ["", "N1", "N2", "N3", "N4", "N5", "N6", "N7", "C1", "Cw", "L1", "Lw"];
    private static readonly byte[] Closed = [Outside, End, Single];
    private static readonly byte[] Open = [Begin, Inside];
    public const int ModelBytes = 20 + (States * Size + States) * sizeof(float);

    private readonly float[] coefficients;
    private readonly float outsideBias;

    private RuAddressModel(float[] coefficients, float outsideBias)
    {
        this.coefficients = coefficients;
        this.outsideBias = outsideBias;
    }

    /// <summary>Read exact version, shape and finite float32 coefficients from a local weight file.</summary>
    public static RuAddressModel Load(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != ModelBytes || !bytes[..8].SequenceEqual("AGRADDR1"u8)
            || BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]) != Size
            || BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]) != States)
            throw new ArgumentException("invalid-address-model");
        float bias = BinaryPrimitives.ReadSingleLittleEndian(bytes[16..]);
        if (!float.IsFinite(bias)) throw new ArgumentException("invalid-address-model");

        var weights = new float[States * Size + States];
        for (int i = 0; i < weights.Length; i++)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(bytes[(20 + i * sizeof(float))..]);
            if (!float.IsFinite(value)) throw new ArgumentException("invalid-address-model");
            weights[i] = value;
        }
        return new RuAddressModel(weights, bias);
    }

    /// <summary>Find nonoverlapping postal address intervals using learned token scores and valid BIOES paths.</summary>
    public IReadOnlyList<AddressMatch> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Find(text.AsSpan());
    }

    /// <summary>Infer directly on a decoded slice with bounded stack space and pooled long buffers.</summary>
    internal IReadOnlyList<AddressMatch> Find(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return [];
        Token[]? rentedTokens = null;
        char[]? rentedLower = null;
        Span<Token> tokenBuffer = text.Length <= StackCharacters
            ? stackalloc Token[text.Length]
            : (rentedTokens = ArrayPool<Token>.Shared.Rent(text.Length));
        Span<char> lowercase = text.Length <= StackCharacters
            ? stackalloc char[text.Length]
            : (rentedLower = ArrayPool<char>.Shared.Rent(text.Length));
        try
        {
            int count = Tokenize(text, tokenBuffer, lowercase);
            return count == 0 ? [] : Decode(text, lowercase, tokenBuffer[..count]);
        }
        finally
        {
            if (rentedTokens is not null) ArrayPool<Token>.Shared.Return(rentedTokens);
            // Lowercase words still carry the input. Clear the used buffer before release.
            if (rentedLower is not null)
            {
                lowercase[..text.Length].Clear();
                ArrayPool<char>.Shared.Return(rentedLower);
            }
        }
    }

    /// <summary>Keep the same BIOES scoring and tie order with compact traceback storage.</summary>
    private IReadOnlyList<AddressMatch> Decode(ReadOnlySpan<char> text, ReadOnlySpan<char> lowercase,
        ReadOnlySpan<Token> tokens)
    {
        int width = checked(tokens.Length * States);
        byte[]? rented = null;
        Span<byte> predecessors = width <= StackCharacters * States
            ? stackalloc byte[width]
            : (rented = ArrayPool<byte>.Shared.Rent(width));
        try { return Decode(text, lowercase, tokens, predecessors); }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Calculate per-token scores and trace the selected path from the final state.</summary>
    private IReadOnlyList<AddressMatch> Decode(ReadOnlySpan<char> text, ReadOnlySpan<char> lowercase,
        ReadOnlySpan<Token> tokens, Span<byte> predecessors)
    {
        Span<double> scores = stackalloc double[States];
        Span<double> next = stackalloc double[States];
        Span<float> logits = stackalloc float[States];
        Span<int> columns = stackalloc int[40];
        scores.Fill(double.NegativeInfinity);
        scores[Outside] = 0;
        for (int position = 0; position < tokens.Length; position++)
        {
            Score(text, lowercase, tokens, position, logits, columns);
            byte closed = Best(scores, Closed);
            byte open = Best(scores, Open);
            for (int state = 0; state < States; state++)
            {
                byte previous = state is Inside or End ? open : closed;
                predecessors[position * States + state] = previous;
                next[state] = scores[previous] + logits[state];
                if (state == Outside) next[state] += outsideBias;
            }
            next.CopyTo(scores);
        }

        return ToIntervals(tokens, predecessors, Best(scores, Closed));
    }

    /// <summary>Enumerate regex ranges without allocating Match objects or per-token strings.</summary>
    private static int Tokenize(ReadOnlySpan<char> text, Span<Token> tokens, Span<char> lowercase)
    {
        int count = 0;
        foreach (ValueMatch match in TokenPattern().EnumerateMatches(text))
        {
            var value = text.Slice(match.Index, match.Length);
            char first = value[0];
            byte shape;
            if (char.IsAsciiDigit(first))
                shape = (byte)Math.Min(value.Length, 7);
            else if (char.IsLetter(first))
                shape = (byte)(FirstLetterShape + (first > 127 ? 0 : 2) + (value.Length == 1 ? 0 : 1));
            else
                shape = Punctuation;

            bool hasUpper = false;
            bool hasLower = false;
            foreach (char letter in value)
            {
                hasUpper |= char.IsUpper(letter);
                hasLower |= char.IsLower(letter);
            }
            byte casing = hasUpper && !hasLower ? (byte)0 : char.IsUpper(first) ? (byte)1 : (byte)2;
            if (shape == Punctuation || shape >= FirstLetterShape)
                value.ToLowerInvariant(lowercase.Slice(match.Index, match.Length));
            tokens[count++] = new Token(match.Index, match.Length, shape, casing);
        }
        return count;
    }

    /// <summary>Score labels in sorted hash-column order, matching the sparse trainer.</summary>
    private void Score(ReadOnlySpan<char> text, ReadOnlySpan<char> lowercase, ReadOnlySpan<Token> tokens,
        int position, Span<float> logits, Span<int> columns)
    {
        int count = Features(text, lowercase, tokens, position, columns);
        Span<int> active = columns[..count];
        active.Sort();
        logits.Clear();
        int i = 0;
        while (i < active.Length)
        {
            int column = active[i++];
            int repeats = 1;
            while (i < active.Length && active[i] == column)
            {
                repeats++;
                i++;
            }
            for (int state = 0; state < States; state++)
                logits[state] += repeats * coefficients[States + state * Size + column];
        }
        for (int state = 0; state < States; state++)
            logits[state] += coefficients[state];
    }

    /// <summary>Encode the current token and a three-token neighbourhood on each side.</summary>
    private static int Features(ReadOnlySpan<char> text, ReadOnlySpan<char> lowercase,
        ReadOnlySpan<Token> tokens, int position, Span<int> columns)
    {
        Token token = tokens[position];
        Span<char> shapeBuffer = stackalloc char[3];
        Span<char> neighborBuffer = stackalloc char[3];
        ReadOnlySpan<char> shape = ReadShape(token, text, shapeBuffer);
        int count = 0;
        columns[count++] = Hash("type:", shape);
        columns[count++] = Hash("case:", "utl".AsSpan(token.Casing, 1), ":", shape);
        if (!token.IsNumber)
        {
            var word = lowercase.Slice(token.Start, token.Length);
            columns[count++] = Hash("word:", word);
            if (token.Shape != Punctuation)
            {
                for (int length = 2; length <= Math.Min(word.Length, 5); length++)
                {
                    columns[count++] = Hash("begin:", word[..length]);
                    columns[count++] = Hash("end:", word[^length..]);
                }
            }
        }

        for (int delta = -3; delta <= 3; delta++)
        {
            if (delta == 0) continue;
            int index = position + delta;
            ReadOnlySpan<char> prefix = Delta(delta);
            if ((uint)index >= (uint)tokens.Length)
            {
                columns[count++] = Hash(prefix, "out");
                continue;
            }
            Token neighbor = tokens[index];
            ReadOnlySpan<char> neighborShape = ReadShape(neighbor, text, neighborBuffer);
            columns[count++] = Hash(prefix, "type:", neighborShape);
            if (!neighbor.IsNumber)
                columns[count++] = Hash(prefix, "word:", lowercase.Slice(neighbor.Start, neighbor.Length));
            if (Math.Abs(delta) == 1)
                columns[count++] = Hash(prefix, "pair:", shape, ":", neighborShape);
        }
        return count;
    }

    /// <summary>Resolve common shapes from literals and format punctuation in three UTF-16 units.</summary>
    private static ReadOnlySpan<char> ReadShape(Token token, scoped ReadOnlySpan<char> text, Span<char> scratch)
    {
        if (token.Shape != Punctuation) return Shapes[token.Shape];
        scratch[0] = 'P';
        text.Slice(token.Start, token.Length).CopyTo(scratch[1..]);
        return scratch[..(token.Length + 1)];
    }

    /// <summary>Represent neighbourhood offsets without allocating per-token feature strings.</summary>
    private static ReadOnlySpan<char> Delta(int delta) => delta switch
    {
        -3 => "-3:", -2 => "-2:", -1 => "-1:", 1 => "1:", 2 => "2:", 3 => "3:",
        _ => throw new ArgumentOutOfRangeException(nameof(delta))
    };

    /// <summary>Combine feature segments in exactly the same UTF-8 FNV-1a hash as training.</summary>
    private static int Hash(ReadOnlySpan<char> first, ReadOnlySpan<char> second,
        ReadOnlySpan<char> third = default, ReadOnlySpan<char> fourth = default, ReadOnlySpan<char> fifth = default)
    {
        uint result = AddHash(2166136261, first);
        result = AddHash(result, second);
        result = AddHash(result, third);
        result = AddHash(result, fourth);
        return (int)(AddHash(result, fifth) & (Size - 1));
    }

    /// <summary>Hash a segment rune by rune and tolerate arbitrary UTF-16 text safely.</summary>
    private static uint AddHash(uint hash, ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            uint scalar = value[i];
            if (scalar < 0x80)
            {
                hash = HashByte(hash, scalar);
                continue;
            }
            if (scalar < 0x800)
            {
                hash = HashByte(hash, 0xc0 | (scalar >> 6));
                hash = HashByte(hash, 0x80 | (scalar & 0x3f));
                continue;
            }
            if (char.IsSurrogate((char)scalar))
            {
                if (i + 1 < value.Length && char.IsSurrogatePair(value[i], value[i + 1]))
                {
                    scalar = (uint)char.ConvertToUtf32(value[i], value[i + 1]);
                    i++;
                    hash = HashByte(hash, 0xf0 | (scalar >> 18));
                    hash = HashByte(hash, 0x80 | ((scalar >> 12) & 0x3f));
                    hash = HashByte(hash, 0x80 | ((scalar >> 6) & 0x3f));
                    hash = HashByte(hash, 0x80 | (scalar & 0x3f));
                    continue;
                }
                scalar = 0xfffd;
            }
            hash = HashByte(hash, 0xe0 | (scalar >> 12));
            hash = HashByte(hash, 0x80 | ((scalar >> 6) & 0x3f));
            hash = HashByte(hash, 0x80 | (scalar & 0x3f));
        }
        return hash;
    }

    /// <summary>Advance the FNV-1a state by one UTF-8 byte.</summary>
    private static uint HashByte(uint hash, uint value) => unchecked((hash ^ value) * 16777619);

    /// <summary>Choose the first maximum to keep ties stable across implementations.</summary>
    private static byte Best(ReadOnlySpan<double> scores, ReadOnlySpan<byte> allowed)
    {
        byte best = allowed[0];
        for (int i = 1; i < allowed.Length; i++)
            if (scores[allowed[i]] > scores[best]) best = allowed[i];
        return best;
    }

    /// <summary>Materialize entire address intervals including original internal whitespace.</summary>
    private static IReadOnlyList<AddressMatch> ToIntervals(ReadOnlySpan<Token> tokens,
        ReadOnlySpan<byte> predecessors, byte tag)
    {
        List<AddressMatch>? result = null;
        int end = 0;
        for (int i = tokens.Length - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (tag == End) end = token.Start + token.Length;
            if (tag == Begin) (result ??= []).Add(new AddressMatch(token.Start, end - token.Start));
            if (tag == Single) (result ??= []).Add(new AddressMatch(token.Start, token.Length));
            tag = predecessors[i * States + tag];
        }
        if (result is null) return [];
        result.Reverse();
        return result;
    }

    [GeneratedRegex(@"[A-Za-zА-Яа-яЁё]+|[0-9]+|[\uD800-\uDBFF][\uDC00-\uDFFF]|[^\s]",
        RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    private readonly record struct Token(int Start, int Length, byte Shape, byte Casing)
    {
        public bool IsNumber => Shape is > Punctuation and < FirstLetterShape;
    }
}

/// <summary>A detected postal address interval measured in UTF-16 units.</summary>
public readonly record struct AddressMatch(int Start, int Length);
