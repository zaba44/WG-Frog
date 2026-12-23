// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace FrogVXLAN.Usluga;

/// <summary>
/// Pilnuje, zeby do uslugi trafily tylko pliki, ktorym program juz ufa. Usluga ma pelne prawa do komputera, a folder programu
/// moze zmieniac kazdy program uzytkownika, takze wtedy, gdy okno jest otwarte.
/// </summary>
internal static unsafe partial class Oryginal
{
    /// <summary>SHA-256 bibliotek z wireguard-nt-1.1.zip. Przy zmianie wersji wireguard.dll trzeba je zmienic; pilnuje tego test.</summary>
    public static readonly IReadOnlyDictionary<string, string> Biblioteki = new Dictionary<string, string>
    {
        [@"amd64\wireguard.dll"] = "b1b85e072c45d81358be29d94c599dc76652f912be8c0f0a41e2d5d89a6461d3",
        [@"arm64\wireguard.dll"] = "75bcdc025d6c00e8315af5d62b869d760ca6a253fc82d70f146e789f059a3e0c",
        [@"x86\wireguard.dll"] = "9b292e9e912177df5b99979fb36cc2552ef7428f089f48ef2d524e27d51f7c15",
    };

    /// <summary>Kopiuje same znane biblioteki i sprawdza kopie, bo tylko jej nikt juz nie podmieni.</summary>
    public static void KopiujBiblioteki(string skad, string dokad)
    {
        foreach (var (nazwa, suma) in Biblioteki)
        {
            string plik = Path.Combine(skad, nazwa), cel = Path.Combine(dokad, nazwa);
            if (!File.Exists(plik)) continue;   // brak tej potrzebnej wykryje Kopiuj
            Directory.CreateDirectory(Path.GetDirectoryName(cel)!);
            File.Copy(plik, cel, true);
            using FileStream f = File.OpenRead(cel);
            if (!Convert.ToHexString(SHA256.HashData(f)).Equals(suma, StringComparison.OrdinalIgnoreCase)) throw Podmieniony(plik);
        }
    }

    /// <summary>
    /// Poki plik jest tak otwarty, nikt nie zmieni mu nazwy ani go nie podmieni. .NET doczytuje z exe kolejne czesci programu
    /// po nazwie pliku, wiec podlozony plik dostalby prawa administratora juz w otwartym oknie.
    /// </summary>
    public static FileStream? Zablokuj(string plik)
    {
        try { return new FileStream(plik, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }   // trzyma go inny program; zostaje sprawdzenie przy kopiowaniu
    }

    /// <summary>Kopiuje exe, z ktorego dziala ten proces. Uruchomionego pliku nie da sie nadpisac, ale da sie zmienic mu nazwe i podlozyc inny.</summary>
    public static void KopiujProgram(string plik, string cel)
    {
        using FileStream z = new(plik, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!ToObraz(z.SafeFileHandle, GetModuleHandle(null))) throw Podmieniony(plik);
        using FileStream k = File.Create(cel);
        z.CopyTo(k);
    }

    /// <summary>Czy otwarty plik to ten sam, z ktorego Windows wczytal modul. Windows podaje jego obecna nazwe, takze po zmianie.</summary>
    internal static bool ToObraz(SafeFileHandle plik, nint modul)
    {
        const int n = 32768;
        const uint nt = 2, otwarta = 8;   // VOLUME_NAME_NT, FILE_NAME_OPENED (krotka nazwa 8.3 zostaje krotka)
        var b = new char[n];
        fixed (char* p = b)
        {
            uint d = GetMappedFileName(-1, modul, p, n);
            if (d == 0) return false;
            string obraz = new(p, 0, (int)d);
            foreach (uint jak in new[] { nt, nt | otwarta })
                if (GetFinalPathNameByHandle(plik, p, n, jak) is > 0 and < n and var ile && obraz.Equals(new string(p, 0, (int)ile), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static InvalidOperationException Podmieniony(string plik) => new(T(
        $"Plik {plik} nie jest oryginalny albo jest uszkodzony, więc usługa go nie dostanie. Zamknij program całkowicie i rozpakuj WG-Frog od nowa z pobranej paczki.",
        $"The file {plik} is not the original one or is damaged, so the service will not get it. Exit the program completely and unpack WG-Frog again from the downloaded package."));

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? nazwa);
    [LibraryImport("kernel32.dll", EntryPoint = "K32GetMappedFileNameW")]
    private static partial uint GetMappedFileName(nint proces, nint adres, char* nazwa, uint n);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW")]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle plik, char* nazwa, uint n, uint jak);
}
