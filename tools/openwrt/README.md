# VpnHood packages for OpenWrt

On OpenWrt 25.12, CLIENT or CONNECT can turn the router into a VPN gateway. A phone or computer on the LAN sets it up in a browser using the app's screens. LAN devices then use the tunnel without installing an app. Install one gateway package at a time. The separate SERVER package runs a VPN server on the router.

The x86-64 gateway lab uses a router with 512 MB of RAM. The app and its VPN host used about 280 MB while connected. Choose a package whose filename ends in the result of `apk --print-arch`. The releases include `x86_64`, `aarch64_generic`, `aarch64_cortex-a53`, `aarch64_cortex-a72` (Raspberry Pi 4) and `aarch64_cortex-a76` (Raspberry Pi 5) packages; the ARM64 ones carry the same build. The packages depend on OpenWrt 25.12's own packages, ICU 78 among them, so they install on 25.12.

## Install and manage the gateway

Download the matching `VpnHoodClient-openwrt-*.apk` or `VpnHoodConnect-openwrt-*.apk` from its GitHub release. Copy the local package to the router and install it over SSH as root. Stock LuCI cannot install these unsigned packages. For example:

```sh
apk add --allow-untrusted /tmp/VpnHoodClient-openwrt-x86_64.apk
```

The package obtains its dependencies from OpenWrt's package repositories. If the router cannot reach those repositories, copy the required packages for that firmware and architecture to it too and install them in the same `apk add` command.

The install makes the router the LAN's VPN gateway, starts the app's service and prints the page's address. Where the router's settings do not fit the gateway, such as firewall flow offloading turned on, LuCI changes not yet applied, dnsmasq with upstream servers of its own, or more than one dnsmasq, the package still installs, changes nothing on the router and says what to change; then `vhclient gateway on` (`vhconnect` for CONNECT) finishes it.

Open the printed address, such as `http://192.168.1.1:4700/` for VpnHood! CLIENT, from the LAN; `vhclient gateway status` prints it again. The page asks you to set a password on the first visit. A browser stays signed in after entering that password. Setting a new password signs every browser out. From the router's command line, use `vhclient remote-access reset-password` or `vhconnect remote-access reset-password` to recover access.

`vhclient gateway off` stops the app and gives the LAN its ordinary internet back, keeping the package; `vhclient gateway on` turns it on again. Apply or revert any pending LuCI firewall and DHCP changes first: both refuse to work over them.

The package updates itself, as the app's other Linux installs do, through an updater apart from the app, so a release that fails to run still gets the next one. Cron runs `/opt/vpnhood-client/vhupdate -scheduled` each night at 4 and a minute drawn at install, by the router's clock (System → System in LuCI sets its time zone; UTC until then). The upgrade from an earlier release replaces its twice-a-day line with this one. It reads the router's feed, `VpnHoodClient-openwrt-<arch>.json` in the latest release, which `/opt/vpnhood-client/publish.json` names. It downloads with `curl`, which it installs at its first run where the router has none (`apk update && apk add curl`): OpenWrt's own `wget` cannot read GitHub's answers, whose header lines outgrow its buffer. `curl` is no dependency of the package, as an upgrade's `apk add` resolves a new dependency from apk's index alone, which OpenWrt keeps in memory and loses at every restart. A newer package is downloaded into the storage's `updates` folder only where the flash has room for it, for its install (apk writes the new files beside the old ones before it replaces them) and 16 MB more. It is installed with `apk add` at once, though the VPN is in use: the install restarts the service, and the Kill Switch holds the LAN meanwhile, as at any stop but a person's disconnect. Where the VPN is connected, the updater installs only once the Kill Switch's block is up, so the LAN never goes out around the tunnel; else the package waits for the next night, as it does for a VPN still connecting. A Kill Switch a person has on stays as it is; one that is off, the updater sets to until-disconnect for the install. Whatever comes of the install (done, failed, refused for room, or called off by Automatic Updates), that one goes back to off once the VPN is connected again, or after two minutes, unless a person has chosen another level meanwhile. Where the service does not answer then, as a release that does not start, the block stays, as that is what it guards against: the level goes back at a later run whose release answers, from the record `/opt/vpnhood-client/kill-switch.raised`, and the run that installs the next release, the night's or one by hand, connects the VPN again before it. `/opt/vpnhood-client/kill-switch-off` lifts the block meanwhile. After an install under a service that did not answer, the updater starts the service where it is enabled, as a release that crashed is not running and the hooks would leave its replacement stopped. A VPN that was in use is connected again after, by always on where it is on, else by the updater's `connect`, which takes the profile and location the page left; one that failed is in the system log (`logread -e vpnhood-client-update`). `vhclient update` installs at once too. A package is deleted once apk has had it, installed or not, and an install that failed after stopping the service starts it again on the old version. Automatic Updates on the page turns cron's runs off, by `/opt/vpnhood-client/update.off`, which an upgrade keeps. A run that cannot reach the feed leaves `update.missed`, and the service runs the updater again at its next connect, through the tunnel, with `-waitForIdle`: it downloads the release, which then waits for the night's run, the next disconnect, or Install on the page.

