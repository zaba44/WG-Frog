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

    private static void WaitFor(Func<bool> what) => Assert.True(SpinWait.SpinUntil(what, 20_000));   // the first tests share the processor with drawing all pages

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
