#nullable enable
using System;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Protocol;

// Bounded, unauthenticated protocol check. No token, Identify, account or audio traffic.
public static class GatewayHandshake
{
	public static async Task<int?> MeasureHeartbeatAsync(WebSocket socket, CancellationToken token, TimeProvider? clock = null)
    {
        byte[]? hello = await ReadGatewayMessageAsync(socket, token);
        if (hello == null || !IsGatewayHello(hello)) return null;

        // Only time this round trip. DNS, TLS, the WebSocket upgrade and HELLO are already complete.
        clock ??= TimeProvider.System;
        var heartbeat = new ArraySegment<byte>("{\"op\":1,\"d\":null}"u8.ToArray());
        long start = clock.GetTimestamp();
        await socket.SendAsync(heartbeat, WebSocketMessageType.Text, true, token);
        byte[]? ack = await ReadGatewayMessageAsync(socket, token);
        var elapsed = clock.GetElapsedTime(start).TotalMilliseconds;
        if (ack == null || elapsed < 0 || elapsed > int.MaxValue) return null;
        try
        {
            using var json = JsonDocument.Parse(ack);
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("op", out var op) && op.ValueKind == JsonValueKind.Number &&
                op.TryGetInt32(out int code) && code == 11 ? (int)Math.Round(elapsed) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

	private static async Task<byte[]?> ReadGatewayMessageAsync(WebSocket socket, CancellationToken cancellationToken)
	{
		byte[] buffer = new byte[8192];
		int length = 0;
		for (int frames = 0; frames < 64; frames++)
		{
			if (length >= buffer.Length)
			{
				break;
			}
			WebSocketReceiveResult webSocketReceiveResult = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), cancellationToken);
			if (webSocketReceiveResult.MessageType != WebSocketMessageType.Text)
			{
				return null;
			}
			length += webSocketReceiveResult.Count;
			if (webSocketReceiveResult.EndOfMessage)
			{
				return buffer[..length];
			}
		}
		return null;
	}

	public static bool IsGatewayHello(ReadOnlyMemory<byte> bytes)
	{
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(bytes);
			JsonElement rootElement = jsonDocument.RootElement;
			JsonElement value;
			int value2;
			JsonElement value3;
			JsonElement value4;
			double value5;
			return rootElement.ValueKind == JsonValueKind.Object && rootElement.TryGetProperty("op", out value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out value2) && value2 == 10 && rootElement.TryGetProperty("d", out value3) && value3.ValueKind == JsonValueKind.Object && value3.TryGetProperty("heartbeat_interval", out value4) && value4.ValueKind == JsonValueKind.Number && value4.TryGetDouble(out value5) && value5 > 0.0 && double.IsFinite(value5);
		}
		catch (JsonException)
		{
			return false;
		}
	}
}
