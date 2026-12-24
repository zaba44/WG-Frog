// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FrogVXLAN.Siec;

/// <summary>
/// Otwarta karta TAP-Windows6. Sterownik dopuszcza jeden uchwyt naraz, a po jego zamknieciu (takze przy awarii
/// programu) sam zglasza odlaczony kabel - znikaja wtedy adres i trasy tej karty.
/// </summary>
public sealed unsafe partial class KartaTap : IKartaRamek
{
    // Kody z tap-windows.h (licencja MIT).
    private const uint IoctlWersja = 0x00220008, IoctlStanKabla = 0x00220018;

    private const int LiczbaOdczytow = 16, LiczbaZapisow = 64, RozmiarBufora = 2048;
    private const int ERROR_IO_PENDING = 997;
    private const uint Nieskonczonosc = 0xFFFFFFFF;

    private readonly SafeFileHandle _uchwyt;
    private readonly ManualResetEvent _stop = new(false);
    private readonly nint _uchwytStop;
    private readonly Operacja[] _odczyty, _zapisy;
    private int _odczyt, _zapis;
    private bool _zwolniona;

    /// <summary>Jedna operacja w toku: wlasny bufor, zdarzenie i OVERLAPPED w pamieci niezarzadzanej.</summary>
    private struct Operacja
    {
        public byte* Bufor;
        public NativeOverlapped* Ov;
        public bool WToku;
    }

    public Version WersjaSterownika { get; }

