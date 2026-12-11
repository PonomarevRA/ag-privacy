using AgPrivacy;
using System.Text.RegularExpressions;

/// <summary>Hash position, orthography and local context without storing a vocabulary.</summary>
internal static class ShapeFeatures
{
    private const string Vowels = "аеёиоуыэюяaeiouy";

    /// <summary>Stable FNV-1a over UTF-16 units, shared with the native training extractor.</summary>
    private static void Add(List<int> ids, string value)
    {
        uint hash = 2166136261;
        foreach (char c in value) hash = unchecked((hash ^ c) * 16777619u);
        ids.Add((int)(hash % SpanModel.Size));
    }

    /// <summary>Share character evidence across positions while keeping role-dependent endings.</summary>
    private static void Token(List<int> ids,string raw,string role,bool inside)
    {
        string word = raw.ToLowerInvariant();
        string shape = raw.Length == 1 ? "initial" : raw.All(char.IsUpper) ? "caps" :
            char.IsUpper(raw[0]) ? "title" : "lower";
        string script = word[0] >= 'а' && word[0] <= 'я' || word[0]=='ё' ? "ru" : "en";
        Add(ids,role+shape+script);
        Add(ids,role+"len"+Math.Min(12,raw.Length));
        if (!inside) Add(ids,role+"context"+word);
        for (int i=1; i<=Math.Min(4,word.Length); i++)
        {
            Add(ids,role+"$"+word[^i..]);
            Add(ids,role+"^"+word[..i]);
            if (inside)
            {
                Add(ids,"$"+word[^i..]);
                Add(ids,"^"+word[..i]);
            }
        }
        if (!inside) return;
        string consonants = new(word.Where(c => !Vowels.Contains(c)).ToArray());
        string vowels = new(word.Where(c => Vowels.Contains(c)).ToArray());
        Add(ids,"cons"+consonants);
        Add(ids,role+"v"+vowels);
        Add(ids,"edges"+word[..Math.Min(3,word.Length)]+"-"+word[^Math.Min(3,word.Length)..]);
        for (int i=0;i+3<=word.Length;i++) Add(ids,"tri"+word.Substring(i,3));
    }

    /// <summary>Use the candidate and at most two words on each side. No suite or row IDs.</summary>
    public static int[] Build(string text,Match[] words,EntitySpan span,int vote,bool prior,bool other,List<EntitySpan> union)
    {
        var ids = new List<int>(160);
        int a=span.Start, b=a+span.Length;
        int first=0;
        while(first<words.Length && words[first].Index+words[first].Length<=a) first++;
        int end=first;
        while(end<words.Length && words[end].Index<b) end++;
        int count=end-first;
        Add(ids,"bias");
        Add(ids,"vote"+vote);
        Add(ids,"prior"+prior+other);
        Add(ids,"n"+count);
        Add(ids,"n/v"+count+"/"+vote);
        Add(ids,"alen"+Math.Min(32,span.Length));
        Add(ids,"before"+(a==0 ? '~' : text[a-1]));
        Add(ids,"after"+(b==text.Length ? '~' : text[b]));
        Add(ids,"words"+Math.Min(words.Length/4,8));
        Add(ids,"context"+text.Contains('=')+text.Contains(':')+text.Contains('{')+text.Any(char.IsDigit));
        foreach (var s in union)
            if (s.Start<b && s.Start+s.Length>a && (s.Start!=a || s.Length!=span.Length))
                Add(ids,"overlap"+Math.Sign(a-s.Start)+"/"+Math.Sign(b-s.Start-s.Length));
        for (int i=Math.Max(first-2,0);i<Math.Min(end+2,words.Length);i++)
        {
            bool inside=i>=first && i<end;
            string role=i<first ? "L"+(first-i) : i>=end ? "R"+(i-end) : i==first ? "F" : i==end-1 ? "Z" : "M";
            Token(ids,words[i].Value,role,inside);
        }
        return ids.Distinct().Order().ToArray();
    }
}
