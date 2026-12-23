// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.Zabezpieczenia;

internal static class ZapisPliku
{
    /// <summary>Stary plik znika dopiero, gdy nowy lezy caly na dysku. Bez tego brak miejsca albo pradu niszczylby jedyna dobra kopie.</summary>
    public static void Calosc(string plik, byte[] dane)
    {
        string tmp = $"{plik}.{Guid.NewGuid():N}.tmp";   // nazwy nie da sie zgadnac i podlozyc wczesniej dowiazania
        try
        {
            using (var s = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                s.Write(dane);
                s.Flush(true);
            }
            File.Move(tmp, plik, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // moga w nim byc klucze
            throw;
        }
    }
}
