using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FOG.WebView2;

internal sealed class WindowsRecoveryPlatform : IRecoveryPlatform
{
	private struct ProxyInfo
	{
		public uint Type;

		public nint Proxy;

		public nint Bypass;
	}

	private struct UserProxy
	{
		[MarshalAs(UnmanagedType.Bool)]
		public bool AutoDetect;

		public nint AutoConfig;

		public nint Proxy;

		public nint Bypass;
	}

    private readonly SemaphoreSlim _processGate = new(1,1);

    public Task<RecoverySnapshot> CaptureAsync(AdapterView adapter, CancellationToken token) =>
        Task.Run(() => Capture(adapter, token),token);

    private RecoverySnapshot Capture(AdapterView adapter, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		IReadOnlyList<AdapterView> source = WindowsAdapterView.Read();
		AdapterView adapterView = source.FirstOrDefault((AdapterView x) => x.Id == adapter.Id);
		string text = "";
		try
		{
			NetworkInterface[] array = (from x in NetworkInterface.GetAllNetworkInterfaces()
				where x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback && x.GetIPProperties().UnicastAddresses.Count > 0
				select x).ToArray();
			bool direct;
			string summary;
			if ((object)adapterView == null || !adapterView.Primary || !(adapterView.Status == "Подключён") || Enumerable.Count(source, (AdapterView x) => x.Primary) != 1)
			{
				text = "активный адаптер неоднозначен";
			}
			else if (array.Count(x=>x.GetIPProperties().GatewayAddresses.Count>0)!=1 || !array.Any(x=>x.Id==adapterView.Id && x.GetIPProperties().GatewayAddresses.Count>0))
			{
				text = "несколько активных интерфейсов; путь DNS неоднозначен";
			}
			else if (NetworkInterface.GetAllNetworkInterfaces().Any((NetworkInterface x) =>
			{
				bool flag = x.OperationalStatus == OperationalStatus.Up && x.NetworkInterfaceType != NetworkInterfaceType.Loopback;
				if (flag)
				{
					NetworkInterfaceType networkInterfaceType = x.NetworkInterfaceType;
					bool flag2 = ((networkInterfaceType == NetworkInterfaceType.Ppp || networkInterfaceType == NetworkInterfaceType.Tunnel) ? true : false);
					flag = flag2 || new string[8] { "vpn", "tun", "tap", "warp", "wireguard", "kosmos", "virtual", "openvpn" }.Any((string word) => (x.Name + " " + x.Description).Contains(word, StringComparison.OrdinalIgnoreCase));
				}
				return flag;
			}))
			{
				text = "обнаружен VPN или виртуальный туннель";
			}
			else if (FOG.Protocol.LocalNetworkPolicy.Read() != "direct" || adapterView.Dns is not {Length:>0})
			{
				text = "политика сети, прокси или DNS не определён";
			}
			else if (!TryReadProxy(out direct, out summary) || !direct)
			{
				text = "прокси, PAC/WPAD или неизвестная конфигурация";
			}
			else if (!HasRights())
			{
				text = "нужны права администратора";
			}
		}
		catch (Exception ex) when ((ex is NetworkInformationException || ex is SecurityException || ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			text = "не удалось безопасно проверить настройки";
		}
		bool safe = text.Length == 0;
		string attachment = (((object)adapterView == null) ? "missing" : string.Join('|', new string[2] { adapterView.Id, adapterView.Status }.Concat(adapterView.IPv4 ?? Array.Empty<string>()).Concat(adapterView.IPv6 ?? Array.Empty<string>()).Concat(adapterView.Gateway ?? Array.Empty<string>())));
		string[] source2 = adapterView?.Dns ?? Array.Empty<string>();
		return new RecoverySnapshot(adapter.Id, attachment, safe, text, new OriginalDns(DnsMode.Unknown, source2.Where((string x) => IPAddress.TryParse(x, out IPAddress address) && address.AddressFamily == AddressFamily.InterNetwork).ToArray(), DnsMode.Unknown, source2.Where((string x) => IPAddress.TryParse(x, out IPAddress address) && address.AddressFamily == AddressFamily.InterNetworkV6).ToArray()));
    }

    private static bool HasRights()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public async Task<DnsObservation> ResolveAsync(bool youtube,CancellationToken token)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(youtube ? "www.youtube.com." : "gateway.discord.gg.",token);
            return new DnsObservation(addresses.Length>0 ? DnsAnswer.Ok : DnsAnswer.NameError,[]);
        }
        catch(SocketException ex)
        {
            return new DnsObservation(ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData
                ? DnsAnswer.NameError : DnsAnswer.Unknown,[]);
        }
    }

    public async Task ClearCacheAsync(RecoverySnapshot snapshot,CancellationToken token)
    {
        var adapter=WindowsAdapterView.Read().FirstOrDefault(x=>x.Id==snapshot.AdapterId);
        if (adapter==null || !ConnectionRecovery.Stable(snapshot,await CaptureAsync(adapter,token)))
            throw new InvalidOperationException("Network changed");
        token.ThrowIfCancellationRequested();
        await RunFixedAsync("flushdns",token);
    }

    internal async Task<string> ReadProxySummaryAsync(CancellationToken token)
	{
		string basic = await RunFixedAsync("proxy", token);
		string text;
		try
		{
			text = await RunFixedAsync("advproxy", token);
		}
		catch (InvalidOperationException)
		{
			text = "show advproxy не поддерживается этой Windows.";
		}
		TryReadProxy(out bool _, out string summary);
		return Regex.Replace("WinHTTP:\n" + basic + "\n\nWinHTTP advanced:\n" + text + "\n\nПользовательский прокси:\n" + summary, "[^\\s;/:]+:[^@\\s;]+@", "[учётные данные скрыты]@");
	}

	private async Task<string> RunFixedAsync(string action, CancellationToken token)
	{
		await _processGate.WaitAsync(token);
		try
		{
			using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
			limit.CancelAfter(TimeSpan.FromSeconds(6L));
			string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.System);
			ProcessStartInfo processStartInfo = new ProcessStartInfo
			{
				FileName = Path.Combine(folderPath, action == "flushdns" ? "ipconfig.exe" : "netsh.exe"),
				UseShellExecute = false,
				CreateNoWindow = true,
				WindowStyle = ProcessWindowStyle.Hidden,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
            if (action == "flushdns") processStartInfo.ArgumentList.Add("/flushdns");
            else if (action is "proxy" or "advproxy")
            {
                processStartInfo.ArgumentList.Add("winhttp");
                processStartInfo.ArgumentList.Add("show");
                processStartInfo.ArgumentList.Add(action);
            }
            else throw new ArgumentOutOfRangeException(nameof(action));
            token.ThrowIfCancellationRequested();
            using Process process = Process.Start(processStartInfo) ?? throw new InvalidOperationException("Could not start fixed diagnostic");
			string result;
			try
			{
				Task<string> output = ReadBounded(process.StandardOutput, limit.Token);
				Task<string> task = ReadBounded(process.StandardError, limit.Token);
				InlineArray3<Task> buffer = default;
				buffer[0] = output;
				buffer[1] = task;
				buffer[2] = process.WaitForExitAsync(limit.Token);
				await Task.WhenAll(buffer);
				if (process.ExitCode != 0)
				{
					throw new IOException("Fixed diagnostic returned exit code " + process.ExitCode);
				}
				result = await output;
			}
			finally
			{
				if (!process.HasExited)
				{
					process.Kill(entireProcessTree: true);
					await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2L));
				}
			}
			return result;
		}
		finally
		{
			_processGate.Release();
		}
	}

	private static async Task<string> ReadBounded(StreamReader reader, CancellationToken token)
	{
		StringBuilder result = new StringBuilder();
		char[] buffer = new char[512];
		int num;
		while ((num = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
		{
			if (result.Length + num > 8192)
			{
				throw new IOException("Diagnostic output exceeds limit");
			}
			result.Append(buffer, 0, num);
		}
		return result.ToString();
	}

	[DllImport("winhttp.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool WinHttpGetDefaultProxyConfiguration(out ProxyInfo info);

	[DllImport("winhttp.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool WinHttpGetIEProxyConfigForCurrentUser(out UserProxy info);

	[DllImport("kernel32.dll")]
	private static extern nint GlobalFree(nint pointer);

	private static bool TryReadProxy(out bool direct, out string summary)
	{
		direct = false;
		summary = "Не удалось прочитать; изменения запрещены.";
		ProxyInfo info = default;
		UserProxy info2 = default;
		try
		{
			if (!WinHttpGetDefaultProxyConfiguration(out info) || !WinHttpGetIEProxyConfigForCurrentUser(out info2))
			{
				return false;
			}
			bool flag = info2.AutoConfig != IntPtr.Zero;
			bool flag2 = info2.Proxy != IntPtr.Zero;
			direct = info.Type == 1 && !info2.AutoDetect && !flag && !flag2;
			ref string reference = ref summary;
			string text;
			if (info2.AutoDetect)
			{
				text = "Автообнаружение WPAD включено (PAC не загружался).";
			}
			else if (flag)
			{
				text = "PAC настроен (не загружался).";
			}
			else
			{
				text = (flag2 ? "Задан пользовательский прокси." : "Явный пользовательский прокси не задан.");
			}
			reference = text;
			return true;
		}
		finally
		{
			nint[] array = new nint[5] { info.Proxy, info.Bypass, info2.AutoConfig, info2.Proxy, info2.Bypass };
			foreach (nint num in array)
			{
				if (num != IntPtr.Zero)
				{
					GlobalFree(num);
				}
			}
		}
	}
}
