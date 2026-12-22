// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Siec;

namespace FrogVXLAN.Usluga;

/// <summary>Usluga Windows: zegar i kanal dla okna wokol <see cref="PracaUslugi"/>.</summary>
internal sealed class UslugaWindows : ServiceBase
{
    public const string Argument = "--usluga", Kanal = "WG-Frog-usluga";
    private const int NajdluzszyRozkaz = 1 << 20;

    private readonly PracaUslugi _praca = new(InstalatorUslugi.Dane);
    private readonly CancellationTokenSource _koniec = new();

    public UslugaWindows()
    {
        ServiceName = InstalatorUslugi.Nazwa;
        AutoLog = false;
        CanShutdown = true;
        CanHandleSessionChangeEvent = true;
    }

    protected override void OnStart(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => _praca.Dziennik(T("BŁĄD, usługa się kończy: ", "ERROR, the service is ending: ") + e.ExceptionObject);
        _praca.Dziennik(T($"Start usługi {InstalatorUslugi.Wersja(Environment.ProcessPath!)}.", $"Service {InstalatorUslugi.Wersja(Environment.ProcessPath!)} started."));
        _praca.Wczytaj();
        NetworkChange.NetworkAddressChanged += (_, _) => _praca.ZmianaSieci();
        new Thread(Zegar) { IsBackground = true, Name = "Zegar" }.Start();
        foreach (bool pierwszy in new[] { true, false })
            _ = Task.Run(() => Obsluguj(() => NamedPipeServerStreamAcl.Create(Kanal, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, Uprawnienia()), _praca, pierwszy, _koniec.Token));
    }

    private void Zegar()
    {
        bool zapora = false;
        for (int s = 0; !_koniec.IsCancellationRequested; s++)
        {
            try
            {
                if (!zapora && s % 10 == 0)
                {
                    // Przy starcie Windows zapora moze jeszcze nie dzialac. Wychodzace tunele dzialaja i bez tej reguly.
                    if (s == 0) SystemSieci.UsunRegule();
                    try { SystemSieci.DodajReguleWg(); zapora = true; }
                    catch (InvalidOperationException e) { if (s == 0) _praca.Dziennik(e.Message); }
                }
                _praca.Tyknij();
            }
            catch (Exception e) { _praca.Dziennik(T("BŁĄD: ", "ERROR: ") + e.Message); }
            _koniec.Token.WaitHandle.WaitOne(1000);
        }
    }

    /// <summary>Tylko administratorzy tego komputera, nigdy przez siec.</summary>
    internal static PipeSecurity Uprawnienia()
    {
        var u = new PipeSecurity();
        u.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        u.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        u.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return u;
    }

    internal static async Task Obsluguj(Func<NamedPipeServerStream> nowy, PracaUslugi praca, bool pierwszy, CancellationToken koniec)
    {
        while (!koniec.IsCancellationRequested)
        {
            try
            {
                using NamedPipeServerStream p = nowy();
                await p.WaitForConnectionAsync(koniec);
                await Odpowiedz(p, praca);
            }
            catch (OperationCanceledException) when (koniec.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { /* klient milczal, czekamy na nastepnego */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (pierwszy && e is UnauthorizedAccessException) praca.Dziennik(T("BŁĄD: kanał usługi jest zajęty przez inny program: ", "ERROR: another program is using the service channel: ") + e.Message);
                await Task.Delay(1000);
            }
            catch (Exception e) { praca.Dziennik(T("BŁĄD w kanale usługi: ", "ERROR in the service channel: ") + e.Message); await Task.Delay(1000); }
        }
    }

    internal static int CzasKlienta = 10_000;   // testy skracaja

    internal static async Task Odpowiedz(Stream p, PracaUslugi praca)
    {
        using var czas = new CancellationTokenSource(CzasKlienta);   // klient, ktory milczy, nie moze zajac kanalu
        string? linia = await CzytajLinie(p, czas.Token);
        if (linia == null) return;
        Odpowiedz o;
        try
        {
            Rozkaz r = JsonSerializer.Deserialize(linia, JsonUslugi.Default.Rozkaz) ?? throw new InvalidOperationException(T("Puste polecenie.", "Empty command."));
            o = await Task.Run(() => praca.Wykonaj(r));
        }
        catch (Exception e) { o = new Odpowiedz { Blad = e is AggregateException a ? a.GetBaseException().Message : e.Message }; }
        using var czasOdpowiedzi = new CancellationTokenSource(CzasKlienta);
        await p.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o, JsonUslugi.Default.Odpowiedz) + "\n"), czasOdpowiedzi.Token);
        await p.FlushAsync(czasOdpowiedzi.Token);
        if (p is not NamedPipeServerStream s) return;
        try { await Task.Run(s.WaitForPipeDrain).WaitAsync(czasOdpowiedzi.Token); }
        catch (OperationCanceledException) { s.Disconnect(); }   // klient nie odebral odpowiedzi
    }

    private static async Task<string?> CzytajLinie(Stream p, CancellationToken stop)
    {
        using var pamiec = new MemoryStream();
        var b = new byte[4096];
        while (pamiec.Length < NajdluzszyRozkaz)
        {
            int n = await p.ReadAsync(b, stop);
            if (n == 0) return null;
            pamiec.Write(b, 0, n);
            if (b[n - 1] == '\n') return Encoding.UTF8.GetString(pamiec.GetBuffer(), 0, (int)pamiec.Length);
        }
        return null;
    }

    protected override void OnSessionChange(SessionChangeDescription z)
    {
        if (z.Reason == SessionChangeReason.SessionLogoff) _praca.Wylogowanie();
    }

    protected override void OnStop() => Zamknij();
    protected override void OnShutdown() => Zamknij();

    private void Zamknij()
    {
        if (_koniec.IsCancellationRequested) return;
        try { RequestAdditionalTime(30_000); } catch (InvalidOperationException) { /* przy zamykaniu Windows nie mozna o to prosic */ }
        _koniec.Cancel();
        _praca.Zakoncz();
        SystemSieci.UsunReguleWg();
        _praca.Dziennik(T("Usługa zatrzymana.", "Service stopped."));
    }
}
