# VpnHood on Linux

Ubuntu and Debian are what this is tested on; anything with systemd will do. The app's binary is
three things depending on the first word you give it, and a second binary beside it, the VPN host,
holds each connection:

| | What it is | Who runs it |
| --- | --- | --- |
| **The service** | The app: your servers, settings and connects. Shows nothing. | root, by systemd |
| **The VPN host** | The VPN service — the tunnel device, the routes, the DNS — one per connection. | the service, at each connect |
| **The window** | The app, in a window. Holds no VPN of its own. | you, from the app menu |
| **The commands** | `connect`, `status`, `profile`… | you, from a terminal |

The window and the commands do not need root and never ask for it. They drive the service over
`http://127.0.0.1:4700`, which is the same API a paired phone's browser uses — so a headless
machine loses the window and nothing else.

Why the split: creating a tun device, editing the routing table and calling `resolvectl` all
require root, but a *window* must not run as root — a root GUI is refused outright by Wayland, and
it would open your links and write your files as root. So root is confined to the service and the
VPN host it starts.

---

## Install

```bash
# x64 and arm64, picked for you. A download that fails stops it and says so, with curl's reason where curl is installed.
sudo bash -c 'u=https://github.com/vpnhood/VpnHood/releases/latest/download/VpnHoodClient-linux.sh; if command -v curl >/dev/null; then s=$(curl -fsSL $u); else s=$(wget -qO- $u); fi || { echo "Could not download $u" >&2; exit 1; }; bash -c "$s" vpnhood-install'
```

The installer must run as root and will say so rather than half-install. It:

- unpacks the build under `/opt/VpnHoodClient/bin/<version>/`; an update removes old versions,
  keeping the three newest, any installed in the last 30 days and any still running
- puts `vhclient` on your `PATH` (`/usr/local/bin/vhclient`)
- writes and starts `VpnHoodClient.service`, enabled at boot unless you answer no
- writes `VpnHoodClientUpdater.timer`, which keeps the app up to date unless you install with
  `-noautoupdate`, without asking: at boot and every 12 hours it downloads a newer version, and
  installs it only while the VPN is disconnected, or once it disconnects; a run that could not reach
  the server runs again once the VPN connects. The app's **Settings › Automatic Updates** turns the
  timer on and off, and an update keeps that choice
- on a machine with a display manager, or WSLg, adds **VpnHood! CLIENT** to the application menu and
  installs the libraries the window needs (`libx11-6`, `libice6`, `libsm6`, `libfontconfig1`,
  `xdg-utils`, as `apt` names them), by `dnf`, `zypper` or `pacman` where there is no `apt`, and
  names any it still cannot find, for you to install
- adds `wget`, which it and the updater use, where the command came down by `curl`
- adds `systemd-resolved` where the machine has no way to set the VPN's DNS, and at a new install
  turns it on where it comes installed and off, as on Arch, keeping the machine's servers as a
  fallback. Not where it is masked or only a resolver on the machine answers: the connect's error
  then says what to do
- installs MsQuic, for the QUIC channel, from Microsoft's package feed, which it removes again
  unless it was there before; a distribution built on another, such as Linux Mint, takes that
  one's feed. Arch has no package for it: there it puts Microsoft's build in the
  version's folder and installs `numactl`, which MsQuic needs. Without MsQuic the client uses TCP
- runs one at a time: after its questions, it waits for an install or uninstall already running,
  such as the updater's, which would otherwise undo its choices (`/run/VpnHoodClient-install.lock`)

Flags worth knowing:

| Flag | Effect |
| --- | --- |
| `-q` | No questions. An update keeps the install's choices; a new install starts at boot and updates itself. |
| `-noautostart` | Do not start the service at boot. |
| `-noautoupdate` | Do not update the app by itself. |
| `-autoupdate` | Update the app by itself again, after `-noautoupdate`. |
| `-nodesktop` | Service and commands only: no menu entry, no GUI libraries, even where a display manager is found. |
| `-desktop` | The menu entry and the libraries where no display manager is found. |
| `-help`, `-h` | List the options. |

