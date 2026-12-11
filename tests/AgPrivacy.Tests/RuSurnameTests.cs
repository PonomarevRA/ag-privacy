using AgPrivacy;
using Xunit;

namespace AgPrivacy.Tests;

/// <summary>Only fabricated strings are used in conversation and integration checks.</summary>
public class RuSurnameTests
{
    private const string Intro = "Сегодня звонил Иванов Илья Сергеевич.";
    private const string Reply = "Перезвони Иванову завтра.";

    /// <summary>Read the external pilot weights from a source checkout, never embed them in Core.</summary>
    private static byte[] Weights([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(file)!, "../../models/AG-RuSurname.bin"));

    private sealed class Primary : IPersonDetector
    {
        public string Version => "synthetic";
        public IReadOnlyList<EntitySpan> Find(string text) => text == Intro
            ? [new(15, "Иванов Илья Сергеевич".Length, "PERSON")] : [];
    }

    [Fact]
    public void ShippedPrimaryAndSessionCoverThreeTurnsIncludingPatronymic()
    {
        var model = MicroPersonModel.Load(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "person-default.bin")));
        using var session = new RuSurnameDetector(Weights(), model).OpenDialogue(true);
        var policy = PrivacyPolicy.Compile("{\"schemaVersion\":\"ag-privacy-policy-v1\"}"u8);
        using var aliases = new Pseudonymizer(new byte[32],"test");
        foreach (string text in new[] { Intro, "Что хотел Иванов?", Reply })
        {
            var result = session.MaskTurnForDisplay(text,policy,aliases);
            Assert.True(result.Allowed);
            Assert.NotNull(result.Text);
            Assert.DoesNotContain("Иванов", result.Text);
            Assert.DoesNotContain("Сергеевич", result.Text);
            Assert.DoesNotContain("Илья", result.Text);
        }
    }

    [Fact]
    public void SessionRemembersOnlyConfirmedNamesAndPreservesOffsets()
    {
        var detector = new RuSurnameDetector(Weights(), new Primary());
        using var session = detector.OpenDialogue(onlyRemembered: true);
        using var second = detector.OpenDialogue(onlyRemembered: true);
        Assert.Empty(session.FindTurn("Иванов"));
        Assert.Empty(session.FindTurn(Reply));
        Assert.Equal(new Primary().Find(Intro), session.FindTurn(Intro));
        Assert.Equal(new EntitySpan(10,6,"PERSON"), Assert.Single(session.FindTurn("Что хотел Иванов?")));
        Assert.Equal(new EntitySpan(10,7,"PERSON"), Assert.Single(session.FindTurn(Reply)));
        Assert.Equal(new EntitySpan(3,8,"PERSON"), Assert.Single(session.FindTurn("🙂 Ивановым")));
        Assert.Empty(session.FindTurn("Модуль Иванов"));
        Assert.Empty(session.FindTurn("Город Иванов"));
        Assert.Empty(session.FindTurn("user_Иванов"));
        Assert.Empty(second.FindTurn(Reply));
        session.Reset();
        Assert.Empty(session.FindTurn(Reply));
    }

    [Fact]
    public void RepetitionsDoNotExtendTheEightTurnWindow()
    {
        using var session = new RuSurnameDetector(Weights(), new Primary()).OpenDialogue(true);
        session.FindTurn(Intro);
        for (int i = 0; i < 8; i++) Assert.Single(session.FindTurn(Reply));
        Assert.Empty(session.FindTurn(Reply));
        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.FindTurn(Reply));
    }

    [Fact]
    public void MaskingUsesTheExistingEngineAndNeverCertifiesOutput()
    {
        var policy = PrivacyPolicy.Compile("{\"schemaVersion\":\"ag-privacy-policy-v1\"}"u8);
        using var aliases = new Pseudonymizer(new byte[32],"test");
        using var session = new RuSurnameDetector(Weights(), new Primary()).OpenDialogue(true);
        foreach (string text in new[] { Intro, "Что хотел Иванов?", Reply })
        {
            var result = session.MaskTurnForDisplay(text,policy,aliases);
            Assert.True(result.Allowed);
            Assert.False(result.SafeForAgent);
            Assert.NotNull(result.Text);
            Assert.DoesNotContain("Иванов", result.Text);
            Assert.Equal(1, result.Replacements);
        }
    }

    [Fact]
    public void ShippedWeightsAlsoWorkWithoutHistory()
    {
        var detector = new RuSurnameDetector(Weights());
        Assert.Contains(new EntitySpan(10,7,"PERSON"), detector.Find(Reply));
        Assert.Empty(detector.Find("Проверь количество договоров."));
        Assert.Throws<InvalidOperationException>(() => detector.OpenDialogue());
    }

    [Fact]
    public void InvalidWeightsAreRejected()
    {
        byte[] bytes = Weights();
        Assert.Throws<ArgumentException>(() => new RuSurnameDetector(bytes.AsSpan(1)));
        bytes[0] = 0;
        Assert.Throws<ArgumentException>(() => new RuSurnameDetector(bytes));
        bytes = Weights();
        BitConverter.GetBytes(float.NaN).CopyTo(bytes,12);
        Assert.Throws<ArgumentException>(() => new RuSurnameDetector(bytes));
    }

    [Fact]
    public void DialogueHandlesAdjectivalAndFeminineFormsWithAnIndependentAnchor()
    {
        foreach (var pair in new[] { ("Вяземский Илья", "Вяземскому"), ("Иванова Анна", "Ивановой") })
        {
            var detector = new RuSurnameDetector(Weights(), new OneAnchor(pair.Item1));
            using var chat = detector.OpenDialogue(true);
            Assert.Single(chat.FindTurn(pair.Item1));
            Assert.Equal(new EntitySpan(0,pair.Item2.Length,"PERSON"), Assert.Single(chat.FindTurn(pair.Item2)));
        }
    }

    private sealed class OneAnchor(string name) : IPersonDetector
    {
        public string Version => "synthetic-pair";
        public IReadOnlyList<EntitySpan> Find(string text) => text == name ? [new(0,text.Length,"PERSON")] : [];
    }
}
