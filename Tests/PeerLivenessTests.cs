// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Service;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;
using Xunit;

namespace FrogVXLAN.Tests;

public class PeerLivenessTests
{
    private readonly PeerLiveness _c = new();
    private long _now = 100_000;

    /// <summary>Consecutive seconds: how many bytes went out and came in during each.</summary>
    private long? SecondsUntilSilent(int count, Func<int, (long SentNow, long ReceivedNow)> traffic, string key = "a")
    {
        for (int i = 0; i < count; i++)
        {
            var (w, p) = traffic(i);
            (_w, _p) = (_w + w, _p + p);
            _c.Add([new PeerStatus(key, _w, _p, null, null, [], 0)], _now += 1000);
        }
        return _c.SilentSeconds(key);
    }
    private long _w, _p;

    [Fact]
    public void Sending_without_a_reply_is_reported_after_twenty_odd_seconds()
    {
        Assert.Null(SecondsUntilSilent(22, _ => (148, 0)));
        Assert.Equal(22, SecondsUntilSilent(1, _ => (148, 0)));
        Assert.Equal(82, SecondsUntilSilent(60, _ => (0, 0)));   // it stays, although we no longer send anything
        Assert.Null(SecondsUntilSilent(1, _ => (0, 92)));   // a reply
    }

    [Fact]
    public void One_way_traffic_is_not_a_failure() =>    // syslog: the other side sends back an empty packet every 10 s
        Assert.Null(SecondsUntilSilent(300, i => (400, i % 10 == 9 ? 32 : 0)));

    [Fact]
    public void Empty_packets_alone_need_no_reply() =>
        Assert.Null(SecondsUntilSilent(600, i => (i % 25 == 0 ? 64 : 32, 0)));

    [Fact]
    public void Lost_packet_and_a_new_handshake_after_twenty_seconds_raise_no_alarm() =>
        Assert.Null(SecondsUntilSilent(60, i => i switch { 0 => (96, 0), 15 => (148, 0), 20 => (148, 0), 21 => (0, 92), _ => (0, 0) }));

    [Fact]
    public void After_sleep_the_network_has_time_to_return()
    {
        SecondsUntilSilent(10, _ => (148, 0));
        _now += 3_600_000;
        Assert.Null(SecondsUntilSilent(15, _ => (148, 0)));
        Assert.Null(SecondsUntilSilent(21, _ => (148, 0)));
        Assert.NotNull(SecondsUntilSilent(5, _ => (148, 0)));   // and if it did not return, it is a failure after all
    }

    [Fact]
    public void Short_route_loss_without_traffic_raises_no_alarm()
    {
        for (int i = 0; i < 60; i++) _c.Add([new PeerStatus("a", 0, 0, null, null, [], 0)], _now += 1000, _ => i is > 5 and < 15);
        Assert.Null(_c.SilentSeconds("a"));
    }

    [Fact]
    public void No_route_to_the_server_is_silence_too()
    {
        for (int i = 0; i < 30; i++) _c.Add([new PeerStatus("a", 0, 0, null, null, [], 0)], _now += 1000, _ => true);
        Assert.NotNull(_c.SilentSeconds("a"));
        Assert.True(Networking.WindowsNetwork.HasRoute(System.Net.IPAddress.Loopback));
        Assert.True(Networking.WindowsNetwork.HasRoute(System.Net.IPAddress.IPv6Loopback));
    }

    [Fact]
    public void Each_peer_is_assessed_separately()
    {
        for (int i = 1; i <= 40; i++) _c.Add([new PeerStatus("zywy", i * 500, i * 500, null, null, [], 0), new PeerStatus("martwy", i * 148, 0, null, null, [], 0)], _now += 1000);
        Assert.Null(_c.SilentSeconds("zywy"));
        Assert.NotNull(_c.SilentSeconds("martwy"));
    }

    [Fact]
    public void Counter_reset_starts_over()
    {
        Assert.NotNull(SecondsUntilSilent(40, _ => (148, 0)));
        _w = 0;
        Assert.Null(SecondsUntilSilent(1, _ => (0, 0)));
    }

    private static TunnelEvent[] Run(TunnelWatcher s, params (TunnelView W, int Count)[] steps) =>
        [.. steps.SelectMany(k => Enumerable.Repeat(k.W, k.Count)).Select(w => s.Observe(w, false)).Where(z => z != TunnelEvent.None)];

    [Fact]
    public void Notifies_about_a_tunnel_that_never_came_up()
    {
        Assert.Empty(Run(new(), (TunnelView.Connecting, 15), (TunnelView.NotResponding, 29)));
        // Attempts every 20 seconds must not reset the counter or repeat the message.
        Assert.Equal([TunnelEvent.Failed, TunnelEvent.Connected], Run(new(), (TunnelView.Error, 20), (TunnelView.Connecting, 3), (TunnelView.Error, 20), (TunnelView.Connecting, 3), (TunnelView.Error, 60), (TunnelView.Connected, 5)));
        Assert.Empty(Run(new(), (TunnelView.Error, 20), (TunnelView.Connecting, 3), (TunnelView.Connected, 5)));
        var watching = new TunnelWatcher();
        for (int i = 0; i < 100; i++) Assert.Equal(TunnelEvent.None, watching.Observe(TunnelView.Error, true));
        Assert.Equal(TunnelEvent.Failed, watching.Observe(TunnelView.Error, false));
    }

