#!/bin/bash
# The uninstaller, which the installer places beside the launcher as vhuninstall, or by the app's own name for it
# (VhAppUninstallerName), which it says in its usage: the server's and the
# desktop client's alike, since it removes only what it finds. The storage - settings, profiles,
# certificates - stays for a later install unless -purge, as apt's remove keeps what its purge deletes.
# One group, which bash reads whole before it runs any of it: this file is deleted on the way.
{
productName="$(productNameParam)";
assemblyName="$(assemblyNameParam)";
launcher="$(launcherNameParam)";
uninstallerName="$(uninstallerNameParam)";

# The install's folder is this script's own: the installer may have been given another than /opt's.
destinationPath="$(dirname "$(readlink -f "$0")")";

function show_help() {
	echo "Usage: $destinationPath/$uninstallerName [options]";
	echo "  -purge                delete the settings and data in $destinationPath/storage too";
	echo "  -h, -help             this";
	echo "Options take one dash or two: -purge or --purge.";
}

purge="";
for arg in "$@"; do
	# An option takes two dashes too, as the GNU tools' long options do
	if [ "${arg:0:2}" = "--" ]; then
		arg="${arg:1}";
	fi

	if [ "$arg" = "-purge" ]; then
		purge="y";
	elif [ "$arg" = "-help" ] || [ "$arg" = "-h" ]; then
		show_help;
		exit 0;
	else
		echo "Unknown argument! argument: $arg (-help lists the options)";
		exit 1;
	fi
done

if [ "$(id -u)" != "0" ]; then
	echo "This uninstaller must run as root. Try:";
	echo "  sudo \"$destinationPath/$uninstallerName\" $*";
	exit 1;
fi

# The installer's lock: an install running now, the updater's say, would write back part of what this
# removes, so this waits for it, as an install started meanwhile waits for this.
if command -v flock >/dev/null 2>&1; then
	exec 9>>"/run/$assemblyName-install.lock";
	if ! flock -n 9; then
		echo "Another install or uninstall of $productName is running. Waiting for it to finish...";
		flock 9;
	fi
fi

# Nothing is deleted but an install's folder, which has its publish.json
if [ "$destinationPath" = "/" ] || [ ! -f "$destinationPath/publish.json" ]; then
	echo "Not an install of $productName: $destinationPath";
	exit 1;
fi

echo "Uninstalling $productName...";

# The services first, while the launcher their stop runs is still there; the updater's timer before it, which would
# start it again
for unit in "$assemblyName.service" "${assemblyName}Updater.timer" "${assemblyName}Updater.service"; do
	if [ -f "/etc/systemd/system/$unit" ]; then
		systemctl disable --now "$unit" >/dev/null 2>&1;
		rm -f "/etc/systemd/system/$unit";
	fi
done
systemctl daemon-reload;
systemctl reset-failed "$assemblyName.service" "${assemblyName}Updater.service" >/dev/null 2>&1;

# What still runs from the install - a server started by hand, a client's open windows - ends by
# SIGTERM, on which the server removes its tun and NAT rules as on its stop command
function running_pids() {
	local proc;
	for proc in /proc/[0-9]*; do
		if [[ $(readlink "$proc/exe" 2>/dev/null) == "$destinationPath/bin/"* ]]; then
			echo "${proc#/proc/}";
		fi
	done
}
pids=$(running_pids);
if [ -n "$pids" ]; then
	echo "Stopping what still runs from $destinationPath...";
	# shellcheck disable=SC2086
	kill -TERM $pids 2>/dev/null;
	for _ in $(seq 1 20); do
		pids=$(running_pids);
		[ -z "$pids" ] && break;
		sleep 0.5;
	done
	# shellcheck disable=SC2086
	[ -n "$pids" ] && kill -KILL $pids 2>/dev/null;
fi
rm -rf "/run/$assemblyName";

# The client's kill switch block, which outlives the app's stop by design (a crash's, a reboot's), goes with the app:
# by its way out, which needs neither the service nor the app, so a broken install's uninstall lifts it too; after
# the service, which could put it back.
if [ -x "$destinationPath/kill-switch-off" ]; then
	"$destinationPath/kill-switch-off";
fi

# The client's command on the PATH, only while it is this install's
if [ "$(readlink -f "/usr/local/bin/$launcher")" = "$destinationPath/$launcher" ]; then
	rm -f "/usr/local/bin/$launcher";
fi

# The client's menu entry and its icon, at every size
desktopEntry="/usr/share/applications/$assemblyName.desktop";
if [ -f "$desktopEntry" ]; then
	rm -f "$desktopEntry" /usr/share/icons/hicolor/*/apps/"$assemblyName.png";
	update-desktop-database /usr/share/applications >/dev/null 2>&1;
	if command -v gtk-update-icon-cache >/dev/null 2>&1; then
		gtk-update-icon-cache -f -t /usr/share/icons/hicolor >/dev/null 2>&1;
	fi
fi

# The client's tray entry at sign-in
rm -f "/etc/xdg/autostart/$assemblyName.desktop";

if [ "$purge" = "y" ]; then
	rm -rf "$destinationPath";
else
	find "$destinationPath" -mindepth 1 -maxdepth 1 ! -name storage -exec rm -rf {} +;
	rmdir "$destinationPath" 2>/dev/null;
fi

echo "$productName has been uninstalled.";
if [ -d "$destinationPath/storage" ]; then
	echo "  Its settings and data are kept for a later install: $destinationPath/storage";
	echo "  To remove them too: sudo rm -rf \"$destinationPath\"";
fi

# The operating system's updates the server's installer set up (-osupdate) stay, -purge or not: the person
# chose them for the machine, not for the app. The names are install-os-updates.sh's.
osUpdatesFiles=();
for file in "/etc/apt/apt.conf.d/90$assemblyName-os-updates" \
	"/etc/systemd/system/apt-daily-upgrade.timer.d/90-$assemblyName-os-updates.conf" \
	"/etc/dnf/$assemblyName-os-updates.conf" "/etc/systemd/system/${assemblyName}OsUpdates.service" \
	"/etc/systemd/system/${assemblyName}OsUpdates.timer"; do
	if [ -f "$file" ]; then
		osUpdatesFiles+=("\"$file\"");
	fi
done
if [ ${#osUpdatesFiles[@]} -gt 0 ]; then
	echo "  The operating system updates it set up stay on: security fixes every night, and a restart when";
	echo "  one needs it. To stop them:";
	if [ -f "/etc/systemd/system/${assemblyName}OsUpdates.timer" ]; then
		echo "    sudo systemctl disable --now ${assemblyName}OsUpdates.timer";
	fi
	echo "    sudo rm -f ${osUpdatesFiles[*]}";
	echo "    sudo systemctl daemon-reload";
fi
exit 0;
} # the group opened at the top
