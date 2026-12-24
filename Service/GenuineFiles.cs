// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace FrogVXLAN.Service;

/// <summary>
/// Makes sure the service gets only files the program already trusts. The service has full rights to the computer, and any of the user's
/// programs can change the program folder, also while the window is open.
/// </summary>
internal static unsafe partial class GenuineFiles
{
    /// <summary>SHA-256 of the libraries from wireguard-nt-1.1.zip. They must change together with wireguard.dll; a test checks this.</summary>
    public static readonly IReadOnlyDictionary<string, string> Libraries = new Dictionary<string, string>
    {
        [@"amd64\wireguard.dll"] = "b1b85e072c45d81358be29d94c599dc76652f912be8c0f0a41e2d5d89a6461d3",
        [@"arm64\wireguard.dll"] = "75bcdc025d6c00e8315af5d62b869d760ca6a253fc82d70f146e789f059a3e0c",
        [@"x86\wireguard.dll"] = "9b292e9e912177df5b99979fb36cc2552ef7428f089f48ef2d524e27d51f7c15",
    };

    /// <summary>Copies only the known libraries and verifies the copies, because nobody can replace those any more.</summary>
    public static void CopyLibraries(string source, string destination)
    {
        foreach (var (name, sum) in Libraries)
        {
            string file = Path.Combine(source, name), target = Path.Combine(destination, name);
            if (!File.Exists(file)) continue;   // ServiceInstaller.CopyProgram has already checked the needed one
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
            using FileStream f = File.OpenRead(target);
            if (!Convert.ToHexString(SHA256.HashData(f)).Equals(sum, StringComparison.OrdinalIgnoreCase)) throw Replaced(file);
        }
    }

    /// <summary>
    /// While the file is open like this, nobody can rename or replace it. .NET reads further parts of the program from the exe
    /// by file name, so a planted file would get administrator rights inside an already open window.
    /// </summary>
    public static FileStream? LockFile(string file)
    {
        try { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }   // another program holds it; the check while copying remains
    }

    /// <summary>Copies the exe this process runs from. A running file cannot be overwritten, but it can be renamed and another one planted.</summary>
    public static void CopyProgram(string file, string target)
    {
        using FileStream z = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!MatchesLoadedImage(z.SafeFileHandle, GetModuleHandle(null))) throw Replaced(file);
        using FileStream k = File.Create(target);
        z.CopyTo(k);
    }

    /// <summary>Whether the open file is the one Windows loaded the module from. Windows returns its current name, also after a rename.</summary>
    internal static bool MatchesLoadedImage(SafeFileHandle file, nint module)
    {
        const int n = 32768;
        const uint nt = 2, opened = 8;   // VOLUME_NAME_NT, FILE_NAME_OPENED (a short 8.3 name stays short)
        var b = new char[n];
        fixed (char* p = b)
        {
            uint d = GetMappedFileName(-1, module, p, n);
            if (d == 0) return false;
            string image = new(p, 0, (int)d);
            foreach (uint flags in new[] { nt, nt | opened })
                if (GetFinalPathNameByHandle(file, p, n, flags) is > 0 and < n and var count && image.Equals(new string(p, 0, (int)count), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static InvalidOperationException Replaced(string file) => new(T(
        $"Plik {file} nie jest oryginalny albo jest uszkodzony, więc usługa go nie dostanie. Zamknij program całkowicie i rozpakuj WG-Frog od nowa z pobranej paczki.",
        $"The file {file} is not the original one or is damaged, so the service will not get it. Exit the program completely and unpack WG-Frog again from the downloaded package."));

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);
    [LibraryImport("kernel32.dll", EntryPoint = "K32GetMappedFileNameW")]
    private static partial uint GetMappedFileName(nint process, nint address, char* name, uint n);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW")]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* name, uint n, uint flags);
}
