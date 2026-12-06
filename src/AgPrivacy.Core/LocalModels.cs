namespace AgPrivacy;

/// <summary>An immutable set of one or both offline text detectors.</summary>
public sealed class LocalModels
{
    private readonly IPersonDetector? person;
    private readonly RuAddressModel? address;

    private LocalModels(IPersonDetector? person, RuAddressModel? address)
    {
        this.person = person;
        this.address = address;
    }

    /// <summary>Load supplied weight bytes. An empty span leaves that detector unloaded.</summary>
    public static LocalModels Load(ReadOnlySpan<byte> personWeights, ReadOnlySpan<byte> addressWeights)
    {
        if (personWeights.IsEmpty && addressWeights.IsEmpty)
            throw new ArgumentException("At least one model is required.");

        return new LocalModels(
            personWeights.IsEmpty ? null : PilotSpanSelection.Load(personWeights),
            addressWeights.IsEmpty ? null : RuAddressModel.Load(addressWeights));
    }

    /// <summary>Return each detector's original hypotheses as separate UTF-16 lists.</summary>
    public LocalModelMatches Detect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new LocalModelMatches(person?.Find(text) ?? [], address?.Find(text) ?? []);
    }
}

/// <summary>Model-specific hypotheses. Intervals from different detectors may overlap.</summary>
public readonly record struct LocalModelMatches(
    IReadOnlyList<EntitySpan> People,
    IReadOnlyList<AddressMatch> Addresses);
