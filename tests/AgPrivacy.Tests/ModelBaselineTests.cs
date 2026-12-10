using System.Security.Cryptography;
using Xunit;

namespace AgPrivacy.Tests;

public sealed class ModelBaselineTests
{
    /// <summary>Check the released detector identity used in subsequent quality comparisons.</summary>
    [Fact]
    public void BundledPersonModelMatchesTheFrozenBaseline()
    {
        using var model = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "person-fi-fio-v2.bin"));
        string digest = Convert.ToHexStringLower(SHA256.HashData(model));
        Assert.Equal("1198c79b828b00c5fa6685ee0090f6f6fcaaf7225aecab961cbf5c0cf07114de", digest);
    }

    /// <summary>Verify the wire digest for both the stack and rented HMAC input buffers.</summary>
    [Theory]
    [InlineData(false, "0ea05d8272529ddd62285ed18b8e36dc6ad71dff0d6d7fba31361ce9e71722cd")]
    [InlineData(true, "4eecdcc14a076f62227ea161e7f3ed433ae78d5d36b7af2b0af98c79043f845c")]
    public void AliasesRetainTheLengthPrefixedUtf8Digest(bool largeFrame, string expected)
    {
        string value = largeFrame ? new string('Ж', 600) : "synthetic-token-ёж";
        using var aliases = new Pseudonymizer(new byte[32], "baseline-release");

        Assert.Equal($"[REDACTED:v1:{expected}]", aliases.Replace("SECRET", value));
    }
}
