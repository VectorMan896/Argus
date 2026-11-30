using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Argus;

// -------------------------------------------------------------------------------------------------
//  Who is this PC talking to?
//
//  Read-only: this is the list of connections Windows already keeps, with the process that owns each one. No packet capture, no driver,
//  nothing sent anywhere and no name lookups, so nothing about the PC's connections ever leaves it. No administrator rights needed.
//  A table read only shows what exists at that moment: very short connections between two reads are not seen.
// -------------------------------------------------------------------------------------------------

internal enum NetScope { ThisPc, LocalNetwork, Internet, Any, Multicast }

/// <summary>One TCP connection or listener, or one UDP endpoint (no remote end).</summary>
internal sealed record NetConnection(int Pid, bool Tcp, IPEndPoint Local, IPEndPoint? Remote, string State)
{
    public bool IsListener => Tcp && State == "Listen";
}

internal static class NetworkTable
{
    private const int AF_INET = 2, AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5, UDP_TABLE_OWNER_PID = 1;
    private const uint ERROR_INSUFFICIENT_BUFFER = 122;

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(byte[]? table, ref int size, bool order, int family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(byte[]? table, ref int size, bool order, int family, int tableClass, uint reserved);

    private static readonly string[] States =
        { "?", "Closed", "Listen", "SynSent", "SynReceived", "Established", "FinWait1", "FinWait2", "CloseWait", "Closing", "LastAck", "TimeWait", "DeleteTcb" };

    /// <summary>Every TCP and UDP entry, IPv4 and IPv6, with its owning process id.</summary>
    public static List<NetConnection> Read()
    {
        var all = new List<NetConnection>();
        foreach (int family in new[] { AF_INET, AF_INET6 })
        {
            bool v6 = family == AF_INET6;
            if (Fetch((byte[]? b, ref int s) => GetExtendedTcpTable(b, ref s, false, family, TCP_TABLE_OWNER_PID_ALL, 0)) is { } tcp) all.AddRange(Parse(tcp, true, v6));
            if (Fetch((byte[]? b, ref int s) => GetExtendedUdpTable(b, ref s, false, family, UDP_TABLE_OWNER_PID, 0)) is { } udp) all.AddRange(Parse(udp, false, v6));
        }
        return all;
    }

    private delegate uint TableCall(byte[]? buffer, ref int size);

    private static byte[]? Fetch(TableCall call)
    {
        int size = 0;
        call(null, ref size);
        for (int attempt = 0; attempt < 4 && size > 0; attempt++)           // the table can grow between asking for its size and reading it
        {
            var buffer = new byte[size];
            uint r = call(buffer, ref size);
            if (r == 0) return buffer;
            if (r != ERROR_INSUFFICIENT_BUFFER) break;
        }
        return null;
    }

    /// <summary>
    /// A MIB_*_OWNER_PID table: a row count, then fixed-size rows. Ports are in network byte order in the low two bytes.
    /// IPv4 TCP: state, local address, local port, remote address, remote port, pid.
    /// IPv6 TCP: local address[16], scope, local port, remote address[16], scope, remote port, state, pid.
    /// UDP: local address (and scope for IPv6), local port, pid.
    /// </summary>
    internal static List<NetConnection> Parse(byte[] table, bool tcp, bool v6)
    {
        var rows = new List<NetConnection>();
        if (table.Length < 4) return rows;
        int count = BitConverter.ToInt32(table, 0);
        int size = tcp ? (v6 ? 56 : 24) : (v6 ? 28 : 12);

        for (int i = 0, at = 4; i < count && at + size <= table.Length; i++, at += size)
        {
            if (tcp && !v6)
                rows.Add(new NetConnection(Int(at + 20), true, End(at + 4, at + 8), End(at + 12, at + 16), State(Int(at))));
            else if (tcp)
                rows.Add(new NetConnection(Int(at + 52), true, End6(at, at + 16, at + 20), End6(at + 24, at + 40, at + 44), State(Int(at + 48))));
            else if (!v6)
                rows.Add(new NetConnection(Int(at + 8), false, End(at, at + 4), null, ""));
            else
                rows.Add(new NetConnection(Int(at + 24), false, End6(at, at + 16, at + 20), null, ""));
        }
        return rows;

        int Int(int o) => BitConverter.ToInt32(table, o);
        int Port(int o) => (table[o] << 8) | table[o + 1];
        IPEndPoint End(int address, int port) => new(new IPAddress(table.AsSpan(address, 4)), Port(port));
        IPEndPoint End6(int address, int scope, int port) => new(new IPAddress(table.AsSpan(address, 16), (uint)Int(scope)), Port(port));
        static string State(int s) => s > 0 && s < States.Length ? States[s] : "?";
    }

    /// <summary>Where an address is, from fixed ranges only (no lookups).</summary>
    public static NetScope ScopeOf(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return NetScope.ThisPc;
        if (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)) return NetScope.Any;
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
            return a.IsIPv6Multicast ? NetScope.Multicast : a.IsIPv6LinkLocal || a.IsIPv6UniqueLocal ? NetScope.LocalNetwork : NetScope.Internet;
        var b = a.GetAddressBytes();
        if (b[0] >= 224) return NetScope.Multicast;                                   // multicast, reserved and broadcast
        bool local = b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127);
        return local ? NetScope.LocalNetwork : NetScope.Internet;
    }

    public static string Describe(NetScope s) => s switch
    {
        NetScope.ThisPc => "this PC",
        NetScope.LocalNetwork => "local network",
        NetScope.Internet => "internet",
        NetScope.Multicast => "multicast",
        _ => "any",
    };
}