Upgrade by hand with `apk add --allow-untrusted /tmp/<new-package>.apk`. Settings, access keys, the gateway and the kill switch's boot guard stay as they were. A running service restarts using the new build. To remove CLIENT, run `apk del vpnhood-client`, which turns the gateway off first; `apk del vpnhood-connect` for CONNECT. Removal keeps the app's storage for reinstalling, but not a download waiting there, and takes the updater's cron line away.

If the package's removal reports incomplete gateway cleanup, first apply or revert the pending router settings. Then run the recovery command printed by the installer to restore the router's firewall and DNS settings.

Run one of these at a time: `apk add` or `apk del` of the package, `vhclient gateway on` or `off`, and `remote-access reset-password`. Each stops and starts the service, and an upgrade starts it again after its files are replaced, whatever ran in between.

The app needs ICU, about 37 MB with its data: without it, .NET runs with no culture data and the app refuses the languages it offers.

## What runs

- `/etc/init.d/VpnHoodClient`: procd runs the app's service, `VpnHoodClient daemon --remote-access --gateway`, and restarts it after a crash. Remote access is on from its start, on the router's LAN addresses, at the port the app's settings name (4700 for VpnHood! CLIENT).
- `vhclient`: the app's command line, as on every Linux install (`vhclient status`, `vhclient kill-switch until-disconnect`, `vhclient always-on on`, `vhclient connect`), with one command of the router's own, which the wrapper in `/usr/sbin` hands to the package's `/usr/lib/vpnhood-client/vpnhood-gateway`: `vhclient gateway on` sends the LAN through the tunnel, then enables and starts the service; `off` stops it, lifts the kill switch's block and restores ordinary LAN routing; `status` reports the gateway, what keeps the LAN from the tunnel, and the web address.
- Before each connect the app runs `vpnhood-gateway check`, which it finds on the service's `PATH`: a setting that lets the LAN around the tunnel, such as flow offloading turned on in LuCI after the install, stops the connect, and the app's page shows what to change. Only a gateway's service runs the check, and only where the helper is installed, so the Linux app elsewhere has none.

