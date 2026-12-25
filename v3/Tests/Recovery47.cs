using FOG.Agent;
using FOG.Protocol;
using System.IO;

internal static partial class Home47
{
    private sealed class RecoveryStand47 : IDisposable
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly List<string> Calls = [];
        internal readonly RecoveryProbe47 Probe;
        internal readonly RecoveryTransport47 Transport;
        internal RecoveryContext Current = new("stand-A", 7, 4703, 123456);
        internal Func<RecoveryContext>? Capture;
        internal Func<DateTimeOffset, bool>? Ready = _ => true;

        internal RecoveryStand47()
        {
            Probe = new(this);
            Transport = new(this);
        }

        internal TargetedRecovery Create()
        {
            Transport.Expected = Current;
            return new(Probe, Transport, Capture ?? (() => Current), Ready == null ? null : ReadReady);
        }

        private bool ReadReady(DateTimeOffset since)
        {
            Calls.Add("ready");
            if (since < Transport.Staged || since > Probe.AfterStarted) Calls.Add("wrong-READY-window");
            return Ready!(since);
        }

        // TargetedRecovery catches collaborator exceptions. Record contract violations outside its catch path.
        internal void Step(string name, CancellationToken token)
        {
            Calls.Add(name);
            if (!token.CanBeCanceled || token.IsCancellationRequested) Calls.Add("invalid-token");
        }

