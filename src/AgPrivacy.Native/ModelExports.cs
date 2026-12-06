using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AgPrivacy.Native;

/// <summary>Versioned C ABI for stateful, in-process use of the offline text models.</summary>
public static unsafe class ModelExports
{
    internal const int Ok = 0;
    internal const int BufferTooSmall = 1;
    internal const int InvalidArgument = -1;
    internal const int InvalidWeights = -2;
    internal const int Closed = -3;
    internal const int InferenceFailed = -4;
    private static readonly ConcurrentDictionary<ulong, LocalModels> Models = new();
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static long lastHandle;

    /// <summary>Return the ABI version required by the language adapters.</summary>
    [UnmanagedCallersOnly(EntryPoint = "ag_model_abi_version", CallConvs = [typeof(CallConvCdecl)])]
    public static uint AbiVersion() => 1;

    /// <summary>Copy and validate weights before publishing a new opaque handle.</summary>
    [UnmanagedCallersOnly(EntryPoint = "ag_model_open", CallConvs = [typeof(CallConvCdecl)])]
    public static int Open(byte* person, nuint personLength, byte* address, nuint addressLength, ulong* handle)
    {
        if (handle == null)
            return InvalidArgument;

        *handle = 0;
        if (!ValidRange(person, personLength, PilotSpanSelection.MaximumFileBytes) ||
            !ValidRange(address, addressLength, RuAddressModel.ModelBytes) ||
            (personLength == 0 && addressLength == 0))
            return InvalidArgument;

        try
        {
            LocalModels models = LocalModels.Load(new ReadOnlySpan<byte>(person, (int)personLength),
                new ReadOnlySpan<byte>(address, (int)addressLength));
            ulong id = unchecked((ulong)Interlocked.Increment(ref lastHandle));
            if (id == 0 || !Models.TryAdd(id, models))
                return InferenceFailed;

            *handle = id;
            return Ok;
        }
        catch (ArgumentException)
        {
            return InvalidWeights;
        }
        catch
        {
            return InferenceFailed;
        }
    }

    /// <summary>Detect ranges and report whether caller-owned storage contains a usable response.</summary>
    [UnmanagedCallersOnly(EntryPoint = "ag_model_detect", CallConvs = [typeof(CallConvCdecl)])]
    public static int Detect(ulong handle, byte* input, nuint inputLength, ModelSpan* output, nuint capacity,
        nuint* count)
    {
        if (count == null)
            return InvalidArgument;

        *count = 0;
        if (!ValidRange(input, inputLength, PrivacyLimits.InputBytes) || capacity > int.MaxValue ||
            (output == null && capacity != 0))
            return InvalidArgument;

        try
        {
            // The retrieved reference remains valid if another caller closes this handle.
            if (!Models.TryGetValue(handle, out LocalModels? models))
                return Closed;

            string text = StrictUtf8.GetString(new ReadOnlySpan<byte>(input, (int)inputLength));
            LocalModelMatches matches = models.Detect(text);
            int required = checked(matches.People.Count + matches.Addresses.Count);
            if (capacity < (nuint)required)
            {
                *count = (nuint)required;
                return BufferTooSmall;
            }

            if (required != 0)
                WriteMatches(text, inputLength, matches, new Span<ModelSpan>(output, required));

            *count = (nuint)required;
            return Ok;
        }
        catch (DecoderFallbackException)
        {
            return InvalidArgument;
        }
        catch
        {
            return InferenceFailed;
        }
    }

    /// <summary>Release the model handle. A zero or previously closed handle is harmless.</summary>
    [UnmanagedCallersOnly(EntryPoint = "ag_model_close", CallConvs = [typeof(CallConvCdecl)])]
    public static void Close(ulong handle) => Models.TryRemove(handle, out _);

    /// <summary>Check lengths while leaving pointer validity to the native caller.</summary>
    private static bool ValidRange(byte* pointer, nuint length, int maximum) =>
        length <= (nuint)maximum && (length == 0 || pointer != null);

    /// <summary>Use byte coordinates directly for ASCII and map Unicode coordinates once per response.</summary>
    private static void WriteMatches(string text, nuint inputLength, LocalModelMatches matches,
        Span<ModelSpan> output)
    {
        if ((nuint)text.Length == inputLength)
        {
            Fill(matches, output, []);
            return;
        }

        int[]? rented = null;
        int count = text.Length + 1;
        Span<int> offsets = count <= 512
            ? stackalloc int[count]
            : (rented = ArrayPool<int>.Shared.Rent(count)).AsSpan(0, count);
        try
        {
            int bytes = 0;
            for (int index = 0; index < text.Length; index++)
            {
                offsets[index] = bytes;
                char letter = text[index];
                if (char.IsHighSurrogate(letter))
                {
                    // An interval that splits a scalar must fail instead of silently changing the boundary.
                    offsets[++index] = -1;
                    bytes += 4;
                }
                else
                {
                    bytes += letter <= 0x7f ? 1 : letter <= 0x7ff ? 2 : 3;
                }
            }

            offsets[text.Length] = bytes;
            Fill(matches, output, offsets);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<int>.Shared.Return(rented);
        }
    }

    /// <summary>Keep the detector order and category-specific hypotheses.</summary>
    private static void Fill(LocalModelMatches matches, Span<ModelSpan> output, ReadOnlySpan<int> offsets)
    {
        int index = 0;
        foreach (EntitySpan hit in matches.People)
            output[index++] = ToNativeSpan(1, hit.Start, hit.Length, offsets);
        foreach (AddressMatch hit in matches.Addresses)
            output[index++] = ToNativeSpan(2, hit.Start, hit.Length, offsets);
    }

    /// <summary>Translate a half-open UTF-16 interval to bytes and validate scalar alignment.</summary>
    private static ModelSpan ToNativeSpan(uint kind, int start, int length, ReadOnlySpan<int> offsets)
    {
        int end = start + length;
        if (!offsets.IsEmpty)
        {
            start = offsets[start];
            end = offsets[end];
        }

        if (start < 0 || end <= start)
            throw new InvalidOperationException("Model interval splits a Unicode scalar.");

        return new ModelSpan(kind, (uint)start, (uint)end);
    }
}

/// <summary>Blittable interval returned to C callers.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct ModelSpan(uint kind, uint start, uint end)
{
    public readonly uint Kind = kind;
    public readonly uint Start = start;
    public readonly uint End = end;
}
