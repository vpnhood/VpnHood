# VpnHood packages for OpenWrt

On OpenWrt 25.12, CLIENT or CONNECT can turn the router into a VPN gateway. A phone or computer on the LAN sets it up in a browser using the app's screens. LAN devices then use the tunnel without installing an app. Install one gateway package at a time. The separate SERVER package runs a VPN server on the router.

The x86-64 gateway lab uses a router with 512 MB of RAM. The app and its VPN host used about 280 MB while connected. Choose a package whose filename ends in the result of `apk --print-arch`. The releases include `x86_64`, `aarch64_generic`, `aarch64_cortex-a53`, `aarch64_cortex-a72` (Raspberry Pi 4) and `aarch64_cortex-a76` (Raspberry Pi 5) packages; the ARM64 ones carry the same build. The packages depend on OpenWrt 25.12's own packages, ICU 78 among them, so they install on 25.12.

## Install and manage the gateway

Download the matching `VpnHoodClient-openwrt-*.apk` or `VpnHoodConnect-openwrt-*.apk` from its GitHub release. Copy the local package to the router and install it over SSH as root. Stock LuCI cannot install these unsigned packages. For example:

```sh
apk add --allow-untrusted /tmp/VpnHoodClient-openwrt-x86_64.apk
vhopenwrt enable
vhopenwrt status
```

The package obtains its dependencies from OpenWrt's package repositories. If the router cannot reach those repositories, copy the required packages for that firmware and architecture to it too and install them in the same `apk add` command.

Open the address `vhopenwrt status` prints, such as `http://192.168.1.1:4700/` for VpnHood! CLIENT, from the LAN. The page asks you to set a password on the first visit. A browser stays signed in after entering that password. Setting a new password signs every browser out. From the router's command line, use `vhclient remote-access reset-password` or `vhconnect remote-access reset-password` to recover access.

Upgrade with `apk add --allow-untrusted /tmp/<new-package>.apk`. Settings, access keys, and the kill switch's boot guard are outside the package's files. A running service restarts using the new build. To remove CLIENT, run `vhopenwrt disable` and then `apk del vpnhood-client`. Use `apk del vpnhood-connect` for CONNECT. Apply or revert any pending LuCI firewall and DHCP changes before disabling the gateway. Removal keeps the app's storage for reinstalling.

If the package's removal reports incomplete gateway cleanup, first apply or revert the pending router settings. Then run the recovery command printed by the installer to restore the router's firewall and DNS settings.

Run one of these at a time: `apk add` or `apk del` of the package, `vhopenwrt enable` or `disable`, and `remote-access reset-password`. Each stops and starts the service, and an upgrade starts it again after its files are replaced, whatever ran in between.

The app needs ICU, about 37 MB with its data: without it, .NET runs with no culture data and the app refuses the languages it offers.

## What runs

- `/etc/init.d/VpnHoodClient`: procd runs the app's service, `VpnHoodClient daemon --remote-access --gateway`, and restarts it after a crash. Remote access is on from its start, on the router's LAN addresses, at the port the app's settings name (4700 for VpnHood! CLIENT).
- `vhclient`: the app's command line, as on every Linux install (`vhclient status`, `vhclient kill-switch until-disconnect`, `vhclient always-on on`, `vhclient connect`).
- `vhopenwrt enable`: sends the LAN through the tunnel, then enables and starts the service. `disable` stops it, lifts the kill switch's block and restores ordinary LAN routing. `status` reports the gateway and the web address.

The app lives in `/opt/vpnhood-client/bin/app` and keeps its settings, profiles and password in `/opt/vpnhood-client/storage`. What changes all the time stays in memory, sparing the flash: the app's log and the VPN service's folder, whose state it writes every second, are links into `/var/run/vpnhood-client`. Turn on Always on (`vhclient always-on on`, or in the app's settings) for the router to connect by itself after a restart.

## The gateway

While enabled, the firewall forwards the LAN into the app's VPN adapter, `VpnHoodClient`, and the app's routes send the LAN's traffic there while it is connected, but for what its split tunneling leaves out. Whether the LAN reaches the internet while the VPN is not connected is the app's Kill Switch: off, it does, as without the VPN; until disconnect, nothing leaves but through the tunnel from a connect until a person disconnects, through a crash and a reboot; lockdown, never. The kill switch holds the traffic the router forwards and the LAN resolver's lookups, never the router's own, which serves the LAN and keeps its clock, nor what the LAN sends the router: while the LAN is held, its devices still get their addresses and reach the app's page, LuCI and SSH, so the page turns the kill switch off. With the service stopped, LuCI's System, Startup starts it again. With the service stopped, `vhclient kill-switch off` lifts a block that is left.

LAN DNS stays on dnsmasq, whose upstream follows the tunnel: the VPN's DNS while connected, the WAN's resolvers otherwise. The router's own lookups, such as `apk`'s, ask the same servers directly rather than through dnsmasq, so they work while the kill switch holds the LAN.

The gateway requires firewall flow offloading to be disabled, as an offloaded flow goes around the kill switch, and dnsmasq to take its upstream servers from its resolv-file alone (no `noresolv`, no servers of its own but a domain's). Only the `lan` zone is sent through the tunnel; while the kill switch blocks, other zones, such as a guest network, are held too. A firmware upgrade removes `/opt`; install again after it. [OpenWrt firewall documentation](https://openwrt.org/docs/guide-user/firewall/firewall_configuration) · [OpenWrt procd documentation](https://openwrt.org/docs/guide-developer/procd-init-scripts)

The WAN zone's default input policy keeps the page off the WAN.

## Install and manage SERVER

Install the matching `VpnHoodServer-openwrt-*.apk` over SSH with `apk add --allow-untrusted`. The package provides `/etc/init.d/VpnHoodServer` and `vhserver`. Enable and start the service:

```sh
/etc/init.d/VpnHoodServer enable
/etc/init.d/VpnHoodServer start
vhserver gen --help
```

Its first start writes its settings, `/opt/vpnhood-server/storage/appsettings.json`, from the package's own, on TCP and UDP port 443, or on 8443 or 9443 where something else listens on 443, as LuCI's HTTPS does on most routers. A settings file that is there stays as it is: edit it to change the port, then restart the service. While the server runs, the firewall lets the WAN reach the ports it binds on addresses the WAN can reach (443 where its settings name none), through rules of the service's own that go when it stops, so the router's firewall settings stay as its administrator made them. A port another program listens on is never opened, so a server that cannot take its port never opens that program's to the WAN; the system log says so. A managed server whose ports its MANAGER sets needs those opened by hand.

Stock OpenWrt has no `iptables`, which the server's TUN adapter needs for its NAT, so the server carries its users' traffic itself ("Apps will use TCP forwarding" in its log). Use `apk del vpnhood-server` to stop and remove the package while retaining configuration and access keys in its storage directory.

## Build for a local smoke test

Publish the Linux app off the router with the `linux-musl-x64` (x86-64) or `linux-musl-arm64` runtime. CLIENT and CONNECT need their VPN host and the browser archive in the publish directory. Run `build-apk.sh client|connect|server <arch> <version> <publish-dir> <output-dir>` in Alpine 3.24, which has the APK v3 builder. Release CI runs this recipe for each product with its regular Linux project's build settings. `install.sh` still installs a local CLIENT publish for development when an APK is unnecessary.
