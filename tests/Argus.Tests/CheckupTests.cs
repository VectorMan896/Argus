namespace Argus.Tests;

/// <summary>The check-up judged on made-up facts. Nothing here reads or changes this PC, apart from drawing the window.</summary>
public sealed class CheckupTests
{
    private static SystemSummary Healthy() => new()
    {
        TotalRam = 16UL << 30, AvailRam = 10UL << 30, MemLoad = 37,
        DiskFree = 400L << 30, DiskTotal = 900L << 30, DiskName = "C:", Uptime = TimeSpan.FromHours(5), ProcessCount = 200,
    };

    private static StartupItem Item(string name, bool enabled = true, bool broken = false, string publisher = "", string? command = null) =>
        new() { Name = name, Enabled = enabled, Broken = broken, Publisher = publisher, Command = command ?? $@"C:\Apps\{name}\{name}.exe", Source = StartupSource.UserRun };

    private static CheckupFacts Facts(SystemSummary? s = null, IReadOnlyList<StartupItem>? startup = null, long tempBytes = 10 << 20, DiskKind drive = DiskKind.Ssd,
                                      DiskTip? busy = null, bool autostart = true, int waiting = 0, bool learning = false) =>
        new(s ?? Healthy(), startup ?? Array.Empty<StartupItem>(), new TempReport { Files = 12, Bytes = tempBytes }, 7, drive, busy, autostart, waiting, learning);

    private static List<CheckResult> Worth(CheckupFacts f) => Checkup.Judge(f).Where(r => r.Severity != CheckSeverity.Fine).ToList();

    [Fact]
    public void A_healthy_pc_is_all_fine_and_still_says_what_was_checked()
    {
        var all = Checkup.Judge(Facts());
        Assert.All(all, r => Assert.Equal(CheckSeverity.Fine, r.Severity));
        Assert.True(all.Count >= 9, "every check is listed, passing ones included");
        Assert.All(all, r => Assert.Equal(CheckAction.None, r.Action));
    }

    [Theory]
    [InlineData(150, null)]                 // 16.7% of 900 GB
    [InlineData(130, "Advice")]             // 14.4%
    [InlineData(91, "Advice")]              // just over 10%
    [InlineData(80, "Serious")]             // 8.9%
    public void Space_on_the_system_drive_is_advice_under_15_percent_and_serious_under_10(int freeGb, string? severity)
    {
        var s = Healthy(); s.DiskFree = (long)freeGb << 30;
        var worth = Worth(Facts(s));
        if (severity == null) { Assert.Empty(worth); return; }
        var r = Assert.Single(worth);
        Assert.Equal((Enum.Parse<CheckSeverity>(severity), CheckAction.StorageSettings), (r.Severity, r.Action));
    }

    [Fact]
    public void Serious_comes_first_then_advice_then_fine()
    {
        var s = Healthy(); s.DiskFree = 20L << 30; s.Uptime = TimeSpan.FromDays(9);
        var order = Checkup.Judge(Facts(s)).Select(r => r.Severity).ToList();
        Assert.Equal(CheckSeverity.Serious, order[0]);
        Assert.Equal(order.OrderBy(x => x).ToList(), order);
    }

    [Fact]
    public void Old_temp_files_are_offered_over_a_gigabyte_and_a_check_still_running_or_failed_says_so()
    {
        Assert.Empty(Worth(Facts(tempBytes: 1L << 30)));
        Assert.Equal(CheckAction.CleanTemp, Assert.Single(Worth(Facts(tempBytes: (1L << 30) + 1))).Action);
        Assert.Contains(Checkup.Judge(Facts() with { OldTemp = null }), r => r.Detail == "Still checking...");
        Assert.Contains(Checkup.Judge(Facts() with { OldTemp = new TempReport { Error = "no access" } }), r => r.Detail.Contains("no access"));
    }

    [Fact]
    public void Startup_entries_that_are_broken_or_optional_are_offered_one_by_one()
    {
        var items = new[]
        {
            Item("OldThing", broken: true), Item("Discord"), Item("Steam"), Item("SomethingElse"),
            Item("Spare", enabled: false, broken: true),                       // already switched off
            Item("Argus", broken: true),                                       // never suggests switching off itself
        };
        var worth = Worth(Facts(startup: items));
        Assert.Equal(new[] { "Discord", "OldThing", "Steam" }, worth.Select(r => r.Startup!.Name).OrderBy(n => n).ToArray());
        Assert.All(worth, r => Assert.Equal(CheckAction.SwitchOffStartup, r.Action));
    }

