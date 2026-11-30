# Network monitoring: plan

Status: **phases 1 and 2 built** (written 2026-11-19, built 2026-11-30, not yet released). Phases 3 to 5 are not started; their questions are in [Decisions needed](#decisions-needed).

Where the build differs from the plan below:
- **R1** flags only programs without a valid signature (like the *Suspicious* check). A signed program that listens is shown on the page, not raised.
- **R4** skips validly signed programs instead of keeping a list of browser and launcher names.
- **R6** is not a finding of its own: an analytics or suspicious entry says that the program is connected to the internet.
- **Learning mode** does not hold network findings back. They are Ask only, and learning mode never changes what Ask does.
- No host names yet (the DNS cache is not read), and services inside `svchost` are not told apart.

## Goal

Show which programs on the PC are talking to the network, and raise a finding when something looks wrong: a program from a temp folder that is reachable from
the network, a remote-access tool nobody remembers installing, a program connecting to a known-bad port, one program talking to dozens of hosts. Like every
other Argus finding it asks first, it explains itself in plain words, and it never touches core Windows.

## Rules this has to follow (they come from SAFETY.md and SECURITY.md)

1. **Local and read-only first.** Argus reads the list of connections Windows already keeps. It does not capture packets, read what is sent, install a driver or
   depend on Npcap/WinPcap. Nothing about the connections leaves the PC.
2. **No new network use.** Argus's only network traffic stays the optional update check. So no reverse-DNS lookups, no geo-IP web services and no online
   "is this address bad" lookups. (Open decision 2.)
3. **Same rails as everything else.** A new finding category that is **Ask by default and never Auto**; core Windows programs and exclusions are never offered;
   learning mode only records; every rule can be switched off.
4. **Quiet on an older PC.** One cheap table read per scan, nothing sampled while the Network page is closed except what the watcher needs for the findings.
5. **Honest about limits.** Argus sees connections that exist when it looks. It cannot see content, short-lived connections between scans, or how many bytes a program
   sent without administrator rights. The page says so.

## What Windows gives us

| Need | Source | Administrator? | Notes |
|---|---|---|---|
| Every TCP connection and listener, with the owning process id | `GetExtendedTcpTable` (IPv4 and IPv6), `TCP_TABLE_OWNER_PID_ALL` | no | Works from a normal shell (`Get-NetTCPConnection` uses the same call). |
| UDP endpoints with the owning process id | `GetExtendedUdpTable` | no | Endpoints only: UDP has no connections. |
| Which service inside a `svchost.exe` owns a connection | `TCP_TABLE_OWNER_MODULE_ALL` / `GetOwnerModuleFromTcpEntry` | sometimes | Nice to have; otherwise "svchost" stays one lump (and is never touched anyway). |
| Program path, publisher, signature | what `Detector` and `Authenticode` already do | no | Reuse; results are cached already. |
| Remote name for an address | Windows' DNS client cache | no, but **unreliable** | It can come back empty from a normal shell, so treat names as a bonus, never a requirement. |
| Bytes sent and received per program | ETW "Kernel-Network" events, or per-connection TCP statistics | **yes** | Phase 3, behind *Administrator mode*. |
| Block a program's internet access | Windows Firewall rules (`INetFwPolicy2`) | **yes** | Phase 4, only after the earlier phases prove useful. |

## What an ordinary PC looks like

A read-only look at a real desktop shaped the rules:

- One busy program can hold dozens of connections to only a few hosts. A busy program is not a weird one, so the fan-out rule counts **hosts**, not connections.
- Besides Windows itself, several ordinary programs listen on all interfaces (game launchers, development servers, vendor utilities). A plain "listening" rule
  would be noisy, hence the guards below.
- Remote-access tools are often installed and connected for good reasons, so the notice about them is information for the owner to confirm, not an accusation.

## What counts as weird (the rules)

Each rule produces a reason in plain words, with the program, the port and whether the other end is on the local network or the internet. Addresses are classified as
loopback, local network, link-local, multicast or public with fixed ranges (no lookup).

| # | Rule | Why it is odd | Guard against false alarms | Default |
|---|---|---|---|---|
| R1 | A program **listens on all interfaces** | Anything on the network can reach it; backdoors and file-sharing tools do this | Skipped for core Windows listeners (same name-and-folder check as `Safety`), for loopback-only listeners, and for programs in `network-trusted.txt`. Stronger (higher score) when the file is unsigned or in a user-writable folder | on |
| R2 | An **unsigned or publisher-less program in a temp, downloads, public or roaming folder** has a public connection or a listener | The usual shape of a dropper or a stolen-data uploader | Reuses the `Detector` score and the signature check; a valid signature from a known publisher clears it | on |
| R3 | A program connects out to a **port on the unusual-ports list** (4444, 1337, 31337, IRC 6667-6669, Tor 9001/9030 and similar) | Common default ports of backdoors and chat-based control | The list is a plain file the user can edit (`network-ports.txt`); a trusted program is skipped | on |
| R4 | One program holds connections to **many different public hosts** (default 30 or more at once) | Scanning, a botnet, or a peer-to-peer program | Counts hosts, not connections; browsers, game launchers and anything on the exclusion list are skipped; the threshold is a setting | on |
| R5 | **Remote-access tool is active** (AnyDesk, RustDesk, TeamViewer, VNC, Chrome Remote Desktop, Quick Assist and so on) | Somebody can control the PC; this is also how scam calls work | Information, not an accusation: it names the tool and says whether it is connected or only listening, and offers *It's mine* (adds it to trusted) or *End it*. The tool list is a data file | on |
| R6 | A program on the **analytics blocklist** has live outside connections | Shows what the blocklist would be closing, and that the closed program really was talking out | Only informs when the category is Ask or Off; if Auto, it is simply closed as today | on |
| R7 | **Beaconing**: the same program contacts the same host and port at regular intervals | Typical of malware checking in | Needs history over minutes, and the scan only sees connections that happen to be open, so it is weak: leave it for Phase 3 with real event data | later |
| R8 | **A lot of data sent** by a program that normally sends little | Data theft, ransomware reporting back | Needs byte counts, so administrator rights; compare with that program's own recent normal, not a fixed number | Phase 3 |

A rule never fires on its own for a core Windows program, on Argus itself, or on anything the user excluded. A finding is raised once per program and rule until the user
decides; "It's fine" adds the program to `network-trusted.txt`, which every rule checks.

## How it fits the existing code

- `Network.cs` (new): the table reader (P/Invoke, both address families, TCP and UDP), the address classifier, a snapshot type (program, pid, local and remote endpoint, state).
  Pure functions where possible so they can be tested with made-up tables.
- `NetworkRules.cs` (new): takes a snapshot plus the program facts the `Detector` already collects and returns findings. No Windows calls inside, so it is fully testable.
- `Category.Network` in `Model.cs`, with a handler in `Config.cs` that is **Ask**, and in `Actions.Execute` the normal close path. `Finding` gets the connection facts for the dialog.
- `Watcher.cs`: take one snapshot per scan and run the rules; findings flow through the same Ask / learning / exclusions / notification path as every other category.
- `MainForm.Network.cs` + `NetworkUi.cs` (new): a **Network** page. It is added **after Activity (page 6)** so the existing `--tab` numbers do not shift. Programs with their
  connection count, host count, listeners, and flags; a "show only unusual" switch; a details pane with every connection of the selected program; the same *What restarts it?*,
  *End program* and *It's fine* buttons. The table is only read while the page is on screen, like the Disk card.
- Rules page: one toggle per rule, the host-count threshold, and the category's Off / Ask setting. `Settings` gains the fields; old settings files keep working (new fields default).
- Data files in `%APPDATA%\Argus`, created from defaults like `blocklist.txt`: `network-ports.txt`, `network-remote-access.txt`, `network-trusted.txt`.
- CLI: `Argus.exe --network [--sample N]` prints the same table and findings read-only (also the easiest way to test on a real PC); `--listeners FILE` is not needed.
- Docs that must change when it ships: README (new page and options), SAFETY.md ("reads the connection list, never packets"), SECURITY.md ("no new network use; no capture driver"),
  CHANGELOG, TODO.

## Phases

| Phase | What ships | Rough size | Needs |
|---|---|---|---|
| 1. See it | `Network.cs`, the Network page, `--network`. Read-only, no findings. Tests: table parsing from a captured buffer, classifier, grouping, a real listener opened by the test shows up with the test's own process id (loopback only, no outside traffic), the page draws | about the size of the Disk card | nothing special |
| 2. Raise findings | `NetworkRules.cs`, `Category.Network`, Watcher and Rules-page wiring, rules R1-R6, trusted/ports/remote-access files, learning-mode and exclusion behaviour. Tests: each rule on made-up snapshots including the false-alarm guards, core Windows and exclusions never flagged, once-per-program, learning mode records only | larger than phase 1; most of the work is the guards | phase 1 |
| 3. How much | per-program bytes (ETW) in *Administrator mode*, rules R7 and R8, a "most active programs" column | large and fiddly (a real-time event session without a library, or one NuGet package) | decision 3 |
| 4. Block | "Block this program's internet" as a firewall rule named `Argus block: <program>`, recorded in the *Disabled by Argus* list so it can be put back, administrator only, confirmation that names the consequence, never for core Windows or DNS-critical programs | medium, but it changes a Windows security setting | decision 4, and the SAFETY rewrite |
| 5. Names and places | host names (DNS cache and, only if allowed, lookups) and an offline country database | depends | decision 2 and a licence check |

Recommended build order: **1, then 2**, then look at real findings on a few PCs (the learning mode will show how noisy the rules are) before deciding on 3 and 4.

## Decisions needed

1. **First build = phases 1 and 2** (read-only page plus Ask-only findings)? Recommended: yes. Phase 1 alone is a smaller first step if you want to look at the data first.
2. **Host names.** Recommended: no lookups for now; show addresses and, where Windows happens to have them, names from its own DNS cache. Doing lookups means Argus sends DNS queries,
   which is new network use and has to be said in SAFETY.md. A country database would be a shipped file with its own licence.
3. **Traffic volume** (phase 3, administrator only). Worth building, or is "who is connected" enough?
4. **Blocking** (phase 4). Include at all? It is the first thing in Argus that changes the Windows Firewall, so it needs the same careful wording as the "known unwanted software" item.
5. **The default unusual-ports list and the remote-access tool list.** I will draft both from well-known public lists; you decide what stays.

## Risks and open questions

- **Noise.** The biggest risk. Mitigations: learning mode (a fresh install already records first), once-per-program findings, a trusted list, thresholds that count hosts, and the
  guards in the table. Run it on at least two PCs before turning anything on by default.
- **Short-lived connections are invisible** to a table read. Fine for listeners and long connections, which is most of what the rules need; it is why beaconing is left for phase 3.
- **svchost** hosts many services, so its connections cannot be told apart without the module lookup; it is core Windows and is never flagged, and the page just shows it.
- **Privacy of the page itself.** It lists who this PC talks to. It stays on screen only; the Activity log records the program, the rule and the port, and the remote address only
  as local network or internet unless you decide otherwise.
- **Virtual and VPN adapters** make "local network" fuzzy (a VPN's private range). The classifier uses fixed private ranges and says "private" rather than "your home network".
- **IPv6** doubles the table code paths; test both from the start.
