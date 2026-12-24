// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing;
using System.Net;
using System.Windows.Forms;
using FrogVXLAN.Ui;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Tests;

[Collection("vault")]   // shared scale and theme
public class LookTests
{
    [Theory]
    [InlineData(TunnelPhase.Disconnected, false, null, 0, null, false, TunnelView.Disconnected)]
    [InlineData(TunnelPhase.Connecting, false, null, 0, null, false, TunnelView.Connecting)]
    [InlineData(TunnelPhase.Connecting, true, null, 0, null, false, TunnelView.Hung)]
    [InlineData(TunnelPhase.WorkerUnresponsive, false, 5L, 99, 1L, false, TunnelView.Hung)]
    [InlineData(TunnelPhase.Running, false, null, 3, 1L, false, TunnelView.Connecting)]   // still waiting for the first reply
    [InlineData(TunnelPhase.Running, false, null, 20, 1L, false, TunnelView.NotResponding)]
    [InlineData(TunnelPhase.Running, false, null, 900, 500L, false, TunnelView.NotResponding)]   // WireGuard stopped trying, but there was never a reply
    [InlineData(TunnelPhase.Running, false, null, 20, null, false, TunnelView.Idle)]   // nothing went out, so nobody was supposed to reply
    [InlineData(TunnelPhase.Running, false, 179L, 900, 1L, false, TunnelView.Connected)]
    [InlineData(TunnelPhase.Running, false, 40L, 900, 1L, true, TunnelView.NotResponding)]   // the handshake is fresh, but the server is already silent
    [InlineData(TunnelPhase.Running, false, 600L, 900, 400L, true, TunnelView.NotResponding)]   // silence alone does not clear the alarm
    [InlineData(TunnelPhase.Running, false, 600L, 900, 400L, false, TunnelView.Idle)]
    public void Assesses_state(TunnelPhase f, bool reconnecting, long? handshake, long sinceStart, long? sinceSent, bool silent, TunnelView result) =>
        Assert.Equal(result, TunnelAssessment.Assess(f, reconnecting, true, handshake, sinceStart, sinceSent, silent));

    [Fact]
    public void Meter_counts_speed_and_gaps()
    {
        var p = new TrafficMeter();
        var a = new TunnelStatus { Received = 1000, Sent = 100 };
        p.Add(a, 10_000);
        Assert.Empty(p.History);
        p.Add(a, 11_000);   // the same report; the clocks missed each other
        Assert.Empty(p.History);
        p.Add(new TunnelStatus { Received = 5000, Sent = 100 }, 12_000);
        Assert.Equal((2000d, 0d), p.Now);
        Assert.Equal(12_000, p.LastReceived);
        p.Add(null, 15_000);
        Assert.Null(p.History.Last());
        p.Add(new TunnelStatus { Received = 10, Sent = 10 }, 16_000);   // the counter starts from zero after reconnecting
        Assert.Equal(2, p.History.Count);
        for (int i = 1; i < 100; i++) p.Add(new TunnelStatus { Received = 10 + i, Sent = 10 }, 16_000 + i * 1000);
        Assert.Equal(TrafficMeter.Samples, p.History.Count);
    }

