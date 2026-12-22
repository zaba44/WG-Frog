// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;

namespace FrogVXLAN.Usluga;

/// <summary>Strona okna. Kazde polecenie to osobne polaczenie z kanalem uslugi.</summary>
public sealed partial class KlientUslugi
{
    private long _linia;

    // Testy podmieniaja kanal.
    internal Func<Rozkaz, Task<Odpowiedz>>? Zamiast;

    /// <summary>Bez sprawdzenia serwera zwykly program moglby zalozyc kanal o tej nazwie i dostac klucze.</summary>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetNamedPipeServerProcessId(nint kanal, out int pid);

    public async Task<Odpowiedz> Wyslij(Rozkaz r)
    {
        (r.PoLinii, r.Angielski) = (_linia, Angielski);
        Odpowiedz o = Zamiast != null ? await Zamiast(r) : await PrzezKanal(r);
        if (o.Blad is { } blad) throw new InvalidOperationException(T("Usługa WG-Frog: ", "WG-Frog service: ") + blad);
        return o;
    }

    /// <summary>Stan wszystkich tuneli i nowe linie dziennika.</summary>
    public async Task<Odpowiedz> Stan()
    {
        Odpowiedz o = await Wyslij(new Rozkaz { Co = Rozkaz.Stan });
        _linia = o.NumerLinii;
        return o;
    }

    private static async Task<Odpowiedz> PrzezKanal(Rozkaz r)
    {
        // Rozlaczenie opornego tunelu trwa kilkanascie sekund, samo pytanie o stan ulamek sekundy.
        using var czas = new CancellationTokenSource(r.Co == Rozkaz.Stan ? 5000 : 45_000);
        try
        {
            using var p = new NamedPipeClientStream(".", UslugaWindows.Kanal, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            await p.ConnectAsync(3000, czas.Token);
            int usluga = TunelAplikacji.Pid(InstalatorUslugi.Nazwa);
            if (GetNamedPipeServerProcessId(p.SafePipeHandle.DangerousGetHandle(), out int pid) == 0 || usluga == 0 || pid != usluga)
                throw new InvalidOperationException(T("Na kanale usługi odpowiada inny program. Nic mu nie wysłano.", "Another program is answering on the service channel. Nothing was sent to it."));
            await p.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(r, JsonUslugi.Default.Rozkaz) + "\n"), czas.Token);
            using var czytnik = new StreamReader(p, Encoding.UTF8);
            string linia = await czytnik.ReadLineAsync(czas.Token) ?? throw new IOException(T("brak odpowiedzi", "no reply"));
            return JsonSerializer.Deserialize(linia, JsonUslugi.Default.Odpowiedz)!;
        }
        catch (OperationCanceledException) { throw new InvalidOperationException(T("Usługa WG-Frog nie odpowiedziała na czas.", "The WG-Frog service did not reply in time.")); }
        catch (Exception e) when (e is IOException or System.TimeoutException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidOperationException(T("Usługa WG-Frog nie odpowiada: ", "The WG-Frog service is not responding: ") + e.Message, e);
        }
    }

    public Task Ustaw(WpisUslugi w, bool polacz) => Wyslij(new Rozkaz { Co = Rozkaz.Ustaw, Id = w.Id, Wpis = w, Sila = polacz });
    public Task<Odpowiedz> Usun(Guid id) => Wyslij(new Rozkaz { Co = Rozkaz.Usun, Id = id });
    public Task Polacz(Guid id, Zlecenie z) => Wyslij(new Rozkaz { Co = Rozkaz.Polacz, Id = id, Zlecenie = z });
    public Task Rozlacz(Guid id, bool sila) => Wyslij(new Rozkaz { Co = Rozkaz.Rozlacz, Id = id, Sila = sila });
}
