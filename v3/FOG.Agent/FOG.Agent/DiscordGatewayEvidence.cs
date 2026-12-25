using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace FOG.Agent;

internal static class DiscordGatewayEvidence
{
	internal static (bool? Gateway, bool? Voice, bool VoiceIdle) Read(DateTimeOffset since)
	{
		string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", "logs", "renderer_js.log");
		try
		{
			using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			bool flag = fileStream.Length > 65536;
			if (flag)
			{
				fileStream.Seek(-65536L, SeekOrigin.End);
			}
			byte[] array = new byte[65536];
			int count = fileStream.ReadAtLeast(array, array.Length, throwOnEndOfStream: false);
			string text = Encoding.UTF8.GetString(array, 0, count);
			if (flag)
			{
				int num = text.IndexOf('\n');
				text = ((num < 0) ? "" : text.Substring(num + 1));
			}
			DateTimeOffset now = DateTimeOffset.Now;
			return (Gateway: Parse(text, since, now), Voice: ParseVoice(text, since, now), VoiceIdle: IsVoiceIdle(text, since, now));
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			return (Gateway: null, Voice: null, VoiceIdle: false);
		}
	}

	internal static bool IsVoiceIdle(string text, DateTimeOffset since, DateTimeOffset now)
	{
		bool result = false;
		DateTimeOffset dateTimeOffset = since;
		string[] array = text.Split('\n');
		foreach (string text2 in array)
		{
			if (text2.Length < 25 || !text2.Contains("[RTCControlSocket(default)]", StringComparison.Ordinal) || !DateTimeOffset.TryParseExact(text2.AsSpan(1, 23), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var result2) || result2 < dateTimeOffset || result2 > now || now - result2 > TimeSpan.FromSeconds(120L))
			{
				continue;
			}
			if (text2.Contains("[RTCControlSocket(default)] CLOSE", StringComparison.Ordinal))
			{
				result = true;
			}
			else
			{
				if (!text2.Contains("[CONNECT]", StringComparison.Ordinal))
				{
					continue;
				}
				result = false;
			}
			dateTimeOffset = result2;
		}
		return result;
	}

	internal static bool? ParseVoice(string text, DateTimeOffset since, DateTimeOffset now)
	{
		bool? result = null;
		DateTimeOffset dateTimeOffset = since;
		string[] array = text.Split('\n');
		foreach (string text2 in array)
		{
			if (text2.Length < 25 || text2[0] != '[' || text2[24] != ']' || !DateTimeOffset.TryParseExact(text2.AsSpan(1, 23), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var result2) || result2 < dateTimeOffset || result2 > now || now - result2 > TimeSpan.FromSeconds(120L))
			{
				continue;
			}
			bool flag = text2.Contains("[RTCControlSocket(default)]", StringComparison.Ordinal);
			bool flag2 = text2.Contains("[RTCConnection(", StringComparison.Ordinal) && text2.Contains(", default)]", StringComparison.Ordinal);
			if (!flag && !flag2)
			{
				continue;
			}
			if (flag2 && text2.Contains("=> RTC_CONNECTED", StringComparison.Ordinal))
			{
				result = true;
			}
			else if (flag && text2.Contains("did not receive OP_HELLO in time", StringComparison.Ordinal))
			{
				result = false;
			}
			else
			{
				if (!flag2 || (!text2.Contains("=> DISCONNECTED", StringComparison.Ordinal) && !text2.Contains("=> RTC_DISCONNECTED", StringComparison.Ordinal)))
				{
					continue;
				}
				result = null;
			}
			dateTimeOffset = result2;
		}
		return result;
	}

	internal static bool? Parse(string text, DateTimeOffset since, DateTimeOffset now)
	{
		bool? result = null;
		DateTimeOffset dateTimeOffset = since;
		string[] array = text.Split('\n');
		foreach (string text2 in array)
		{
			if (text2.Length >= 25 && text2[0] == '[' && text2[24] == ']' && text2.Contains("[GatewaySocket]", StringComparison.Ordinal) && DateTimeOffset.TryParseExact(text2.AsSpan(1, 23), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var result2) && !(result2 < dateTimeOffset) && !(result2 > now) && !(now - result2 > TimeSpan.FromSeconds(120L)))
			{
				bool? flag;
				if (text2.Contains("[READY]", StringComparison.Ordinal))
				{
					flag = true;
				}
				else
				{
					flag = (text2.Contains("did not receive OP_HELLO in time", StringComparison.Ordinal) ? new bool?(false) : ((bool?)null));
				}
				if (flag.HasValue)
				{
					dateTimeOffset = result2;
					result = flag;
				}
			}
		}
		return result;
	}
}