    [Theory]
    [InlineData("Realtek Audio Helper", "")]
    [InlineData("SecurityHealth", "Microsoft Corporation")]
    [InlineData("Teams updater", "Microsoft Corporation")]
    [InlineData("NvBackend discord", "NVIDIA Corporation")]
    [InlineData("MyBackupTool", "")]                          // not on the short list: no opinion
    public void Windows_security_drivers_and_unknown_programs_are_never_suggested_for_switching_off(string name, string publisher) =>
        Assert.Empty(Worth(Facts(startup: new[] { Item(name, publisher: publisher) })));

    [Fact]
    public void The_optional_list_also_matches_the_program_file_and_not_just_any_word()
    {
        Assert.True(Checkup.IsOptionalAtStartup(Item("My launcher", command: "\"C:\\Games\\steam.exe\" -silent")));
        Assert.False(Checkup.IsOptionalAtStartup(Item("Steamroller")));
        Assert.False(Checkup.IsOptionalAtStartup(Item("Zoomit")));
    }

    [Fact]
    public void Memory_uptime_drive_autostart_decisions_and_learning_each_have_their_own_line()
    {
        var s = Healthy(); s.TotalRam = 4UL << 30; s.AvailRam = 400UL << 20; s.MemLoad = 90; s.Uptime = TimeSpan.FromDays(12);
        var worth = Worth(Facts(s, drive: DiskKind.Hdd, autostart: false, waiting: 2, learning: true));

        Assert.Equal(CheckAction.FreeMemory, worth.Single(r => r.Title.Contains("90% full")).Action);
        Assert.Contains(worth, r => r.Title.Contains("4 GB of RAM"));
        Assert.Contains(worth, r => r.Title.Contains("12 days"));
        Assert.Contains(worth, r => r.Title.Contains("spinning hard disk"));
        Assert.Equal(CheckAction.StartWithWindows, worth.Single(r => r.Title.Contains("does not start with Windows")).Action);
        Assert.Equal(CheckAction.OpenDecisions, worth.Single(r => r.Title.StartsWith("2 thing")).Action);
        Assert.Equal(CheckAction.ReviewLearning, worth.Single(r => r.Title.Contains("only watching")).Action);

        Assert.DoesNotContain(Checkup.Judge(Facts(waiting: -1)), r => r.Title.Contains("Waiting", StringComparison.OrdinalIgnoreCase));   // not known: not claimed
    }

    [Fact]
    public void Many_startup_programs_and_a_busy_disk_are_mentioned()
    {
        var many = Enumerable.Range(1, 12).Select(i => Item("App" + i)).ToList();
        Assert.Contains(Worth(Facts(startup: many)), r => r.Title.StartsWith("12 programs start with Windows"));

        var hdd = Worth(Facts(busy: new DiskTip(97, DiskKind.Hdd))).Single();
        Assert.Contains("97%", hdd.Title);
        Assert.Contains("one thing at a time", hdd.Detail);
        Assert.DoesNotContain("one thing at a time", Worth(Facts(busy: new DiskTip(97, DiskKind.Ssd))).Single().Detail);
        Assert.Equal(85, Checkup.DiskBusyPercent);
    }

    [Fact]
    public void Every_action_has_a_button_text_and_the_command_line_knows_checkup()
    {
        foreach (var a in Enum.GetValues<CheckAction>().Where(a => a != CheckAction.None)) Assert.NotEmpty(Checkup.ButtonText(a));
        var o = Cli.Parse(new[] { "--checkup" });
        Assert.Equal((CliMode.Perf, true), (o.Mode, o.Checkup));
    }

    [Fact]
    public void The_window_lists_both_groups_has_a_button_per_fixable_line_and_reports_the_press()
    {
        var s = Healthy(); s.DiskFree = 20L << 30;
        var results = Checkup.Judge(Facts(s, startup: new[] { Item("Discord") }, autostart: false));
        using var d = new CheckupDialog();
        d.Apply(results);
        d.Apply(results);                                                       // applying again replaces, it does not stack
        Assert.Equal(2, d.Cards.Count());
        Assert.Equal(3, d.ActionButtons.Count());
        Assert.Contains("3 worth fixing", d.Summary);

        CheckResult? pressed = null;
        d.ActionRequested += r => pressed = r;
        var button = d.ActionButtons.First();
        typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(button, new object[] { EventArgs.Empty });
        Assert.Equal(CheckAction.StorageSettings, pressed?.Action);

        d.CreateControl(); d.Show(); d.Hide();
        using var bmp = new Bitmap(d.ClientSize.Width, d.ClientSize.Height);
        d.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        string? dir = Environment.GetEnvironmentVariable("ARGUS_TEST_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(dir)) bmp.Save(Path.Combine(dir, "checkup-window.png"));
    }
}
