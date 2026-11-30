namespace Argus;

/// <summary>
/// The Network page: every program with a connection, what stands out about it, and each of its connections. Read-only apart from the two
/// buttons the host handles (end the program, or trust it). The list stays on screen only; it is not written anywhere.
/// </summary>
internal sealed class NetworkView : Card
{
    private readonly ListView _programs = new(), _details = new();
    private readonly Toggle _onlyUnusual = new();
    private readonly Label _status, _pick;
    private readonly PillButton _end, _trust, _starts;
    private List<NetProgram> _all = new();

    public ListView Programs => _programs;
    public ListView Details => _details;
    public Toggle OnlyUnusual => _onlyUnusual;
    public PillButton EndButton => _end;
    public PillButton TrustButton => _trust;

    public event Action<NetProgram>? EndRequested, TrustRequested, StartersRequested;

    public NetworkView()
    {
        Title = "Connections";
        Subtitle = "Read from the list Windows already keeps: no packet capture, nothing is sent anywhere";
        Dock = DockStyle.Fill;

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Card };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));

        _programs.Columns.Add("Program", 220); _programs.Columns.Add("Connected", 100); _programs.Columns.Add("Internet hosts", 120);
        _programs.Columns.Add("Listening on", 170); _programs.Columns.Add("What stands out", 300);
        _details.Columns.Add("Type", 70); _details.Columns.Add("This PC", 250); _details.Columns.Add("Other end", 270);
        _details.Columns.Add("State", 120); _details.Columns.Add("Where", 200);
        foreach (var list in new[] { _programs, _details })
        {
            list.Dock = DockStyle.Fill; list.Margin = new Padding(0, 0, 0, 8);
            Theme.StyleList(list, false);
            list.MultiSelect = false; list.ShowItemToolTips = true;
        }
        _programs.SelectedIndexChanged += (_, _) => ShowSelected();

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Card, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        _end = new PillButton("End program", "", PillStyle.Danger) { Margin = new Padding(0, 0, 10, 0), Enabled = false };
        _trust = new PillButton("It's mine", "", PillStyle.Secondary) { Margin = new Padding(0, 0, 10, 0), Enabled = false };
        _starts = new PillButton("What restarts it?", "", PillStyle.Secondary) { Margin = new Padding(0, 0, 22, 0), Enabled = false };
        _end.Click += (_, _) => { if (Selected() is { Protected: false } p) EndRequested?.Invoke(p); };
        _trust.Click += (_, _) => { if (Selected() is { Protected: false } p) TrustRequested?.Invoke(p); };
        _starts.Click += (_, _) => { if (Selected() is { Protected: false } p) StartersRequested?.Invoke(p); };
        _onlyUnusual.Margin = new Padding(0, 6, 8, 0);
        _onlyUnusual.Changed += (_, _) => Fill();
        var only = new Label { AutoSize = true, Text = "Only what stands out", ForeColor = Theme.Muted, BackColor = Theme.Card, Font = Theme.Ui(9.5f), Margin = new Padding(0, 9, 18, 0) };
        _status = new Label { AutoSize = true, ForeColor = Theme.Muted, BackColor = Theme.Card, Font = Theme.Ui(9f), Margin = new Padding(0, 10, 0, 0), Text = "Reading..." };
        bar.Controls.AddRange(new Control[] { _end, _trust, _starts, _onlyUnusual, only, _status });

        _pick = new Label
        {
            Dock = DockStyle.Fill, Text = "Select a program to see each of its connections.", Font = Theme.Ui(10f), ForeColor = Theme.Muted,
            BackColor = Theme.Card, TextAlign = ContentAlignment.MiddleCenter,
        };
        var lower = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Margin = new Padding(0) };
        lower.Controls.Add(_details); lower.Controls.Add(_pick);
        _details.Visible = false;

        body.Controls.Add(_programs, 0, 0); body.Controls.Add(lower, 0, 1); body.Controls.Add(bar, 0, 2);
        Controls.Add(body);
    }

    public NetProgram? Selected() => _programs.SelectedItems.Count > 0 ? _programs.SelectedItems[0].Tag as NetProgram : null;

    public void Apply(List<NetProgram> programs)
    {
        _all = programs;
        Fill();
    }

    private void Fill()
    {
        string? keep = Selected()?.Key;
        var shown = _onlyUnusual.Checked ? _all.Where(p => p.Reasons.Count > 0).ToList() : _all;
        _programs.BeginUpdate();
        _programs.Items.Clear();
        foreach (var p in shown)
        {
            var it = new ListViewItem(p.Name + (p.Processes > 1 ? $"  ({p.Processes})" : "")) { Tag = p, ToolTipText = p.Path ?? p.Name };
            it.SubItems.Add(p.Established.ToString()); it.SubItems.Add(p.Hosts.ToString());
            it.SubItems.Add(string.Join(", ", p.ListeningPorts.Take(5)) + (p.ListeningPorts.Count() > 5 ? " ..." : ""));
            it.SubItems.Add(p.Reasons.Count > 0 ? string.Join("; ", p.Reasons) : p.Protected ? "Windows" : p.Trusted ? "Trusted" : p.Excluded ? "Excluded" : "");
            if (p.Reasons.Count > 0) { it.ForeColor = Theme.Warn; it.ToolTipText = "This program " + string.Join("\nIt ", p.Reasons) + "\n" + (p.Path ?? ""); }
            else if (p.Protected || p.Trusted || p.Excluded) it.ForeColor = Theme.Muted;
            it.Selected = p.Key == keep;
            _programs.Items.Add(it);
        }
        _programs.EndUpdate();
        int odd = _all.Count(p => p.Reasons.Count > 0);
        _status.Text = $"{_all.Count} programs, {odd} stand out";
        ShowSelected();
    }

    private void ShowSelected()
    {
        var p = Selected();
        _end.Enabled = _trust.Enabled = _starts.Enabled = p is { Protected: false };
        _details.Visible = p != null;
        _pick.Visible = p == null;
        _details.BeginUpdate();
        _details.Items.Clear();
        if (p != null)
            foreach (var c in p.Connections.OrderBy(c => !c.IsListener).ThenBy(c => !c.Tcp).ThenBy(c => c.Local.Port).Take(300))
            {
                var it = new ListViewItem(c.Tcp ? "TCP" : "UDP");
                it.SubItems.Add(c.Local.ToString());
                it.SubItems.Add(c.Remote == null || c.IsListener ? "" : c.Remote.ToString());
                it.SubItems.Add(c.State);
                it.SubItems.Add(c.Remote == null || c.IsListener
                    ? (NetworkTable.ScopeOf(c.Local.Address) == NetScope.ThisPc ? "this PC only" : "open to the network")
                    : NetworkTable.Describe(NetworkTable.ScopeOf(c.Remote.Address)));
                _details.Items.Add(it);
            }
        _details.EndUpdate();
    }
}