Every flag takes two dashes too: `--noautoupdate` is `-noautoupdate`. An option from an earlier
release, such as `-autostart`, is still taken.

For VpnHood! CONNECT the names are `vhconnect` and `VpnHoodConnect.service`. It ships with its
server built in and cannot be given another access key, so it has **no `profile` command and no
`--profile` option** — see [One profile, or many](#one-profile-or-many). Everything else is
identical.

### Uninstall

Right-click **VpnHood! CLIENT** in the application menu and choose **Uninstall**; it asks for an
administrator's password. Or from a terminal:

```bash
sudo /opt/VpnHoodClient/vhuninstall           # keeps your settings and profiles for a later install
sudo /opt/VpnHoodClient/vhuninstall -purge    # deletes them too
rm -rf ~/.cache/com.vpnhood.client.linux.web ~/.cache/VpnHoodClient   # the window's; the second, an older release's
```

It stops the service and any open window, and removes the units, `vhclient`, the menu entry and its
icon, and the program. MsQuic, a system package, stays; on Arch it was in the program's folder.
The menu's **Uninstall** needs `pkexec`; the installer leaves it out where there is none.

---

## Commands

`vhclient --help` lists them; `vhclient <command> --help` explains one. Every command that talks to
the service says so plainly when it is not running, and tells you how to start it.

A command run while the service is still coming up — right after an install, or right after a
reboot — waits for it rather than failing. Only a service that is not running at all is reported
immediately.

### First run

```bash
vhclient profile add 'vh:...'     # or a file: vhclient profile add ~/mykey.txt
vhclient connect
vhclient status
```

### Reference

| Command | What it does |
| --- | --- |
| `vhclient` | Prints the help. |
| `vhclient ui` | Opens the window. Starts the service first if it is not running. |
| `vhclient connect [--profile P] [--location L] [--no-wait]` | Connects, and waits until it has an answer: exit 0 means connected, not merely requested. |
| `vhclient disconnect` | Drops the tunnel. The service keeps running. |
| `vhclient status [--json] [--watch]` | What the app is doing, and a newer version on its way: downloading, waiting for the VPN to disconnect, installing. |
| `vhclient locations [--profile P] [--json]` | The server locations a profile offers. |
| `vhclient always-on [on\|off]` | Connects when the service starts, before anyone signs in, and again after a failure to reach a server, waiting longer each time; a refused key, a used-up quota or a disconnect stops it until the next connect. Bare, it says which; `status` says what it is doing. |
| `vhclient kill-switch [off\|until-disconnect\|lockdown]` | Lets nothing out but the VPN tunnel: from a connect until a disconnect, through a crash and a reboot, or with `lockdown` after a disconnect too. Bare, it says which. `sudo vhclient kill-switch off` lifts the block with the service stopped too. |
| `vhclient profile list [--json]` *(CLIENT only)* | Profiles on this device; `*` marks the one connect uses. |
| `vhclient profile add <access-key>` *(CLIENT only)* | Adds a profile from an access key, or from the path of a file holding one. |
| `vhclient profile remove <profile>` *(CLIENT only)* | Removes one. |
| `vhclient profile set-default <profile>` *(CLIENT only)* | Chooses the profile `connect` uses when given none. |
| `vhconnect sign-in [email]` *(CONNECT only)* | Signs in to the account, so a machine with no window can use its plan. It asks for the password with nothing shown, or reads it from standard input, then a second factor's code the same way. Signed in already, it says as whom. |
| `vhconnect sign-out` *(CONNECT only)* | Signs out. |
| `vhconnect premium-code [code\|remove]` *(CONNECT only)* | Sets the premium code the app connects with, as the window's dialog does; `remove` takes it off. Bare, it says whether one is set. |
| `vhclient remote-access [on\|off]` | Lets a phone or computer on the same network open the app in its browser and drive it, as a phone drives the app on a TV: `on` prints the link to open, which pairs that browser; `off` closes it, and every paired browser with it. Bare, it says which, with the link while it is on. |
| `vhclient update` | Installs the newer version now, downloading it first, even with updates off; the VPN disconnects while it installs. Exit 0 once the install has started, or when there is none; `status` says when the service is back. |
| `vhclient service start\|stop\|restart` | Drives the systemd unit. Asks for your password. |
| `vhclient service status` | What systemd says. No password needed. |
| `vhclient service log [-f] [-n N]` | The service's log, which the service sends: the last N lines of its two parts, the app's and the VPN service's; `-f` follows both. The journal's instead when the service does not answer: the unit's lines and the window's. No password needed. |

### One profile, or many

Whether the `profile` command and the `--profile` option exist at all depends on the app, and it
follows one fact: can this app be given an access key?

| | `vhclient` (CLIENT) | `vhconnect` (CONNECT) |
| --- | --- | --- |
| Takes access keys | yes | no — one, built in |
| `profile` command | yes | **absent** |
| `--profile` on `connect` / `locations` | yes | **absent** |

On CONNECT there is exactly one profile and nothing to choose between, so those are not printed in
help, not parsed, and not quietly accepted. It is the same answer the app gives
`AppOptions.IsAddAccessKeySupported`; a head states it once, in `DesktopInitParams`.

**Naming a profile.** On CLIENT, anywhere a command takes a profile you may give its id or its
name, and a name may be a prefix — `vhclient connect -p "VpnHood Sam"` is enough. A prefix that
matches two profiles is refused rather than guessed.

**Naming none.** `connect` and `locations` without `--profile` use, in order: the profile the app
is set to; failing that, the only profile there is. With several profiles and no default chosen
they stop and say so rather than pick one — `vhclient profile set-default <name>`. (Adding a key
does not make it the default; that is the app's behaviour, and the window's.)

**Naming a location.** Use the string in the first column of `vhclient locations`, for example
`US/Virginia` or `US/*`. `*/*` means fastest.

### Exit codes

Scripts can branch on these instead of parsing:

| Code | Meaning |
| --- | --- |
| `0` | Did what was asked. For `status`: connected. |
| `1` | Failed. The reason is on stderr. |
| `3` | `status` only: not connected. |
| `130` | Interrupted. |

### `--json`

`status`, `locations` and `profile list` take `--json`, and what they print is the app's own
object — the very fields the window reads, not a second format invented for the shell. A script
that outgrows the printed columns does not outgrow the command.

```bash
vhclient status --json | jq -r '.connectionState, .sessionStatus.sessionTraffic.received'
```

---

## Settings

Most settings are not commands, because a file you can read and diff beats twenty flags. The
service reads:

```
/opt/VpnHoodClient/storage/settings.json
```

It belongs to root, so edit it with `sudo`, then `sudo vhclient service restart`. Profiles, the log
and the app's other state live beside it in the same folder, which is root's alone (mode 700): read
it with `sudo` too, or read the log with `vhclient service log`.

The window and the commands write nothing there. The window keeps its own extracted content under
`~/.cache/com.vpnhood.client.linux.web/`, per user and named by the app id — which is what lets it run
without privilege.

---

## A headless machine

With no display manager the installer adds no window: the service and the commands only (`-nodesktop`
forces that anywhere). Drive it from the shell or from a unit of your own:

```bash
sudo bash -c 'u=https://.../VpnHoodClient-linux.sh; if command -v curl >/dev/null; then s=$(curl -fsSL $u); else s=$(wget -qO- $u); fi || { echo "Could not download $u" >&2; exit 1; }; bash -c "$s" vpnhood-install -q'
sudo vhclient profile add /root/access-key.txt
vhclient connect --location US/Virginia
vhclient status
```

VpnHood! CONNECT has no key to add: it connects on the plan of an account or a premium code, so a machine
with no window signs in first, and a script gives the password on standard input:

```bash
vhconnect sign-in you@example.com            # or: vhconnect premium-code XXXX-XXXX-XXXX-XXXX-XXXX
printf '%s
' "$PASSWORD" | vhconnect sign-in you@example.com
vhconnect connect
```

To connect on boot, add a unit that waits for the service and then asks it to connect:

```ini
[Unit]
Description=Connect VpnHood
After=VpnHoodClient.service
Requires=VpnHoodClient.service

[Service]
Type=oneshot
ExecStart=/usr/local/bin/vhclient connect

[Install]
WantedBy=multi-user.target
```

`connect` waits for a real answer and exits non-zero if the connection failed, so `Type=oneshot`
reports honestly.

To drive the machine from a phone instead, `vhclient remote-access on` prints a link; open it in a browser on
the same network, and the app's own screens are there: add a key, sign in, pick a location, connect.

A box with no screen at all, such as a router, runs its service as `daemon --remote-access`: remote access is on
from the start, at the address `vhclient remote-access` prints, and asks for no pairing. It listens on the machine's
private addresses only, never on a public one. Until a password is set
the page is open to the network, and it asks for one; once set, a browser signs in once and stays signed in, until
the password changes again (Settings, Password), which signs every browser out. To clear a lost password, run
`sudo vhclient remote-access reset-password` (use `vhconnect` on CONNECT and omit `sudo` on OpenWrt).
A running service restarts to apply the reset. Open the page and set a new password. A router adds `--gateway`: its kill switch
then holds the traffic it forwards for its network, and not its own, which serves the network and keeps its
clock. Before each connect, a gateway runs `vpnhood-gateway check` where the service's `PATH` has one, as the OpenWrt
packages give it, and refuses the connect with what that prints. On a machine with systemd, give the options in a drop-in, which an update keeps while it rewrites the unit:
`sudo systemctl edit VpnHoodClient.service`, then, under `[Service]`, an empty `ExecStart=` and the unit's own
`ExecStart` line (`systemctl cat VpnHoodClient.service` shows it) with the options at its end.

---

## When something is wrong

| What you see | What it is |
| --- | --- |
| `The VpnHoodClient service is not running.` | Exactly that. `sudo vhclient service start`, then `vhclient service log`. |
| The menu entry does nothing | The window could not open. Run `vhclient ui` in a terminal to see why — usually a missing GUI library on a machine installed with `-nodesktop`. Its warnings and errors are in the journal too: `journalctl -t VpnHoodClient`. |
| `status` says `None` forever | No profile, or none chosen. `vhclient profile list`. |
| Connects, but no traffic | Check the log: `vhclient service log -n 100`. |
| `The VPN cannot use its interface name` | Another VPN — or another app built on VpnHood under the same name — has an interface called `VpnHoodClient`. The message says whose it is. Stop that VPN, or, if it is gone and left the interface behind, `sudo ip link delete VpnHoodClient`. |

The journal holds what systemd knows too, a start that failed before the app opened its log
included: `journalctl -u VpnHoodClient -n 200`. The window's own warnings and errors are under its
name: `journalctl -t VpnHoodClient`.

---

## How it fits together

For anyone changing this. The command line is a UI over the app's API, exactly as the Avalonia
window is, so it lives beside the Avalonia hosts and is split the same way: shared projects - the
window, and the service with its commands - and one small adapter per platform.

```
src/libs/AppUi/
├── VpnHood.AppHosting.Desktop/    the window, which every desktop host runs
│   ├── InProcessDesktopHost.cs       the app and its window in one process, the whole job where the OS
│   │                                 holds the tunnel (the Windows VPN plug-in's); "dev" runs its window
│   ├── DesktopInitParams.cs          what a head declares: its init params, its UI, whether it takes keys
│   ├── DaemonConnection.cs           the app's API over loopback: the service's, or this process's own
│   ├── MainThreadQueue.cs            the host's main thread, which the window gets
│   ├── Window/                       the window and the one message in its place, one window per person
│   │                                 and session, the access key a launch was given
│   ├── Platform/                     what every host implements: the window's paths (IDesktopUiPaths),
│   │                                 the session, the app it holds (IAppDaemonHost), the peer check
│   │                                 (Windows' own here, for both Windows hosts); IInProcessDesktopPlatform
│   │                                 where there is no service
│   ├── Channel/                      the handler every call of the window goes through, and the answer
│   │                                 it follows
│   └── Exceptions/                   the daemon not running, or refusing the caller
├── VpnHood.AppHosting.Desktop.Daemon/  the service and the command line, for the hosts that have one
│   ├── DesktopHost.cs                builds the command tree and dispatches
│   ├── Platform/                     what a service's platform implements: IDesktopPlatform - paths, the
│   │                                 instance, how to be the daemon (and a debugger's), its logs, and what
│   │                                 only some have: "service install" - over its paths (IAppDesktopPaths),
│   │                                 the running instance (IAppInstanceController), the headless app's
│   │                                 factory, the channel's pipe or socket
│   ├── Channel/                      the channel the service hands its address over, to administrators
│   │                                 only: its two ends, and the connection that follows it
│   ├── Commands/                     one type per command, and what they share: the printer, the
│   │                                 session, the profile lookup
│   └── Updaters/                     the desktop's own updater
├── VpnHood.AppHosting.Desktop.Linux/  systemd, /opt, XDG, root
│   ├── LinuxDesktopHost.cs           a Linux head's entry point
│   ├── LinuxDesktopPlatform.cs       what Linux answers, as an IDesktopPlatform
│   ├── LinuxDesktopPaths.cs
│   ├── LinuxInstanceController.cs    systemctl / journalctl, streams passed through
│   └── LinuxDaemonHost.cs            VpnHoodLinuxApp: the service's, root required, or a debugger's
├── VpnHood.AppHosting.Desktop.WindowsTun/  the same design on Windows: a LocalSystem service, ProgramData
│   ├── WindowsDesktopHost.cs         a Windows head's entry point
│   ├── WindowsDesktopPlatform.cs     what Windows answers, as an IDesktopPlatform
│   ├── WindowsDesktopPaths.cs        ProgramData for the service, the person's local app data for the UI
│   ├── WindowsInstanceController.cs  the service control manager; elevates a stop as sudo would
│   ├── WindowsServiceSetup.cs        "service install | uninstall"
│   └── WindowsDaemonHost.cs          VpnHoodWindowsApp: the service's, in storage only it may write, or a debugger's
└── VpnHood.AppHosting.Desktop.WindowsVpnPlugin/  an MSIX package's: no service, Windows' VPN host has the tunnel
    ├── WindowsVpnPluginDesktopHost.cs      its head's entry point, over InProcessDesktopHost
    ├── WindowsVpnPluginDesktopPlatform.cs  what the package answers, as an IInProcessDesktopPlatform
    ├── WindowsVpnPluginDesktopPaths.cs     LocalState, the instance named by the app id
    └── WindowsVpnPluginAppHost.cs          VpnHoodWindowsVpnPluginApp, in the window's process
```

A head is then its options — the product's, and its channel's lines — and one line naming its UI,
an `IDesktopUi` (`VpnHood.AppHosting.Desktop.Abstractions`), which the window runs on the host's main
thread: `static int Main` returns `LinuxDesktopHost.Run(args, …)` — see
[`Client.Linux.Web/App.cs`](../../src/apps/Client/Client.Linux.Web/App.cs). Nothing in the shared
projects read a static or name a platform: every command is handed an `IDesktopPlatform`, which
each platform implements (`LinuxDesktopPlatform`, `WindowsDesktopPlatform`). Only Windows has
`service install`, and a daemon run the service control manager stops by a call. The tray is the
UI's, not the platform's (`AvaloniaDesktopUi`).
`VpnHood.AppLogic.App.Linux` is back to the one thing it always was, `VpnHoodLinuxApp`.

Beside each desktop head is its VPN host head (`Client.Linux.VpnHost`, `Client.Windows.VpnHost`), whose
`Main` is one call into the VPN service's project (`VpnHood.Core.Client.VpnServices.Host.Linux`,
`.WindowsTun`), `LinuxVpnHost.Run` or `WindowsVpnHost.Run`: Core alone, no AppLogic. The desktop head
references it marked `VhAppVpnHost`, with `ReferenceOutputAssembly="false"`, and compiles against
nothing of it: its build and its publish put the VPN host's whole output beside the head's, both
executables in one folder over one runtime, a file both carry the same file or the build fails
(`VpnHood.AppHosting.Desktop.Daemon`'s targets). The app finds
it there by the name its build records (`VhAppVpnHostName`, `<binary's name>VpnHost`). The daemon starts it
at each connect, and it ends with its session; with the daemon too - on Linux the unit's stop sends it
SIGTERM, which closes its session, and on Windows a kill-on-close job ends it with the daemon's process.
It writes the daemon's sinks from its first line (the journal, the Event Log) and its own `vpn.log`,
which `service log` shows beside the app's. See [client-architecture.md](../client-architecture.md).

**In a debugger** a head runs `dev`, which the desktop heads' launch profiles pass: the daemon and
the window in one process, with no service installed. The window still reaches the app over loopback, as
it reaches the service, and the daemon starts the VPN host at each connect, as the service does: a
breakpoint in the tunnel needs the debugger attached to it. Its first lines go to `vpn-host.log` beside
`vpn.log` on Windows, as a `dev` run's daemon is no service with an Event Log source, and to the terminal
on Linux. The app and the tunnel in one process are `AvaloniaUI.Dev`'s (`WindowsInProcessDevice`).
The app keeps its storage in the person's own folder of the app (`IAppDesktopPaths.DevStoragePath`:
`%LOCALAPPDATA%\<app id>`, `~/.local/share/<app id>`; a Debug build's id ends in `.debug`, so it is
never a release's) and runs as whoever started
it, so a tunnel needs an administrator or root unless DebugData1 has `/null-capture`. Its
single-instance lock is a file in that folder too, not where the service's is. A Debug build
installed as a service from the build's own folder holds the build's files: uninstall it first
(`VpnHoodClient service uninstall`).

Points that are easy to get wrong:

1. **The port is not a constant.** The local listener takes 4700 when it is free and whatever the
   OS gives when it is not (`WebHostListeners.ResolvePort`), and the address carries a token made
   at each bind. That is why the service hands the address over its channel - a Unix socket under
   `/run/<name>/`, a named pipe on Windows - to an administrator alone, and nothing dials a
   hard-coded port.
2. **The UI must not reach for `VpnHoodApp.Instance`.** It gets a `VpnHoodApi` — in process on
   Android and iOS, over loopback here and on Windows — and the presentation layer already knows
   only `VhApp`. `AvaloniaDesktopHost.Run` takes either.
3. **The seam is "the running instance", not "the service".** On Linux that is a systemd unit, which
   a signal stops; on Windows a service under the service control manager, which stops it with a
   call (`IDesktopPlatform.HostDaemon`, `ServiceBase`). The Windows VPN plug-in's build has none: its
   app runs in the window's process and Windows' VPN host holds the tunnel, so it hosts the window over
   that app (`InProcessDesktopHost`), with the window's share of the paths (`IDesktopUiPaths`).
4. **Hints print `CommandName`, not the binary's name.** `vhclient` is on the `PATH`;
   `VpnHoodClient` is not. The launcher script says its own name in `VH_LAUNCHER_NAME`.
5. **A tun lives with its process, and says whose it is.** The adapter makes its tun itself
   (`TUNSETIFF`), not with `ip tuntap add`, whose tun outlives its process: the kernel removes it, its
   routes and its `resolvectl` DNS with it, once the service ends, by a crash too, as WinTun does on
   Windows. Only the `resolvconf` fallback's DNS entry and the nftables tables that keep a container's
   DNS off the local network outlive a crash, and the service's start, after its single-instance lock
   on the app id, takes them off. The other interfaces' DNS domains, which the adapter takes off while
   DNS must stay in the VPN (Split DNS on Always use VPN, `VpnAdapterOptions.UseExclusiveDns`), stay
   off after a crash too: the adapter records them under `/run/vpnhood` before it takes them, and the
   same start gives them back. A tun's name says nothing about its
   owner, so the adapter writes the app id on each one as the interface's alias
   (`ip link set dev VpnHoodClient alias <app id>`; the server writes `com.vpnhood.server`), or its
   first 64 characters, a dash and a hash where an alias cannot hold it as it is. A version before
   kept its tun past a crash, so the start also clears a tun no process holds that carries that tag;
   a connect clears the same under its own name — and, from a version before tags, an untagged one —
   and refuses a name another owner holds, and says whose (`LinuxTunVpnAdapter`, `LinuxTunInfo`).
6. **The service opens nothing for a person.** It runs as root with no session, so a page it opened
   would open nowhere, or as root. A plan sold on the web carries its checkout page
   (`SubscriptionPlan.CheckoutUrl`), and the window opens it as it opens any link, in the person's
   own browser.
7. **One window per app, person and session.** The window serves a pipe named for its app, its person
   and its display (`DesktopUiInstance`; .NET's pipes are Unix sockets here,
   `/tmp/CoreFxPipe_<app id>-ui-<user>-<display>`). A second launch asks that pipe first and, if a
   window answers, brings it forward and ends; another person, another display, or another app - even
   one whose executable has the same name - finds no pipe of
   theirs and gets a window of its own. The display, not logind's `XDG_SESSION_ID`, names the
   session: apps the user's systemd starts, as GNOME's terminal is, lack the id. Looking and serving
   run under a lock file in the person's UI folder, so a sign-in's start and a click at the same
   moment open one window.
8. **The tray is where the desktop shows one.** Avalonia's tray registers with whoever owns
   `org.kde.StatusNotifierWatcher` on the session bus: KDE, and GNOME with Ubuntu's AppIndicator
   extension; plain GNOME has none. Where there is one, closing the window only hides it — the
   tray's Open or a second launch brings it back, its Exit & Disconnect disconnects and ends the
   window's process — and where there is none, closing ends it. The service runs on either way. The installer's
   `/etc/xdg/autostart/<name>.desktop` runs `ui --tray` at every sign-in: an administrator's waits
   up to 30 s for the desktop's tray and shows the icon with the window closed, and ends after that
   wait on a desktop without one; a standard user's ends at once.
9. **One tunnel on the machine, whichever app made it.** Every app built on VpnHood takes the tunnel
   before its adapter comes up (`IVpnTunnelLock`): a lock file in `/run/vpnhood-tunnel/`, root's alone,
   and beside it a socket on which the holder hears another app ask it to let go. As on Android, the
   holder drops its tun at once and lets go, then ends its session with the error a revoked VPN shows
   there; the new app waits for nothing else of it. The dropped tun's adapter has given the other
   interfaces their DNS domains back by then (point 5), so the new app's adapter finds them to take. A
   crash lets the lock go with the process, and the tun with it (point 5). A connect with `/null-capture` makes no adapter and takes no tunnel. Windows
   does the same with a mutex and an event in an administrators' namespace (`WindowsVpnTunnelLock`).

The installer is [`pub/lib/vh-installer/linux/install-client.sh`](../../pub/lib/vh-installer/linux/install-client.sh),
which is **not** the server's `install.sh` next to it. Each head picks its template in its
`_publish.ps1` (`-installTemplate`). The menu entry's icon, and the tray's, is the head's own: the
icon file it names as a Windows head does (`ApplicationIcon`), whose pictures the build writes beside
the binary, the largest as `AppIcon.png` and each other as `AppIcon-<pixels>.png`. The installer puts
each smaller one at its size in the icon theme, and the tray draws each size from its own picture, so
a small icon is the one drawn for that size, as on Windows. The largest picture must be stored as PNG
in the icon, as icon editors store their 256 px one; a smaller one stored as a bitmap is left out.
