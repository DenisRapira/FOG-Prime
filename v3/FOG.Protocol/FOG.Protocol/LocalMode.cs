using System;
using System.IO;

namespace FOG.Protocol;

public static class LocalMode
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetEnvironmentVariable("FOG_PRIME_EXPERIMENTAL_TARGETED_RECOVERY")=="1" ? "FOG Prime Targeted Prototype" : "FOG Prime");
    private static string Flag => Path.Combine(DirectoryPath,"adaptive-apps-v1.enabled");
    public static bool Enabled => File.Exists(Flag);
    public static void Set(bool enabled)
    {
        if(enabled)
        {
            Directory.CreateDirectory(DirectoryPath);
            using var flag=new FileStream(Flag,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read);
        }
        else File.Delete(Flag);
    }
}
