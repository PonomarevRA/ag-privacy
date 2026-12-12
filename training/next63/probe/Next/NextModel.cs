using System.IO.Compression;
using System.Buffers.Binary;

namespace AgPrivacy.Next;

/// <summary>Read signed 8- or 16-bit coefficients directly. Each 256-value block has one scale.</summary>
internal sealed class PackedWeights
{
    private readonly byte[] values;
    private readonly float[] scales;
    private readonly int mask;
    private readonly bool wide;

    /// <summary>Validate all lengths and scales before accepting a model.</summary>
    internal PackedWeights(BinaryReader reader, bool small = false)
    {
        int count = reader.ReadInt32();
        int bits = reader.ReadInt32();
        if (count != SpanModel.Size && !(small && count is 16384 or 65536)) throw new InvalidDataException();
        if (bits is not (8 or 16)) throw new InvalidDataException();
        wide = bits == 16;
        mask = count - 1;
        scales = new float[count / 256];
        for (int i = 0; i < scales.Length; i++)
        {
            float value = reader.ReadSingle();
            if (!float.IsFinite(value) || value <= 0 || value > 100) throw new InvalidDataException();
            scales[i] = value;
        }
        values = new byte[count * (bits / 8)];
        reader.BaseStream.ReadExactly(values);
    }

    /// <summary>Fold hashes for the smaller distilled heads, as in the training matrix.</summary>
    public float this[int hash]
    {
        get
        {
            int id = hash & mask;
            int value = wide ? BinaryPrimitives.ReadInt16LittleEndian(values.AsSpan(2 * id)) : (sbyte)values[id];
            return value * scales[id >> 8];
        }
    }
}

/// <summary>Load a bounded, versioned model with a shared Logs/News base and packed rankers.</summary>
internal static class NextModel
{
    /// <summary>Read exactly one expected block, rejecting a corrupt length before allocating memory.</summary>
    private static byte[] Block(BinaryReader reader, int size)
    {
        if (reader.ReadInt32() != size) throw new InvalidDataException("Invalid block length.");
        byte[] data = new byte[size];
        reader.BaseStream.ReadExactly(data);
        return data;
    }

    /// <summary>Reuse the original paired evaluator's format and compatibility checks at startup.</summary>
    internal static IPersonDetector Load(Stream input)
    {
        using var stream = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual("AGNANO01"u8)) throw new InvalidDataException();
        double cutoff = reader.ReadDouble();
        if (!double.IsFinite(cutoff)) throw new InvalidDataException();
        byte[] left = Block(reader, 770532);
        byte[] right = left.ToArray();
        int start = checked(32 + BinaryPrimitives.ReadInt32LittleEndian(left.AsSpan(12)));
        Block(reader, 65676).CopyTo(right, start);
        var pair = new SharedPair(left, right);
        // Only the two routing votes are used. Both branches share the same underlying BIO model.
        var trees = new PersonTreeRouter(pair.Parent, pair.Parent, Block(reader, 43848));
        var linear = new PersonBranchRouter(pair.Parent, pair.Parent, Block(reader, 572));
        var main = new PackedWeights(reader);
        var ranker = new SplitRanker(new PackedWeights(reader), new PackedWeights(reader));
        var extra = new PackedWeights(reader, true);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return new FullNameHead(new FastSpan(trees, linear, main, pair, ranker), extra, cutoff);
    }
}