/// <summary>One program's connections, for the Network page and <c>--network</c>.</summary>
internal sealed class NetProgram
{
    public string Name = "";
    public string? Path;
    public int Pid;                       // one of its processes (the one with the most connections)
    public DateTime? ProcStart;
    public int Processes;
    public List<NetConnection> Connections = new();
    public bool Protected;                // core Windows: shown, never touched, never judged
    public bool Excluded, Trusted;
    public List<string> Reasons = new();

    public string Key => Path ?? Name;
    public int Established => Connections.Count(c => c.Tcp && c.State == "Established");
    public int Hosts => Connections.Where(c => c.State == "Established" && c.Remote != null && NetworkTable.ScopeOf(c.Remote.Address) == NetScope.Internet)
                                   .Select(c => c.Remote!.Address).Distinct().Count();
    public IEnumerable<int> ListeningPorts => Connections.Where(c => c.IsListener && NetworkTable.ScopeOf(c.Local.Address) != NetScope.ThisPc)
                                                         .Select(c => c.Local.Port).Distinct().OrderBy(p => p);

    /// <summary>Everything with a connection, grouped by program, judged by the same rules the watcher uses. Unusual first.</summary>
    public static List<NetProgram> Snapshot(Settings s, PatternList excluded, NetworkLists lists)
    {
        var groups = new Dictionary<string, NetProgram>(StringComparer.OrdinalIgnoreCase);
        // pid 0 holds connections that are already closing: they no longer belong to a program
        foreach (var byPid in NetworkTable.Read().Where(c => c.Pid != 0).GroupBy(c => c.Pid).OrderByDescending(g => g.Count()))
        {
            string name; string? path = null; DateTime? start = null;
            try
            {
                using var p = Process.GetProcessById(byPid.Key);
                name = p.ProcessName;
                if (byPid.Key > 4) { path = Native.GetProcessPath(byPid.Key); try { start = p.StartTime; } catch { } }
            }
            catch { continue; }                       // gone since the table was read (closing connections can outlive their program)

            if (!groups.TryGetValue(path ?? name, out var g))
                groups[path ?? name] = g = new NetProgram
                {
                    Name = name, Path = path, Pid = byPid.Key, ProcStart = start,
                    Protected = byPid.Key <= 4 || Safety.IsNeverAuto(name, byPid.Key, path),
                    Excluded = excluded.Match(name, path) != null,
                    Trusted = lists.Trusted.Match(name, path) != null,
                };
            g.Processes++;
            g.Connections.AddRange(byPid);
        }

        foreach (var g in groups.Values.Where(g => !g.Protected && !g.Excluded && !g.Trusted))
            g.Reasons = NetworkRules.Reasons(g.Name, g.Path, g.Connections, () => NetworkRules.Signed(g.Path), s, lists).Values.ToList();

        return groups.Values.OrderByDescending(g => g.Reasons.Count).ThenByDescending(g => g.Established).ThenBy(g => g.Name).ToList();
    }
}
