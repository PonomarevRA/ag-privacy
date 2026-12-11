# AG-RuSurname and Fast v3

[Русский](ru-surname.md) · [Baseline manifest](../models/AG-RuSurname.baseline.json) · [Detector comparison](surname-comparison.md)

This optional local detector finds individual Russian surnames, including inflected references in later turns. The evaluated pipeline uses two Fast v3 experts, Russian and English span rankers, and AG-RuSurname. Library defaults and strict masking are unchanged.

## Run the synthetic example

Use the .NET 10 SDK from the repository root.

```sh
cd tools/AgPrivacy.SpanFast
dotnet build SpanFast.csproj -c Release
python3 verify_surname.py
echo '["Сегодня звонил Иванов Илья Сергеевич.","Что хотел Иванов?","Перезвони Иванову завтра."]' | dotnet bin/Release/net10.0/SpanFast.dll surname dialogue
```

The output is `[[[15,36]],[[4,16]],[[10,17]]]`. Offsets are zero-based UTF-16 units with exclusive ends. The second span also covers a preceding verb, a known boundary error. The third covers just the inflected surname.

Each input line in `dialogue` is a JSON array of strings for a single conversation. A new line starts a new session. The `wide` profile also detects previously unseen surnames. For independent records use `text`, one JSON string per line. Output consists of PERSON intervals only. Exit code 2 means the input was rejected. An empty prediction does not guarantee that the input is safe to disclose.

## Library integration

```csharp
using AgPrivacy;

var expert = new RuSurnameDetector(File.ReadAllBytes("models/AG-RuSurname.bin"), primary);
using var chat = expert.OpenDialogue(onlyRemembered: true);
foreach (string turn in turns)
{
    PrivacyResult result = chat.MaskTurnForDisplay(turn, policy, aliases);
    if (!result.Allowed || result.Text is null) throw new InvalidOperationException();
    ShowMaskedText(result.Text);
}
```

Supply an IPersonDetector as primary, a PrivacyPolicy and a Pseudonymizer. For offsets call FindTurn instead of MaskTurnForDisplay, once per turn and in order. The latter uses heuristic masking and leaves SafeForAgent false. Existing primary spans are retained. The API default for onlyRemembered is false. Use true explicitly to limit additional singletons to previously confirmed surnames. Each chat retains up to 32 keyed fingerprints for eight turns. It never keeps messages. Reset rotates the key. Dispose clears the state. Never share a session between conversations.

The 327,696-byte AGSURN01 file uses learned character weights, case folding, word shape and three context tokens on each side. No surname dictionary is shipped. The primary detector may miss a full name, absorb adjacent words or confuse a name with an organization. Inflection handling is incomplete and does not disambiguate people with the same surname. Benchmarks apply to the stated Fast v3 profile, not to an arbitrary primary detector.
