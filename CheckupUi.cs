namespace Argus;

/// <summary>The check-up window: what is worth fixing, then everything that is fine. Buttons only raise <see cref="ActionRequested"/>; the main window does the work.</summary>
internal sealed class CheckupDialog : Form
{
    private readonly FlowLayoutPanel _body;
    private readonly Label _summary, _status;

    public event Action<CheckResult>? ActionRequested;

    internal string Summary => _summary.Text;
    internal IEnumerable<PillButton> ActionButtons => _body.Controls.OfType<RowCard>().SelectMany(c => c.Controls.OfType<PillButton>());
    internal IEnumerable<RowCard> Cards => _body.Controls.OfType<RowCard>();

    public CheckupDialog()
    {
        Text = "Argus check-up";
        ClientSize = new Size(780, 640);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Ui(9.5f);
        Icon = Assets.AppIcon();

        var title = new Label { Text = "Check-up", Font = Theme.Ui(17f, FontStyle.Bold), ForeColor = Theme.Text, BackColor = Theme.Bg, AutoSize = false, Bounds = new Rectangle(28, 18, 724, 36) };
        _summary = new Label { Text = "Looking at this PC...", Font = Theme.Ui(10f), ForeColor = Theme.Muted, BackColor = Theme.Bg, AutoSize = false, Bounds = new Rectangle(30, 56, 724, 24) };
        _body = new FlowLayoutPanel { Bounds = new Rectangle(20, 88, 744, 480), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Bg };
        Theme.DarkScroll(_body);
        _status = new Label { Font = Theme.Ui(9f), ForeColor = Theme.Good, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, Bounds = new Rectangle(30, 588, 620, 24), Text = "Nothing is changed unless you press a button." };
        var close = new PillButton("Close", "", PillStyle.Secondary, 90) { Location = new Point(662, 580), BackColor = Theme.Bg };
        close.Click += (_, _) => Close();
        Controls.AddRange(new Control[] { title, _summary, _body, _status, close });
    }

    public void Apply(IReadOnlyList<CheckResult> results)
    {
        int scroll = -_body.AutoScrollPosition.Y;
        _body.SuspendLayout();
        foreach (var old in _body.Controls.Cast<Control>().ToList()) old.Dispose();
        var worth = results.Where(r => r.Severity != CheckSeverity.Fine).ToList();
        var fine = results.Where(r => r.Severity == CheckSeverity.Fine).ToList();
        if (worth.Count > 0) _body.Controls.Add(Group("Worth fixing", worth));
        if (fine.Count > 0) _body.Controls.Add(Group("Fine", fine));
        _body.ResumeLayout();
        _body.AutoScrollPosition = new Point(0, scroll);
        _summary.Text = $"Checked {results.Count} things: {worth.Count} worth fixing, {fine.Count} fine.";
    }

    public void ShowResult(string text, bool good = true)
    {
        _status.ForeColor = good ? Theme.Good : Theme.Warn;
        _status.Text = text;
    }

    private RowCard Group(string title, List<CheckResult> rows)
    {
        var card = new RowCard { Title = title, Width = 700 };          // leaves room for the margins and the scroll bar
        foreach (var r in rows)
        {
            Control ctl;
            if (r.Action == CheckAction.None) ctl = new Label { Size = new Size(1, 1), BackColor = Theme.Card };
            else
            {
                var b = new PillButton(Checkup.ButtonText(r.Action), "", r.Severity == CheckSeverity.Serious ? PillStyle.Primary : PillStyle.Secondary, 160) { Tag = r };
                b.Click += (_, _) => ActionRequested?.Invoke(r);
                ctl = b;
            }
            card.AddRow(r.Title, r.Detail, ctl);
        }
        return card;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(Handle);
    }
}
