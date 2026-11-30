using System.Text.RegularExpressions;

namespace Argus;

// -------------------------------------------------------------------------------------------------
//  The check-up: examine the PC and say what was checked, what is fine and what would help.
//
//  This is the one source of advice (the check-up window, the Performance page and --checkup all show it). Gathering the facts only reads;
//  every action offered is something Argus already does elsewhere, and nothing happens without a press. Judge is a pure function of the facts.
// -------------------------------------------------------------------------------------------------

internal enum CheckSeverity { Serious, Advice, Fine }

internal enum CheckAction { None, StorageSettings, CleanTemp, SwitchOffStartup, FreeMemory, OpenPerformance, StartWithWindows, OpenDecisions, ReviewLearning }

internal sealed record CheckResult(CheckSeverity Severity, string Title, string Detail, CheckAction Action = CheckAction.None, StartupItem? Startup = null);

/// <summary>What the check-up looks at. OldTemp is null while the temp folder is still being measured; Waiting is -1 when not known.</summary>
internal sealed record CheckupFacts(SystemSummary System, IReadOnlyList<StartupItem> Startup, TempReport? OldTemp, int TempAgeDays, DiskKind Drive,
                                    DiskTip? DiskBusy, bool ArgusStartsWithWindows, int Waiting, bool Learning);

internal static class Checkup
{
    public const double DiskBusyPercent = 85;            // average over the last ten seconds
    private const long TempWorthCleaning = 1L << 30;      // 1 GB
    private const int ManyStartupPrograms = 8;

