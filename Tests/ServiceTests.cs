// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Processes;
using FrogVXLAN.Service;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Tests;

public sealed class ServiceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private DateTime _atStart = DateTime.UtcNow;
    private static readonly string Key = Convert.ToBase64String(new byte[32]);
    private static ServiceEntry MakeEntry(string name, int lineNo) => new()
    {
        Id = new Guid(lineNo, 0, 0, new byte[8]), Name = name,
        ConfigText = $"[Interface]\r\nPrivateKey = {Key}\r\nAddress = 10.8.{lineNo}.2/32\r\n[Peer]\r\nPublicKey = {Key}\r\nAllowedIPs = 10.8.{lineNo}.0/24\r\nEndpoint = 127.0.0.1:9\r\n",
    };

    /// <summary>Setting the phase is enough to fake a connection, so no real adapters are created.</summary>
    private ServiceCore CreateCore(List<string> connected, Func<TunnelProfile, WorkerRequest>? plan = null) => new(_folder)
    {
        MakePlan = (p, _, _) => plan?.Invoke(p) ?? new WorkerRequest { Name = p.Name, Routes = ["10.8.0.0/24"] },
        WindowsStart = () => _atStart,
        ConnectTunnel = (t, z) => { connected.Add(t.Profile.Name); (t.LastRequest, t.Phase) = (z, TunnelPhase.Running); return Task.CompletedTask; },
    };

    private static void WaitFor(Func<bool> what) => Assert.True(SpinWait.SpinUntil(what, 5000));

    [Fact]
    public void Connects_at_start_and_manual_disconnect_lasts_until_the_next_one()
    {
        List<string> connected = [];
        ServiceCore a = CreateCore(connected);
        a.Load();
        a.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("biuro", 1) });
        a.Tick();
        Thread.Sleep(50);
        Assert.Empty(connected);   // giving it to the service does not connect it yet
        Assert.DoesNotContain("biuro", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_folder, "tunele.dat"))));

        _atStart += TimeSpan.FromHours(1);
        ServiceCore b = CreateCore(connected);   // "Windows restart"
        b.Load();
        b.Tick();
        WaitFor(() => connected.Count == 1);
        ServiceTunnelState s = b.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels.Single();
        Assert.Equal((TunnelPhase.Running, MakeEntry("biuro", 1).ComputeHash()), (s.Phase, s.Hash));

        Assert.Equal(TunnelPhase.Disconnected, b.Execute(new ServiceCommand { Action = ServiceCommand.Disconnect, Id = s.Id }).Tunnels.Single().Phase);
        b.OnNetworkChanged();
        Thread.Sleep(50);
        b.Tick();
        Thread.Sleep(50);
        Assert.Single(connected);
        ServiceCore c = CreateCore(connected);   // only the service restarted, for example after an update
        c.Load();
        c.Tick();
        Thread.Sleep(50);
        Assert.Single(connected);
        c.OnSignOut();
        Thread.Sleep(2100);
        c.Tick();
        WaitFor(() => connected.Count == 2);
    }

    [Fact]
    public void Unresolved_collision_waits_for_the_user()
    {
        List<string> connected = [];
        CreateCore(connected).Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("biuro", 1), Force = true });
        ServiceCore p = CreateCore(connected, _ => throw new UnresolvedCollisionException("10.8.1.0/24: zajęta."));
        p.Load();
        p.Tick();
        WaitFor(() => p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels[0].Phase == TunnelPhase.Error);
        Assert.Contains("zajęta", p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels[0].Error);
        // The window passes the choice, but the configuration stays the service's own.
        var foreign = new WorkerRequest { Name = "podstawiona", WireGuardConfigText = "inna", Routes = ["10.8.1.7/32"] };
        ServiceReply o = p.Execute(new ServiceCommand { Action = ServiceCommand.Connect, Id = MakeEntry("", 1).Id, Request = foreign });
        Assert.Equal((TunnelPhase.Running, "10.8.1.7/32"), (o.Tunnels[0].Phase, o.Tunnels[0].Routes.Single()));
        Assert.Equal(("biuro", MakeEntry("biuro", 1).ConfigText), (foreign.Name, foreign.WireGuardConfigText));
    }

    [Fact]
    public void Changes_and_removes_tunnels()
    {
        ServiceCore p = CreateCore([]);
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("a", 1) });
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("b", 2) });
        Assert.Throws<InvalidOperationException>(() => p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("A", 3) }));   // the adapter is named like the tunnel
        Assert.Throws<InvalidOperationException>(() => p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = new ServiceEntry { Name = "x", ConfigText = "bzdura" } }));
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("nowa", 1) });
        p.Execute(new ServiceCommand { Action = ServiceCommand.Remove, Id = MakeEntry("", 2).Id });
        ServiceCore n = CreateCore([]);
        n.Load();
        Assert.Equal(["nowa"], n.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels.Select(t => t.Name));
    }

    [Fact]
    public void Failed_save_changes_nothing()
    {
        ServiceCore p = CreateCore([]);
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("a", 1) });
        using var blocker = new FileStream(Path.Combine(_folder, "tunele.dat"), FileMode.Open, FileAccess.Read, FileShare.Read);
        for (int i = 0; i < 2; i++) Assert.ThrowsAny<Exception>(() => p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("b", 1) }));   // a retry must not pretend to succeed
        Assert.ThrowsAny<Exception>(() => p.Execute(new ServiceCommand { Action = ServiceCommand.Remove, Id = MakeEntry("", 1).Id }));
        Assert.Equal("a", p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels.Single().Name);
    }

    [Fact]
    public void Failed_removal_does_not_stop_the_tunnel_for_good()
    {
        List<string> connected = [];
        ServiceCore p = CreateCore(connected);
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("a", 1), Force = true });
        using var blocker = new FileStream(Path.Combine(_folder, "tunele.dat"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAny<Exception>(() => p.Execute(new ServiceCommand { Action = ServiceCommand.Remove, Id = MakeEntry("", 1).Id }));
        p.Tick();
        WaitFor(() => connected.Count == 1);
    }

    [Fact]
    public void Unreadable_file_does_not_delete_tunnels()
    {
        string file = Path.Combine(_folder, "tunele.dat");
        CreateCore([]).Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("a", 1) });
        byte[] good = File.ReadAllBytes(file);
        ServiceCore p = CreateCore([]);
        p.ReadRetryDelay = 1;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))   // for example an antivirus at Windows start
        {
            p.Load();
            Assert.ThrowsAny<Exception>(() => p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }));   // an empty list would tell the window to remove the service
        }
        p.OnSignOut();
        Assert.Equal(good, File.ReadAllBytes(file));
        p.Load();
        Assert.Equal("a", p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels.Single().Name);

        File.WriteAllText(file, "zepsuty");
        ServiceCore n = CreateCore([]);
        n.ReadRetryDelay = 1;
        n.Load();
        Assert.Empty(n.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels);
        Assert.Equal("zepsuty", File.ReadAllText(Directory.GetFiles(_folder, "*.uszkodzony").Single()));
    }

    [Fact]
    public void Next_tunnel_waits_until_the_previous_one_has_routes()
    {
        List<TunnelProcess> connected = [];
        var p = new ServiceCore(_folder)
        {
            MakePlan = (x, _, _) => new WorkerRequest { Name = x.Name }, WindowsStart = () => _atStart,
            ConnectTunnel = (t, _) => { t.Phase = TunnelPhase.Connecting; connected.Add(t); return Task.CompletedTask; },
        };
        for (int i = 1; i < 3; i++) p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = MakeEntry("t" + i, i), Force = true });
        p.Tick();
        WaitFor(() => connected.Count == 1);
        Thread.Sleep(600);
        Assert.Single(connected);
        connected[0].Phase = TunnelPhase.Running;
        WaitFor(() => connected.Count == 2);
    }

    [Fact]
    public async Task Silent_client_does_not_block_the_pipe()
    {
        string name = "wgfrog-test-" + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource();
        int earlier = WindowsService.ClientTimeout;
        WindowsService.ClientTimeout = 700;
        try
        {
            Task server = WindowsService.Serve(() => new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous), CreateCore([]), false, stop.Token);
            using (var silent = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await silent.ConnectAsync(5000);
                await Task.Delay(1500);
            }
            using var k = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await k.ConnectAsync(5000);
            await k.WriteAsync(Encoding.UTF8.GetBytes("""{"Co":"stan"}""" + "\n"));
            Assert.NotNull(await new StreamReader(k, Encoding.UTF8).ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            stop.Cancel();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { WindowsService.ClientTimeout = earlier; }
    }

    [Fact]
    public async Task Pipe_carries_commands_and_errors()
    {
        ServiceCore p = CreateCore([]);
        string name = "wgfrog-test-" + Guid.NewGuid().ToString("N");
        async Task<ServiceReply> ThroughPipe(string line)
        {
            using var s = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            Task server = Task.Run(async () => { await s.WaitForConnectionAsync(); await WindowsService.Answer(s, p); });
            using var k = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await k.ConnectAsync(5000);
            await k.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
            string reply = (await new StreamReader(k, Encoding.UTF8).ReadLineAsync())!;
            await server;
            return JsonSerializer.Deserialize(reply, ServiceJson.Default.ServiceReply)!;
        }
        ServiceEntry big = MakeEntry("łódź", 1);
        big.ConfigText += "# " + new string('x', 20_000) + "\r\n";   // more than one read
        Assert.Null((await ThroughPipe(JsonSerializer.Serialize(new ServiceCommand { Action = ServiceCommand.Set, Entry = big }, ServiceJson.Default.ServiceCommand))).Error);
        Assert.Equal("łódź", (await ThroughPipe("""{"Co":"stan"}""")).Tunnels.Single().Name);
        Assert.Contains("nie zna polecenia", (await ThroughPipe("""{"Co":"nowosc"}""")).Error);
        Assert.NotNull((await ThroughPipe("to nie json")).Error);
    }

    [Fact]
    public void Only_system_and_administrators_have_access()
    {
        string[] allowed = ["S-1-5-18", "S-1-5-32-544"];
        DirectorySecurity f = ServiceInstaller.CreateSystemAndAdministratorsAccess();
        Assert.True(f.AreAccessRulesProtected);
        Assert.Equal(allowed, f.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference.Value).Order());
        var k = WindowsService.BuildAccess().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        Assert.Equal(allowed, k.Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference.Value).Order());
        Assert.Equal("S-1-5-2", k.Single(r => r.AccessControlType == AccessControlType.Deny).IdentityReference.Value);   // access over the network
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ServiceInstaller.FilePath);
    }

    [Fact]
    public async Task Tunnel_in_the_window_shows_the_service_state()
    {
        List<string> commands = [];
        var service = new ServiceClient { TestTransport = r => { commands.Add(r.Action); return r.Action == ServiceCommand.Connect && commands.Count > 2 ? throw new InvalidOperationException("odmowa") : Task.FromResult(new ServiceReply()); } };
        var t = new TunnelProcess(MakeEntry("biuro", 1).ToProfile(), _ => { }) { Service = service };
        long before = Environment.TickCount64;
        await Task.Delay(40);
        await t.Connect(new WorkerRequest());
        Assert.Equal(TunnelPhase.Connecting, t.Phase);
        t.Accept(new ServiceTunnelState { Phase = TunnelPhase.Disconnected }, before);   // a reply from before the command
        Assert.Equal(TunnelPhase.Connecting, t.Phase);
        await Task.Delay(40);
        t.Accept(new ServiceTunnelState { Phase = TunnelPhase.Running, SinceUtc = DateTime.UtcNow, Status = new TunnelStatus { SecondsSinceHandshake = 3 }, Routes = ["10.8.1.0/24"] }, Environment.TickCount64);
        Assert.Equal(TunnelView.Connected, t.View);
        Assert.Equal("10.8.1.0/24", t.LastRequest!.Routes.Single());
        await t.Disconnect(false);
        Assert.Equal(TunnelPhase.Disconnected, t.Phase);
        await t.Connect(new WorkerRequest());
        Assert.Equal((TunnelPhase.Error, "odmowa"), (t.Phase, t.Error));
        Assert.Equal([ServiceCommand.Connect, ServiceCommand.Disconnect, ServiceCommand.Connect], commands);
    }

    [Fact]
    public void Failed_update_restores_previous_files()
    {
        string f = Path.Combine(Path.GetTempPath(), "wgfrog-" + Guid.NewGuid().ToString("N")), fresh = Path.Combine(f, "nowe"), old = Path.Combine(f, "stare");
        string Exe(string w) => Path.Combine(w, "a.exe");
        string Dll(string w) => Path.Combine(w, "driver", "b.dll");
        void Save(string w, string content)
        {
            Directory.CreateDirectory(Path.Combine(w, "driver"));
            File.WriteAllText(Exe(w), content);
            File.WriteAllText(Dll(w), content);
        }
        try
        {
            Save(f, "1");
            Save(fresh, "2");
            using (File.Open(Dll(f), FileMode.Open, FileAccess.Read, FileShare.Read))   // an antivirus holds one file
                Assert.ThrowsAny<Exception>(() => ServiceInstaller.Swap(fresh, old));
            ServiceInstaller.Restore(old);
            Assert.Equal(("1", "1"), (File.ReadAllText(Exe(f)), File.ReadAllText(Dll(f))));
            Save(fresh, "3");
            ServiceInstaller.Swap(fresh, old);
            Assert.Equal(("3", "3"), (File.ReadAllText(Exe(f)), File.ReadAllText(Dll(f))));
            ServiceInstaller.Restore(old);
            Assert.Equal(("1", "1"), (File.ReadAllText(Exe(f)), File.ReadAllText(Dll(f))));
            Assert.False(Directory.Exists(old) || Directory.Exists(fresh));
        }
        finally { Directory.Delete(f, true); }
    }

    [Fact]
    public void Rollback_removes_files_added_by_the_new_version()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName, fresh = Path.Combine(f, "nowe"), old = Path.Combine(f, "stare");
        void WriteFile(string content, params string[] p)
        {
            string file = Path.Combine([f, .. p]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
        string[] AssertPresent() => [.. Directory.GetFiles(f, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(f, p) + "=" + File.ReadAllText(p)).Order()];
        try
        {
            WriteFile("1", "a.exe");
            WriteFile("klucze", "dane", "tunele.dat");
            string[] before = AssertPresent();
            void WriteNew() { WriteFile("2", "nowe", "a.exe"); WriteFile("2", "nowe", "b.dll"); WriteFile("2", "nowe", "x", "y", "łódź.dll"); }
            WriteNew();
            ServiceInstaller.Swap(fresh, old);
            Assert.True(File.Exists(Path.Combine(f, "x", "y", "łódź.dll")));
            ServiceInstaller.Restore(old);
            Assert.Equal(before, AssertPresent());
            Assert.False(Directory.Exists(Path.Combine(f, "x")));

            WriteNew();
            using (File.Open(Path.Combine(fresh, "x", "y", "łódź.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))   // an error halfway through the swap
                Assert.ThrowsAny<Exception>(() => ServiceInstaller.Swap(fresh, old));
            ServiceInstaller.Restore(old);
            Directory.Delete(fresh, true);
            Assert.Equal(before, AssertPresent());
        }
        finally { Directory.Delete(f, true); }
    }

    private static void WriteAll(string folder, params string[] files)
    {
        foreach (string p in files)
        {
            string file = Path.Combine(folder, p);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, p);
        }
    }

    private static string[] ReadAll(string folder) => !Directory.Exists(folder) ? [] :
        [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(folder, p) + (new FileInfo(p).Length < 1000 ? "=" + File.ReadAllText(p) : "")).Order(StringComparer.Ordinal)];

    private static readonly string[] ServiceFiles = ["WG-Frog.exe", @"driver\wireguard\amd64\wireguard.dll", @"dane\tunele.dat", @"dane\usluga.log", @"biblioteki\x\a.dll"];

    [Fact]
    public void Removing_the_service_deletes_only_its_own_files()
    {
        string f = Path.Combine(_folder, "usluga");
        WriteAll(f, ServiceFiles);
        ServiceInstaller.RemoveFiles(f);
        Assert.False(Directory.Exists(f));
        ServiceInstaller.RemoveFiles(f);   // nothing to do is not an error

        WriteAll(f, [.. ServiceFiles, "moje.txt", @"driver\tap-windows6\tap.sys"]);
        ServiceInstaller.RemoveFiles(f);
        Assert.Equal([@"driver\tap-windows6\tap.sys=driver\tap-windows6\tap.sys", "moje.txt=moje.txt"], ReadAll(f));
    }

    [Theory]
    [InlineData("WG-Frog-tunele.json")]
    [InlineData("WG-Frog-sejf.json")]
    [InlineData("FrogVXLAN-tunele.json")]
    [InlineData("WG-Frog-tunele-sprzed-hasla.json")]
    [InlineData("WG-Frog-tunele.json.20261229-120000.uszkodzony")]
    public void Removing_the_service_keeps_tunnels_and_their_program(string tunnels)
    {
        string f = Path.Combine(_folder, "usluga");
        string[] mine = ["WG-Frog.exe", @"driver\wireguard\amd64\wireguard.dll", @"sterownik\tap-windows6\tap.sys", "WG-Frog.log", tunnels];
        WriteAll(f, mine);
        string[] before = ReadAll(f);
        WriteAll(f, ServiceFiles);
        ServiceInstaller.RemoveFiles(f);
        Assert.Equal(before, ReadAll(f));
    }

    [Fact]
    public void Interrupted_installation_gives_back_the_program_that_was_there()
    {
        string f = Path.Combine(_folder, "usluga"), fresh = Path.Combine(f, "nowe");
        WriteAll(f, "WG-Frog.exe", "WG-Frog-tunele.json", @"driver\wireguard\amd64\wireguard.dll");
        string[] before = ReadAll(f);
        Directory.CreateDirectory(Path.Combine(fresh, "driver", "wireguard", "arm64"));
        File.WriteAllText(Path.Combine(fresh, "WG-Frog.exe"), "nowy");
        File.WriteAllText(Path.Combine(fresh, "driver", "wireguard", "arm64", "wireguard.dll"), "nowy");
        ServiceInstaller.Swap(fresh, Path.Combine(f, "stare"));
        WriteAll(f, @"dane\tunele.dat");
        ServiceInstaller.RemoveFiles(f);
        Assert.Equal(before, ReadAll(f));
    }

    [Fact]
    public void Failed_first_installation_keeps_a_program_without_tunnels()
    {
        string f = Path.Combine(_folder, "usluga");
        WriteAll(f, "WG-Frog.exe", @"driver\wireguard\amd64\wireguard.dll", "biuro.wgfrog");
        string[] before = ReadAll(f);
        WriteAll(f, @"nowe\WG-Frog.exe", @"dane\tunele.dat");
        ServiceInstaller.RemoveFiles(f, true);
        Assert.Equal(before, ReadAll(f));
    }

    private static void Link(string link, string target)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Theory]
    [InlineData("driver", false)]
    [InlineData("driver", true)]
    [InlineData(@"driver\wireguard", false)]
    [InlineData("dane", false)]
    [InlineData(@"biblioteki\x", true)]
    public void Removing_the_service_does_not_follow_links(string link, bool withTunnels)
    {
        string f = Path.Combine(_folder, "usluga"), foreign = Path.Combine(_folder, "obcy");
        WriteAll(foreign, @"wireguard\amd64\wireguard.dll", @"amd64\wireguard.dll", "a.txt");
        string[] before = ReadAll(foreign);
        WriteAll(f, ["WG-Frog.exe", @"stare\driver\wireguard\a.txt", .. withTunnels ? new[] { "WG-Frog-tunele.json" } : []]);
        File.WriteAllText(Path.Combine(f, "stare", "dodane.lista"), @"driver\wireguard\a.txt");
        Assert.Null(ServiceInstaller.FindLink(f));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(f, link))!);
        Link(Path.Combine(f, link), foreign);
        Assert.Equal(Path.Combine(f, link), ServiceInstaller.FindLink(f));
        ServiceInstaller.RemoveFiles(f);
        Assert.Equal(before, ReadAll(foreign));
        Assert.Equal(withTunnels, File.Exists(Path.Combine(f, "WG-Frog.exe")));
        if (Directory.Exists(Path.Combine(f, link))) Directory.Delete(Path.Combine(f, link));
    }

    [Theory]
    [InlineData("stare", "WG-Frog-sejf.json")]
    [InlineData("nowe", "biuro.wgfrog")]
    [InlineData("dane", "klienci.txt")]
    [InlineData("biblioteki", "a.dll")]
    public void Knows_a_folder_of_the_user_with_the_same_name(string own, string file)
    {
        string f = Path.Combine(_folder, "usluga");
        WriteAll(f, @"dane\tunele.dat", @"dane\usluga.1.log", @"biblioteki\WG-Frog\x\a.dll", @"nowe\WG-Frog.exe", @"nowe\driver\wireguard\LICENSE.txt", @"stare\WG-Frog.exe", @"stare\sterownik\wireguard\amd64\wireguard.dll", @"stare\dodane.lista");
        Assert.All(ServiceInstaller.OwnFolders, p => Assert.Null(ServiceInstaller.FindForeign(f, p)));
        WriteAll(f, Path.Combine(own, file));
        Assert.Equal(Path.Combine(f, own, file), ServiceInstaller.FindForeign(f, own));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Old_backup_of_the_user_does_not_replace_current_tunnels(bool withTunnels)
    {
        string f = Path.Combine(_folder, "usluga");
        WriteAll(f, [@"stare\WG-Frog-sejf.json", @"nowe\biuro.wgfrog", .. withTunnels ? new[] { "WG-Frog-sejf.json" } : []]);
        string[] before = ReadAll(f);
        WriteAll(f, @"dane\tunele.dat", @"biblioteki\WG-Frog\a.dll");
        ServiceInstaller.RemoveFiles(f);
        Assert.Equal(before, ReadAll(f));
    }

    [Fact]
    public void Package_list_knows_every_driver_file()
    {
        string driver = Path.Combine(AppContext.BaseDirectory, "driver");
        Assert.All(Directory.GetFiles(driver, "*", SearchOption.AllDirectories), p => Assert.True(ProgramRelocation.IsProgramFile(Path.GetRelativePath(AppContext.BaseDirectory, p)), p));
    }

    [Fact]
    public void Rollback_stays_in_its_folder()
    {
        string f = Path.Combine(_folder, "usluga"), foreign = Path.Combine(_folder, "usluga2", "a.txt");
        WriteAll(f, "a.exe", "b.dll", @"stare\a.exe");
        WriteAll(Path.GetDirectoryName(foreign)!, "a.txt");
        File.WriteAllLines(Path.Combine(f, "stare", "dodane.lista"), [@"..\usluga2\a.txt", foreign, "b.dll"]);
        ServiceInstaller.Restore(Path.Combine(f, "stare"));
        Assert.True(File.Exists(foreign));
        Assert.Equal([@"a.exe=stare\a.exe"], ReadAll(f));
    }

    [Fact]
    public void Driver_folder_loses_its_own_permissions()
    {
        var d = Directory.CreateDirectory(Path.Combine(_folder, "driver", "wireguard"));
        DirectorySecurity u = d.GetAccessControl();
        u.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-1-0"), FileSystemRights.FullControl, AccessControlType.Allow));
        u.SetAccessRuleProtection(true, true);
        d.SetAccessControl(u);
        ServiceInstaller.InheritAccess(d.Parent!.FullName);
        Assert.False(d.GetAccessControl().AreAccessRulesProtected);
        Assert.Empty(d.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)));
        Assert.NotEmpty(d.GetAccessControl().GetAccessRules(false, true, typeof(SecurityIdentifier)));
    }

    /// <summary>A real exe, because the version decides whether the program is copied.</summary>
    private string MakeProgram(string name, params string[] files)
    {
        string f = Path.Combine(_folder, name);
        WriteAll(f, files);
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(f, "WG-Frog.exe"));
        return f;
    }

    [Fact]
    public void Program_moves_out_of_the_service_folder_with_tunnels()
    {
        string[] mine = [@"driver\tap-windows6\tap.sys", @"driver\wireguard\amd64\wireguard.dll", @"Help\help.pl.md", "WG-Frog-sejf.json", "WG-Frog-tunele-sprzed-hasla.json", "WG-Frog.log"];
        string from = MakeProgram("usluga", [.. mine, @"dane\tunele.dat", @"biblioteki\a.dll", @"stare\WG-Frog.exe", @"nowe\WG-Frog.exe"]), to = Path.Combine(_folder, "a", "b");
        string[] before = ReadAll(from);
        ProgramRelocation.Copy(from, to);
        Assert.Equal(mine.Select(p => p + "=" + p).Append("WG-Frog.exe").Order(StringComparer.Ordinal), ReadAll(to));
        Assert.Equal(File.ReadAllBytes(Path.Combine(from, "WG-Frog.exe")), File.ReadAllBytes(Path.Combine(to, "WG-Frog.exe")));
        Assert.Equal(before, ReadAll(from));
    }

    [Fact]
    public void Moving_the_program_again_does_not_overwrite_newer_tunnels()
    {
        string from = MakeProgram("usluga", "WG-Frog-tunele.json", "WG-Frog.log", "LICENSE"), to = Path.Combine(_folder, "b");
        WriteAll(to, "WG-Frog-sejf.json");
        string[] tunnels = ReadAll(to);
        ProgramRelocation.Copy(from, to);   // the program is missing there, the tunnels are not
        Assert.Equal([.. new[] { "LICENSE=LICENSE", "WG-Frog.exe" }, .. tunnels], ReadAll(to).OrderBy(p => p.StartsWith("WG-Frog-")));
        File.WriteAllText(Path.Combine(from, "LICENSE"), "inna");
        ProgramRelocation.Copy(from, to);   // the same version
        Assert.Equal("LICENSE", File.ReadAllText(Path.Combine(to, "LICENSE")));
    }

    [Fact]
    public void Moving_the_program_does_not_overwrite_files_of_the_user()
    {
        string[] users = ["biuro.wgfrog", @"docs\dom.conf", @"docs\tunele.zip", @"driver\kopia.zip", "notatki.txt", "WG-Frog.log"];
        string from = MakeProgram("usluga", [.. users, "WG-Frog-tunele.json", "LICENSE"]), to = Path.Combine(_folder, "b");
        WriteAll(to, [.. users, "LICENSE"]);
        foreach (string p in users.Append("LICENSE")) File.WriteAllText(Path.Combine(to, p), "nowsze");
        ProgramRelocation.Copy(from, to);
        Assert.All(users, p => Assert.Equal("nowsze", File.ReadAllText(Path.Combine(to, p))));
        Assert.Equal("LICENSE", File.ReadAllText(Path.Combine(to, "LICENSE")));
        Assert.True(ProgramRelocation.HasTunnels(to));
        Assert.False(ProgramRelocation.IsOlder(to, from));
    }

    [Fact]
    public void Interrupted_move_finishes_next_time()
    {
        string from = MakeProgram("usluga", "WG-Frog-sejf.json", "WG-Frog-tunele-sprzed-hasla.json", "biuro.wgfrog"), to = Path.Combine(_folder, "b");
        using (File.Open(Path.Combine(from, "biuro.wgfrog"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => ProgramRelocation.Copy(from, to));
        Assert.True(File.Exists(Path.Combine(to, "WG-Frog-sejf.json")));
        Assert.False(ProgramRelocation.HasTunnels(to));
        Assert.False(File.Exists(Path.Combine(to, "WG-Frog.exe")));   // nobody can start it with only a part of the files
        File.WriteAllText(Path.Combine(to, "WG-Frog-sejf.json"), "nowsze");   // someone opened the program in the meantime
        ProgramRelocation.Copy(from, to);
        Assert.True(ProgramRelocation.HasTunnels(to));
        Assert.Equal(["WG-Frog-sejf.json=nowsze", "WG-Frog-tunele-sprzed-hasla.json=WG-Frog-tunele-sprzed-hasla.json", "WG-Frog.exe", "biuro.wgfrog=biuro.wgfrog"], ReadAll(to));
    }

    [Fact]
    public void Damaged_tunnels_alone_do_not_stop_the_move()
    {
        string from = MakeProgram("usluga", "WG-Frog-tunele.json"), to = Path.Combine(_folder, "b");
        WriteAll(to, "WG-Frog-tunele.json.20261229-120000.uszkodzony");
        Assert.False(ProgramRelocation.HasTunnels(to));
        ProgramRelocation.Copy(from, to);
        Assert.True(ProgramRelocation.HasTunnels(to));
    }

    [Fact]
    public void Knows_who_is_signed_in() => Assert.Contains(ProgramRelocation.SessionUser(), new[] { "\\", WindowsIdentity.GetCurrent().Name }, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Failed_copy_of_the_program_is_repeated()
    {
        string from = MakeProgram("usluga", "WG-Frog-tunele.json"), to = Path.Combine(_folder, "b");
        Directory.CreateDirectory(Path.Combine(to, "WG-Frog.exe"));   // cannot be replaced by a file
        Assert.ThrowsAny<Exception>(() => ProgramRelocation.Copy(from, to));
        Assert.False(ProgramRelocation.HasTunnels(to));
        Directory.Delete(Path.Combine(to, "WG-Frog.exe"));
        ProgramRelocation.Copy(from, to);
        Assert.Equal(["WG-Frog-tunele.json=WG-Frog-tunele.json", "WG-Frog.exe"], ReadAll(to));
    }

    [Fact]
    public void Driver_folder_from_0_8_3_still_works()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName;
        try
        {
            string Dll(string folder) => Path.Combine(f, folder, "wireguard", "a.dll");
            Assert.Equal(Dll("driver"), DriverFiles.Locate(f, "wireguard", "a.dll"));   // the error message shows the new name
            Directory.CreateDirectory(Path.GetDirectoryName(Dll("sterownik"))!);
            File.WriteAllText(Dll("sterownik"), "");
            Assert.Equal(Dll("sterownik"), DriverFiles.Locate(f, "wireguard", "a.dll"));
            Directory.CreateDirectory(Path.GetDirectoryName(Dll("driver"))!);
            Assert.Equal(Dll("sterownik"), DriverFiles.Locate(f, "wireguard", "a.dll"));   // unpacked only in part
            File.WriteAllText(Dll("driver"), "");
            Assert.Equal(Dll("driver"), DriverFiles.Locate(f, "wireguard", "a.dll"));
        }
        finally { Directory.Delete(f, true); }
    }

    [Fact]
    public void Service_gets_only_genuine_libraries()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName, source = Path.Combine(f, "z"), target = Path.Combine(f, "c");
        string driver = Path.Combine(AppContext.BaseDirectory, "driver", "wireguard");
        try
        {
            GenuineFiles.CopyLibraries(driver, source);   // the hashes match the files in the project
            Assert.Equal(GenuineFiles.Libraries.Keys.Order(), Directory.GetFiles(source, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(source, p)).Order());
            string foreign = Path.Combine(source, "amd64", "version.dll");
            File.WriteAllText(foreign, "obcy");
            GenuineFiles.CopyLibraries(source, target);
            Assert.False(File.Exists(Path.Combine(target, "amd64", "version.dll")));
            using (FileStream p = File.OpenWrite(Path.Combine(source, "arm64", "wireguard.dll"))) p.WriteByte(0);
            Assert.Contains("wireguard.dll", Assert.Throws<InvalidOperationException>(() => GenuineFiles.CopyLibraries(source, target)).Message);
        }
        finally { Directory.Delete(f, true); }
    }

    [Fact]
    public void File_planted_under_the_running_name_is_recognized()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName, a = Path.Combine(f, "a.dll"), b = Path.Combine(f, "b.dll");
        string pattern = Path.Combine(Environment.SystemDirectory, "version.dll");
        File.Copy(pattern, a);
        nint module = System.Runtime.InteropServices.NativeLibrary.Load(a);
        bool IsThis(string file) { using FileStream p = new(file, FileMode.Open, FileAccess.Read, FileShare.Read); return GenuineFiles.MatchesLoadedImage(p.SafeFileHandle, module); }
        try
        {
            Assert.True(IsThis(a));
            File.Move(a, b);   // a loaded file cannot be overwritten, but it can be renamed
            File.Copy(pattern, a);
            Assert.False(IsThis(a));
            Assert.True(IsThis(b));
            string backup = Path.Combine(f, "kopia.exe");
            GenuineFiles.CopyProgram(Environment.ProcessPath!, backup);
            Assert.Equal(File.ReadAllBytes(Environment.ProcessPath!), File.ReadAllBytes(backup));
            Assert.Throws<InvalidOperationException>(() => GenuineFiles.CopyProgram(a, backup));
            using (GenuineFiles.LockFile(b))
            {
                Assert.Throws<IOException>(() => File.Move(b, b + "2"));
                Assert.True(IsThis(b));
            }
        }
        finally
        {
            System.Runtime.InteropServices.NativeLibrary.Free(module);
            Directory.Delete(f, true);
        }
    }
}
