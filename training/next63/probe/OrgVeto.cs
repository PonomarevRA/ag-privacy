using System.Text.Json;

namespace AgPrivacy;

/// <summary>Shared character architecture with independent weights for each binary classifier.</summary>
internal sealed class OrgVeto
{
    private const int Width = 4;
    private const int Filters = 40;
    internal const int Limit = 18;
    private const string Alphabet = "_^$-абвгдежзийклмнопрстуфхцчшщъыьэюя";
    private readonly float[] kernel = new float[Width * Alphabet.Length * Filters];
    private readonly float[] head = new float[2 * Filters];
    private readonly float bias;
    private readonly double threshold;

    /// <summary>Check dimensions before packing the learned weights in NumPy row order.</summary>
    internal OrgVeto(JsonElement spec)
    {
        JsonElement layers = spec.GetProperty("kernel");
        if (layers.GetArrayLength() != Width) throw new InvalidDataException("Invalid layer count");
        int stride = Alphabet.Length * Filters;
        for (int i = 0; i < Width; i++)
            CopyRows(layers[i], kernel.AsSpan(i * stride, stride));
        CopyRows(spec.GetProperty("head"), head);
        bias = spec.GetProperty("bias").GetSingle();
        threshold = spec.GetProperty("threshold").GetDouble();
        if (!float.IsFinite(bias) || !double.IsFinite(threshold))
            throw new InvalidDataException("Nonfinite CNN intercept or threshold");
    }

    /// <summary>Accept exactly one finite number per filter and row.</summary>
    private static void CopyRows(JsonElement matrix, Span<float> destination)
    {
        if (matrix.GetArrayLength() != destination.Length / Filters)
            throw new InvalidDataException("Invalid row count");
        int index = 0;
        foreach (var row in matrix.EnumerateArray())
        {
            if (row.GetArrayLength() != Filters) throw new InvalidDataException("Invalid filter count");
            foreach (var number in row.EnumerateArray())
            {
                float value = number.GetSingle();
                if (!float.IsFinite(value)) throw new InvalidDataException("Nonfinite CNN coefficient");
                destination[index++] = value;
            }
        }
    }

    /// <summary>Unsupported values never trigger a decision. Context offsets use raw logit units.</summary>
    internal bool TryClassify(string left, string right, out bool veto, double offset = 0)
    {
        veto = false;
        if (!TryScore(left, right, out double score)) return false;
        veto = score + offset >= threshold;
        return true;
    }

    /// <summary>Expose raw evidence to the learned controller, without applying schema offsets.</summary>
    internal bool TryScore(string left, string right, out double score)
    {
        score = 0;
        Span<int> first = stackalloc int[Limit + 2 * Width];
        Span<int> second = stackalloc int[Limit + 2 * Width];
        if (!Encode(left, first) || !Encode(right, second)) return false;
        score = Score(first, 0) + Score(second, Filters) + bias;
        return true;
    }

    /// <summary>Mirror cnn54.encode with explicit boundary markers and zero padding.</summary>
    private static bool Encode(string word, Span<int> codes)
    {
        if (word.Length is 0 or > Limit) return false;
        codes.Clear();
        codes[Width - 1] = 1;
        for (int i = 0; i < word.Length; i++)
        {
            int code = Alphabet.IndexOf(word[i] == '‑' ? '-' : word[i]);
            if (code < 3) return false;
            codes[Width + i] = code;
        }
        codes[Width + word.Length] = 2;
        return true;
    }

    /// <summary>Convolve every padded window, apply ReLU by pooling against zero, then project by word position.</summary>
    private float Score(ReadOnlySpan<int> codes, int offset)
    {
        Span<float> max = stackalloc float[Filters];
        max.Clear();
        int stride = Alphabet.Length * Filters;
        for (int i = 0; i <= codes.Length - Width; i++)
        {
            int a = codes[i] * Filters;
            int b = codes[i + 1] * Filters + stride;
            int c = codes[i + 2] * Filters + 2 * stride;
            int d = codes[i + 3] * Filters + 3 * stride;
            for (int j = 0; j < Filters; j++)
            {
                float activation = kernel[a+j] + kernel[b+j] + kernel[c+j] + kernel[d+j];
                max[j] = MathF.Max(max[j], activation);
            }
        }
        float score = 0;
        for (int j = 0; j < Filters; j++) score += max[j] * head[offset+j];
        return score;
    }
}
