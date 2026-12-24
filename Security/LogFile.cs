// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.Security;

/// <summary>The log on disk. A full file gets a number and the last three are kept, so the history never disappears entirely.</summary>
internal static class LogFile
{
    internal const int SizeLimit = 1 << 20, OlderFiles = 3;

    /// <summary>A read-only folder or a full disk must not stop the program, so the error is ignored.</summary>
    public static void Append(string file, string line)
    {
        try
        {
            try { if (new FileInfo(file) is { Exists: true, Length: > SizeLimit }) Rotate(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // someone holds an older file; new entries matter more than the size
            File.AppendAllText(file, line + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Rotate(string file)
    {
        for (int i = OlderFiles; i > 0; i--)
        {
            string older = i == 1 ? file : Numbered(file, i - 1);
            if (File.Exists(older)) File.Move(older, Numbered(file, i), true);
        }
    }

    internal static string Numbered(string file, int i) => Path.ChangeExtension(file, i + Path.GetExtension(file));
}
