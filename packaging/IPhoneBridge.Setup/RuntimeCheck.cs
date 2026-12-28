using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace IPhoneBridge.Setup;

internal static class RuntimeCheck
{
    // A .NET 10 apphost uses one installation. Combining frameworks found
    // in an SDK cache and a system installation would give a false positive.
    private static string ResolveRoot()
    {
        foreach (var name in new[] { "DOTNET_ROOT_X64", "DOTNET_ROOT" })
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value) && Directory.Exists(value))
                return value;
        }

        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var registered = machine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
        if (registered?.GetValue("InstallLocation") is string root && !string.IsNullOrWhiteSpace(root))
            return root;

        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        return string.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432"), "ARM64",
            StringComparison.OrdinalIgnoreCase) || (!File.Exists(Path.Combine(defaultRoot, "dotnet.exe")) && Directory.Exists(Path.Combine(defaultRoot, "x64")))
            ? Path.Combine(defaultRoot, "x64") : defaultRoot;
    }

    private static Version? LatestFramework(string root, string name, string marker)
    {
        var folder = Path.Combine(root, "shared", name);
        if (!Directory.Exists(folder)) return null;
        return Directory.EnumerateDirectories(folder)
            .Where(dir => File.Exists(Path.Combine(dir, name + ".deps.json")) && File.Exists(Path.Combine(dir, marker)))
            .Select(dir => Version.TryParse(Path.GetFileName(dir), out var version) ? version : null)
            .Where(v => v != null && v.Major == 10 && v.Minor == 0 && v.Build >= 0 && v.Revision == -1)
            .OrderByDescending(v => v)
            .FirstOrDefault();
    }

    private static bool IsX64Host(string path)
    {
        if (!File.Exists(path)) return false;
        using var file = new BinaryReader(File.OpenRead(path));
        if (file.BaseStream.Length < 64 || file.ReadUInt16() != 0x5a4d) return false;
        file.BaseStream.Position = 0x3c;
        int offset = file.ReadInt32();
        if (offset < 0 || offset > file.BaseStream.Length - 6) return false;
        file.BaseStream.Position = offset;
        return file.ReadUInt32() == 0x4550 && file.ReadUInt16() == 0x8664;
    }

    public static string? RequiredAction()
    {
        var root = ResolveRoot();
        var host = Path.Combine(root, "host", "fxr");
        if (!IsX64Host(Path.Combine(root, "dotnet.exe")) || !Directory.Exists(host) ||
            !Directory.EnumerateDirectories(host).Any(dir =>
                Version.TryParse(Path.GetFileName(dir), out var v) && v.Major >= 10 &&
                File.Exists(Path.Combine(dir, "hostfxr.dll"))))
            return "請安裝 .NET Desktop Runtime 和 ASP.NET Core Runtime。";

        var desktop = LatestFramework(root, "Microsoft.WindowsDesktop.App", "System.Windows.Forms.dll");
        var asp = LatestFramework(root, "Microsoft.AspNetCore.App", "Microsoft.AspNetCore.dll");
        var core = LatestFramework(root, "Microsoft.NETCore.App", "coreclr.dll");
        var missing = new List<string>();
        if (desktop == null) missing.Add(".NET Desktop Runtime");
        if (asp == null) missing.Add("ASP.NET Core Runtime");
        if (missing.Count > 0) return "請安裝 " + string.Join(" 和 ", missing) + "。";

        // The desktop and web runtimes require at least the corresponding
        // .NET Core patch. A partial runtime update can leave them out of sync.
        if (core == null || core < desktop || core < asp)
            return "請更新 .NET Runtime 至最新的 10.0 修補版本。";
        return null;
    }
}
