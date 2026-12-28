using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace IPhoneBridge.Windows;

public enum FolderLayout { Flat, Date, Type, DateThenType }

public sealed partial class LocalTransferServer
{
    private FolderLayout _layout;

    private static string FileCategory(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".png" or ".heic" or ".heif" or ".avif" or
        ".webp" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".dng" or ".raw" or ".cr2" or ".cr3" or
        ".arw" or ".nef" or ".raf" or ".rw2" or ".orf" or ".svg" => "照片",
        ".mp4" or ".mov" or ".m4v" or ".avi" or ".mkv" or ".wmv" or ".webm" or ".3gp" or
        ".3g2" or ".mpg" or ".mpeg" or ".mts" or ".m2ts" or ".flv" or ".vob" or ".ogv" => "影片",
        ".mp3" or ".m4a" or ".m4b" or ".aac" or ".ogg" or ".oga" or ".opus" or ".flac" or
        ".wav" or ".aiff" or ".aif" or ".alac" or ".amr" or ".wma" or ".caf" or ".mid" => "音訊",
        ".txt" or ".md" or ".rtf" or ".pdf" or ".docx" or ".doc" or ".xlsx" or ".xls" or ".pptx" or
        ".ppt" or ".csv" or ".tsv" or ".odt" or ".ods" or ".odp" or ".epub" or ".pages" or
        ".numbers" or ".key" or ".html" or ".htm" or ".xml" or ".json" => "文件",
        _ => "其他"
    };

    // Open each generated directory itself, never a junction target. Deny sharing for delete
    // while letting parallel transfers add their own files to the same category.
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle OpenInboxDirectory(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    private static SafeFileHandle PinDirectory(string path)
    {
        const uint backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000;
        const uint listDirectoryAndReadAttributes = 0x00000081;
        var handle = OpenInboxDirectory(path, listDirectoryAndReadAttributes, FileShare.ReadWrite, IntPtr.Zero,
            FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid || (File.GetAttributes(handle) &
                (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new UnauthorizedAccessException();
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private string SaveToInbox(string source, string root, string name, DateTime receivedAt, CancellationToken token)
    {
        // Partial data stays in the user-selected root. Classify only upon successful completion,
        // even when a large transfer crosses midnight.
        var folder = root;
        SafeFileHandle CreateAndPin(string segment)
        {
            token.ThrowIfCancellationRequested();
            folder = Directory.CreateDirectory(Path.Combine(folder, segment)).FullName;
            return PinDirectory(folder);
        }
        using var date = _layout is FolderLayout.Date or FolderLayout.DateThenType
            ? CreateAndPin(receivedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null;
        using var type = _layout is FolderLayout.Type or FolderLayout.DateThenType
            ? CreateAndPin(FileCategory(name)) : null;
        return MoveWithoutOverwrite(source, folder, name, token);
    }

    private static bool ReceiptExists(string root, string path, long size)
    {
        try
        {
            // Only paths from a successful local move reach this method.
            var folder = Path.GetDirectoryName(path)!;
            var parent = string.Equals(root, folder, StringComparison.OrdinalIgnoreCase)
                ? null : Path.GetDirectoryName(folder);
            using var first = parent is not null && !string.Equals(root, parent, StringComparison.OrdinalIgnoreCase)
                ? PinDirectory(parent) : null;
            using var last = parent is not null ? PinDirectory(folder) : null;
            var file = new FileInfo(path);
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
