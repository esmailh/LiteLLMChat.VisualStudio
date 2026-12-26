using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LiteLLM.Core;

/// <summary>Durable whole-file replacement shared by every JSON store. Windows ReplaceFileW intermittently
/// returns ERROR_UNABLE_TO_REMOVE_REPLACED (1175) when a watcher touches the destination; MoveFileExW with
/// REPLACE_EXISTING | WRITE_THROUGH renames over the destination without that delete race, and transient
/// sharing violations are retried without ever publishing a partial temporary file.</summary>
public static class AtomicFile
{
    private const uint MoveFileReplaceExisting = 0x00000001;
    private const uint MoveFileWriteThrough = 0x00000008;
    // Concurrent writers racing MoveFileEx over the same destination can report access denied rather than a
    // sharing violation for the loser; it is the same transient race and the bounded retry still fails closed.
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorUnableToRemoveReplaced = 1175;
    private static readonly object[] DestinationLocks = CreateDestinationLocks();

    private static object[] CreateDestinationLocks()
    {
        var locks = new object[64];
        for (var i = 0; i < locks.Length; i++) locks[i] = new object();
        return locks;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string existingFileName, string newFileName, uint flags);

    public static void WriteAllText(string path, string content, Encoding encoding, string? backupPath = null, Action<string>? validateStaged = null)
    {
        if (encoding == null) throw new ArgumentNullException(nameof(encoding));
        WriteAllBytes(path, encoding.GetBytes(content ?? ""), backupPath, validateStaged);
    }

    public static void WriteAllBytes(string path, byte[] bytes, string? backupPath = null, Action<string>? validateStaged = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("An atomic write path is required.", nameof(path));
        if (bytes == null) throw new ArgumentNullException(nameof(bytes));
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            validateStaged?.Invoke(temporary);
            if (!string.IsNullOrEmpty(backupPath) && File.Exists(fullPath))
            {
                var backup = Path.GetFullPath(backupPath!);
                var backupDirectory = Path.GetDirectoryName(backup);
                if (!string.IsNullOrEmpty(backupDirectory)) Directory.CreateDirectory(backupDirectory);
                var backupTemporary = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var source = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var destination = new FileStream(backupTemporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        source.CopyTo(destination);
                        destination.Flush(true);
                    }
                    MoveReplace(backupTemporary, backup);
                }
                finally { TryDelete(backupTemporary); }
            }
            MoveReplace(temporary, fullPath);
        }
        finally { TryDelete(temporary); }
    }

    private static void MoveReplace(string source, string destination)
    {
        var gate = DestinationLocks[StringComparer.OrdinalIgnoreCase.GetHashCode(destination) & (DestinationLocks.Length - 1)];
        lock (gate)
        {
            Exception? last = null;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                if (MoveFileExW(source, destination, MoveFileReplaceExisting | MoveFileWriteThrough)) return;
                var code = Marshal.GetLastWin32Error();
                var error = new IOException(new Win32Exception(code).Message, unchecked((int)0x80070000) | (code & 0xffff));
                last = error;
                if (!IsTransient(code) || attempt == 7) throw error;
                Thread.Sleep(15 << Math.Min(attempt, 5));
            }
            throw last!;
        }
    }

    private static bool IsTransient(int code) =>
        code == ErrorAccessDenied || code == ErrorSharingViolation || code == ErrorLockViolation || code == ErrorUnableToRemoveReplaced;

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
    }
}