        public void Dispose() => Stop.Dispose();
    }

    private sealed class RecoveryProbe47(RecoveryStand47 stand) : IRecoveryProbe
    {
        internal Func<RecoverySample[], RecoverySample[]> Before = batch => batch;
        internal Func<RecoverySample[], RecoverySample[]> After = batch => batch;
        internal DateTimeOffset BeforeStamp, AfterStarted;
        internal CancellationToken TrialToken;
        private int calls;

        public Task<IReadOnlyList<RecoverySample>> MeasureAsync(CancellationToken token)
        {
            bool after = ++calls == 2;
            stand.Step(after ? "after" : "before", token);
            if (calls > 2) throw new InvalidOperationException("Unexpected third measurement");
            if (after) AfterStarted = DateTimeOffset.UtcNow;
            else TrialToken = token;

            var stamp = DateTimeOffset.UtcNow;
            if (!after) BeforeStamp = stamp;
            var samples = new RecoverySample[6];
            for (int i = 0; i < 3; i++)
            {
                samples[2*i] = new(TargetedRecovery.Gateway, after, 20 + i, stamp);
                samples[2*i+1] = new(TargetedRecovery.Control, true, 100, stamp);
            }
            return Task.FromResult<IReadOnlyList<RecoverySample>>((after ? After : Before)(samples));
        }
    }

    // One stand owns one lease. Disposal deliberately does not perform an implicit rollback.
    private sealed class RecoveryTransport47(RecoveryStand47 stand) : IRecoveryTransport, IRecoveryLease
    {
        public bool SupportsNewFlowRules { get; set; } = true;
        internal RecoveryContext Expected = null!;
        internal DateTimeOffset Staged;
        internal bool Accept = true;
        internal Action? OnBegin, OnCommit, OnRollback, OnDispose;

        public Task<IRecoveryLease> BeginAsync(RecoveryContext expected, CancellationToken token)
        {
            stand.Step("begin", token);
            if (expected != Expected) stand.Calls.Add("wrong-stage-context");
            OnBegin?.Invoke();
            Staged = DateTimeOffset.UtcNow;
            return Task.FromResult<IRecoveryLease>(this);
        }

        public Task<bool> CommitAsync(RecoveryContext expected, CancellationToken token)
        {
            stand.Step("commit", token);
            if (expected != Expected) stand.Calls.Add("wrong-commit-context");
            OnCommit?.Invoke();
            return Task.FromResult(Accept);
        }

        public Task RollbackAsync(CancellationToken token)
        {
            stand.Step("rollback", token);
            if (token == stand.Probe.TrialToken || token == stand.Stop.Token) stand.Calls.Add("reused-token");
            OnRollback?.Invoke();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            stand.Calls.Add("dispose");
            OnDispose?.Invoke();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task RecoveryTests()
    {
        const string staged = "before begin";
        const string measured = staged + " after";
        const string checkedReady = measured + " ready";
        const string commit = checkedReady + " commit";
        const string cleanup = " rollback dispose";
        const string success = commit + " dispose";
        var failures = new List<string>();

        async Task Case(string name, string status, string trace, Action<RecoveryStand47>? arrange = null,
            Func<RecoveryReport, bool>? verify = null)
        {
            using var stand = new RecoveryStand47();
            string actual = "";
            try
            {
                arrange?.Invoke(stand);
                var initial = stand.Current;
                var result = await stand.Create().RunAsync(stand.Stop.Token);
                var calls = string.Join(" ", stand.Calls);
                bool applied = trace.Contains("dispose") || status == "rollback-unconfirmed";
                bool stale = initial != stand.Current || status == "network-changed";
                bool empty = result.Before.Count == 0 && result.After.Count == 0 &&
                    result.BeforeGateway.Count == 0 && result.AfterGateway.Count == 0;
                actual = $"got {result.Status} applied={result.Applied} committed={result.Committed} " +
                    $"samples={result.Before.Count}/{result.After.Count} [{calls}]";
                Check(result.Status == status && result.Applied == applied &&
                    result.Committed == (status == "client-ready") && calls == trace && (!stale || empty) &&
                    (verify?.Invoke(result) ?? true), "recovery " + name);
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: expected {status} [{trace}], {actual} ({ex.Message})");
            }
        }

        static RecoverySample[] Change(RecoverySample[] batch, int index, Func<RecoverySample, RecoverySample> edit)
        {
            batch[index] = edit(batch[index]);
            return batch;
        }

        static RecoverySample[] Control(RecoverySample[] batch, int first, int second, int third)
        {
            batch[1] = batch[1] with { DurationMs = first };
            batch[3] = batch[3] with { DurationMs = second };
            batch[5] = batch[5] with { DurationMs = third };
            return batch;
        }

        static bool ReadyLine(DateTimeOffset since, int seconds)
        {
            var at = since.ToLocalTime().AddSeconds(seconds);
            var line = FormattableString.Invariant($"[{at:yyyy-MM-dd HH:mm:ss.fff}] [GatewaySocket] [READY]");
            return DiscordGatewayEvidence.Parse(line, since, since.AddSeconds(2)) == true;
        }

        await Case("new READY", "client-ready", success, s => s.Ready = since => ReadyLine(since, 1),
            r => r.EnginePid == 4703 && r.Before.Count == 6 && r.After.Count == 6 &&
                r.BeforeGateway is { Count: 3, Failures: 3, FailureFraction: 1, MedianMs: null } &&
                r.AfterGateway is { Count: 3, Failures: 0, MinMs: 20, MedianMs: 21, MaxMs: 22 } &&
                r.AfterGateway.LastMeasuredAt == r.After[4].MeasuredAt);
        await Case("no client evidence", "rolled-back", checkedReady + cleanup, s => s.Ready = _ => false);
        await Case("no READY reader", "rolled-back", measured + cleanup, s => s.Ready = null);
        await Case("pre-stage READY", "rolled-back", checkedReady + cleanup, s => s.Ready = since => ReadyLine(since, -1));
        await Case("future READY", "rolled-back", checkedReady + cleanup, s => s.Ready = since => ReadyLine(since, 3));
        await Case("one Gateway response", "reachable", "before",
            s => s.Probe.Before = b => Change(b, 4, x => x with { Ok = true }));
        await Case("control unavailable", "inconclusive", "before",
            s => s.Probe.Before = b => Change(b, 3, x => x with { Ok = false }));
        await Case("no new-flow support", "unsupported", "before", s => s.Transport.SupportsNewFlowRules = false);
        await Case("no PID", "unsupported", "before", s => s.Current = s.Current with { EnginePid = null });
        await Case("Gateway failed again", "rolled-back", measured + cleanup,
            s => s.Probe.After = b => Change(b, 2, x => x with { Ok = false }));
        await Case("control dropped", "rolled-back", measured + cleanup,
            s => s.Probe.After = b => Change(b, 5, x => x with { Ok = false }));

        // Two strictly over max(median * 1.5, median + 150); one outlier alone is tolerated.
        await Case("control +150 boundary", "client-ready", success, s => s.Probe.After = b => Control(b, 900, 250, 250));
        await Case("control +150 regression", "rolled-back", measured + cleanup,
            s => s.Probe.After = b => Control(b, 251, 100, 251));
        foreach (bool regression in new[] { false, true })
        {
            int ms = regression ? 601 : 600;
            await Case($"control median 400 -> {ms}", regression ? "rolled-back" : "client-ready",
                regression ? measured + cleanup : success, s =>
                {
                    s.Probe.Before = b => Control(b, 900, 100, 400);
                    s.Probe.After = b => Control(b, ms, ms, 400);
                });
        }

        foreach (var (fault, corrupt) in new (string, Func<RecoverySample[], RecoverySample[]>)[]
        {
            ("missing sample", b => b[..5]),
            ("wrong 4:2 split", b => Change(b, 1, x => x with { Endpoint = TargetedRecovery.Gateway })),
            ("negative duration", b => Change(b, 2, x => x with { DurationMs = -1 })),
            ("over budget", b => Change(b, 2, x => x with { DurationMs = 45001 })),
            ("stale Gateway", b => Change(b, 2, x => x with { MeasuredAt = x.MeasuredAt.AddSeconds(-1) })),
            ("future control", b => Change(b, 3, x => x with { MeasuredAt = x.MeasuredAt.AddSeconds(1) }))
        })
        {
            await Case("before: " + fault, "inconclusive", "before", s => s.Probe.Before = corrupt);
            await Case("after: " + fault, "rolled-back", measured + cleanup, s => s.Probe.After = corrupt);
        }

        // UtcNow may repeat on Windows. Separate two fixture events by one clock tick, not a fixed sleep.
        static void AdvancePast(DateTimeOffset stamp)
        {
            if (!SpinWait.SpinUntil(() => DateTimeOffset.UtcNow > stamp, TimeSpan.FromSeconds(1)))
                throw new TimeoutException("Fixture clock did not advance");
        }

        await Case("after: replayed baseline control", "rolled-back", measured + cleanup, s =>
        {
            s.Transport.OnBegin = () => AdvancePast(s.Probe.BeforeStamp);
            s.Probe.After = b => Change(b, 1, x => x with { MeasuredAt = s.Probe.BeforeStamp });
        });
        await Case("after: between stage and measurement", "rolled-back", measured + cleanup, s =>
        {
            DateTimeOffset between = default;
            s.Capture = () =>
            {
                if (s.Transport.Staged != default && s.Probe.AfterStarted == default && between == default)
                {
                    between = DateTimeOffset.UtcNow;
                    AdvancePast(between);
                }
                return s.Current;
            };
            s.Probe.After = b => Change(b, 4, x => x with { MeasuredAt = between });
        });
        await Case("after: future at probe return", "rolled-back", measured + cleanup, s =>
        {
            // A slow context read must not extend the measurement window.
            DateTimeOffset future = default;
            s.Probe.After = b =>
            {
                future = DateTimeOffset.UtcNow.AddMilliseconds(100);
                return Change(b, 3, x => x with { MeasuredAt = future });
            };
            s.Capture = () =>
            {
                if (future != default) AdvancePast(future);
                return s.Current;
            };
        });

        await Case("capture failed", "failed", "", s => s.Capture = () => throw new InvalidOperationException());
        await Case("probe failed after stage", "failed", measured + cleanup,
            s => s.Probe.After = _ => throw new IOException());
        await Case("stage rejected", "failed", staged, s => s.Transport.OnBegin = () => throw new IOException());
        await Case("commit rejected", "rolled-back", commit + cleanup, s => s.Transport.Accept = false);
        await Case("stage ACK lost", "rollback-unconfirmed", staged,
            s => s.Transport.OnBegin = () => throw new RecoveryControlUncertainException(new IOException()));
        await Case("commit ACK lost, channel broken", "rollback-unconfirmed", commit + cleanup, s =>
        {
            s.Transport.OnCommit = () => throw new IOException();
            s.Transport.OnRollback = () => throw new IOException();
        });
        await Case("rollback ACK lost", "rollback-unconfirmed", checkedReady + cleanup, s =>
        {
            s.Ready = _ => false;
            s.Transport.OnRollback = () => throw new IOException();
        });
        await Case("dispose failed", "rollback-unconfirmed", success, s => s.Transport.OnDispose = () => throw new IOException());

        await Case("cancel before stage", "cancelled", "before",
            s => s.Probe.Before = b => { s.Stop.Cancel(); return b; });
        await Case("cancel at stage ACK", "cancelled", staged + cleanup, s => s.Transport.OnBegin = s.Stop.Cancel);
        await Case("cancel before commit", "cancelled", checkedReady + cleanup,
            s => s.Ready = _ => { s.Stop.Cancel(); return true; });
        await Case("cancel at commit ACK", "cancelled", commit + cleanup, s => s.Transport.OnCommit = s.Stop.Cancel);
        await Case("cancel after commit", "cancelled", success + " rollback", s => s.Transport.OnDispose = s.Stop.Cancel);
        await Case("cancel during final capture", "cancelled", success + " rollback", s =>
        {
            bool released = false;
            s.Transport.OnDispose = () => released = true;
            s.Capture = () =>
            {
                if (released) s.Stop.Cancel();
                return s.Current;
            };
        });
        await Case("cancel after commit, revoke ACK lost", "rollback-unconfirmed", success + " rollback", s =>
        {
            s.Transport.OnDispose = s.Stop.Cancel;
            s.Transport.OnRollback = () => throw new IOException();
        });

        await Case("network changed before stage", "network-changed", "before",
            s => s.Probe.Before = b => { s.Current = s.Current with { Network = "stand-B" }; return b; });
        await Case("PID changed at stage", "network-changed", staged + cleanup,
            s => s.Transport.OnBegin = () => s.Current = s.Current with { EnginePid = 4704 });
        await Case("same PID reused", "network-changed", measured + cleanup,
            s => s.Probe.After = b => { s.Current = s.Current with { EngineStarted = 123457 }; return b; });
        await Case("transient context failure discards samples", "network-changed", measured + cleanup, s =>
        {
            bool unavailable = false;
            s.Probe.After = b => { unavailable = true; return b; };
            s.Capture = () =>
            {
                if (!unavailable) return s.Current;
                unavailable = false;
                throw new InvalidOperationException();
            };
        });
        await Case("generation changed before commit", "network-changed", checkedReady + cleanup,
            s => s.Ready = _ => { s.Current = s.Current with { Generation = 8 }; return true; });
        await Case("PID changed at commit ACK", "network-changed", commit + cleanup,
            s => s.Transport.OnCommit = () => s.Current = s.Current with { EnginePid = 4704 });
        await Case("network changed after commit", "network-changed", success + " rollback",
            s => s.Transport.OnDispose = () => s.Current = s.Current with { Network = "stand-B" });
        await Case("network changed, revoke ACK lost", "rollback-unconfirmed", success + " rollback", s =>
        {
            s.Transport.OnDispose = () => s.Current = s.Current with { Network = "stand-B" };
            s.Transport.OnRollback = () => throw new IOException();
        });

        using (var stand = new RecoveryStand47())
        {
            var recovery = stand.Create();
            Task<RecoveryReport>? overlapping = null;
            stand.Probe.Before = batch => { overlapping = recovery.RunAsync(stand.Stop.Token); return batch; };
            var first = await recovery.RunAsync(stand.Stop.Token);
            Check(first.Committed && overlapping != null &&
                (await overlapping) is { Status: "busy", Applied: false, Committed: false } &&
                string.Join(" ", stand.Calls) == success, "recovery overlapping check never takes a second lease");
        }

        if (failures.Count != 0) throw new Exception("Recovery47:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
    }
}
