namespace Argus;

internal sealed partial class MainForm
{
    private const int NetworkPage = 6;                     // added after Activity, so the older --tab numbers keep their meaning
    private NetworkView _netView = null!;
    private readonly System.Windows.Forms.Timer _netTick = new() { Interval = 3000 };
    private bool _netReading;

    private Control BuildNetwork()
    {
        _netView = new NetworkView();
        _netView.EndRequested += EndNetworkProgram;
        _netView.TrustRequested += p =>
        {
            Trust(p.Path, p.Name);
            RefreshNetwork();
        };
        _netView.StartersRequested += p => ShowStartersFor(p.Name, p.Path);
        _netTick.Tick += (_, _) => RefreshNetwork();
        return _netView;
    }

    /// <summary>The connections are only read while the page is on screen (the watcher does its own read for findings).</summary>
    private void UpdateNetworkSampling(bool on)
    {
        if (on == _netTick.Enabled) return;
        _netTick.Enabled = on;
        if (on) RefreshNetwork();
    }

    private void RefreshNetwork()
    {
        if (_netReading) return;
        _netReading = true;
        Task.Run(() =>
        {
            List<NetProgram>? list = null;
            try { list = NetProgram.Snapshot(Config.Settings, Config.Excl, Config.Net); }
            catch (Exception ex) { Log.Write("could not read the connection list: " + ex.Message); }
            if (IsHandleCreated) BeginInvoke(() => { _netReading = false; if (list != null) _netView.Apply(list); });
        });
    }

    /// <summary>"It's mine": the network rules stop mentioning this program. The other checks still apply to it.</summary>
    private void Trust(string? path, string name)
    {
        Config.Net.Trusted.Add(path != null ? "path:" + path : name);
        Log.Write($"{name}: trusted for network checks (network-trusted.txt).");
        _watcher.ScanNow();
    }

    private void EndNetworkProgram(NetProgram p)
    {
        if (MessageBox.Show(this, $"End {p.Name}? Unsaved work in it may be lost.", "Argus", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        // the normal fix for a finding: same protections, graceful close first, counted towards "keeps coming back"
        _watcher.Apply(new Finding { Key = "Network:" + p.Pid, Category = Category.Network, Pid = p.Pid, ProcName = p.Name, Path = p.Path, ProcStart = p.ProcStart, Reason = "ended from the Network page" });
    }
}
