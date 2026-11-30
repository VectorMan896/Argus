using System.Net;
using System.Net.Sockets;

namespace Argus.Tests;

/// <summary>
/// Network monitoring. The rules run on made-up connections. The only real sockets are listeners and connections on this machine's
/// loopback address (nothing leaves the PC, and no firewall prompt appears), and the only programs flagged or closed are throwaway
/// copies of ping.exe.
/// </summary>
[Collection("Config")]
public sealed class NetworkTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly NetworkLists _lists = new();

    public NetworkTests() { _lists.Load(_dir.Path); }
    public void Dispose() => _dir.Dispose();

    // ---- reading the Windows tables ----------------------------------------------------------------------------------------------

    private static byte[] Table(int rowSize, params byte[][] rows)
    {
        var t = new byte[4 + rows.Length * rowSize];
        BitConverter.GetBytes(rows.Length).CopyTo(t, 0);
        for (int i = 0; i < rows.Length; i++) rows[i].CopyTo(t, 4 + i * rowSize);
        return t;
    }

    private static byte[] Dword(int v) => BitConverter.GetBytes(v);
    private static byte[] Port(int p) => new byte[] { (byte)(p >> 8), (byte)p, 0, 0 };                 // network byte order
    private static byte[] Row(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void The_ipv4_tcp_table_is_read_field_by_field_with_ports_in_network_order()
    {
        var row = Row(Dword(5), new byte[] { 192, 168, 1, 10 }, Port(50000), new byte[] { 8, 8, 4, 4 }, Port(443), Dword(1234));
        var c = Assert.Single(NetworkTable.Parse(Table(24, row), tcp: true, v6: false));
        Assert.Equal((1234, true, "192.168.1.10:50000", "8.8.4.4:443", "Established"), (c.Pid, c.Tcp, c.Local.ToString(), c.Remote!.ToString(), c.State));
    }

    [Fact]
    public void The_ipv6_and_udp_tables_are_read_too()
    {
        byte[] local = IPAddress.IPv6Loopback.GetAddressBytes(), remote = IPAddress.Parse("2001:db8::1").GetAddressBytes();
        var v6 = Row(local, Dword(0), Port(8080), remote, Dword(0), Port(80), Dword(2), Dword(77));
        var c = Assert.Single(NetworkTable.Parse(Table(56, v6), tcp: true, v6: true));
        Assert.Equal((77, 8080, 80, "Listen"), (c.Pid, c.Local.Port, c.Remote!.Port, c.State));
        Assert.Equal(IPAddress.Parse("2001:db8::1"), c.Remote.Address);

        var udp = Assert.Single(NetworkTable.Parse(Table(12, Row(new byte[] { 0, 0, 0, 0 }, Port(5353), Dword(9))), tcp: false, v6: false));
        Assert.Equal((9, false, 5353), (udp.Pid, udp.Tcp, udp.Local.Port));
        Assert.Null(udp.Remote);

        var udp6 = Assert.Single(NetworkTable.Parse(Table(28, Row(local, Dword(0), Port(53), Dword(8))), tcp: false, v6: true));
        Assert.Equal((8, 53), (udp6.Pid, udp6.Local.Port));
    }

    [Fact]
    public void A_short_or_lying_table_is_never_read_past_its_end()
    {
        Assert.Empty(NetworkTable.Parse(Array.Empty<byte>(), true, false));
        var lying = Table(24);
        BitConverter.GetBytes(1000).CopyTo(lying, 0);                           // says 1000 rows, holds none
        Assert.Empty(NetworkTable.Parse(lying, true, false));
    }

    [Theory]
    [InlineData("127.0.0.1", "ThisPc")]
    [InlineData("::1", "ThisPc")]
    [InlineData("0.0.0.0", "Any")]
    [InlineData("::", "Any")]
    [InlineData("10.1.2.3", "LocalNetwork")]
    [InlineData("172.16.0.1", "LocalNetwork")]
    [InlineData("172.31.255.255", "LocalNetwork")]
    [InlineData("172.32.0.1", "Internet")]
    [InlineData("192.168.0.5", "LocalNetwork")]
    [InlineData("169.254.9.9", "LocalNetwork")]
    [InlineData("100.100.0.1", "LocalNetwork")]
    [InlineData("::ffff:192.168.0.5", "LocalNetwork")]
    [InlineData("fe80::1", "LocalNetwork")]
    [InlineData("fd00::1", "LocalNetwork")]
    [InlineData("224.0.0.1", "Multicast")]
    [InlineData("ff02::1", "Multicast")]
    [InlineData("8.8.8.8", "Internet")]
    [InlineData("2001:4860::8888", "Internet")]
    public void Addresses_are_classified_from_fixed_ranges(string address, string scope) =>
        Assert.Equal(Enum.Parse<NetScope>(scope), NetworkTable.ScopeOf(IPAddress.Parse(address)));

    [Fact]
    public void A_real_listener_and_connection_show_up_with_this_programs_process_id()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);               // loopback only: unreachable from outside
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);
            using var server = listener.AcceptTcpClient();

            var mine = NetworkTable.Read().Where(c => c.Pid == Environment.ProcessId).ToList();

            Assert.Contains(mine, c => c.IsListener && c.Local.Port == port);
            Assert.Contains(mine, c => c.State == "Established" && c.Remote!.Port == port);
        }
        finally { listener.Stop(); }
    }

    // ---- the rules, on made-up connections -----------------------------------------------------------------------------------------

    private static NetConnection Listen(int port, string at = "0.0.0.0", int pid = 1) => new(pid, true, new IPEndPoint(IPAddress.Parse(at), port), null, "Listen");

    private static NetConnection To(string address, int remotePort, int localPort = 50000, int pid = 1) =>
        new(pid, true, new IPEndPoint(IPAddress.Parse("192.168.1.10"), localPort), new IPEndPoint(IPAddress.Parse(address), remotePort), "Established");

    private Dictionary<NetRule, string> Why(IReadOnlyList<NetConnection> c, bool signed = false, string name = "thing",
                                            string? path = @"C:\Program Files\Thing\thing.exe", Settings? s = null) =>
        NetworkRules.Reasons(name, path, c, () => signed, s ?? new Settings(), _lists);

    [Fact]
    public void An_unsigned_program_accepting_connections_from_the_network_stands_out_and_a_signed_one_does_not()
    {
        var why = Why(new[] { Listen(8377) });
        Assert.Contains("8377", why[NetRule.Listening]);
        Assert.Empty(Why(new[] { Listen(8377) }, signed: true));
        Assert.Empty(Why(new[] { Listen(8377, "127.0.0.1") }));                   // only this PC can reach it
        Assert.Empty(Why(new[] { Listen(8377, "::1") }));
        Assert.True(Why(new[] { Listen(8377, "192.168.1.10") }).ContainsKey(NetRule.Listening));     // one network card is still the network
    }

    [Fact]
    public void An_unsigned_program_online_from_a_risky_folder_stands_out()
    {
        var online = new[] { To("8.8.8.8", 443) };
        string temp = @"C:\Users\someone\AppData\Local\Temp\x\thing.exe";
        Assert.True(Why(online, path: temp).ContainsKey(NetRule.RiskyFolder));
        Assert.True(Why(online, path: @"C:\Users\Public\thing.exe").ContainsKey(NetRule.RiskyFolder));
        Assert.Empty(Why(online, path: temp, signed: true));
        Assert.Empty(Why(online));                                                 // installed program, ordinary port
        Assert.Empty(Why(new[] { To("192.168.1.20", 443) }, path: temp));          // only the local network
        Assert.Empty(Why(online, path: null));                                      // a path that cannot be read is not accused
    }

    [Fact]
    public void An_unusual_port_stands_out_even_for_a_signed_program_but_only_for_connections_going_out()
    {
        var why = Why(new[] { To("8.8.8.8", 4444) }, signed: true);
        Assert.Contains("4444", why[NetRule.UnusualPort]);
        Assert.Contains("internet", why[NetRule.UnusualPort]);
        Assert.Contains("local network", Why(new[] { To("192.168.1.99", 6667) }, signed: true)[NetRule.UnusualPort]);
        // somebody connected TO us, and their end happens to use a listed port number
        Assert.DoesNotContain(NetRule.UnusualPort, Why(new[] { Listen(3000), To("8.8.8.8", 4444, localPort: 3000) }, signed: true).Keys);
        Assert.Empty(Why(new[] { To("127.0.0.1", 4444) }, signed: true));
    }

    [Fact]
    public void Reasons_name_ports_and_where_but_never_addresses()
    {
        var all = Why(new[] { To("8.8.8.8", 4444), Listen(8000) }, path: @"C:\Users\Public\thing.exe");
        Assert.Equal(3, all.Count);
        Assert.All(all.Values, text => Assert.DoesNotContain("8.8.8.8", text));
    }

    [Fact]
    public void Many_internet_hosts_stand_out_at_the_threshold_counting_hosts_not_connections()
    {
        NetConnection[] Hosts(int n) => Enumerable.Range(1, n).Select(i => To($"8.8.{i / 250}.{i % 250 + 1}", 443, 50000 + i)).ToArray();
        Assert.False(Why(Hosts(29)).ContainsKey(NetRule.ManyHosts));
        Assert.Contains("30", Why(Hosts(30))[NetRule.ManyHosts]);
        Assert.Empty(Why(Hosts(60), signed: true));
        Assert.Empty(Why(Enumerable.Range(0, 100).Select(i => To("8.8.8.8", 443, 50000 + i)).ToArray()));     // 100 connections, one host
        Assert.Empty(Why(Hosts(60), s: new Settings { NetManyHosts = 0 }));
    }

    [Fact]
    public void A_remote_access_tool_is_mentioned_when_connected_or_waiting_even_if_signed()
    {
        Assert.Contains("connected right now", Why(new[] { To("8.8.8.8", 443) }, signed: true, name: "AnyDesk")[NetRule.RemoteAccess]);
        Assert.Contains("waiting", Why(new[] { Listen(7070) }, signed: true, name: "rustdesk")[NetRule.RemoteAccess]);
        Assert.Empty(Why(Array.Empty<NetConnection>(), signed: true, name: "AnyDesk"));                          // running but not on the network
        Assert.Empty(Why(new[] { To("8.8.8.8", 443) }, signed: true, name: "firefox"));
    }

    [Fact]
    public void Each_rule_can_be_switched_off_and_trusted_programs_are_never_judged()
    {
        var c = new[] { Listen(8000), To("8.8.8.8", 4444) };
        var off = new Settings { NetListening = false, NetRiskyFolder = false, NetUnusualPorts = false, NetRemoteAccess = false, NetManyHosts = 0 };
        Assert.Empty(Why(c, name: "AnyDesk", path: @"C:\Users\Public\AnyDesk.exe", s: off));

        _lists.Trusted.Add(@"path:C:\Program Files\Thing\thing.exe");
        Assert.Empty(Why(c));
        Assert.NotEmpty(Why(c, path: @"C:\Users\Public\thing.exe"));             // trust is by path: a namesake elsewhere is still judged
    }

    [Fact]
    public void The_list_files_are_created_with_defaults_and_port_lines_are_read_leniently()
    {
        foreach (var f in new[] { "network-trusted.txt", "network-remote-access.txt", "network-ports.txt" }) Assert.True(File.Exists(_dir.Combine(f)), f);
        Assert.Contains(4444, _lists.Ports);
        Assert.NotNull(_lists.RemoteAccess.Match("AnyDesk", null));
        Assert.Equal(new[] { 21, 80 }, NetworkLists.ParsePorts(new[] { "# a comment", "80", " 21 # ftp", "abc", "0", "70000", "" }).OrderBy(p => p).ToArray());
    }

    // ---- never automatic ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Network_findings_can_be_off_or_ask_but_never_automatic()
    {
        Assert.Equal(Handling.Ask, new Settings().For(Category.Network));
        Assert.Equal(Handling.Ask, new Settings { Network = Handling.Auto }.For(Category.Network));      // even if settings.json is edited
        Assert.Equal(Handling.Off, new Settings { Network = Handling.Off }.For(Category.Network));
        Assert.True(Watcher.WasClosed(new Finding { Category = Category.Network }, "killed"));            // closes count towards "keeps coming back"
    }

    // ---- inside the detector: same rails as every other check (throwaway program, made-up connections) ---------------------------

    private static Finding? Net(List<Finding> found, int pid) => found.SingleOrDefault(f => f.Pid == pid && f.Category == Category.Network);

    private static Settings OnlyNetwork() => new() { Analytics = Handling.Off, Hung = Handling.Off, Hog = Handling.Off, Weird = Handling.Off, Blocker = Handling.Off };

    private PatternList Patterns(string file, params string[] lines)
    {
        File.WriteAllLines(_dir.Combine(file), lines);
        var l = new PatternList(); l.Load(_dir.Combine(file));
        return l;
    }

    [Fact]
    public void A_finding_stays_while_the_program_runs_and_goes_when_trusted_switched_off_or_ended()
    {
        var p = Fake.Start(_dir.Path, "argus_net_probe.exe");
        int pid = p.Id;
        var connections = new List<NetConnection> { Listen(8377, pid: pid) };
        var s = OnlyNetwork();
        var det = new Detector(s, Patterns("block.txt", "# none"), Patterns("excl.txt", "# none"), _lists, () => connections);
        try
        {
            var f = Net(det.Scan(), pid);
            Assert.NotNull(f);
            Assert.Contains("8377", f!.Reason);

            connections.Clear();                                                   // the connection closed again
            Assert.NotNull(Net(det.Scan(), pid));                                  // still listed: not flickering, not re-notifying

            // the probe is also in a temp folder, so two rules matched; switching one off leaves the other
            s.NetListening = false;
            Assert.DoesNotContain("8377", Net(det.Scan(), pid)!.Reason);
            s.NetRiskyFolder = false;
            Assert.Null(Net(det.Scan(), pid));                                     // every matching rule switched off
            s.NetListening = s.NetRiskyFolder = true;
            Assert.NotNull(Net(det.Scan(), pid));

            s.Network = Handling.Off;
            Assert.Null(Net(det.Scan(), pid));
            s.Network = Handling.Ask;
            Assert.Null(Net(det.Scan(), pid));                                     // turned off means forgotten

            connections.Add(Listen(8377, pid: pid));
            Assert.NotNull(Net(det.Scan(), pid));
            _lists.Trusted.Add("path:" + _dir.Combine("argus_net_probe.exe"));      // "It's mine"
            Assert.Null(Net(det.Scan(), pid));
        }
        finally { Fake.Kill(p); }

        _lists.Load(_dir.Path);
        File.WriteAllText(_dir.Combine("network-trusted.txt"), "# none");
        _lists.Trusted.Reload();
        connections.Clear(); connections.Add(Listen(8377, pid: pid));
        Assert.Null(Net(det.Scan(), pid));                                          // the program has ended
    }

    [Fact]
    public void An_excluded_program_and_core_windows_are_never_listed()
    {
        var p = Fake.Start(_dir.Path, "argus_net_probe.exe");
        var explorer = System.Diagnostics.Process.GetProcessesByName("explorer").FirstOrDefault();      // only read here, never touched
        var connections = new List<NetConnection> { Listen(8377, pid: p.Id), Listen(4000, pid: Environment.ProcessId) };
        if (explorer != null) connections.Add(To("8.8.8.8", 4444, pid: explorer.Id));
        try
        {
            var det = new Detector(OnlyNetwork(), Patterns("block.txt", "# none"), Patterns("excl.txt", "argus_net_probe"), _lists, () => connections);
            var found = det.Scan();
            Assert.Null(Net(found, p.Id));                                          // excluded
            Assert.Null(Net(found, Environment.ProcessId));                         // Argus itself
            if (explorer != null) Assert.Null(Net(found, explorer.Id));             // core Windows
        }
        finally { Fake.Kill(p); }
    }

    [Fact]
    public void A_program_already_listed_as_suspicious_gets_one_entry_that_also_says_it_is_online()
    {
        var p = Fake.Start(_dir.Path, "svchost.exe");                               // a fake Windows name in a temp folder
        try
        {
            var s = OnlyNetwork(); s.Weird = Handling.Ask;
            var det = new Detector(s, Patterns("block.txt", "# none"), Patterns("excl.txt", "# none"), _lists,
                                   () => new List<NetConnection> { To("8.8.8.8", 4444, pid: p.Id) });
            List<Finding> mine = new();
            for (int i = 0; i < 20 && mine.Count == 0; i++, Thread.Sleep(250)) mine = det.Scan().Where(f => f.Pid == p.Id).ToList();

            var only = Assert.Single(mine);
            Assert.Equal(Category.Weird, only.Category);
            Assert.Contains("connected to the internet", only.Reason);
        }
        finally { Fake.Kill(p); }
    }

    // ---- command line and page ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_command_line_knows_network()
    {
        var o = Cli.Parse(new[] { "--network" });
        Assert.Equal((CliMode.Perf, true), (o.Mode, o.Network));
    }

    [Fact]
    public void The_snapshot_groups_by_program_and_never_judges_this_program()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var all = NetProgram.Snapshot(new Settings(), Patterns("excl.txt", "# none"), _lists);
            var mine = all.Single(g => g.Connections.Any(c => c.Pid == Environment.ProcessId));
            Assert.True(mine.Protected);
            Assert.Empty(mine.Reasons);
        }
        finally { listener.Stop(); }
    }

    private static NetProgram Program_(string name, bool isProtected, params string[] reasons) => new()
    {
        Name = name, Pid = 4321, Processes = 1, Protected = isProtected, Reasons = reasons.ToList(),
        Connections = new() { Listen(7070), To("8.8.8.8", 443) },
    };

    [Fact]
    public void The_page_lists_programs_filters_to_what_stands_out_and_keeps_its_buttons_off_for_windows()
    {
        using var view = new NetworkView { Size = new Size(950, 560) };
        view.Apply(new() { Program_("AnyDesk", false, "is a remote-access tool"), Program_("svchost", true), Program_("firefox", false) });
        Assert.Equal(3, view.Programs.Items.Count);
        Assert.False(view.EndButton.Enabled);                                       // nothing selected

        using var form = new Form { ClientSize = view.Size };
        form.Controls.Add(view); form.CreateControl(); form.Show(); form.Hide();
        view.Programs.Items[1].Selected = true;                                     // the Windows one
        Assert.False(view.EndButton.Enabled);
        Assert.False(view.TrustButton.Enabled);
        view.Programs.Items[1].Selected = false;
        view.Programs.Items[0].Selected = true;
        Assert.True(view.EndButton.Enabled && view.TrustButton.Enabled);
        Assert.Equal(2, view.Details.Items.Count);

        using var bmp = new Bitmap(view.Width, view.Height);
        view.DrawToBitmap(bmp, new Rectangle(0, 0, view.Width, view.Height));
        bool ink = false;
        for (int y = 0; y < bmp.Height && !ink; y += 5) for (int x = 0; x < bmp.Width && !ink; x += 5) ink = bmp.GetPixel(x, y).ToArgb() != Theme.Card.ToArgb();
        Assert.True(ink, "the page drew nothing");

        view.OnlyUnusual.SetSilently(true);
        view.Apply(new() { Program_("AnyDesk", false, "is a remote-access tool"), Program_("firefox", false) });
        Assert.Single(view.Programs.Items);
    }
}
