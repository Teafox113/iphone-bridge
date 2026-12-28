using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace IPhoneBridge.Setup;

internal static class Installation
{
    public static readonly string Version = typeof(Installation).Assembly.GetName().Version.ToString(3);
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "iPhone Bridge");
    private const string Executable = "IPhoneBridge.Windows.exe";
    public static readonly string AppPath = Path.Combine(Folder, Executable);
    private static readonly string IconPath = Path.Combine(Folder, "phone-bridge-" + Version + ".ico");
    private static readonly string ShortcutFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "iPhone Bridge");
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\IPhoneBridge";

    public static Stream Payload(string name) =>
        typeof(Installation).Assembly.GetManifestResourceStream("IPhoneBridge.Setup.Payload." + name)
            ?? throw new InvalidOperationException("安裝檔缺少必要元件 " + name + "。請重新下載。");

    // Stage each file alongside its destination, so File.Replace works even if
    // the user's Start menu is redirected to a separate volume.
    private sealed class PendingFile
    {
        private readonly string _path;
        public readonly string Staging;
        private readonly string _backup;
        private bool _replaced;
        private bool _created;

        public PendingFile(string path)
        {
            _path = path;
            string id = Guid.NewGuid().ToString("N");
            Staging = Path.Combine(Path.GetDirectoryName(path), id + Path.GetExtension(path));
            _backup = Staging + ".bak";
        }

        public void Commit()
        {
            if (File.Exists(_path))
            {
                File.Replace(Staging, _path, _backup);
                _replaced = true;
            }
            else
            {
                File.Move(Staging, _path);
                _created = true;
            }
        }

        public void Finish(bool success)
        {
            if (!success)
            {
                if (_replaced) File.Replace(_backup, _path, null);
                if (_created) File.Delete(_path);
            }
            if (success && _replaced) File.Delete(_backup);
            File.Delete(Staging);
        }
    }

    public static void Install(IProgress<int> progress)
    {
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(ShortcutFolder);
        string? lastIcon = null;
        using (var previous = Registry.CurrentUser.OpenSubKey(UninstallKey))
        {
            if (previous?.GetValue("DisplayVersion") is string prior &&
                System.Version.TryParse(prior, out var priorVersion) && priorVersion.Build >= 0)
                lastIcon = Path.Combine(Folder, "phone-bridge-" + priorVersion.ToString(3) + ".ico");
        }
        var changes = new List<PendingFile>();
        bool success = false;
        try
        {
            var files = new Dictionary<string, string>
            {
                [Executable] = AppPath,
                ["phone-bridge.ico"] = IconPath,
                ["uninstall.ps1"] = Path.Combine(Folder, "uninstall.ps1"),
                ["LICENSE"] = Path.Combine(Folder, "LICENSE"),
                ["THIRD-PARTY-NOTICES.txt"] = Path.Combine(Folder, "THIRD-PARTY-NOTICES.txt")
            };

            long installedBytes = 0;
            foreach (var file in files)
            {
                var pending = new PendingFile(file.Value);
                changes.Add(pending);
                using var source = Payload(file.Key);
                using var target = new FileStream(pending.Staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                source.CopyTo(target);
                installedBytes += target.Length;
                progress.Report(10 + changes.Count * 12);
            }
            var shortcut = new PendingFile(Path.Combine(ShortcutFolder, "iPhone Bridge.lnk"));
            changes.Add(shortcut);
            CreateShortcut(shortcut.Staging);
            foreach (var change in changes) change.Commit();
            progress.Report(90);
            RegisterUninstaller(installedBytes);
            success = true;
        }
        finally
        {
            foreach (var change in changes.AsEnumerable().Reverse())
            {
                try { change.Finish(success); }
                catch (IOException) { /* Keep any backup when Windows still has the file open. */ }
                catch (UnauthorizedAccessException) { }
            }
        }

        try
        {
            if (lastIcon != null && !string.Equals(lastIcon, IconPath, StringComparison.OrdinalIgnoreCase))
                File.Delete(lastIcon);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        progress.Report(100);
    }

    private static void CreateShortcut(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("無法存取 Windows 捷徑服務。");
        object shell = Activator.CreateInstance(type);
        try
        {
            dynamic shortcut = ((dynamic)shell).CreateShortcut(path);
            try
            {
                shortcut.TargetPath = AppPath;
                shortcut.WorkingDirectory = Folder;
                shortcut.Description = "在 Windows 與 iPhone 或 Android 之間雙向傳檔";
                shortcut.IconLocation = IconPath + ",0";
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static void RegisterUninstaller(long installedBytes)
    {
        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe");
        var script = Path.Combine(Folder, "uninstall.ps1");
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey, writable: true)
            ?? throw new InvalidOperationException("無法建立解除安裝資訊。");
        key.SetValue("DisplayName", "iPhone Bridge");
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", "floofyfox");
        key.SetValue("InstallLocation", Folder);
        key.SetValue("DisplayIcon", IconPath);
        key.SetValue("EstimatedSize", (int)((installedBytes + 1023) / 1024), RegistryValueKind.DWord);
        key.SetValue("UninstallString", $"\"{ps}\" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{script}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }
}
