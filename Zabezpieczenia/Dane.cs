// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace FrogVXLAN.Zabezpieczenia;

/// <summary>
/// Folder z tunelami, ustawieniami i dziennikiem. Zwykle ten sam, z ktorego dziala program. Program uruchomiony po zalogowaniu dziala
/// z chronionej kopii, a dane ma dalej w folderze uzytkownika. Tam kazdy program moze podlozyc dowiazanie do pliku systemowego,
/// wiec taka kopia czyta i zapisuje dane bez praw administratora.
/// </summary>
internal static unsafe partial class Dane
{
    public static string Folder { get; private set; } = AppContext.BaseDirectory;

    /// <summary>Dziala chroniona kopia, a folder danych nalezy do uzytkownika.</summary>
    public static bool Osobno { get; private set; }

    private static readonly Lazy<SafeAccessTokenHandle> Token = new(Ograniczony);

    public static void Ustaw(string folder) => (Folder, Osobno) = (folder, true);

    public static T Jako<T>(Func<T> praca) => Osobno ? BezPraw(praca) : praca();
    public static void Jako(Action praca) => Jako(() => { praca(); return 0; });

    /// <summary>Z prawami, jakie mialby program uruchomiony bez zgody administratora. Praca musi byc krotka i w tym samym watku.</summary>
    public static T BezPraw<T>(Func<T> praca) => WindowsIdentity.RunImpersonated(Token.Value, praca);

    /// <summary>Czy zwykly program tego uzytkownika moze tu pisac.</summary>
    public static bool Zapisywalny(string folder)
    {
        string proba = Path.Combine(folder, $"WG-Frog-{Guid.NewGuid():N}.tmp");
        try
        {
            return BezPraw(() =>
            {
                using (new FileStream(proba, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Kopia wlasnego tokenu bez praw administratora i z poziomem zwyklego programu. Tokenu polaczonego (TokenLinkedToken) Windows nie daje
    /// w postaci, ktora otwieralaby pliki, chyba ze pyta usluga systemowa.
    /// </summary>
    private static SafeAccessTokenHandle Ograniczony()
    {
        const uint kopiuj = 2, czytaj = 8, zmien = 0x80, bezPrawAdministratora = 4;
        const int wlasciciel = 4, poziom = 25;
        if (OpenProcessToken(-1, kopiuj | czytaj | zmien, out SafeAccessTokenHandle moj) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        using (moj)
        {
            if (CreateRestrictedToken(moj, bezPrawAdministratora, 0, 0, 0, 0, 0, 0, out SafeAccessTokenHandle t) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                // Wlascicielem nowych plikow bylaby grupa administratorow, a jej ten token juz nie ma.
                Wpisz(t, wlasciciel, WindowsIdentity.GetCurrent().User!, 0);
                Wpisz(t, poziom, new SecurityIdentifier("S-1-16-8192"), 0x20);
                return t;
            }
            catch { t.Dispose(); throw; }
        }

        static void Wpisz(SafeAccessTokenHandle t, int co, SecurityIdentifier sid, uint atrybuty)
        {
            byte[] b = new byte[sid.BinaryLength];
            sid.GetBinaryForm(b, 0);
            fixed (byte* p = b)
            {
                var z = new SID_AND_ATTRIBUTES { Sid = (nint)p, Attributes = atrybuty };
                if (SetTokenInformation(t, co, &z, sizeof(SID_AND_ATTRIBUTES)) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES { public nint Sid; public uint Attributes; }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int OpenProcessToken(nint proces, uint dostep, out SafeAccessTokenHandle token);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int CreateRestrictedToken(SafeAccessTokenHandle token, uint flagi, uint n1, nint wylacz, uint n2, nint usun, uint n3, nint ogranicz, out SafeAccessTokenHandle nowy);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int SetTokenInformation(SafeAccessTokenHandle token, int klasa, void* dane, int rozmiar);
}
