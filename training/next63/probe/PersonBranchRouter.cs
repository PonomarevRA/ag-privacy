using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace AgPrivacy;

/// <summary>Chooses one local PERSON expert per text using a learned linear score.</summary>
public sealed class PersonBranchRouter : IPersonDetector
{
    private readonly IPersonDetector logs;
    private readonly IPersonDetector news;
    private readonly double intercept;
    private readonly double[] coefficients;

    public string Version { get; }

    /// <summary>Loads AGROUTE1 with little-endian feature count, intercept and feature coefficients.</summary>
    public PersonBranchRouter(IPersonDetector logs, IPersonDetector news, ReadOnlySpan<byte> weights)
    {
        this.logs = logs ?? throw new ArgumentNullException(nameof(logs));
        this.news = news ?? throw new ArgumentNullException(nameof(news));
        const int headerBytes = 12;
        const int expectedBytes = headerBytes + (1 + RoutingFeatures.Count) * sizeof(double);
        if (weights.Length != expectedBytes || !weights.StartsWith("AGROUTE1"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(weights[8..]) != RoutingFeatures.Count)
            throw new ArgumentException("Invalid AGROUTE1 header or length.", nameof(weights));

        intercept = ReadFinite(weights[headerBytes..]);
        coefficients = new double[RoutingFeatures.Count];
        for (int i = 0; i < coefficients.Length; i++)
            coefficients[i] = ReadFinite(weights[(headerBytes + (i + 1) * sizeof(double))..]);
        Version = $"AGROUTE1/{logs.Version}/{news.Version}";
    }

    /// <summary>Rejects invalid model parameters before any text is processed.</summary>
    private static double ReadFinite(ReadOnlySpan<byte> weights)
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(weights);
        if (!double.IsFinite(value))
            throw new ArgumentException("Non-finite AGROUTE1 parameter.", nameof(weights));
        return value;
    }

    /// <summary>Computes the log odds from the text shape. Ties go to the log expert.</summary>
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
        for (int i = 0; i < coefficients.Length; i++)
            score += coefficients[i] * features[i];
        if (!double.IsFinite(score))
            throw new ArithmeticException("Non-finite AGROUTE1 score.");
        return score >= 0;
    }

    /// <summary>Preserves the selected expert's original UTF-16 offsets and metadata.</summary>
    public IReadOnlyList<EntitySpan> Find(string text) => (UseLogs(text) ? logs : news).Find(text);
}
