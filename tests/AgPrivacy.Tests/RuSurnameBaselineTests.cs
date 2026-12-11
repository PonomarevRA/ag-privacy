using System.Security.Cryptography;
using System.Text.Json;
using AgPrivacy;
using Xunit;

namespace AgPrivacy.Tests;

/// <summary>Pin the reference artifact separately from the mutable training and evaluation inputs.</summary>
public sealed class RuSurnameBaselineTests
{
    private const string ExpectedSha = "f6ce5294fc9a09069f376056b8fe14ae8419f90e6b1fac333df5d9f6fac64f1c";

    /// <summary>Resolve the optional weight file and its manifest from the source checkout.</summary>
    private static string ModelPath(string name, [System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "../../models", name);

    /// <summary>A model swap requires a deliberate update to both the identity and the reference measurements.</summary>
    [Fact]
    public void WeightsMatchTheSelectedSpeechCheckpoint()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(ModelPath("AG-RuSurname.baseline.json")));
        var reference = doc.RootElement.GetProperty("model");
        var weights = File.ReadAllBytes(ModelPath("AG-RuSurname.bin"));
        Assert.Equal(ExpectedSha, reference.GetProperty("sha256").GetString());
        Assert.Equal(ExpectedSha, Convert.ToHexStringLower(SHA256.HashData(weights)));
        Assert.Equal(weights.Length, reference.GetProperty("bytes").GetInt32());
        Assert.Equal(reference.GetProperty("threshold").GetSingle(),
            System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(weights.AsSpan(8)));
        Assert.Contains(ExpectedSha, new RuSurnameDetector(weights).Version);
    }

    /// <summary>Keep full coverage distinct from exact boundaries and pin the conservative dialogue profile.</summary>
    [Fact]
    public void DialogueReferenceRequiresHistoryAndCountsExactBoundariesSeparately()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(ModelPath("AG-RuSurname.baseline.json")));
        var root = doc.RootElement;
        string mode = root.GetProperty("primaryDialogueProfile").GetString()!;
        Assert.Equal("anchored", mode);
        var selected = root.GetProperty("profiles").GetProperty(mode);
        Assert.True(selected.GetProperty("onlyRemembered").GetBoolean());
        var panels = selected.GetProperty("panels");
        var repeated = panels.GetProperty("dialog");
        Assert.Equal(432, repeated.GetProperty("gold").GetInt32());
        Assert.Equal(432, repeated.GetProperty("full").GetInt32());
        Assert.Equal(209, repeated.GetProperty("exact").GetInt32());
        Assert.Equal(70, panels.GetProperty("after_fi").GetProperty("full").GetInt32());
        Assert.Equal(0, panels.GetProperty("trap").GetProperty("new_false").GetInt32());
    }
}