The app lives in `/opt/vpnhood-client/bin/app` and keeps its settings, profiles and password in `/opt/vpnhood-client/storage`. What changes all the time stays in memory, sparing the flash: the app's log and the VPN service's folder, whose state it writes every second, are links into `/var/run/vpnhood-client`. Turn on Always on (`vhclient always-on on`, or in the app's settings) for the router to connect by itself after a restart.

## The gateway

While the gateway is on, the firewall forwards the LAN into the app's VPN adapter, `VpnHoodClient`, and the app's routes send the LAN's traffic there while it is connected, but for what its split tunneling leaves out. Whether the LAN reaches the internet while the VPN is not connected is the app's Kill Switch: off, it does, as without the VPN; until disconnect, nothing leaves but through the tunnel from a connect until a person disconnects, through a crash and a reboot; lockdown, never. The kill switch holds the traffic the router forwards and the LAN resolver's lookups, never the router's own, which serves the LAN and keeps its clock, nor what the LAN sends the router: while the LAN is held, its devices still get their addresses and reach the app's page, LuCI and SSH, so the page turns the kill switch off. With the service stopped, LuCI's System, Startup starts it again. With the service stopped, `vhclient kill-switch off` lifts a block that is left.

LAN DNS stays on dnsmasq, whose upstream follows the tunnel: the VPN's DNS while connected, the WAN's resolvers otherwise. The router's own lookups, such as `apk`'s, ask the same servers directly rather than through dnsmasq, so they work while the kill switch holds the LAN.

The gateway requires firewall flow offloading to be disabled, as an offloaded flow goes around the kill switch, and dnsmasq to take its upstream servers from its resolv-file alone (no `noresolv`, no servers of its own but a domain's), one dnsmasq instance, and no firewall or DHCP changes left unapplied, in uci or LuCI: `gateway on` refuses otherwise, and so does each connect. Only the `lan` zone is sent through the tunnel; while the kill switch blocks, other zones, such as a guest network, are held too. A firmware upgrade removes `/opt`; install again after it. [OpenWrt firewall documentation](https://openwrt.org/docs/guide-user/firewall/firewall_configuration) · [OpenWrt procd documentation](https://openwrt.org/docs/guide-developer/procd-init-scripts)

The WAN zone's default input policy keeps the page off the WAN.

## Install and manage SERVER

A managed server gets its command from VpnHood! MANAGER, the server's install dialog's OpenWrt item, run as root on the router: it installs curl and the router's package, writes `/opt/vpnhood-server/storage/appsettings.json` with the MANAGER's connection and the router's own settings over the MANAGER's (`ServerConfig`: TCP and UDP port 8443, no QUIC, no HTTP-01 challenge, as LuCI holds port 80, no swap file on the flash, and the local networks open), then enables and starts the service. MANAGER gives a server whose system is OpenWrt the same port for its access points. The firewall rules below read the port from those settings. A standalone server is installed as follows.

Install the matching `VpnHoodServer-openwrt-*.apk` over SSH with `apk add --allow-untrusted`. The package provides `/etc/init.d/VpnHoodServer` and `vhserver`. Enable and start the service:

```sh
/etc/init.d/VpnHoodServer enable
/etc/init.d/VpnHoodServer start
vhserver gen --help
```

Its first start writes its settings, `/opt/vpnhood-server/storage/appsettings.json`, from the package's own, on TCP and UDP port 443, or on 8443 or 9443 where something else listens on 443, as LuCI's HTTPS does on most routers. A settings file that is there stays as it is: edit it to change the port, then restart the service. While the server runs, the firewall lets the WAN reach the ports it binds on addresses the WAN can reach (443 where its settings name none), through rules of the service's own that go when it stops, so the router's firewall settings stay as its administrator made them. A port another program listens on is never opened, so a server that cannot take its port never opens that program's to the WAN; the system log says so. A managed server whose ports its MANAGER sets needs those opened by hand.

A router's own server is how its people reach their home or office from away, so its first settings open the local networks to its users (`"NetFilter": { "IncludeLocalNetwork": true }` under `FileAccessManager`): their apps send the router's networks through the tunnel, and reach the LAN's devices and the router itself, its page, SSH and DNS. Set it to `false` and restart the service to keep them to the internet. The server's VPN adapter, `VpnHoodServer`, takes its users' traffic out of the WAN too. Stock OpenWrt has no `iptables`, so the adapter masquerades it with an nftables table of its own, `vpnhood_nat_VpnHoodServer`. While the server runs, fw4 lets what comes in by the adapter through as the LAN's own, to the `wan` and `lan` zones and to the router, through more rules of the service's own; other zones, such as a guest network, stay closed. The way back is fw4's, for established connections. What goes to the LAN is not masqueraded: its devices answer the users' virtual addresses through the router, their gateway.

The server offers IPv6 to its users only where it finds a public IPv6 address of its own, so on a router without IPv6 from its provider the users reach the LAN, and the internet, over IPv4 alone.

The package updates itself as the gateway's does: cron runs `/opt/vpnhood-server/vhupdate -scheduled` twice a day, which reads `VpnHoodServer-openwrt-<arch>.json` in the latest release and, where the flash has room, downloads and installs a newer package at once, restarting the server, as the server's Linux updater does. `/opt/vpnhood-server/vhupdate` updates it at once. `touch /opt/vpnhood-server/update.off` turns cron's runs off, which an upgrade keeps; deleting the file turns them on again.

Use `apk del vpnhood-server` to stop and remove the package while retaining configuration and access keys in its storage directory.

## Build for a local smoke test

Publish the Linux app off the router with the `linux-musl-x64` (x86-64) or `linux-musl-arm64` runtime. CLIENT and CONNECT need their VPN host and the browser archive in the publish directory. Run `build-apk.sh client|connect|server <arch> <version> <publish-dir> <output-dir>` in Alpine 3.24, which has the APK v3 builder. Release CI runs this recipe for each product with its regular Linux project's build settings. `install.sh` still installs a local CLIENT publish for development when an APK is unnecessary.
