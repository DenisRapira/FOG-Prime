#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal sealed record Dial(Attempt Result, Stream? Stream);
internal interface IDomainPath
{
    string Context(); // Throws if the path is ambiguous or a tunnel is active.
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken token);
    Task<Dial> DialAsync(IPAddress address, CancellationToken token);
}

internal sealed class Flow(Stream stream, Func<bool,string?,int?,Decision?> complete)
{
    internal Stream Stream { get; } = stream;
    internal string? Family { get; init; }
    private int _finished;
    internal Decision? Finish(bool accepted,string? neutral=null,int? delay=null) =>
        Interlocked.Exchange(ref _finished,1)==0 ? complete(accepted,neutral,delay) : null;
}

// One explicit caller owns the returned stream. There is deliberately no collection
// of established sockets for policy changes to iterate, close or reconfigure.
internal sealed class DomainConnector(DomainRules rules, IDomainPath path, TimeProvider clock)
{
    internal static IPAddress[] Candidates(IPAddress[] answer)
    {
        if(answer.Length<2) return answer;
        var first=answer[0];
        var second=answer.FirstOrDefault(ip=>ip.AddressFamily!=first.AddressFamily)
            ?? answer.FirstOrDefault(ip=>!ip.Equals(first));
        return second==null ? [first] : [first,second];
    }

    private sealed record DialResult(Stream? Stream,Attempt First,Attempt Backup);

    // Both dials belong to this new flow. Only one stream can escape; neither can
    // send HTTP or TLS data until the caller validates the binding again.
    internal static int FamilyDelay(SavedRule rule,Plan plan,long now)
    {
        if (plan.State.Scope!=rule.State.Scope || rule.State.ExpiresAt<=now ||
            plan.State.Mode!=RouteMode.Resolver || plan.State.CooldownUntil>now ||
            rule.Recent.Length<2) return 250;
        var a=rule.Recent[^2];
        var b=rule.Recent[^1];
        bool Won(Decision d)=>d.First==FirstChoice.Primary && d.Action=="staggered-alternate" &&
            d.Verification=="accepted" && d.At<=now && now-d.At<=DomainPolicy.EvidenceWindow;
        return Won(a) && Won(b) && a.Reason!="context-changed" && b.Reason!="context-changed" &&
            b.At-a.At>=DomainPolicy.MinSpacing ? 125 : 250;
    }

    private async Task<DialResult> ConnectAsync(IPAddress[] pair,int index,Action validate,CancellationToken token,int delay)
    {
        using var race=CancellationTokenSource.CreateLinkedTokenSource(token);
        var primary=path.DialAsync(pair[index],race.Token);
        Task<Dial>? other=null;
        Stream? winner=null;
        try
        {
            if (!primary.IsCompleted && pair.Length==2 && pair[0].AddressFamily!=pair[1].AddressFamily)
            {
                await Task.WhenAny(primary,Task.Delay(delay,race.Token));
                if (!primary.IsCompleted)
                {
                    validate();
                    other=path.DialAsync(pair[1-index],race.Token);
                    await Task.WhenAny(primary,other);
                    if (!primary.IsCompleted && other.IsCompletedSuccessfully && other.Result.Result.Ok)
                    {
                        winner=other.Result.Stream ?? throw new IOException("Missing alternate stream.");
                        return new(winner,default,other.Result.Result);
                    }
                }
            }

            var first=await primary;
            if (first.Result.Ok!=(first.Stream!=null)) throw new IOException("Invalid primary dial.");
            if (!first.Result.PathFailure || pair.Length!=2)
            {
                winner=first.Stream;
                return new(winner,first.Result,default);
            }
            validate();
            other??=path.DialAsync(pair[1-index],race.Token);
            var second=await other;
            if (second.Result.Ok!=(second.Stream!=null)) throw new IOException("Invalid alternate dial.");
            winner=second.Stream;
            return new(winner,first.Result,second.Result);
        }
        finally
        {
            race.Cancel();
            await Release(primary);
            if (other!=null) await Release(other);
        }

        async Task Release(Task<Dial> task)
        {
            try
            {
                var socket=(await task.ConfigureAwait(false)).Stream;
                if (!ReferenceEquals(socket,winner)) socket?.Dispose();
            }
            catch (Exception) when (task.IsFaulted || task.IsCanceled) { /* observed above, or cancelled loser */ }
        }
    }

    internal async Task<Flow> OpenAsync(string name, Guid binding, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        string host=DomainName.Parse(name);
        SavedRule Current()
        {
            var rule=rules.Read(host);
            if (rule==null || rule.Id!=binding) throw new InvalidOperationException("Rule no longer bound.");
            return rule;
        }
        _=Current();
        var context=path.Context();
        SavedRule Validate()
        {
            budget.Token.ThrowIfCancellationRequested();
            if (context!=path.Context()) throw new IOException("Network changed before handoff.");
            return Current();
        }
        ProbeTrace.MarkCurrent("dns");
        var addresses=Candidates(await path.ResolveAsync(host,budget.Token));
        if (addresses.Length==0) throw new IOException("No eligible address.");
        var snapshot=Validate();
        // Ordered answers: never apply an old preference to a different DNS slot.
        string scope=DomainName.Hash(context+"|"+string.Join("|",addresses.Select(ip=>ip.ToString())));
        long started=clock.GetUtcNow().ToUnixTimeMilliseconds();
        var plan=DomainPolicy.Choose(snapshot.State,scope,addresses.Length==2,started);
        int index=plan.First==FirstChoice.Primary ? 0 : 1;
        Stream? pending=null;
        try
        {
            ProbeTrace.MarkCurrent("tcp");
            var result=await ConnectAsync(addresses,index,()=>Validate(),budget.Token,FamilyDelay(snapshot,plan,started));
            pending=result.Stream;
            Validate();
            Decision? Record(bool accepted,string? neutral=null,int? delay=null)
            {
                long completed=clock.GetUtcNow().ToUnixTimeMilliseconds();
                if (token.IsCancellationRequested || context!=path.Context() || completed<started ||
                    (plan.State.ExpiresAt>0 && completed>=plan.State.ExpiresAt)) return null;
                var effect=!accepted && neutral!=null
                    ? DomainPolicy.Unverified(plan,result.First,result.Backup,completed,neutral,delay)
                    : result.First.Status==AttemptStatus.None && result.Backup.Ok
                    ? DomainPolicy.Staggered(plan,result.Backup,completed,accepted)
                    : DomainPolicy.Finish(plan,result.First,result.Backup,completed,accepted);
                return rules.Complete(snapshot,effect.State,effect.Entry) ? effect.Entry : null;
            }
            if (pending==null)
            {
                Record(false);
                throw new IOException("No TCP connection established.");
            }
            token.ThrowIfCancellationRequested();
            ProbeTrace.MarkCurrent("tls");
            var connected=new Flow(pending,Record)
            {
                Family=addresses[result.Backup.Ok?1-index:index].AddressFamily==
                    System.Net.Sockets.AddressFamily.InterNetworkV6 ? "ipv6" : "ipv4"
            };
            pending=null;
            return connected;
        }
        finally { pending?.Dispose(); }
    }
}
