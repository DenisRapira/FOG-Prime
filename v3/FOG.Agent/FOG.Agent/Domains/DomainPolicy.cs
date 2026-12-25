#nullable enable
using System;

namespace FOG.Agent;

internal readonly record struct Attempt(AttemptStatus Status, int Ms)
{
    internal bool Ok => Status == AttemptStatus.Connected;
    internal bool PathFailure => Status is AttemptStatus.Timeout or AttemptStatus.Refused or AttemptStatus.Unreachable;
}

internal sealed record Plan(RouteState State, FirstChoice First, string Reason, bool HasBackup);
internal sealed record Transition(RouteState State, Decision Entry);

// Elapsed times are TCP connection times, not application-level availability.
// One sample = a real new flow. A fallback only occurs before any payload is handed off.
internal static class DomainPolicy
{
    // All persisted times and time windows below are Unix milliseconds.
    internal const int MinSpacing = 5_000, EvidenceWindow = 300_000, TrialLifetime = 150_000,
        PreferenceLifetime = 900_000, Cooldown = 120_000;

    internal static Plan Choose(RouteState state, string scope, bool hasBackup, long now)
    {
        bool changed = state.Scope != scope;
        bool expired = state.ExpiresAt <= now || now < state.LastAt ||
            state.ExpiresAt > now + PreferenceLifetime;
        if (changed || expired || !hasBackup)
        {
            string reason = !hasBackup ? "single-address" : state.Scope == "" ? "first-use" :
                changed ? "context-changed" : "expired";
            return new(new RouteState { Scope=scope }, FirstChoice.Primary, reason, hasBackup);
        }

        return state.Mode switch
        {
            RouteMode.Restore => new(state, FirstChoice.Primary,"verify-working-primary",true),
            RouteMode.Trial => new(state, FirstChoice.Standby,"three-paired-failures",true),
            RouteMode.Preferred => new(state, FirstChoice.Standby,"confirmed-standby",true),
            _ => new(state, FirstChoice.Primary,
                now < state.CooldownUntil ? "rollback-cooldown" :
                state.Evidence != 0 ? "await-confirmation" : "resolver-order",true)
        };
    }

    // A server-side refusal cannot qualify a trial or lower a previously learned preference.
    internal static Transition Unverified(Plan plan,Attempt first,Attempt backup,long now,string stage,int? delay)
    {
        bool trial=plan.State.Mode==RouteMode.Trial;
        var state=trial ? new RouteState
        {
            Scope=plan.State.Scope,PrimaryConfirmed=plan.State.PrimaryConfirmed,
            ExpiresAt=now+PreferenceLifetime,CooldownUntil=now+Cooldown
        } : plan.State;
        var verification = delay is >0 and <=86400 ? "defer:"+delay.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : ConnectivityTracker.Stage(stage);
        return new(state,new Decision(now,plan.First,plan.Reason,first.Status,first.Ms,
            backup.Status,backup.Ms,trial?"trial-rejected":"not-ranked",state.Mode,verification));
    }

    // A cancelled first dial is not evidence of failure. Keep the .46 wire format
    // (None = no first result) and never promote an address just for winning a race.
    internal static Transition Staggered(Plan plan,Attempt backup,long now,bool accepted)
    {
        if (!plan.HasBackup || !backup.Ok) throw new InvalidOperationException("Invalid staggered result.");
        var state=plan.State;
        if (accepted && plan.First==FirstChoice.Standby)
        {
            state = new RouteState { Scope=state.Scope, PrimaryConfirmed=true, ExpiresAt=now+PreferenceLifetime,
                LastAt=now,CooldownUntil=now+Cooldown };
        }
        else if (state.ExpiresAt==0)
            state=state with { ExpiresAt=now+EvidenceWindow };
        return new(state,new Decision(now,plan.First,plan.Reason,AttemptStatus.None,0,backup.Status,backup.Ms,
            "staggered-alternate",state.Mode,accepted ? "accepted" : "rejected"));
    }

