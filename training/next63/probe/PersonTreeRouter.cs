using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace AgPrivacy;

/// <summary>Routes each text to one local PERSON expert using additive AGROUTE2 trees.</summary>
public sealed class PersonTreeRouter : IPersonDetector
{
    private const int HeaderBytes = 24;
    private const int NodeBytes = 20;
    private const int MaxTrees = 128;
    private const int MaxNodes = 255;
    private readonly IPersonDetector logs;
    private readonly IPersonDetector news;
    private readonly double intercept;
    private readonly Node[][] trees;

    private readonly record struct Node(int Feature, int Left, int Right, double Value);

    public string Version { get; }

    /// <summary>Checks the binary model and every branch before accepting any input text.</summary>
    public PersonTreeRouter(IPersonDetector logs, IPersonDetector news, ReadOnlySpan<byte> weights)
    {
        this.logs = logs ?? throw new ArgumentNullException(nameof(logs));
        this.news = news ?? throw new ArgumentNullException(nameof(news));
        if (weights.Length < HeaderBytes || !weights.StartsWith("AGROUTE2"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(weights[8..]) != RoutingFeatures.Count)
            throw new ArgumentException("Invalid AGROUTE2 header.", nameof(weights));

        int count = BinaryPrimitives.ReadInt32LittleEndian(weights[12..]);
        intercept = BinaryPrimitives.ReadDoubleLittleEndian(weights[16..]);
        if (count is < 1 or > MaxTrees || !double.IsFinite(intercept))
            throw new ArgumentException("Invalid AGROUTE2 tree count or intercept.", nameof(weights));

        trees = new Node[count][];
        weights = weights[HeaderBytes..];
        for (int i = 0; i < count; i++)
            trees[i] = ReadTree(ref weights);
        if (!weights.IsEmpty)
            throw new ArgumentException("Unexpected bytes following AGROUTE2 trees.", nameof(weights));
        Version = $"AGROUTE2/{logs.Version}/{news.Version}";
    }

    /// <summary>Consumes one little-endian tree with local child indices and a root at index zero.</summary>
    private static Node[] ReadTree(ref ReadOnlySpan<byte> weights)
    {
        if (weights.Length < sizeof(int))
            throw new ArgumentException("Missing AGROUTE2 tree length.", nameof(weights));
        int count = BinaryPrimitives.ReadInt32LittleEndian(weights);
        weights = weights[sizeof(int)..];
        if (count is < 1 or > MaxNodes || weights.Length < count * NodeBytes)
            throw new ArgumentException("Invalid AGROUTE2 tree length.", nameof(weights));

        var nodes = new Node[count];
        for (int i = 0; i < count; i++)
        {
            int feature = BinaryPrimitives.ReadInt32LittleEndian(weights);
            int left = BinaryPrimitives.ReadInt32LittleEndian(weights[4..]);
            int right = BinaryPrimitives.ReadInt32LittleEndian(weights[8..]);
            double value = BinaryPrimitives.ReadDoubleLittleEndian(weights[12..]);
            bool leaf = feature == -1 && left == -1 && right == -1;
            bool split = feature is >= 0 and < RoutingFeatures.Count &&
                left >= 0 && left < count && right >= 0 && right < count && left != right;
            if (!double.IsFinite(value) || !(leaf || split))
                throw new ArgumentException("Invalid AGROUTE2 node.", nameof(weights));
            nodes[i] = new Node(feature, left, right, value);
            weights = weights[NodeBytes..];
        }
        ValidateTopology(nodes);
        return nodes;
    }

    /// <summary>Checks reachability and unique parentage independently of the serialized node order.</summary>
    private static void ValidateTopology(Node[] nodes)
    {
        Span<bool> seen = stackalloc bool[nodes.Length];
        Span<int> queue = stackalloc int[nodes.Length];
        seen.Clear();
        seen[0] = true;
        queue[0] = 0;
        int count = 1;
        for (int cursor = 0; cursor < count; cursor++)
        {
            ref readonly Node node = ref nodes[queue[cursor]];
            if (node.Feature == -1)
                continue;
            // Each distinct child enters the queue once. A repeated visit is a cycle or a shared subtree.
            if (seen[node.Left] || seen[node.Right])
                throw new ArgumentException("Repeated AGROUTE2 child.");
            seen[node.Left] = seen[node.Right] = true;
            queue[count++] = node.Left;
            queue[count++] = node.Right;
        }
        if (count != nodes.Length)
            throw new ArgumentException("Unreachable AGROUTE2 nodes.");
    }

    /// <summary>Accumulates the logit in double precision, matching sklearn's float32 feature comparison.</summary>
    public bool UseLogs(string text)
    {
        Span<double> features = stackalloc double[RoutingFeatures.Count];
        RoutingFeatures.Extract(text, features);
        return UseFeatures(features);
    }

    /// <summary>Reuse the same feature vector for both routing votes in the paired expert.</summary>
    internal bool UseFeatures(ReadOnlySpan<double> features)
    {
        double score = intercept;
        foreach (Node[] tree in trees)
        {
            ref readonly Node node = ref tree[0];
            while (node.Feature >= 0)
            {
                int child = (float)features[node.Feature] <= node.Value ? node.Left : node.Right;
                node = ref tree[child];
            }
            score += node.Value;
        }
        if (!double.IsFinite(score))
            throw new ArithmeticException("Non-finite AGROUTE2 score.");
        return score >= 0;
    }

    /// <summary>Returns the selected expert's UTF-16 spans and metadata without merging predictions.</summary>
    public IReadOnlyList<EntitySpan> Find(string text) => (UseLogs(text) ? logs : news).Find(text);
}
