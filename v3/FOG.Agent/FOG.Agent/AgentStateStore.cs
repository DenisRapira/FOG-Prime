using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;
using Microsoft.Extensions.Options;

namespace FOG.Agent;

public sealed class AgentStateStore
{
	private readonly string _statePath;
    private long _lastSequence, _epoch;
    private sealed record Point(DateTime At, string Gateway, string Youtube, int? GatewayMs, int? YoutubeMs,
        bool? EngineChanged, StabilitySample? Stability);
    private readonly List<Point> _history = new(40);

    private void Observe(AgentSnapshot snapshot)
    {
        var report = snapshot.Connectivity;
        if (_epoch != snapshot.NetworkEpoch) _history.Clear();
        _epoch = snapshot.NetworkEpoch;
        if (!snapshot.EngineRunning || snapshot.TransportMode != "engine" ||
            report is not { Context: "home" } || !report.Fresh(snapshot.UpdatedAt))
        {
            _history.Clear();
            return;
        }
        var at = report.MeasuredAt.UtcDateTime;
        if (_history.Count > 0 && at < _history[^1].At) _history.Clear();
        _history.RemoveAll(p => snapshot.UpdatedAt.UtcDateTime - p.At > TimeSpan.FromMinutes(20));
        if (_history.Count > 0 && at == _history[^1].At) return;
        ServiceHealth Row(string name) => report.Components.FirstOrDefault(c => c.Service == name);
        string Status(string name) => Row(name)?.Status is "ok" or "retry-ok" or "failed" or "persistent"
            ? Row(name).Status : "unknown";
        int? Duration(string service, string probe) => Row(service)?.Attempts > 0 &&
            snapshot.Probes.FirstOrDefault(p => p.Name == probe) is { LatencyMs: >= 0 and <= 60000 } value
            ? value.LatencyMs : null;
        if (_history.Count == 40) _history.RemoveAt(0);
        _history.Add(new(at, Status("gateway"), Status("youtube"), Duration("gateway","gateway"),
            Duration("youtube","www.youtube.com"), snapshot.EngineChanged, snapshot.Stability));
    }

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly JsonSerializerOptions _json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		WriteIndented = false
	};

	public AgentStateStore(IOptions<AgentOptions> options)
	{
		string text = options.Value.ResolveDataDirectory();
		Directory.CreateDirectory(text);
		_statePath = Path.Combine(text, "state.json");
	}

	public async Task SaveAsync(AgentSnapshot snapshot, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
            if (snapshot.PublicationSequence > 0 && snapshot.PublicationSequence < _lastSequence) return;
            _lastSequence = Math.Max(_lastSequence, snapshot.PublicationSequence);
            Observe(snapshot);
            var state = JsonSerializer.SerializeToNode(snapshot, _json)!.AsObject();
            if (_history.Count > 0) state["history"] = JsonSerializer.SerializeToNode(_history, _json);
            string temporaryPath = _statePath + "." + Path.GetRandomFileName();
            bool created = false;
            try
            {
                await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                {
                    created = true;
                    await JsonSerializer.SerializeAsync(stream, state, _json, cancellationToken);
                }
                File.Move(temporaryPath, _statePath, overwrite: true);
                created = false;
            }
            finally { if (created) File.Delete(temporaryPath); }
		}
		finally
		{
			_gate.Release();
		}
	}
}