    public KartaTap(Guid id)
    {
        _uchwyt = CreateFile($@"\\.\Global\{id:B}.tap", 0xC0000000, 0, 0, 3, 0x40000004, 0);
        if (_uchwyt.IsInvalid)
        {
            int blad = Marshal.GetLastPInvokeError();
            throw new IOException(blad switch
            {
                31 => T("Karta jest zajęta przez inny program (lub drugą kopię WG-Frog).", "The adapter is in use by another program (or a second copy of WG-Frog)."),
                2 => T("Karta nie odpowiada. Sprawdź, czy nie jest wyłączona w połączeniach sieciowych.", "The adapter is not responding. Check that it is not disabled in Network Connections."),
                _ => T("Nie udało się otworzyć karty: ", "Could not open the adapter: ") + new Win32Exception(blad).Message,
            });
        }
        _uchwytStop = _stop.SafeWaitHandle.DangerousGetHandle();
        _odczyty = Przydziel(LiczbaOdczytow);
        _zapisy = Przydziel(LiczbaZapisow);
        try
        {
            uint* w = stackalloc uint[3];
            Ioctl(IoctlWersja, w, 12);
            WersjaSterownika = new Version((int)w[0], (int)w[1], (int)w[2]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>"Wlozony kabel": od tej chwili Windows uzywa karty i np. pyta o adres z DHCP.</summary>
    public void PodlaczKabel()
    {
        uint stan = 1;
        Ioctl(IoctlStanKabla, &stan, 4);
    }

    public int Czytaj(Span<byte> bufor)
    {
        nint* czekaj = stackalloc nint[2];
        czekaj[0] = _uchwytStop;
        while (true)
        {
            // Sterownik konczy odczyty w kolejnosci zlecenia, wiec kolejnosc ramek jest zachowana.
            for (int i = 0; i < _odczyty.Length; i++)
            {
                ref Operacja wolna = ref _odczyty[(_odczyt + i) % _odczyty.Length];
                if (!wolna.WToku && !Zlec(ref wolna, ReadFile(_uchwyt, wolna.Bufor, RozmiarBufora, null, wolna.Ov))) break;
            }
            ref Operacja op = ref _odczyty[_odczyt];
            if (!op.WToku)
            {
                if (_stop.WaitOne(100)) return 0;   // np. karta chwilowo niegotowa po uspieniu komputera
                continue;
            }
            czekaj[1] = op.Ov->EventHandle;
            if (WaitForMultipleObjects(2, czekaj, 0, Nieskonczonosc) == 0) return 0;

            bool ok = GetOverlappedResult(_uchwyt, op.Ov, out int n, 0) != 0;
            op.WToku = false;
            _odczyt = (_odczyt + 1) % _odczyty.Length;
            if (ok && n > 0)
            {
                new ReadOnlySpan<byte>(op.Bufor, n).CopyTo(bufor);
                return n;
            }
            if (_stop.WaitOne(10)) return 0;
        }
    }

    public bool Pisz(ReadOnlySpan<byte> ramka)
    {
        if (ramka.Length > RozmiarBufora) return false;
        // Sterownik oddaje nasz bufor stosowi sieciowemu bez kopiowania (zgloszenie 177 w jego projekcie),
        // dlatego kazdy zapis w toku ma wlasny bufor, uzywany ponownie dopiero po zakonczeniu.
        ref Operacja op = ref _zapisy[_zapis];
        if (op.WToku)
        {
            if (WaitForSingleObject(op.Ov->EventHandle, 100) != 0) return false;
            op.WToku = false;
        }
        ramka.CopyTo(new Span<byte>(op.Bufor, RozmiarBufora));
        _zapis = (_zapis + 1) % _zapisy.Length;
        return Zlec(ref op, WriteFile(_uchwyt, op.Bufor, ramka.Length, null, op.Ov));
    }

    private static bool Zlec(ref Operacja op, int wynik)
    {
        op.WToku = wynik != 0 || Marshal.GetLastPInvokeError() == ERROR_IO_PENDING;
        return op.WToku;
    }

    public void Przerwij() => _stop.Set();

    public void Dispose()
    {
        if (_zwolniona) return;
        _zwolniona = true;
        _stop.Set();
        // Pamiec wolno zwolnic dopiero, gdy sterownik skonczy z kazdym buforem.
        CancelIoEx(_uchwyt, null);
        Zwolnij(_odczyty);
        Zwolnij(_zapisy);
        _uchwyt.Dispose();
        _stop.Dispose();
    }

    private void Ioctl(uint kod, void* dane, int rozmiar)
    {
        nint zdarzenie = CreateEvent(0, 1, 0, 0);
        try
        {
            NativeOverlapped ov = new() { EventHandle = zdarzenie };
            int ok = DeviceIoControl(_uchwyt, kod, dane, rozmiar, dane, rozmiar, null, &ov);
            if (ok == 0 && Marshal.GetLastPInvokeError() == ERROR_IO_PENDING)
                ok = GetOverlappedResult(_uchwyt, &ov, out _, 1);
            if (ok == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally { CloseHandle(zdarzenie); }
    }

    private static Operacja[] Przydziel(int ile)
    {
        var t = new Operacja[ile];
        for (int i = 0; i < ile; i++)
        {
            t[i].Bufor = (byte*)NativeMemory.Alloc(RozmiarBufora);
            t[i].Ov = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
            t[i].Ov->EventHandle = CreateEvent(0, 1, 0, 0);
        }
        return t;
    }

    private void Zwolnij(Operacja[] operacje)
    {
        foreach (Operacja op in operacje)
        {
            if (op.WToku) GetOverlappedResult(_uchwyt, op.Ov, out _, 1);
            CloseHandle(op.Ov->EventHandle);
            NativeMemory.Free(op.Ov);
            NativeMemory.Free(op.Bufor);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string nazwa, uint dostep, uint wspoldzielenie, nint zabezpieczenia, uint tryb, uint flagi, nint wzor);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW")]
    private static partial nint CreateEvent(nint zabezpieczenia, int reczne, int stan, nint nazwa);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int ReadFile(SafeFileHandle h, byte* bufor, int ile, int* przeczytane, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int WriteFile(SafeFileHandle h, byte* bufor, int ile, int* zapisane, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle h, uint kod, void* we, int weIle, void* wy, int wyIle, int* zwrocone, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetOverlappedResult(SafeFileHandle h, NativeOverlapped* ov, out int ile, int czekaj);
    [LibraryImport("kernel32.dll")] private static partial int CancelIoEx(SafeFileHandle h, NativeOverlapped* ov);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForMultipleObjects(uint ile, nint* uchwyty, int wszystkie, uint ms);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint uchwyt, uint ms);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint uchwyt);
}
