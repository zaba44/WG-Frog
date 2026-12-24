// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.Security;

internal static class FileSaver
{
    /// <summary>The old file disappears only when the new one is completely on disk. Without this a full disk or a power cut would destroy the only good copy.</summary>
    public static void Save(string file, byte[] data)
    {
        string tmp = $"{file}.{Guid.NewGuid():N}.tmp";   // the name cannot be guessed and a link planted in advance
        try
        {
            using (var s = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                s.Write(data);
                s.Flush(true);
            }
            File.Move(tmp, file, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // it may contain keys
            throw;
        }
    }
}
