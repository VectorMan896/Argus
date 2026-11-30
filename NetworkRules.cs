namespace Argus;

// -------------------------------------------------------------------------------------------------
//  What counts as weird network behaviour.
//
//  Findings are always Ask: nothing here ever closes or blocks anything by itself. Core Windows programs, exclusions and the network
//  trusted list are never judged. A valid signature clears the vague signs (listening, many hosts); it does not clear the specific ones
//  (a remote-access tool, a port on the unusual list), because those matter whoever signed the program.
//  Reasons name ports and whether the other end is on the local network or the internet, never addresses: they end up in the log.
// -------------------------------------------------------------------------------------------------

internal enum NetRule { Listening, RiskyFolder, UnusualPort, ManyHosts, RemoteAccess }

/// <summary>The three user-editable files in the settings folder. Created with these defaults on first start.</summary>
internal sealed class NetworkLists
{
    public readonly PatternList Trusted = new();            // programs the network rules never mention
    public readonly PatternList RemoteAccess = new();       // programs that let somebody control this PC
    public HashSet<int> Ports = new();                      // remote ports worth a second look

    public void Load(string dir)
    {
        string trusted = Path.Combine(dir, "network-trusted.txt"), remote = Path.Combine(dir, "network-remote-access.txt"), ports = Path.Combine(dir, "network-ports.txt");
        if (!File.Exists(trusted)) File.WriteAllText(trusted, DefaultTrusted);
        if (!File.Exists(remote)) File.WriteAllText(remote, DefaultRemoteAccess);
        if (!File.Exists(ports)) File.WriteAllText(ports, DefaultPorts);
        Trusted.Load(trusted);
        RemoteAccess.Load(remote);
        try { Ports = ParsePorts(File.ReadAllLines(ports)); } catch { Ports = new(); }
    }

    internal static HashSet<int> ParsePorts(IEnumerable<string> lines) =>
        lines.Select(l => l.Split('#')[0].Trim()).Where(l => int.TryParse(l, out int p) && p is > 0 and < 65536).Select(int.Parse).ToHashSet();

    private const string DefaultTrusted = @"# Programs whose network use Argus should never mention. One pattern per line, * and ? are wildcards.
#   name            process name, with or without .exe        e.g.  steam
#   path:PATTERN    full path of the executable               e.g.  path:C:\Games\*
# ""Never touch this again"" on a Network finding adds the program's path here. Restart Argus after editing by hand.
";

    private const string DefaultRemoteAccess = @"# Programs that let somebody see or control this PC from elsewhere. Argus tells you when one is connected or waiting.
# One program name per line (wildcards allowed). Delete a line to stop being told about it. Restart Argus after editing.
AnyDesk
rustdesk
TeamViewer
TeamViewer_Service
winvnc*
vncserver
tvnserver
uvnc_service
remoting_host
QuickAssist
ScreenConnect*
LogMeIn*
SplashtopStreamer
SupremoService
AA_v3
ammyy*
parsecd
";

    private const string DefaultPorts = @"# Remote ports worth a second look: common defaults of backdoors, chat-based control and anonymising relays.
# One port per line. A program connecting OUT to one of these is listed under Needs a decision. Restart Argus after editing.
4444
1337
31337
6667
6668
6669
9001
9030
12345
54321
";
}

internal static class NetworkRules
{
    private static readonly string[] RiskyDirs = { "\\Temp\\", "\\Downloads\\", "\\Users\\Public\\", "\\AppData\\Roaming\\", "\\$Recycle.Bin\\" };

    /// <summary>True when Windows accepts the file's signature. A path we cannot read is not accused of anything.</summary>
    public static bool Signed(string? path) => path == null || Authenticode.Check(path).State == SigState.Valid;

    public static bool IsOn(NetRule rule, Settings s) => rule switch
    {
        NetRule.Listening => s.NetListening,
        NetRule.RiskyFolder => s.NetRiskyFolder,
        NetRule.UnusualPort => s.NetUnusualPorts,
        NetRule.ManyHosts => s.NetManyHosts > 0,
        _ => s.NetRemoteAccess,
    };

    /// <summary>
    /// Why this program's connections stand out, one plain sentence per rule that matches; empty when none does.
    /// Pure apart from <paramref name="signed"/>, which is only asked when a rule needs it.
    /// </summary>
    public static Dictionary<NetRule, string> Reasons(string name, string? path, IReadOnlyList<NetConnection> connections, Func<bool> signed,
                                                      Settings s, NetworkLists lists)
    {
        var why = new Dictionary<NetRule, string>();
        if (lists.Trusted.Match(name, path) != null) return why;

        var listenPorts = connections.Where(c => c.IsListener).Select(c => c.Local.Port).ToHashSet();
        var reachable = connections.Where(c => c.IsListener && NetworkTable.ScopeOf(c.Local.Address) != NetScope.ThisPc).Select(c => c.Local.Port).Distinct().OrderBy(p => p).ToList();
        var live = connections.Where(c => c.Tcp && c.State is "Established" or "SynSent" && c.Remote != null
                                          && NetworkTable.ScopeOf(c.Remote.Address) is NetScope.Internet or NetScope.LocalNetwork).ToList();
        var outgoing = live.Where(c => !listenPorts.Contains(c.Local.Port)).ToList();          // a connection on a port we listen on came to us
        var internetHosts = live.Where(c => NetworkTable.ScopeOf(c.Remote!.Address) == NetScope.Internet).Select(c => c.Remote!.Address).Distinct().Count();

        bool? isSigned = null;
        bool Unsigned() => !(isSigned ??= signed());

        if (IsOn(NetRule.Listening, s) && reachable.Count > 0 && Unsigned())
            why[NetRule.Listening] = $"is not signed and accepts connections from the network on port {Ports(reachable)}";

        if (IsOn(NetRule.RiskyFolder, s) && (internetHosts > 0 || reachable.Count > 0)
            && path != null && RiskyDirs.Any(d => path.Contains(d, StringComparison.OrdinalIgnoreCase)) && Unsigned())
            why[NetRule.RiskyFolder] = "is an unsigned program in a temp, downloads, public or roaming folder that " +
                                       (internetHosts > 0 ? "is connected to the internet" : "accepts connections from the network");

        if (IsOn(NetRule.UnusualPort, s))
        {
            var odd = outgoing.Where(c => lists.Ports.Contains(c.Remote!.Port)).ToList();
            if (odd.Count > 0)
                why[NetRule.UnusualPort] = $"is connecting to port {Ports(odd.Select(c => c.Remote!.Port).Distinct().OrderBy(p => p))} (on your unusual-ports list) on the " +
                                           (odd.Any(c => NetworkTable.ScopeOf(c.Remote!.Address) == NetScope.Internet) ? "internet" : "local network");
        }

        if (IsOn(NetRule.ManyHosts, s) && internetHosts >= s.NetManyHosts && Unsigned())
            why[NetRule.ManyHosts] = $"is not signed and is talking to {internetHosts} different internet addresses at once";

        if (IsOn(NetRule.RemoteAccess, s) && lists.RemoteAccess.Match(name, path) != null && (live.Count > 0 || reachable.Count > 0))
            why[NetRule.RemoteAccess] = "is a remote-access tool and is " + (live.Count > 0 ? "connected right now" : "waiting for incoming connections") +
                                        " (fine if it is yours)";
        return why;
    }

    private static string Ports(IEnumerable<int> ports) => string.Join(", ", ports.Take(4)) + (ports.Count() > 4 ? " and more" : "");
}
