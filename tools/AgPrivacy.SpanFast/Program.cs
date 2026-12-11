using AgPrivacy;
using System.Text.Json;
if (args.Length < 2) throw new ArgumentException("Use bench|detect|mixed|surname PROFILE [PACKAGE].");
string folder=args.Length>2?args[2]:"package";
byte[] Load(string name) => File.ReadAllBytes(Path.Combine(folder,"AG-RuFIFIO-"+name+".bin"));
var left=Load("Logs");
var right=Load("News");
if (args[0] == "surname")
{
    Environment.ExitCode = SurnameProfile.Run(args[1], folder, left, right);
    return;
}
var shared=args[1] is "fast" or "fast-no" ? new SharedPair(left,right) : null;
IPersonDetector logs=shared is null ? PilotSpanSelection.Load(left) : new Head(shared,true);
IPersonDetector news=shared is null ? PilotSpanSelection.Load(right) : new Head(shared,false);
var trees=new PersonTreeRouter(logs,news,Load("Trees"));
var linear=new PersonBranchRouter(logs,news,Load("Refit"));
var weights=SpanModel.Load(Path.Combine(folder,"AG-RuFIFIO-Span.bin"));
if(args[0]=="pair-check" && shared==null)
{
    var pair=new SharedPair(left,right);
    int rows=0;
    while(Console.ReadLine() is {} line)
    {
        var text=JsonSerializer.Deserialize<string>(line) ?? throw new InvalidDataException();
        var (l,r)=pair.Find(text);
        if(!l.SequenceEqual(logs.Find(text)) || !r.SequenceEqual(news.Find(text)))
            throw new InvalidDataException($"Mismatch at {rows}.");
        rows++;
    }
    Console.WriteLine(rows);
    return;
}
IPersonDetector model=args[1] switch
{
    "fast"=>new FastSpan(logs,news,trees,linear,weights,shared),
    "fast-no"=>new FastSpan(logs,news,trees,linear,weights,shared,false),
    "fast-two"=>new FastSpan(logs,news,trees,linear,weights,null),
    "refit"=>linear,
    "old"=>new SpanModel(logs,news,trees,linear,weights),
    "nogaps"=>new SpanModel(logs,news,trees,linear,weights,true),
    "experts"=>new Both(logs,news),
    _=>throw new ArgumentException("Unknown profile.")
};
if (args[0]=="mixed")
{
    var policy=PrivacyPolicy.Compile("""{"schemaVersion":"ag-privacy-policy-v1"}"""u8);
    using var aliases=new Pseudonymizer(new byte[32],"local-router-evaluation");
    var stream=new StreamingPrivacyMasker(policy,aliases,null,null,null,null,model,LogAnalysisMode.Mixed,model);
    using var output=new JsonLineGuard(Console.OpenStandardOutput());
    try
    {
        var result=await stream.MaskAsync(Console.OpenStandardInput(),output);
        if (result.ConservativeMasks!=0) throw new InvalidDataException();
        output.CompleteRecord();
    }
    catch (InvalidDataException)
    {
        Console.Error.WriteLine("Mixed output rejected.");
        Environment.ExitCode=2;
    }
    return;
}
if(args[0] is "bench" or "batch")
{
    Bench.Run(model,args[1],args[0]=="bench");
    return;
}
if(args[0] is not ("detect" or "detail")) throw new ArgumentException("Unknown command.");
while(Console.ReadLine() is {} line)
{
    string text=JsonSerializer.Deserialize<string>(line) ?? throw new InvalidDataException();
    var hits=model.Find(text);
    Console.WriteLine(args[0]=="detect"?JsonSerializer.Serialize(hits.Select(s=>new[]{s.Start,s.Start+s.Length})):JsonSerializer.Serialize(hits));
}

/// <summary>Cost control only. Force both real calls without constructing a combined output.</summary>
sealed class Both(IPersonDetector first,IPersonDetector second):IPersonDetector
{
    public string Version=>"diagnostic";
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        _=first.Find(text);
        return second.Find(text);
    }
}

/// <summary>Expose a shared branch through the standard router interface without storing extra models.</summary>
sealed class Head(SharedPair pair,bool left):IPersonDetector
{
    public string Version=>"AGPILOT1";
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        var outputs=pair.Find(text);
        return left?outputs.Logs:outputs.News;
    }
}
