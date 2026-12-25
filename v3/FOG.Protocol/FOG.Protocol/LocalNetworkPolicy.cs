#nullable enable
using System;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace FOG.Protocol;

[SupportedOSPlatform("windows")]
public static class LocalNetworkPolicy
{
    private const string InternetSettings = @"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";

    // A user-scoped proxy preference is not an enabled proxy. Unknown settings stay protected.
    internal static bool IsDefaultValue(string name, object? value) =>
        name.Equals("ProxySettingsPerUser",StringComparison.OrdinalIgnoreCase) && value is 1 ||
        name.Equals("CallLegacyWCMPolicies",StringComparison.OrdinalIgnoreCase) && value is 0;

    internal static bool IsEmptyCache(string name,int values,int children) =>
        name.Equals("Cache",StringComparison.OrdinalIgnoreCase) && values==0 && children==0;

    private static bool DefaultsOnly(RegistryKey key)
    {
        foreach (var name in key.GetValueNames())
            if (key.GetValueKind(name)!=RegistryValueKind.DWord || !IsDefaultValue(name,key.GetValue(name)))
                return false;
        foreach (var name in key.GetSubKeyNames())
        {
            using var child=key.OpenSubKey(name);
            if (child==null || !IsEmptyCache(name,child.ValueCount,child.SubKeyCount)) return false;
        }
        return true;
    }

    internal static string JoinPolicy(int error, int status) =>
        error!=0 ? "unknown" : status switch { 1 or 2 => "direct", 3 => "managed", _ => "unknown" };

    private static string LocalJoinPolicy()
    {
        int error=NetGetJoinInformation(0,out var buffer,out var status);
        try { return JoinPolicy(error,status); }
        finally { if(buffer!=0) NetApiBufferFree(buffer); }
    }

    // Do not fetch a PAC file or infer a corporate network from a home router's DNS suffix.
    public static string Read()
    {
        try
        {
            foreach (var name in new[] {"HTTPS_PROXY","HTTP_PROXY","ALL_PROXY"})
                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))) return "proxy";

            foreach (var path in new[]{@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient",
                                      @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig"})
            {
                using var rule = Registry.LocalMachine.OpenSubKey(path);
                if (rule!=null && (rule.SubKeyCount>0 || rule.ValueCount>0)) return "managed";
            }
            if (!string.IsNullOrWhiteSpace(IPGlobalProperties.GetIPGlobalProperties().DomainName)) return "managed";
            using (var settings=Registry.LocalMachine.OpenSubKey(InternetSettings))
            {
                if (settings!=null && (settings.ValueCount!=0 || settings.SubKeyCount!=0))
                {
                    if (!DefaultsOnly(settings)) return "managed";
                    var join=LocalJoinPolicy();
                    if (join!="direct") return join;
                }
            }
            foreach (var hive in new[]{Registry.CurrentUser, Registry.LocalMachine})
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                if (key?.GetValue("ProxyEnable") is int enabled && enabled!=0 ||
                    key?.GetValue("AutoConfigURL") is string url && !string.IsNullOrWhiteSpace(url))
                    return "proxy";
            }
            if (!WinHttpGetDefaultProxyConfiguration(out var info)) return "unknown";
            try { return info.Type==1 ? "direct" : "proxy"; }
            finally
            {
                if(info.Proxy!=0) GlobalFree(info.Proxy);
                if(info.Bypass!=0) GlobalFree(info.Bypass);
            }
        }
        catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException or IOException or
            NetworkInformationException or DllNotFoundException or EntryPointNotFoundException)
        { return "unknown"; }
    }

    [DllImport("netapi32.dll", ExactSpelling=true)]
    private static extern int NetGetJoinInformation(nint server, out nint name, out int status);
    [DllImport("netapi32.dll", ExactSpelling=true)]
    private static extern int NetApiBufferFree(nint buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyInfo { public int Type; public nint Proxy, Bypass; }
    [DllImport("winhttp.dll")] private static extern bool WinHttpGetDefaultProxyConfiguration(out ProxyInfo info);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
