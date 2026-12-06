using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace Luma;

internal static class Diagnostics
{
    private static readonly Dictionary<string, long> written = new(StringComparer.Ordinal);

    public static void LastError(string operation) => Win32(operation, Marshal.GetLastPInvokeError());

    public static void Win32(string operation, int code) =>
        Message(code == 0 ? $"{operation}: failed without an extended Win32 error." :
            $"{operation}: Win32 {code} ({new Win32Exception(code).Message})");

    public static void Message(string message)
    {
        long now = Environment.TickCount64;
        if (written.TryGetValue(message, out long previous) && now - previous < 30_000)
            return;
        if (written.Count >= 64 && !written.ContainsKey(message))
            written.Clear();
        written[message] = now;
        Trace.TraceWarning(message);

        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luma");
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, "overlay.log");
            string line = $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}";
            if (File.Exists(file) && new FileInfo(file).Length >= 128 * 1024)
                File.WriteAllText(file, line);
            else
                File.AppendAllText(file, line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException) { }
    }
}