    [Fact]
    public void Startup_task_is_valid_xml()
    {
        var x = System.Xml.Linq.XDocument.Parse(WindowsStartup.BuildXml("S-1-5-21-1", @"C:\A & B\WG-Frog.exe", WindowsStartup.BuildArguments(@"D:\Moje & Twoje\WG-Frog\")).Replace("UTF-16", "UTF-8"));
        Assert.Contains(x.Descendants(), e => e.Name.LocalName == "Command" && e.Value == @"C:\A & B\WG-Frog.exe");
        Assert.Contains(x.Descendants(), e => e.Name.LocalName == "RunLevel" && e.Value == "HighestAvailable");
    }

    [Fact]
    public void Old_tunnel_file_gives_default_settings()
    {
        TunnelStore m = System.Text.Json.JsonSerializer.Deserialize<TunnelStore>("""{"tunele":[{"id":"7f0c1a52-0000-0000-0000-000000000001","nazwa":"DOM","vxlan":{"vtep":"10.8.0.1","vni":47}}]}""")!;
        Assert.True(m.Settings.CloseHides);
        Assert.False(m.Settings.DetailedList);
        Assert.False(m.Tunnels[0].ConnectAtStart);
        Assert.False(m.Tunnels[0].IsFavorite);
        Assert.Equal(47u, m.Tunnels[0].Vxlan!.Vni);
    }

    // Screenshots of all pages with made-up data. WGFROG_SCREENSHOTS = the folder; without it the test only checks that the pages can be built.

    private static TunnelProcess MakeTunnel(string name, int lineNo, bool vxlan, TunnelPhase phase, long? handshake, long received, long sent, bool start = false)
    {
        string key = Convert.ToBase64String(new byte[32]);
        var p = new TunnelProfile
        {
            Name = name, ConnectAtStart = start, Bridge = "LAN_BIURO", WireGuardInterface = "wg_biuro",
            ConfigText = $"[Interface]\r\nPrivateKey = {key}\r\nAddress = 10.{lineNo}.0.2/32\r\n\r\n[Peer]\r\nPublicKey = {key}\r\nAllowedIPs = 10.{lineNo}.0.0/24\r\nEndpoint = {name.ToLowerInvariant().Replace('ł', 'l')}.example.com:51820\r\n",
            Vxlan = vxlan ? new VxlanSettings { Vtep = $"10.{lineNo}.0.1", Vni = 82 } : null,
        };
        var t = new TunnelProcess(p, _ => { });
        var random = new Random(lineNo);
        long now = Environment.TickCount64 - 70_000, o = received / 2, w = sent / 2;
        for (int i = 0; i < 62 && phase == TunnelPhase.Running; i++, now += 1000)
        {
            if (handshake is < 180) (o, w) = (o + (long)(600_000 * (1 + Math.Sin(i * 0.3)) + random.Next(300_000)), w + random.Next(150_000, 400_000));
            else if (handshake == null) w += 148;
            t.Meter.Add(new TunnelStatus { Received = o, Sent = w }, now);
        }
        t.Phase = phase;
        t.SetSince(DateTime.Now.AddMinutes(-37 * lineNo));
        if (phase is TunnelPhase.Running or TunnelPhase.WorkerUnresponsive)
            t.State = new TunnelStatus { SecondsSinceHandshake = handshake, Received = received, Sent = sent, Mtu = 1420, VxlanMtu = vxlan ? 1370 : 0, PublicKey = key, VxlanText = vxlan ? "Działa" : null, VxlanWorks = vxlan && handshake < 180, VxlanAddress = vxlan ? "10.82.0.12/24" : "", VxlanCounters = "wysłane 820, odebrane 615" };
        return t;
    }

    [Fact]
    public void Returning_to_the_list_with_the_log_expanded()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                TunnelProcess[] t = [MakeTunnel("Biuro", 1, true, TunnelPhase.Running, 18, 882_900_992, 132_120_576)];
                using var window = new MainWindow(t, AppTheme.Light) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
                window.Show();
                ((IMainWindow)window).DetailsExpanded = true;
                t[0].CollisionText = string.Join(" ", Enumerable.Repeat("tekst dluzszy niz pole", 200));
                for (int i = 0; i < 3; i++)
                {
                    window.ShowSettings();
                    Application.DoEvents();
                    window.ShowForTest(new TunnelListPage(window));
                    Application.DoEvents();
                }
                Assert.Contains(ReadAll(window).OfType<TextBox>(), p => p.Multiline && p.ScrollBars == ScrollBars.Vertical);
            }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new InvalidOperationException(error.ToString());
    }

    [Fact]
    public void Pages_can_be_drawn()
    {
        string? folder = Environment.GetEnvironmentVariable("WGFROG_SCREENSHOTS");
        float scale = float.TryParse(Environment.GetEnvironmentVariable("WGFROG_SCALE"), out float s) ? s / 100 : 1;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { foreach (AppTheme m in new[] { AppTheme.Light, AppTheme.Dark }) { RenderIcon(folder, m, scale); LongList(folder, m, scale); } }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new InvalidOperationException(error.ToString());
    }

    private static IEnumerable<Control> ReadAll(Control c) => c.Controls.Cast<Control>().SelectMany(d => ReadAll(d).Prepend(d));

    /// <summary>51 tunnels: order, search, filters, and the chart disappearing after a disconnect.</summary>
    private static void LongList(string? folder, AppTheme theme, float scale)
    {
        List<TunnelProcess> t = [.. Enumerable.Range(1, 48).Select(i => MakeTunnel($"KLIENT_{49 - i:00}", i, false, TunnelPhase.Disconnected, null, 0, 0)),
            MakeTunnel("ZAKLAD_SERWIS_BARDZO_DLUGA_NAZWA", 50, false, TunnelPhase.Running, 18, 882_900_992, 132_120_576), MakeTunnel("Magazyn", 51, false, TunnelPhase.Running, null, 0, 9_000), MakeTunnel("Biuro", 52, false, TunnelPhase.Running, 600, 5_000, 9_000)];
        t[10].Profile.IsFavorite = t[48].Profile.IsFavorite = true;
        t[11].Profile.ConnectAtStart = true;
        using var window = new MainWindow(t, theme) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        if (scale != 1) window.SetScaleForTest(scale);
        window.Show();
        var w = (IMainWindow)window;
        var page = ReadAll(window).OfType<TunnelListPage>().Single();
        string[] VisibleTexts() => [.. ReadAll(page).OfType<TunnelRow>().Where(x => !x.Skipped).Select(x => x.Tunnel.Profile.Name)];
        void Capture(string name)
        {
            for (int i = 0; i < 5; i++) Application.DoEvents();
            LanguageTests.Validate(window, name);
            if (folder == null) return;
            using var b = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(b, new Rectangle(Point.Empty, window.Size));
            b.Save(Path.Combine(folder, $"{name}-{theme}.png"));
        }
        w.SelectedTunnel = t[48];
        Capture("dluga");
        Assert.Equal(51, VisibleTexts().Length);
        Assert.Equal(["Biuro", "Magazyn", "ZAKLAD_SERWIS_BARDZO_DLUGA_NAZWA", "KLIENT_01", "KLIENT_02"], VisibleTexts()[..5]);
        var rows = ReadAll(page).OfType<TunnelRow>().ToHashSet();
        page.RefreshState();
        Assert.True(rows.SetEquals(ReadAll(page).OfType<TunnelRow>()));   // refreshing does not create the rows again

        w.SearchText = "klient_17"; page.FilterChanged();
        Assert.Equal(["KLIENT_17"], VisibleTexts());
        w.SearchText = "magazyn.example"; page.FilterChanged();   // the server address
        Assert.Equal(["Magazyn"], VisibleTexts());
        w.SearchText = "brak takiego"; page.FilterChanged(); Capture("dluga-brak");
        Assert.Empty(VisibleTexts());
        (w.SearchText, w.Filter) = ("", ListFilter.Active); page.FilterChanged(); Capture("dluga-wlaczone");
        Assert.Equal(3, VisibleTexts().Length);
        w.Filter = ListFilter.Favorites; page.FilterChanged();
        Assert.Equal(2, VisibleTexts().Length);
        (w.Filter, w.DetailedList) = (ListFilter.All, true); page.FilterChanged(); Capture("dluga-szczegolowa");

        using (var d = new TrayPopup(w, () => { }, () => { }, () => { }) { Location = new Point(-4000, -4000) })
        {
            d.Show();
            Application.DoEvents();
            if (folder != null)
            {
                using var b = new Bitmap(d.Width, d.Height);
                d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size));
                b.Save(Path.Combine(folder, $"dluga-dymek-{theme}.png"));
            }
        }

