using System.Security.Cryptography;
using System.Runtime.InteropServices;
using static AgPrivacy.RuSurnameFeatures;

namespace AgPrivacy;

/// <summary>One ordered chat. Holds at most 32 keyed fingerprints, never previous messages or names.</summary>
public sealed class RuSurnameDialogue : IDisposable
{
    private readonly RuSurnameDetector detector;
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly (Guid Id, long Turn)[] entries = new (Guid, long)[32];
    private readonly object gate = new();
    private int next;
    private long turn;
    private bool disposed;

    internal bool OnlyRemembered { get; }

    internal RuSurnameDialogue(RuSurnameDetector detector, bool onlyRemembered)
    {
        this.detector = detector;
        OnlyRemembered = onlyRemembered;
    }

    /// <summary>Call once for each complete turn, in order. Never share a session between users.</summary>
    public IReadOnlyList<EntitySpan> FindTurn(string text)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return detector.Detect(text, this);
        }
    }

    /// <summary>Mask a single turn through the normal heuristic pipeline. This never certifies safe disclosure.</summary>
    public PrivacyResult MaskTurnForDisplay(string text, PrivacyPolicy policy, Pseudonymizer aliases)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(aliases);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var view = new TurnView(this, text);
            return new PrivacyEngine(policy, aliases, view).SanitizeText(text, heuristic: true);
        }
    }

    /// <summary>Advance only for the whole turn. Internal probes are stateless and cannot pollute the history.</summary>
    private sealed class TurnView(RuSurnameDialogue session, string input) : IPersonDetector
    {
        private IReadOnlyList<EntitySpan>? cached;
        public string Version => session.detector.Version;
        public IReadOnlyList<EntitySpan> Find(string text) => ReferenceEquals(input, text)
            ? cached ??= session.FindTurn(text) : session.detector.Find(text);
    }

    /// <summary>Use a random session key to avoid joinable or dictionary-searchable unkeyed hashes.</summary>
    private Guid Fingerprint(string stem)
    {
        Span<byte> digest = stackalloc byte[32];
        HMACSHA256.HashData(key, MemoryMarshal.AsBytes(stem.AsSpan()), digest);
        return new Guid(digest[..16]);
    }

    /// <summary>Only an explicit anchor from one of the last eight calls counts.</summary>
    internal bool Contains(string stem)
    {
        if (turn == 0) return false;
        Guid id = Fingerprint(stem);
        foreach (var item in entries)
            if (item.Turn > 0 && turn - item.Turn < 8 && item.Id == id) return true;
        return false;
    }

    /// <summary>Expire old entries. A predicted singleton cannot renew its own lifetime.</summary>
    internal void Advance(List<Token> words, List<int> anchors)
    {
        turn++;
        for (int i = 0; i < entries.Length; i++)
            if (turn - entries[i].Turn >= 8) entries[i] = default;
        foreach (int index in anchors)
        {
            entries[next] = (Fingerprint(Stem(words[index].Word)), turn);
            next = (next + 1) % entries.Length;
        }
    }

    /// <summary>Forget prior turns and rotate the session key.</summary>
    public void Reset()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Array.Clear(entries);
            RandomNumberGenerator.Fill(key);
            turn = next = 0;
        }
    }

    /// <summary>Erase all conversation state and prevent subsequent use.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            Array.Clear(entries);
            CryptographicOperations.ZeroMemory(key);
            disposed = true;
        }
    }
}
