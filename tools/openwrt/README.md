# OpenWrt gateway prototype

This development tool turns an OpenWrt 25.12 router into a VPN gateway: the router runs the VpnHood client app, and every device on its LAN goes through the tunnel with nothing installed on it. A phone or computer on the LAN sets it up in a browser, with the app's own screens: add an access key or sign in, pick a location, connect.

It is tested on x86-64 with a self-contained `linux-musl-x64` publish of the Linux client app (`src/apps/Client/Client.Linux.Web`), which carries its VPN host, `VpnHoodClientVpnHost`, beside it. The router needs 512 MB of RAM: the app and its VPN host use about 280 MB while connected.

## Install

Build the app off the router, then copy the publish and this folder to it:

```sh
dotnet publish src/apps/Client/Client.Linux.Web -c Release -r linux-musl-x64 --self-contained -o publish
```

On the router:

```sh
apk add bash ip-full libstdcpp6 libopenssl3 kmod-tun icu78 icu-full-data78
sh ./install.sh /path/to/publish
vhopenwrt enable
```

Then open the address `vhopenwrt status` prints, such as `http://192.168.1.1:4700/` (VpnHood! CLIENT's port), in a browser on the LAN. Until a password is set, the page is open to anyone on the LAN, and it asks for one. Once it is set, a browser signs in once and stays signed in; a new password (Settings, Password) signs every browser out. `vhopenwrt reset-password` forgets a lost one, and the page asks for a new one.

The app needs ICU, about 37 MB with its data: without it, .NET runs with no culture data and the app refuses the languages it offers.

## What runs

- `/etc/init.d/VpnHoodClient`: procd runs the app's service, `VpnHoodClient daemon --remote-access --gateway`, and restarts it after a crash. Remote access is on from its start, on the router's LAN addresses, at the port the app's settings name (4700 for VpnHood! CLIENT).
- `vhclient`: the app's command line, as on every Linux install (`vhclient status`, `vhclient kill-switch until-disconnect`, `vhclient always-on on`, `vhclient connect`).
- `vhopenwrt enable`: sends the LAN through the tunnel, then enables and starts the service. `disable` stops it, lifts the kill switch's block and gives the LAN its ordinary internet back. `status` says both, with the page's address. `reset-password` forgets the page's password.

The app lives in `/opt/vpnhood-client/bin/app` and keeps its settings, profiles and password in `/opt/vpnhood-client/storage`. What changes all the time stays in memory, sparing the flash: the app's log and the VPN service's folder, whose state it writes every second, are links into `/var/run/vpnhood-client`. Turn on Always on (`vhclient always-on on`, or in the app's settings) for the router to connect by itself after a restart.

## The gateway

While enabled, the firewall forwards the LAN into the app's VPN adapter, `VpnHoodClient`, and the app's routes send the LAN's traffic there while it is connected, but for what its split tunneling leaves out. Whether the LAN reaches the internet while the VPN is not connected is the app's Kill Switch: off, it does, as without the VPN; until disconnect, nothing leaves but through the tunnel from a connect until a person disconnects, through a crash and a reboot; lockdown, never. The kill switch holds the traffic the router forwards and the LAN resolver's lookups, never the router's own, which serves the LAN and keeps its clock, nor what the LAN sends the router: while the LAN is held, its devices still get their addresses and reach the app's page, LuCI and SSH, so the page turns the kill switch off. With the service stopped, LuCI's System, Startup starts it again. With the service stopped, `vhclient kill-switch off` lifts a block that is left.

LAN DNS stays on dnsmasq, whose upstream follows the tunnel: the VPN's DNS while connected, the WAN's resolvers otherwise. The router's own lookups, such as `apk`'s, ask the same servers directly rather than through dnsmasq, so they work while the kill switch holds the LAN.

The gateway requires firewall flow offloading to be disabled, as an offloaded flow goes around the kill switch, and dnsmasq to take its upstream servers from its resolv-file alone (no `noresolv`, no servers of its own but a domain's). Only the `lan` zone is sent through the tunnel; while the kill switch blocks, other zones, such as a guest network, are held too. A firmware upgrade removes `/opt`; install again after it. [OpenWrt firewall documentation](https://openwrt.org/docs/guide-user/firewall/firewall_configuration) · [OpenWrt procd documentation](https://openwrt.org/docs/guide-developer/procd-init-scripts)

The WAN zone's default input policy keeps the page off the WAN.
