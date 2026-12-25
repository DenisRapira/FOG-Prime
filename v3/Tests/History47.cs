using FOG.Agent;
using FOG.Protocol;
using Microsoft.Extensions.Options;
using System.IO;
using System.Text.Json;

internal static partial class Home47
{
    private static async Task HistoryTests()
    {
        var folder = Directory.CreateTempSubdirectory("FOG-47-history-");
        try
        {
            var store = new AgentStateStore(Options.Create(new AgentOptions { StandDirectory = folder.FullName }));
            var path = Path.Combine(folder.FullName,"state.json");
            var clock = new Clock();
            long sequence = 0;
            AgentSnapshot Sample(int seconds, int epoch = 0, string context = "home")
            {
                clock.Seconds = seconds;
                var now = clock.GetUtcNow();
                return new("degraded",true,false,"private",now,
                    [new("gateway",true,32,"ok"),new("www.youtube.com",false,451,"tcp")])
                {
                    NetworkEpoch=epoch, PublicationSequence=++sequence, EngineChanged=false,
                    Stability=new(10000,7,0,0,0,4,null,18,null,false) { Boost=new(120,8700,1000,90,"pressure") },
                    Connectivity=new("partial","youtube",now,
                        [new("gateway","ok","ok",1,0,"probe"),new("youtube","failed","tcp",1,1,"probe")],context)
                };
            }
            JsonElement Read() => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path));
            var late=Sample(0);
            for (int i=1;i<=42;i++) await store.SaveAsync(Sample(i),default);
            await store.SaveAsync(Sample(42),default);
            await store.SaveAsync(late,default);
            var state=Read();
            Check(state.GetProperty("history").GetArrayLength()==40 && !state.TryGetProperty("networkEpoch",out _) &&
                !state.TryGetProperty("publicationSequence",out _),"history bounded, duplicate and late saves ignored");
            using var output=new StringWriter();
            var code=await HomeReport.RunAsync(["--home-report","youtube-stall"],path,output,clock);
            var report=JsonSerializer.Deserialize<JsonElement>(output.ToString());
            Check(code==0 && report.TryGetProperty("history",out var history) && history.GetArrayLength()==40 &&
                history[0].GetProperty("youtubeMs").GetInt32()==451 && !output.ToString().Contains("private"),
                "history writer to support report, no profile");
            var sample=report.GetProperty("history")[39].GetProperty("stability");
            Check(BoostSession.Pressure(report,10)==true && BoostSession.Pressure(report,20)==false &&
                new FileInfo(path).Length<65536,"40 boost rows fit report and respect explicit upload capacity");
            Check(sample.GetProperty("rxDiscarded").GetInt32()==7 && sample.GetProperty("hostTcp4Resent").GetInt32()==4 &&
                sample.GetProperty("hostTcp6Resent").ValueKind==JsonValueKind.Null &&
                sample.GetProperty("gatewayVariationMs").GetInt32()==18,"support export separates adapter and host counters");
            await store.SaveAsync(Sample(1300),default);
            Check(Read().GetProperty("history").GetArrayLength()==1,"history expires after 20 minutes");
            await store.SaveAsync(Sample(1301,1),default);
            Check(Read().GetProperty("history").GetArrayLength()==1,"network epoch isolates home networks");
            await store.SaveAsync(Sample(1302,1,"tunnel"),default);
            Check(!Read().TryGetProperty("history",out _) && folder.GetFiles().Length==1,"VPN drops history, no sidecars");
        }
        finally { File.Delete(Path.Combine(folder.FullName,"state.json")); folder.Delete(); }
    }
}
