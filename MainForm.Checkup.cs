namespace Argus;

internal sealed partial class MainForm
{
    private PillButton _btnCheckup = null!;
    private TempReport? _oldTemp;                 // the last measurement of the temp folder, shared with the Performance page
    private CheckupDialog? _checkup;

    /// <summary>On the first start (and once after updating from a version without it) the check-up opens by itself.</summary>
    private void InitCheckup() => Shown += (_, _) =>
    {
        if (Config.Settings.CheckupShown) { CountCheckup(); return; }
        Config.Settings.CheckupShown = true;
        Config.SaveSettings();
        BeginInvoke(ShowCheckup);
    };

    private void ShowCheckup()
    {
        if (_checkup != null) return;
        using var d = _checkup = new CheckupDialog();
        d.ActionRequested += DoCheckupAction;
        d.Shown += (_, _) => CountCheckup();
        try { d.ShowDialog(this); }
        finally { _checkup = null; }
    }

    /// <summary>Runs the check-up in the background: everything quick first, then, the first time, again once the temp folder has been measured.</summary>
    private void CountCheckup()
    {
        var s = Config.Settings;
        var busy = RecentDiskTip();                    // the disk readings belong to the UI thread: take them before leaving it
        Task.Run(() =>
        {
            try
            {
                Publish(Checkup.Judge(Checkup.Gather(s, _waiting, _oldTemp, busy)));
                if (_oldTemp != null) return;                  // already measured: measuring can take a while on an old disk
                _oldTemp = Checkup.MeasureTemp(s);
                Publish(Checkup.Judge(Checkup.Gather(s, _waiting, _oldTemp, busy)));
            }
            catch (Exception ex) { Log.Write("check-up failed: " + ex.Message); }
        });

        void Publish(List<CheckResult> results)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                int worth = results.Count(r => r.Severity != CheckSeverity.Fine);
                _btnCheckup.Text = worth > 0 ? $"Check-up ({worth})" : "Check-up";
                _btnCheckup.Invalidate();
                _checkup?.Apply(results);
            });
        }
    }

    private async void DoCheckupAction(CheckResult r)
    {
        var d = _checkup;
        if (d == null) return;
        switch (r.Action)
        {
            case CheckAction.StorageSettings:
                Shell("ms-settings:storagesense");
                d.ShowResult("Opened Windows storage settings.");
                return;
            case CheckAction.CleanTemp:
                await TempAsync(clean: true, owner: d);
                _oldTemp = null;                               // measure again
                break;
            case CheckAction.SwitchOffStartup when r.Startup != null:
                string res = Perf.SetStartupEnabled(r.Startup, false);
                _perfResult.Text = $"{r.Startup.Name}: {res}";
                RefreshStartupCounts();
                break;
            case CheckAction.FreeMemory:
                await TrimNowAsync();
                break;
            case CheckAction.StartWithWindows:
                Perf.SetArgusStartup(true);
                _perfResult.Text = Perf.ArgusStartsWithWindows() ? "Argus will start with Windows." : "Could not change the startup entry.";
                break;
            case CheckAction.OpenPerformance: d.Close(); GoTo(2); return;
            case CheckAction.OpenDecisions: d.Close(); GoTo(1); return;
            case CheckAction.ReviewLearning: d.Close(); BeginInvoke(ShowLearningDialog); return;
            default: return;
        }
        if (d.IsDisposed) return;
        d.ShowResult(_perfResult.Text, !_perfResult.Text.Contains("needs administrator", StringComparison.OrdinalIgnoreCase));
        CountCheckup();
    }
}
