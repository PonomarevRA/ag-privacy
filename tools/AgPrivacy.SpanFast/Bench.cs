using System.Diagnostics;
using System.Text.Json;
using AgPrivacy;

/// <summary>Preload JSON strings, then time synchronous Find without file I/O or decoding.</summary>
internal static class Bench
{
    public static void Run(IPersonDetector model,string label,bool paced)
    {
        var rows=new List<string>();
        while(Console.ReadLine() is {} line) rows.Add(JsonSerializer.Deserialize<string>(line)!);
        if(rows.Count==0) throw new InvalidDataException();
        foreach(string row in rows) model.Find(row);
        int count=rows.Count*(paced ? 4 : 12);
        var service=new double[count];
        var latency=new double[count];
        int spans=0;
        var proc=Process.GetCurrentProcess();
        GC.Collect();
        long frequency=Stopwatch.Frequency;
        var cpu=proc.TotalProcessorTime;
        int gc=GC.CollectionCount(0);
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        long start=Stopwatch.GetTimestamp();
        for(int i=0;i<count;i++)
        {
            long due=start+i*frequency/1000;
            if(paced)
                while(Stopwatch.GetTimestamp()<due) Thread.SpinWait(20);
            long before=Stopwatch.GetTimestamp();
            spans+=model.Find(rows[i%rows.Count]).Count;
            long after=Stopwatch.GetTimestamp();
            service[i]=(after-before)*1e6/frequency;
            latency[i]=paced?(after-due)*1e6/frequency:service[i];
        }
        double seconds=(Stopwatch.GetTimestamp()-start)/(double)frequency;
        double bytes=(GC.GetAllocatedBytesForCurrentThread()-allocated)/(double)count;
        double cpuUs=(proc.TotalProcessorTime-cpu).TotalMicroseconds/count;
        Array.Sort(service);
        Array.Sort(latency);
        int p99=(int)Math.Ceiling(count*.99)-1;
        Console.WriteLine(JsonSerializer.Serialize(new {label,count,spans,bytes,rate=count/seconds,
            p99_us=service[p99],p50_us=service[count/2],arrival_p99_us=latency[p99],
            gc0=GC.CollectionCount(0)-gc,cpu_us=cpuUs,mean_us=service.Average()}));
    }
}