    [Fact]
    public void Notifies_once_about_loss_and_return()
    {
        Assert.Equal([TunnelEvent.Lost, TunnelEvent.Restored], Run(new(), (TunnelView.Connected, 5), (TunnelView.NotResponding, 2), (TunnelView.Idle, 9), (TunnelView.NotResponding, 50), (TunnelView.Idle, 9), (TunnelView.NotResponding, 50), (TunnelView.Connected, 5)));
        Assert.Empty(Run(new(), (TunnelView.Connected, 5), (TunnelView.NotResponding, 2), (TunnelView.Idle, 9), (TunnelView.NotResponding, 2)));
        Assert.Empty(Run(new(), (TunnelView.Connected, 5), (TunnelView.Disconnecting, 1), (TunnelView.Disconnected, 5), (TunnelView.Error, 5)));
    }

    [Fact]
    public void Log_keeps_three_previous_files()
    {
        string folder = Directory.CreateTempSubdirectory("wgfrog").FullName, file = Path.Combine(folder, "WG-Frog.log");
        try
        {
            for (int i = 1; i <= 6; i++)
            {
                LogFile.Append(file, "nr " + i);
                File.AppendAllText(file, new string('x', LogFile.SizeLimit));
            }
            LogFile.Append(file, "ostatni");
            Assert.Equal(["WG-Frog.1.log", "WG-Frog.2.log", "WG-Frog.3.log", "WG-Frog.log"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
            Assert.StartsWith("ostatni", File.ReadAllText(file));
            Assert.StartsWith("nr 6", File.ReadAllText(LogFile.Numbered(file, 1)));
            Assert.StartsWith("nr 4", File.ReadAllText(LogFile.Numbered(file, 3)));

            File.AppendAllText(file, new string('x', LogFile.SizeLimit));
            using (new FileStream(LogFile.Numbered(file, 2), FileMode.Open, FileAccess.Read, FileShare.Read)) LogFile.Append(file, "mimo blokady");
            Assert.EndsWith("mimo blokady" + Environment.NewLine, File.ReadAllText(file));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Mtu_says_what_it_belongs_to()
    {
        var t = new TunnelProcess(new TunnelProfile(), _ => { });
        Assert.Equal("MTU: —", ConnectionCard.MtuText(t));
        t.State = new TunnelStatus { Mtu = 1420 };
        Assert.Equal("MTU: WireGuard 1420", ConnectionCard.MtuText(t));
        t.State = new TunnelStatus { Mtu = 1420, VxlanMtu = 1370 };
        Assert.Equal("MTU: WireGuard 1420 · VXLAN 1370", ConnectionCard.MtuText(t));
    }
}

public class WindowsStartupTests
{
    [Theory]
    [InlineData(@"C:\Narzedzia\WG-Frog\", @"C:\Narzedzia\WG-Frog")]
    [InlineData(@"C:\A & B\Żaba folder", @"C:\A & B\Żaba folder")]
    [InlineData(@"E:\", @"E:\.")]
    public void Data_folder_comes_back_from_the_task(string folder, string savedPath)
    {
        string xml = WindowsStartup.BuildXml("S-1-5-21-1", WindowsStartup.LauncherPath, WindowsStartup.BuildArguments(folder)).Replace("UTF-16", "UTF-8");
        Assert.Equal(savedPath, WindowsStartup.ParseXml(xml)!.DataFolder);
        Assert.True(WindowsStartup.IsSamePath(folder, savedPath));
    }

    [Fact]
    public void Task_of_an_old_version_is_not_taken_for_a_safe_one()
    {
        var old = WindowsStartup.ParseXml(WindowsStartup.BuildXml("S-1-5-21-1", @"C:\Narzedzia\WG-Frog.exe", "--zasobnik").Replace("UTF-16", "UTF-8"))!;
        Assert.Null(old.DataFolder);
        Assert.Equal(@"C:\Narzedzia", old.Folder);
        Assert.True(old.IsEnabledAndElevated);
        string xml = WindowsStartup.BuildXml("S-1-5-21-1", @"C:\Narzedzia\WG-Frog.exe", "--zasobnik").Replace("UTF-16", "UTF-8");
        Assert.False(WindowsStartup.ParseXml(xml.Replace("HighestAvailable", "LeastPrivilege"))!.IsEnabledAndElevated);
        Assert.False(WindowsStartup.ParseXml(xml.Replace("<Priority>", "<Enabled>false</Enabled><Priority>"))!.IsEnabledAndElevated);
        // The parameter alone is not enough; the file being started counts.
        Assert.Null(WindowsStartup.ParseXml(WindowsStartup.BuildXml("S-1-5-21-1", @"C:\Narzedzia\WG-Frog.exe", WindowsStartup.BuildArguments(@"C:\X")).Replace("UTF-16", "UTF-8"))!.DataFolder);
    }

    [Fact]
    public void Data_can_be_saved_and_read_without_administrator_rights()
    {
        string folder = Directory.CreateTempSubdirectory("wgfrog").FullName, file = Path.Combine(folder, "a.json");
        try
        {
            Assert.True(UserData.IsWritable(folder));
            UserData.Unprivileged(() => { FileSaver.Save(file, [1, 2, 3]); FileSaver.Save(file, [4]); return 0; });
            Assert.Equal([4], File.ReadAllBytes(file));
            Assert.Equal([file], Directory.GetFiles(folder));
            Assert.False(UserData.IsWritable(Environment.SystemDirectory));   // also when the test runs as administrator
            Assert.ThrowsAny<UnauthorizedAccessException>(() => UserData.Unprivileged(() => { FileSaver.Save(Path.Combine(Environment.SystemDirectory, "wgfrog-test.txt"), [1]); return 0; }));
        }
        finally { Directory.Delete(folder, true); }
    }
}
