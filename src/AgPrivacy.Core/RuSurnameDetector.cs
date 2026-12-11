using System.Buffers.Binary;
using System.Security.Cryptography;
using static AgPrivacy.RuSurnameFeatures;

namespace AgPrivacy;

/// <summary>Optional stateless PERSON expert. Existing detector spans always take precedence.</summary>
public sealed class RuSurnameDetector : IPersonDetector
{
    private readonly IPersonDetector? primary;
    private readonly float[] weights;
    private readonly float threshold;
    public string Version { get; }

    /// <summary>Load the fixed-size learned model. No lexicon or conversation is shared with callers.</summary>
    public RuSurnameDetector(ReadOnlySpan<byte> model, IPersonDetector? primary = null)
    {
        if (model.Length != 12 + Size * 4 || !model.StartsWith("AGSURN01"u8))
            throw new ArgumentException("Invalid AGSURN01 model.", nameof(model));
        threshold = ReadWeight(model[8..]);
        weights = new float[Size];
        for (int i = 0; i < Size; i++)
            weights[i] = ReadWeight(model[(12 + 4 * i)..]);
        this.primary = primary;
        Version = $"AG-RuSurname/{Convert.ToHexStringLower(SHA256.HashData(model))}/{primary?.Version}";
    }

    /// <summary>Refuse invalid parameters before the first prediction.</summary>
    private static float ReadWeight(ReadOnlySpan<byte> bytes)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
        if (!float.IsFinite(value)) throw new ArgumentException("Non-finite AGSURN01 weight.");
        return value;
    }

    /// <summary>One independent text. Repeated helper calls cannot advance a conversation.</summary>
    public IReadOnlyList<EntitySpan> Find(string text) => Detect(text, null);

    /// <summary>Create one private session for a single ordered conversation.</summary>
    public RuSurnameDialogue OpenDialogue(bool onlyRemembered = false)
    {
        if (primary == null) throw new InvalidOperationException("Dialogue memory requires a primary PERSON detector.");
        return new(this, onlyRemembered);
    }

    /// <summary>Use the previous turn state first, then admit anchors for future calls only.</summary>
    internal IReadOnlyList<EntitySpan> Detect(string text, RuSurnameDialogue? memory)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = Scan(text);
        var original = primary?.Find(text) ?? [];
        var result = new List<EntitySpan>(original);
        if (memory != null) CompletePatronymics(text, tokens, result);
        int primaryCount = result.Count;
        var features = new List<int>(160);
        var anchors = new List<int>();
        for (int i = 0; i < tokens.Count; i++)
        {
            Token t = tokens[i];
            if (!t.Candidate || ObjectContext(tokens, i)) continue;
            if (memory != null && IsAnchor(text, tokens, i, original)) anchors.Add(i);
            if (Intersects(result, primaryCount, t)) continue;
            bool known = memory != null && memory.Contains(Stem(t.Word));
            if (!known && memory?.OnlyRemembered == true) continue;
            Encode(tokens, i, features);
            double score = 0;
            foreach (int feature in features) score += weights[feature];
            if (score >= threshold || (known && (t.Style != 0 || score >= -3)))
                result.Add(new EntitySpan(t.Start, t.Word.Length, "PERSON"));
        }
        memory?.Advance(tokens, anchors);
        if (result.Count > original.Count) result.Sort((a,b) => a.Start.CompareTo(b.Start));
        return result;
    }

    /// <summary>Do not split or shrink a decision from the primary detector.</summary>
    private static bool Intersects(List<EntitySpan> spans, int count, Token t)
    {
        for (int i = 0; i < count; i++)
        {
            var span = spans[i];
            if (span.Start < t.End && t.Start < span.Start + span.Length) return true;
        }
        return false;
    }

    /// <summary>Recognize a contiguous patronymic after a given name, never across sentences.</summary>
    private static bool PatronymicAfter(string text, List<Token> tokens, int given)
    {
        if (given + 1 >= tokens.Count) return false;
        Token next = tokens[given + 1];
        int end = tokens[given].End;
        return next.Candidate && next.Style != 0 && next.Word.Length >= 5 &&
            next.Word.AsSpan()[^3..] is "вич" or "вна" or "чна" &&
            text.AsSpan(end, next.Start - end).Trim(' ').IsEmpty;
    }

    /// <summary>Extend a confirmed surname and given name only when the primary stopped before a patronymic.</summary>
    private static void CompletePatronymics(string text, List<Token> tokens, List<EntitySpan> spans)
    {
        if (spans.Count == 0) return;
        for (int i = 1; i + 1 < tokens.Count; i++)
        {
            if (!PatronymicAfter(text, tokens, i) || tokens[i].Style == 0 ||
                !LowercasePersonNames.RussianWords.Names.Contains(tokens[i].Word)) continue;
            var first = tokens[i-1];
            if (!first.Candidate || ObjectContext(tokens, i-1) || !IsAnchor(text, tokens, i-1, spans)) continue;
            var last = tokens[i+1];
            for (int j = 0; j < spans.Count; j++)
            {
                var hit = spans[j];
                if (hit.Type != "PERSON" || hit.Start != first.Start || hit.Start + hit.Length != tokens[i].End) continue;
                if (!Intersects(spans, spans.Count, last)) spans[j] = hit with { Length = last.End - first.Start };
                break;
            }
        }
    }

    /// <summary>Only PERSON spans containing two adjacent title-case words may seed memory.</summary>
    private static bool IsAnchor(string text, List<Token> tokens, int i, IReadOnlyList<EntitySpan> original)
    {
        Token t = tokens[i];
        if (t.Style == 0 || original.Count == 0) return false;
        string stem = Stem(t.Word);
        if (stem.AsSpan()[^2..] is not ("ов" or "ев" or "ин" or "ын" or "ск" or "цк" or "ко" or "ук" or "як" or "ян" or "зе" or "ли"))
            return false;
        for (int j = i - 1; j <= i + 1; j += 2)
        {
            if (j < 0 || j >= tokens.Count || !tokens[j].Candidate || tokens[j].Style == 0) continue;
            var first = tokens[Math.Min(i,j)];
            var last = tokens[Math.Max(i,j)];
            if (!text.AsSpan(first.End, last.Start - first.End).Trim(' ').IsEmpty) continue;
            // Do not admit two arbitrary title-case words merely because a span was too wide.
            bool patronymic = j == i + 1 && PatronymicAfter(text, tokens, j);
            if (!patronymic && !LowercasePersonNames.RussianWords.Names.Contains(tokens[j].Word)) continue;
            foreach (var span in original)
            {
                if (span.Type == "PERSON" && span.Start <= first.Start && span.Start + span.Length >= last.End)
                    return true;
            }
        }
        return false;
    }

    /// <summary>Block explicit non-person labels even after a matching surname in another turn.</summary>
    private static bool ObjectContext(List<Token> tokens, int i) => i > 0 &&
        tokens[i-1].Word is "город" or "городе" or "города" or "проект" or "модуль" or "сервис"
            or "слово" or "слове" or "файл" or "сервер" or "станция" or "станции" or "магазин" or "улица";
}