    internal static Transition Finish(Plan plan, Attempt first, Attempt fallback, long now, bool accepted)
    {
        var state=plan.State;
        if (first.Status == AttemptStatus.None || fallback.Status != AttemptStatus.None &&
            (!plan.HasBackup || !first.PathFailure))
            throw new InvalidOperationException("Impossible attempt sequence.");

        Transition Result(RouteState next, string action) => new(next,
            new Decision(now,plan.First,plan.Reason,first.Status,first.Ms,
                fallback.Status,fallback.Ms,action,next.Mode,first.Ok || fallback.Ok ? (accepted ? "accepted" : "rejected") : "not-connected"));

        RouteState Reset() => new()
        {
            Scope = state.Scope,
            ExpiresAt = now + PreferenceLifetime,
            PrimaryConfirmed = state.PrimaryConfirmed
        };

        Transition Rollback(string reason) => Result(Reset() with
        {
            PrimaryConfirmed = state.PrimaryConfirmed || (accepted && fallback.Ok),
            CooldownUntil = now + Cooldown
        },reason);

        var watch = state.Mode!=RouteMode.Preferred ? WatchKind.None :
            accepted ? WatchKind.Latency : WatchKind.Response;
        bool inWindow = state.Evidence > 0 && state.Watch==watch &&
            now >= state.FirstAt && now - state.FirstAt <= EvidenceWindow;
        bool burst = inWindow && now - state.LastAt < MinSpacing;
        int count = inWindow ? state.Evidence+1 : 1;
        // B timed out and A just passed an application check. Verify A on the
        // next caller, not by spending a second timeout on B or sending a probe.
        if (state.Mode == RouteMode.Restore)
        {
            if (first.Ok && accepted)
            {
                if (now - state.LastAt < MinSpacing) return Result(state,"restore-burst");
                return Rollback("failure-rollback");
            }
            return Result(state with { Mode=RouteMode.Preferred, Evidence=0, LastAt=now },
                "restore-aborted");
        }

        // A TCP handshake alone is not proof of a working endpoint. Never replay a
        // request after TLS/HTTP failure. A trial rejection restores future ordering.
        if (!accepted && (first.Ok || fallback.Ok))
        {
            if (state.Mode==RouteMode.Trial) return Rollback("trial-rejected");
            if (state.Mode==RouteMode.Preferred)
            {
                // If B could not connect and A rejected the request, neither path
                // proved better. Never count A's rejection as a vote against B.
                if (fallback.Ok)
                    return Result(state with { Evidence=0, Watch=WatchKind.None, PrimaryConfirmed=false,
                        FirstAt=0, LastAt=now },"fallback-rejected");
                if (burst) return Result(state,"burst-ignored");
                if (count>=2 && state.PrimaryConfirmed) return Rollback("response-rollback");
                return Result(state with { Evidence=1, Watch=watch, FirstAt=now, LastAt=now },"response-watch");
            }
            return Result(Reset() with { CooldownUntil=state.CooldownUntil },"response-rejected");
        }
        if (plan.First == FirstChoice.Primary)
        {
            var clean = Reset() with { CooldownUntil=state.CooldownUntil };
            if (first.Ok)
                return Result(clean with { PrimaryConfirmed=true },state.Evidence==0 ? "primary-ok" : "transient-cleared");
            if (!first.PathFailure || !fallback.Ok)
                return Result(clean,"no-better-path");
            if (state.CooldownUntil > now) return Result(clean,"fallback-only");
            if (burst) return Result(state,"burst-ignored");

            bool ready = count >= 3;
            return Result(clean with
            {
                Mode = ready ? RouteMode.Trial : RouteMode.Resolver,
                Evidence = count, FirstAt = inWindow ? state.FirstAt : now, LastAt = now,
                ReferenceMs = Math.Max(1,inWindow ? Math.Max(state.ReferenceMs,fallback.Ms) : fallback.Ms),
                ExpiresAt = now + (ready ? TrialLifetime : EvidenceWindow)
            }, ready ? "arm-next-flow" : "transient-fallback");
        }

        bool slow = first.Ok && first.Ms > Math.Max(250,3*state.ReferenceMs);
        if (state.Mode == RouteMode.Trial)
        {
            if (!first.Ok || slow) return Rollback("trial-rollback");
            return Result(Reset() with
            {
                Mode=RouteMode.Preferred, ReferenceMs=Math.Max(1,first.Ms), LastAt=now
            },"trial-confirmed");
        }
        if (first.Ok && !slow)
            return Result(state with { Evidence=0,Watch=WatchKind.None,FirstAt=0,LastAt=now },"preferred-ok");
        if (fallback.Ok)
            return Result(state with { Mode=RouteMode.Restore, PrimaryConfirmed=true, Watch=WatchKind.None,
                Evidence=0, FirstAt=0, LastAt=now },"verify-primary-next");
        if (!slow)
            return Result(state with { Evidence=0,Watch=WatchKind.None,FirstAt=0,LastAt=now },"no-better-path");
        if (burst) return Result(state,"burst-ignored");
        if (count >= 2 && state.PrimaryConfirmed) return Rollback("latency-rollback");
        return Result(state with { Evidence=1,Watch=watch,FirstAt=now,LastAt=now },"latency-watch");
    }
}
