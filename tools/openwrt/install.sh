#!/bin/sh
set -eu

fail() {
	printf '%s\n' "$*" >&2
	exit 1
}

[ "$(id -u)" = 0 ] || fail 'Run the installer as root.'
here=$(dirname "$(readlink -f "$0")")
publish=${1:?Supply the directory of a self-contained linux-musl publish of the Linux client app.}
[ -f "$publish/VpnHoodClient" ] && [ -f "$publish/VpnHoodClientVpnHost" ] ||
	fail 'The publish does not contain VpnHoodClient and its VPN host, VpnHoodClientVpnHost.'

# The new app is copied in beside the old one first, so a copy that fails leaves the router as it was.
app=/opt/vpnhood-client/bin/app
rm -rf -- "$app.new"
mkdir -p "$app.new"
cp -R -- "$publish/." "$app.new/"
chmod 0755 "$app.new/VpnHoodClient" "$app.new/VpnHoodClientVpnHost"

# A running service is stopped for its files to be replaced and started again after; a kill switch that blocks keeps
# the LAN off the internet meanwhile.
service=/etc/init.d/VpnHoodClient
was_running=0
if [ -x "$service" ] && "$service" running; then
	"$service" stop
	was_running=1
	# procd's stop returns before the app's own, which disconnects first
	waited=0
	while "$service" running; do
		[ "$waited" -lt 20 ] || fail 'The service did not stop.'
		sleep 1
		waited=$((waited + 1))
	done
fi

rm -rf -- "$app.old"
if [ -d "$app" ]; then mv -- "$app" "$app.old"; fi
mv -- "$app.new" "$app"
rm -rf -- "$app.old"
cp -R -- "$here/root/." /
chmod 0755 "$service" /usr/sbin/vhclient /usr/lib/vpnhood-client/vpnhood-gateway \
	/usr/lib/vpnhood-client/resolvconf /opt/vpnhood-client/kill-switch-off
rm -f /usr/sbin/vhopenwrt # an older install's command, now vhclient gateway

if [ "$was_running" = 1 ]; then
	"$service" start
fi