        foreach (TunnelProcess x in t) (x.Phase, x.State) = (TunnelPhase.Disconnected, null);   // the measurements stay on purpose, as right after a disconnect
        w.DetailedList = false;
        page.FilterChanged(); page.RefreshState(); Capture("dluga-rozlaczone");
        Assert.True(string.CompareOrdinal(VisibleTexts()[0], "Biuro") == 0 && VisibleTexts().Length == 51);
        TrafficCard traffic = ReadAll(page).OfType<TrafficCard>().Single();
        using var image = new Bitmap(traffic.Width, traffic.Height);
        traffic.DrawToBitmap(image, traffic.ClientRectangle);
        for (int y = 0; y < image.Height; y++) for (int x = 0; x < image.Width; x++) Assert.NotEqual(Look.Divider.ToArgb(), image.GetPixel(x, y).ToArgb());
    }

    private static void RenderIcon(string? folder, AppTheme theme, float scale)
    {
        TunnelProcess[] t =
        [
            MakeTunnel(T("Biuro", "Office"), 1, true, TunnelPhase.Running, 18, 882_900_992, 132_120_576, true), MakeTunnel(T("Magazyn", "Warehouse"), 2, false, TunnelPhase.Running, 95, 216_006_656, 38_797_312, true),
            MakeTunnel(T("Pracownia bardzo długa nazwa", "Workshop with a very long name"), 3, false, TunnelPhase.Running, null, 0, 9_000), MakeTunnel(T("Sklep", "Shop"), 4, false, TunnelPhase.Running, 900, 12_582_912, 6_291_456),
            MakeTunnel(T("Serwis", "Service"), 5, false, TunnelPhase.Disconnected, null, 0, 0), MakeTunnel(T("Oddział", "Branch"), 6, false, TunnelPhase.Running, 40, 38_797_312, 8_388_608),
            MakeTunnel(T("Klient", "Client"), 7, true, TunnelPhase.WorkerUnresponsive, 40, 38_797_312, 8_388_608), MakeTunnel(T("Hala", "Hall"), 8, false, TunnelPhase.Error, null, 0, 0), MakeTunnel("Start", 9, true, TunnelPhase.Connecting, null, 0, 0),
        ];
        t[7].Error = T("Nie udało się znaleźć adresu serwera hala.example.com. Sprawdź internet i DNS.", "Could not find the address of the server hall.example.com. Check the internet connection and DNS.");
        t[5].CollisionText = T("10.6.0.0/24: tę samą sieć ma już tunel „Magazyn”. Nie wiadomo, którędy poszedłby ruch.", "10.6.0.0/24: the tunnel “Warehouse” already has the same network. It is unclear which way the traffic would go.");
        using var window = new MainWindow(t, theme);
        if (scale != 1) window.SetScaleForTest(scale);
        window.ShowInTaskbar = false;
        window.StartPosition = FormStartPosition.Manual;
        window.Location = new Point(-4000, -4000);
        window.Show();
        var w = (IMainWindow)window;
        void Capture(string name)
        {
            for (int i = 0; i < 5; i++) Application.DoEvents();
            LanguageTests.Validate(window, name);
            if (folder == null) return;
            using var b = new Bitmap(window.Width, window.Height);
            window.DrawToBitmap(b, new Rectangle(Point.Empty, window.Size));
            b.Save(Path.Combine(folder, $"{name}-{theme}.png"));
        }
        foreach (TunnelProcess x in t) { w.SelectedTunnel = x; Capture("glowne-" + x.Profile.Name.Split(' ')[0]); }
        w.SelectedTunnel = t[0];
        window.ClientSize = new Size(Look.S(760), Look.S(520));
        Capture("male");
        window.SetNewVersionForTest(new Version(0, 10, 1)); Capture("nowa-wersja");
        window.ClientSize = new Size(Look.S(1040), Look.S(700));
        w.DetailsExpanded = true;
        window.Edit(t[4]); Capture("edycja");
        string key = "PrivateKey = " + Convert.ToBase64String(new byte[32]);
        string ShownText() => ReadAll(window).OfType<TextField>().Single(p => p.Inner.Multiline && p.Value.Contains("PrivateKey")).Value;
        void ClickOn(string text) { ((IButtonControl)ReadAll(window).OfType<ActionButton>().Single(p => p.Text == text)).PerformClick(); Application.DoEvents(); }
        Page ShowPage() => ReadAll(window).OfType<Page>().Single(s => s.Visible);
        Assert.DoesNotContain(key, ShownText());
        ClickOn(T("Pokaż klucze", "Show keys")); Capture("edycja-klucze");
        Assert.Contains(key, ShownText());
        Assert.False(ShowPage().HasChanges);   // just showing it is not a change
        window.SetScaleForTest(scale);   // a page built again, for example after a theme change
        Assert.Contains(key, ShownText());
        ClickOn(T("Ukryj klucze", "Hide keys"));
        Assert.DoesNotContain(key, ShownText());
        Assert.False(ShowPage().HasChanges);
        window.Edit(t[0]); Capture("podglad");
        Assert.DoesNotContain(key, ShownText());
        ClickOn(T("Pokaż klucze", "Show keys"));
        Assert.Contains(key, ShownText());
        window.Add(); Capture("dodaj");
        window.MikroTik(t[0]); Capture("mikrotik");
        window.ShowSettings(); Capture("ustawienia");
        for (int i = 0; i < HelpPage.Chapters(HelpPage.Load()).Count; i++) { window.ShowForTest(new HelpPage(() => { }, _ => { }, i)); Capture("pomoc" + i); }
        window.SetNetworkForTest("Ethernet", "192.168.10.1", "48:8F:5A:11:22:33", "");
        window.ShowNetworks(); Capture("sieci-puste");
        void TypeIn(string s) => ReadAll(window).OfType<TextField>().Single(p => p.Inner.AccessibleName == T("Nazwa sieci", "Network name")).Value = s;
        TypeIn(T("Firma", "Work"));
        window.SetScaleForTest(scale);   // the typed name moves to the new page
        Assert.Equal(T("Firma", "Work"), ReadAll(window).OfType<TextField>().Single(p => p.Inner.AccessibleName == T("Nazwa sieci", "Network name")).Value);
        ClickOn(T("Zapamiętaj tę sieć", "Save this network"));
        window.SetNetworkForTest("Wi-Fi", "10.0.0.1", "00:11:22:33:44:55", "Kawiarnia");
        window.EditNetworks(t[4]);
        ReadAll(window).OfType<CheckOption>().Single(p => p.Text == T("Firma", "Work")).Checked = true;
        Assert.True(ShowPage().HasChanges);
        Capture("sieci-tunel");
        ClickOn(T("Zapisz", "Save"));
        Assert.Single(t[4].Profile.DisconnectInNetworks);
        Assert.False(t[4].Profile.UsesTrustedNetworks);   // without "Connect at startup" nothing happens on its own
        t[4].Profile.ConnectAtStart = true;
        (t[4].TrustedNow, w.SelectedTunnel) = (T("Firma", "Work"), t[4]);
        Assert.Equal(T("Zaufana sieć", "Trusted network"), StateTexts.Describe(t[4]).Text);
        Assert.False(StateTexts.HasProblem(t[4]));
        Capture("sieci-w-zaufanej");
        (t[4].TrustedNow, t[4].Profile.ConnectAtStart) = ("", false);
        window.ShowNetworks(); Capture("sieci");
        var isTaken = new OccupiedNetwork(IPNetwork.Parse("10.6.0.0/24"), T("Frog-Magazyn", "Frog-Warehouse"), NetworkOwner.Frog);
        window.ShowForTest(new CollisionPage(T("Oddział", "Branch"), [new RouteCollision(IPNetwork.Parse("10.6.0.0/24"), isTaken)], [IPAddress.Parse("10.6.0.15")], _ => null, false));
        Capture("kolizja");
        var adapter = new OccupiedNetwork(IPNetwork.Parse("192.168.1.0/24"), "Ethernet", NetworkOwner.LocalNetwork);
        var local = new CollisionPage("Klient", [new RouteCollision(adapter.Network, adapter)], [IPAddress.Parse("192.168.1.1")], _ => null, true);
        window.ShowForTest(local); Capture("kolizja-karta");
        OptionButton[] options = [.. ReadAll(local).OfType<OptionButton>()];
        Assert.Equal([true, false], options.Select(o => o.Checked));
        options[1].Checked = true;
        Assert.False(options[0].Checked);   // one choice, not two
        options[0].Checked = true;
        ((IButtonControl)ReadAll(local).OfType<ActionButton>().Single(p => p.Text == T("Połącz", "Connect"))).PerformClick();
        Assert.Equal(CollisionDecision.Anyway, local.Result.Result!.Value.Decision);

        // an overlap chosen by the user: information instead of an exclamation mark
        (t[5].CollisionText, t[5].OverlapText) = ("", new RouteCollision(adapter.Network, adapter).Notice);
        Assert.False(StateTexts.HasProblem(t[5]));
        Assert.Equal(T("Połączony", "Connected"), StateTexts.Describe(t[5]).Text);
        window.ShowForTest(new TunnelListPage(w)); w.SelectedTunnel = t[5]; Capture("pokrycie");
        Assert.Contains(ReadAll(window).OfType<ActionButton>(), p => p.Text == T("Zmień wybór", "Change choice") && p.Visible);
        window.ShowForTest(new EmptyPage(w)); Capture("pusta");
        var import = new ImportPage(() => [], _ => [new("biuro", "", ImportState.New, ""), new("dom-2", "", ImportState.Renamed, T("Nazwa „dom” jest zajęta przez inną konfigurację.", "The name “dom” is used by another configuration.")), new("klient", "", ImportState.New, ""),
            new("serwis", "", ImportState.AlreadyExists, T("Ta sama konfiguracja jest już jako „Serwis”.", "The same configuration already exists as “Service”.")), new("stary", "", ImportState.Error, T("Linia 3: nieznane ustawienie Jc", "Line 3: unknown setting Jc"))], _ => { }, () => { });
        window.ShowForTest(import); Capture("import-pusty"); import.LoadFiles(["x"]); Capture("import");
        using (var d = new TrayPopup(w, () => { }, () => { }, () => { }))
        {
            d.Location = new Point(-4000, -4000);
            d.Show();
            Application.DoEvents();
            if (folder != null)
            {
                using var b = new Bitmap(d.Width, d.Height);
                d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size));
                b.Save(Path.Combine(folder, $"dymek-{theme}.png"));
            }
        }
        if (folder == null) return;
        using var icons = new Bitmap(400, 80);
        using (Graphics g = Graphics.FromImage(icons))
        {
            g.Clear(theme == AppTheme.Light ? Color.FromArgb(0xEE, 0xEE, 0xEE) : Color.FromArgb(0x20, 0x20, 0x20));
            for (int i = 0; i < 3; i++)
            {
                int x = 8 + i * 130;
                foreach (int b in new[] { 16, 24, 48 })
                {
                    using Bitmap o = TrayIcon.StateImage(i, b);
                    g.DrawImage(o, new Rectangle(x, 16, b, b));
                    x += b + 8;
                }
            }
        }
        icons.Save(Path.Combine(folder, $"ikony-{theme}.png"));
    }
}