    // Launchers, chat apps and updaters: things that can be opened when wanted. Anything not listed gets no opinion.
    private static readonly Regex OptionalAtStartup = new(
        @"\b(steam|epicgameslauncher|epic games launcher|battle\.net|eadesktop|ealauncher|ubisoft|uplay|goggalaxy|gog galaxy|riotclientservices|overwolf|curseforge|" +
        @"discord|slack|telegram|whatsapp|zoom|skype|ccxprocess|adobearm|adobe updater|jusched|googleupdate|googleupdater)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsOptionalAtStartup(StartupItem item)
    {
        if (Perf.LooksEssential(item)) return false;
        string exe = Path.GetFileName(Perf.ExePath(item.Command) ?? "");
        return OptionalAtStartup.IsMatch(item.Name) || OptionalAtStartup.IsMatch(exe);
    }

    public static CheckupFacts Gather(Settings s, int waiting, TempReport? oldTemp, DiskTip? diskBusy = null) =>
        new(Perf.Summary(), Perf.StartupItems(), oldTemp, s.TempAgeDays, DiskType.OfSystemDrive(), diskBusy, Perf.ArgusStartsWithWindows(), waiting, s.Learning);

    /// <summary>Measures the old files in the user's temp folder. Deletes nothing; can take a while on a slow disk.</summary>
    public static TempReport MeasureTemp(Settings s) => Perf.TempFiles(Path.GetTempPath(), s.TempAgeDays, delete: false);

    /// <summary>One or more results for every check, passing ones included; serious first.</summary>
    public static List<CheckResult> Judge(CheckupFacts f)
    {
        var r = new List<CheckResult>();
        void Fine(string title, string detail) => r.Add(new(CheckSeverity.Fine, title, detail));
        void Advise(string title, string detail, CheckAction action = CheckAction.None, StartupItem? item = null) =>
            r.Add(new(CheckSeverity.Advice, title, detail, action, item));
        var s = f.System;

        // space on the system drive
        if (s.DiskTotal <= 0) Fine("Space on the system drive", "Could not be read.");
        else
        {
            double free = s.DiskFree * 100.0 / s.DiskTotal;
            string numbers = $"{s.DiskName} has {free:0}% free ({Perf.Bytes(s.DiskFree)}).";
            if (free < 10) r.Add(new(CheckSeverity.Serious, "The system drive is almost full", numbers + " Windows slows down and updates can fail.", CheckAction.StorageSettings));
            else if (free < 15) Advise("The system drive is getting full", numbers + " Windows works better with more room.", CheckAction.StorageSettings);
            else Fine("Space on the system drive", numbers);
        }

        // old temporary files
        if (f.OldTemp == null) Fine("Old temporary files", "Still checking...");
        else if (f.OldTemp.Error != null) Fine("Old temporary files", "Could not be checked: " + f.OldTemp.Error);
        else if (f.OldTemp.Bytes > TempWorthCleaning)
            Advise($"Old temporary files take {Perf.Bytes(f.OldTemp.Bytes)}", $"{f.OldTemp.Files} files older than {f.TempAgeDays} days. You confirm before anything is deleted.", CheckAction.CleanTemp);
        else Fine("Old temporary files", $"{Perf.Bytes(f.OldTemp.Bytes)} older than {f.TempAgeDays} days: not worth cleaning.");

        // startup programs
        var on = f.Startup.Where(i => i.Enabled && !i.Name.Equals("Argus", StringComparison.OrdinalIgnoreCase)).ToList();
        var broken = on.Where(i => i.Broken).ToList();
        foreach (var i in broken)
            Advise($"Startup entry \"{i.Name}\" points at a missing file", "It starts nothing. Switching it off is safe and can be undone.", CheckAction.SwitchOffStartup, i);
        if (broken.Count == 0) Fine("Startup entries", "None points at a missing file.");

        var optional = on.Where(i => !i.Broken && IsOptionalAtStartup(i)).ToList();
        foreach (var i in optional)
            Advise($"{i.Name} starts with Windows", "Optional: you can open it when you want it. Can be undone.", CheckAction.SwitchOffStartup, i);
        if (optional.Count == 0) Fine("Optional programs at startup", "No launcher, chat app or updater from the list starts with Windows.");

        if (on.Count > ManyStartupPrograms)
            Advise($"{on.Count} programs start with Windows", "Untick the ones you do not need every day.", CheckAction.OpenPerformance);

        // memory
        double gb = s.TotalRam / 1073741824.0;
        if (s.MemLoad >= 80) Advise($"Memory is {s.MemLoad}% full", "Free up memory, or close programs you are not using.", CheckAction.FreeMemory);
        if (gb < 6) Advise($"This PC has {gb:0.#} GB of RAM", "Keep browser tabs, background programs and the startup list short.");
        if (s.MemLoad < 80 && gb >= 6) Fine("Memory", $"{(s.TotalRam - s.AvailRam) / 1073741824.0:0.#} of {gb:0.#} GB in use ({s.MemLoad}%).");

        // time since restart
        if (s.Uptime.TotalDays >= 7) Advise($"Running {s.Uptime.Days} days without a restart", "A restart clears memory leaks and finishes pending updates.");
        else Fine("Restarted recently", $"Up for {(int)s.Uptime.TotalDays}d {s.Uptime.Hours}h.");

        // the system drive itself
        if (f.Drive == DiskKind.Hdd) Advise("The system drive is a spinning hard disk", "Expect slow starts, and avoid running heavy jobs at once.", CheckAction.OpenPerformance);
        else Fine("System drive type", DiskType.Describe(f.Drive) + ".");
        if (f.DiskBusy is { } busy)
            Advise($"The disk has been busy about {busy.Busy:0}% of the time",
                busy.Kind == DiskKind.Hdd ? "A spinning disk does one thing at a time: let updates, indexing and scans finish." : "The Disk card shows who is using it.",
                CheckAction.OpenPerformance);

        // Argus itself
        if (f.ArgusStartsWithWindows) Fine("Argus starts with Windows", "It is watching again after a restart.");
        else Advise("Argus does not start with Windows", "After a restart it is not watching until you open it.", CheckAction.StartWithWindows);

        if (f.Waiting > 0) Advise($"{f.Waiting} thing(s) wait for your decision", "Argus found them and left them to you.", CheckAction.OpenDecisions);
        else if (f.Waiting == 0) Fine("Waiting for you", "Nothing needs a decision right now.");

        if (f.Learning) Advise("Argus is only watching (learning mode)", "See what it would do, untick what it should leave alone, and let it start.", CheckAction.ReviewLearning);
        else Fine("Learning mode", "Off: Argus acts on your rules.");

        return r.OrderBy(x => x.Severity).ToList();              // stable: serious, advice, fine, each in the order checked
    }

    public static string ButtonText(CheckAction a) => a switch
    {
        CheckAction.StorageSettings => "Storage settings",
        CheckAction.CleanTemp => "Clean...",
        CheckAction.SwitchOffStartup => "Switch off",
        CheckAction.FreeMemory => "Free up memory",
        CheckAction.OpenPerformance => "Show me",
        CheckAction.StartWithWindows => "Turn on",
        CheckAction.OpenDecisions => "Open",
        CheckAction.ReviewLearning => "Review",
        _ => "",
    };
}
