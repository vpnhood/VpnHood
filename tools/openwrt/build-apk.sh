#!/bin/sh
set -eu

fail() {
	printf '%s\n' "$*" >&2
	exit 1
}

# publish-info: the app's publish.json, which names its feed for vhupdate and the app's notice; with none, as in a
# local build, the package has no updates
[ "$#" = 5 ] || [ "$#" = 6 ] ||
	fail 'Usage: build-apk.sh client|connect|server arch version publish-dir output-dir [publish-info]'
product=$1
arch=$2
version=$3
publish=$4
output=$5
publish_info=${6:-}
here=$(dirname "$(readlink -f "$0")")

# A dependency added in a later release fails its upgrade where apk's index is gone, as after every restart, since it
# lives in memory: an upgrade is an apk add of the package's file, which resolves from the index alone. So vhupdate
# installs curl at its first need instead.
depends='bash ip-full kmod-tun libstdcpp6 libopenssl3 icu78 icu-full-data78'
case "$product" in
	client) assembly=VpnHoodClient; launcher=vhclient; conflict=vpnhood-connect ;;
	connect) assembly=VpnHoodConnect; launcher=vhconnect; conflict=vpnhood-client ;;
	server) assembly=VpnHoodServer; launcher=vhserver ;;
	*) fail "Unsupported product: $product" ;;
esac
package=vpnhood-$product
case "$arch" in
	x86_64) machine=62; musl_arch=x86_64 ;;
	aarch64_generic|aarch64_cortex-a53|aarch64_cortex-a72|aarch64_cortex-a76) machine=183; musl_arch=aarch64 ;;
	*) fail "Unsupported OpenWrt architecture: $arch" ;;
esac

is_elf_for_machine() {
	[ -f "$1" ] &&
		[ "$(od -An -t x1 -N 6 "$1" | tr -d ' \n')" = 7f454c460201 ] &&
		[ "$(od -An -t u1 -j 18 -N 2 "$1" | xargs)" = "$machine 0" ]
}

check_executable() {
	if ! is_elf_for_machine "$1" || ! grep -aqF "/lib/ld-musl-$musl_arch.so.1" "$1"; then
		fail "Expected a $musl_arch musl executable: $1"
	fi
}

check_executable "$publish/$assembly"
# MsQuic, for QUIC, which the publish takes from the VpnHood.Net.Quic.MsQuic.LinuxNative package: without it the app
# would run on TCP alone, and nothing would say so
is_elf_for_machine "$publish/libmsquic.so.2" && grep -aqF "libc.musl-$musl_arch.so.1" "$publish/libmsquic.so.2" &&
	grep -aqF MsQuicOpenVersion "$publish/libmsquic.so.2" ||
	fail "Expected the $musl_arch musl MsQuic: $publish/libmsquic.so.2"
if [ "$product" != server ]; then
	check_executable "$publish/${assembly}VpnHost"
	[ -s "$publish/assets/web-root.zip" ] || fail 'The publish has no browser UI (assets/web-root.zip).'
	depends="$depends firewall4 !$conflict"
fi

stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
root=$stage/root
app=$root/opt/$package/bin/app
mkdir -p "$app" "$output"
cp -R -- "$publish/." "$app/"
chmod 0755 "$app/$assembly"
if [ "$product" = server ]; then
	cp -R -- "$here/server-root/." "$root/"
	# the gateway's updater and uninstaller, with the server's names; the updater sees by them that there is no VPN of
	# its own to wait for
	for tool in vhupdate vhuninstall; do
		sed 's/VpnHoodClient/VpnHoodServer/g; s/vpnhood-client/vpnhood-server/g' \
			"$here/root/opt/vpnhood-client/$tool" > "$root/opt/$package/$tool"
	done
else
	cp -R -- "$here/root/." "$root/"
	chmod 0755 "$app/${assembly}VpnHost"
	if [ "$product" = connect ]; then
		mv "$root/etc/init.d/VpnHoodClient" "$root/etc/init.d/$assembly"
		mv "$root/usr/sbin/vhclient" "$root/usr/sbin/vhconnect"
		mv "$root/usr/lib/vpnhood-client" "$root/usr/lib/$package"
		mv "$root/opt/vpnhood-client/kill-switch-off" "$root/opt/vpnhood-client/vhupdate" \
			"$root/opt/vpnhood-client/vhuninstall" "$root/opt/$package/"
		rmdir "$root/opt/vpnhood-client"
		for event in iface net; do
			mv "$root/etc/hotplug.d/$event/90-vpnhood-client" "$root/etc/hotplug.d/$event/90-$package"
		done
		find "$root/etc" "$root/usr" -type f -exec sed -i \
			's/VpnHoodClient/VpnHoodConnect/g; s/vpnhood-client/vpnhood-connect/g; s/vhclient/vhconnect/g' {} +
		sed -i 's/vhclient/vhconnect/g' "$root/opt/$package/kill-switch-off"
		sed -i 's/VpnHoodClient/VpnHoodConnect/g; s/vpnhood-client/vpnhood-connect/g' \
			"$root/opt/$package/vhupdate" "$root/opt/$package/vhuninstall"
	fi
	chmod 0755 "$root/opt/$package/kill-switch-off" \
		"$root/usr/lib/$package/resolvconf" "$root/usr/lib/$package/vpnhood-gateway"
fi
chmod 0755 "$root/opt/$package/vhupdate" "$root/opt/$package/vhuninstall"
if [ -n "$publish_info" ]; then
	cp -- "$publish_info" "$root/opt/$package/publish.json"
	chmod 0644 "$root/opt/$package/publish.json"
fi
find "$root/etc" "$root/usr" -type f -exec chmod 0755 {} +

for hook in before-replace after-replace before-remove after-install; do
	sed -e "s/@ASSEMBLY@/$assembly/g" -e "s/@PACKAGE@/$package/g" -e "s/@LAUNCHER@/$launcher/g" \
		"$here/apk-hooks/$hook" > "$stage/$hook"
done
# a gateway's fresh install turns the gateway on (after-install); a server's waits to be started, as after an upgrade
install_hook=after-install
[ "$product" != server ] || install_hook=after-replace

# OpenWrt 25.12 uses apk-tools 3.0.5. Its package format differs from Alpine's older APK v2.
apk mkpkg --compat 3.0.5 --files "$root" --output "$output/$assembly-openwrt-$arch.apk" \
	--info "name:$package" --info "version:$version" --info "arch:$arch" \
	--info "description:VpnHood $product for OpenWrt" --info "depends:$depends" \
	--script "pre-install:$stage/before-replace" --script "post-install:$stage/$install_hook" \
	--script "pre-upgrade:$stage/before-replace" --script "post-upgrade:$stage/after-replace" \
	--script "pre-deinstall:$stage/before-remove"
