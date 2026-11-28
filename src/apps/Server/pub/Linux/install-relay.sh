#!/bin/bash
# VpnHood! relay: a machine on the users' side of a firewall passes one port, TCP and UDP, on to a VpnHood server.
# The kernel forwards (iptables DNAT and MASQUERADE); a systemd service sets the rules at every boot. The server's
# release carries it as <app>-linux-relay.sh:
#   <app>-linux-relay.sh -server <address> [-port <n>] [-serverPort <n>]
# It installs the vhrelay command, which is this same script: vhrelay status|enable|disable|install|uninstall. The
# service runs vhrelay rules-up and rules-down, which only it uses.
# One group, which bash reads whole before it runs any of it: a download cut short runs nothing.
{
function init_names() {
	serviceName="vpnhood-relay";
	unitFile="/etc/systemd/system/$serviceName.service";
	commandFile="/usr/local/bin/vhrelay";
	# every relay rule carries this comment, so the relay finds and removes its own rules whatever their settings,
	# and never another program's
	ruleTag="vpnhood-relay";
	ruleCount=6;
}

function show_help() {
	echo "Usage: vhrelay install -server <address> [-port <n>] [-serverPort <n>]";
	echo "       vhrelay status|enable|disable|uninstall";
	echo "  install               set up the relay, or change it: it starts now and at every boot";
	echo "    -server <address>   the VpnHood server's IPv4 address, or a name that has one";
	echo "    -port <n>           the port the relay takes, TCP and UDP; 443 if not given";
	echo "    -serverPort <n>     the server's port; the relay's port if not given";
	echo "  status                what the relay passes on, and whether it runs";
	echo "  enable, disable       start and stop it, now and at boot; its settings are kept";
	echo "  uninstall             remove the relay, its rules and this command";
	echo "Options take one dash or two: -server or --server. Run as root (sudo).";
}

function fail() {
	echo "Error: $1" >&2;
	exit 1;
}

function require_root() {
	[ "$(id -u)" = "0" ] || fail "run it as root, with sudo.";
}

function is_port() {
	[[ "$1" =~ ^[0-9]{1,5}$ ]] && [ "$((10#$1))" -ge 1 ] && [ "$((10#$1))" -le 65535 ];
}

function is_ipv4() {
	local IFS=.;
	local -a parts;
	[[ "$1" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || return 1;
	read -ra parts <<< "$1";
	for part in "${parts[@]}"; do
		[ "$((10#$part))" -le 255 ] || return 1;
	done
}

# a setting of the installed relay, from its service file
function unit_value() {
	sed -n "s/^Environment=$1=//p" "$unitFile" 2>/dev/null | head -n 1;
}

# firewalld keeps its own tables, whose forwarding rules the relay's rules can't open; checked at every start too,
# as it may come after the install
function refuse_firewalld() {
	if systemctl is-active --quiet firewalld 2>/dev/null; then
		fail "firewalld is running here, and the relay does not work with it yet.";
	fi
}

# a package from the system's packages: apt's name, then dnf's
function install_package() {
	if command -v apt-get >/dev/null; then
		DEBIAN_FRONTEND=noninteractive apt-get install -y -q "$1" >/dev/null 2>&1 ||
			{ apt-get update -q >/dev/null 2>&1 && DEBIAN_FRONTEND=noninteractive apt-get install -y -q "$1" >/dev/null 2>&1; };
	elif command -v dnf >/dev/null; then
		dnf install -y -q "$2" >/dev/null 2>&1;
	fi
}

# iptables, which Debian has none of until it is installed; conntrack, which lets a stop end the open connections
# too, where without it they go on until they end by themselves
function ensure_tools() {
	if ! command -v iptables >/dev/null; then
		echo "Installing iptables...";
		install_package iptables iptables-nft;
		command -v iptables >/dev/null || fail "iptables could not be installed. Install it, then run this again.";
	fi
	if ! command -v conntrack >/dev/null; then
		install_package conntrack conntrack-tools;
	fi
}

# the relay's rules, each as "<table> <its iptables -S line>"
function relay_rules() {
	local chain;
	for chain in nat:PREROUTING nat:POSTROUTING filter:FORWARD; do
		iptables -w -t "${chain%%:*}" -S "${chain##*:}" 2>/dev/null |
			grep -E -- "--comment \"?$ruleTag\"?( |$)" | sed "s/^/${chain%%:*} /";
	done
}

function relay_rule_count() {
	relay_rules | grep -c .;
}

# The open connections of the installed relay's settings: a stop ends them, so a turned-off relay passes nothing
# on and a changed one leaves none on the old server. Without conntrack they end by themselves.
function end_connections() {
	local server port serverPort proto;
	command -v conntrack >/dev/null || return 0;
	server=$(unit_value SERVER);
	port=$(unit_value PORT);
	serverPort=$(unit_value SERVER_PORT);
	if [ -z "$server" ] || [ -z "$port" ] || [ -z "$serverPort" ]; then
		return 0;
	fi
	for proto in tcp udp; do
		conntrack -D -p "$proto" --orig-port-dst "$port" --reply-src "$server" --reply-port-src "$serverPort" >/dev/null 2>&1;
	done
	return 0;
}

# removes every relay rule, by its tag, and ends the relay's open connections; fails if a rule stays
function rules_down() {
	local table line failed=0;
	local -a args;
	while read -r table line; do
		[ -n "$line" ] || continue;
		read -ra args <<< "${line/#-A /-D }";
		iptables -w -t "$table" "${args[@]}" || failed=1;
	done < <(relay_rules);
	end_connections;
	return "$failed";
}

# The rules, for TCP and UDP, from the service file's settings, once each: what is sent to this machine itself on the
# port goes on to the server (only to the machine itself, so a relay that is also its users' router leaves their
# other traffic alone); the server's answers to those connections come back through the relay (MASQUERADE); and
# those connections alone pass FORWARD where Docker or ufw drop forwarded traffic. A rule that can't be set takes
# the others away again, so a failed start leaves none.
function rules_up() {
	local server port serverPort proto;
	require_root;
	server=$(unit_value SERVER);
	port=$(unit_value PORT);
	serverPort=$(unit_value SERVER_PORT);
	if [ -z "$server" ] || [ -z "$port" ] || [ -z "$serverPort" ]; then
		fail "the relay's settings are missing from $unitFile.";
	fi
	refuse_firewalld;
	rules_down || fail "the relay's old rules could not be removed.";
	sysctl -qw net.ipv4.ip_forward=1 || fail "forwarding could not be turned on.";
	for proto in tcp udp; do
		if ! { iptables -w -t nat -A PREROUTING -m addrtype --dst-type LOCAL -p "$proto" --dport "$port" \
				-m comment --comment "$ruleTag" -j DNAT --to-destination "$server:$serverPort" &&
			iptables -w -t nat -A POSTROUTING -p "$proto" -d "$server" --dport "$serverPort" \
				-m conntrack --ctstate DNAT --ctorigdstport "$port" -m comment --comment "$ruleTag" -j MASQUERADE &&
			iptables -w -I FORWARD -p "$proto" -m conntrack --ctstate DNAT --ctorigdstport "$port" \
				--ctreplsrc "$server" --ctreplsrcport "$serverPort" -m comment --comment "$ruleTag" -j ACCEPT; }; then
			rules_down;
			fail "the relay's rules could not be set.";
		fi
	done
}

# The service runs the installed command: rules-up at start, rules-down after a stop and after a start that failed
# (ExecStopPost, unlike ExecStop, runs then too). Its settings are the relay's own record.
function write_unit() {
	cat > "$unitFile" <<EOF
[Unit]
Description=VpnHood! relay: port $port, TCP and UDP, on to $server:$serverPort
After=network.target ufw.service docker.service

[Service]
Type=oneshot
RemainAfterExit=yes
Environment=SERVER=$server
Environment=PORT=$port
Environment=SERVER_PORT=$serverPort
ExecStart=$commandFile rules-up
ExecStopPost=$commandFile rules-down

[Install]
WantedBy=multi-user.target
EOF
}

# The command, as this same script: its functions and the call to main, in one group that bash reads whole before it
# runs any of it, and written beside the old one and moved over it: vhrelay install replaces the very file it runs
# from, which bash reads as it goes.
function write_command() {
	{
		echo "#!/bin/bash";
		echo "# VpnHood! relay. Written by its installer, <app>-linux-relay.sh; vhrelay -help lists the commands.";
		echo "{";
		declare -f;
		echo 'main "$@";';
		echo 'exit;';
		echo "}";
	} > "$commandFile.new" && chmod 755 "$commandFile.new" && mv -f "$commandFile.new" "$commandFile";
}

function install_relay() {
	local address listeners forwarded;
	require_root;
	[ -d /run/systemd/system ] || fail "the relay needs systemd, which is not running here.";
	[ -n "$server" ] || fail "say which server: -server <address> (-help lists the options).";
	port="${port:-443}";
	serverPort="${serverPort:-$port}";
	is_port "$port" || fail "the port is not a number from 1 to 65535: $port";
	is_port "$serverPort" || fail "the server's port is not a number from 1 to 65535: $serverPort";
	port=$((10#$port));
	serverPort=$((10#$serverPort));

	# a name goes in as its address, which the rules need; a later change of the name's address needs a new install
	if ! is_ipv4 "$server"; then
		address=$(getent ahostsv4 "$server" 2>/dev/null | awk 'NR == 1 { print $1 }');
		[ -n "$address" ] || fail "$server is neither an IPv4 address nor a name that has one.";
		echo "$server is $address: the relay uses that address. If the name moves to another one, run this again.";
		server="$address";
	fi

	refuse_firewalld;
	ensure_tools;
	iptables -w -t nat -S >/dev/null 2>&1 || fail "iptables cannot change this machine's rules (in a container, it needs NET_ADMIN).";

	# The port must be the relay's alone: a program that listens on it would lose what comes to it from other
	# machines, and another program's forwarding rule for it (Docker's, for a published port) would come first.
	# Checked before the old relay stops, so a refused change leaves it running; its own rules are no conflict.
	if command -v ss >/dev/null; then
		listeners=$( { ss -Hlntp "sport = :$port"; ss -Hlnup "sport = :$port"; } 2>/dev/null | awk '{ print $NF }' | sort -u | tr '\n' ' ');
		if [ -n "$listeners" ]; then
			fail "port $port is in use on this machine ($listeners). Free it, or give the relay another port with -port.";
		fi
	fi
	forwarded=$(iptables -w -t nat -S 2>/dev/null | grep -E -- "-j (DNAT|REDIRECT)" |
		grep -v -E -- "--comment \"?$ruleTag\"?( |$)" | grep -E -- "--dports? ([0-9]+[,:])*$port([,: ]|$)");
	if [ -n "$forwarded" ]; then
		fail "port $port is already forwarded on this machine, by another program's rule (Docker's, for a published port):
$forwarded
Free it, or give the relay another port with -port.";
	fi

	# the server answers on its port, TCP: a warning only, as some relays reach it only once they are set up
	if command -v timeout >/dev/null && ! timeout 5 bash -c "exec 3<>/dev/tcp/$server/$serverPort" 2>/dev/null; then
		echo "Warning: $server did not answer on TCP port $serverPort from here. The relay is set up anyway.";
	fi

	# the old relay goes first, its connections with it, so a change leaves nothing on the old settings
	if [ -f "$unitFile" ]; then
		systemctl stop "$serviceName" >/dev/null 2>&1;
		rules_down || fail "the old relay's rules could not be removed. Nothing was changed.";
	fi

	write_command || fail "$commandFile could not be written.";
	write_unit || fail "$unitFile could not be written.";
	systemctl daemon-reload || fail "systemd could not read $unitFile.";
	systemctl enable "$serviceName" >/dev/null 2>&1 || fail "the relay could not be set to start at boot.";
	systemctl restart "$serviceName" >/dev/null 2>&1 ||
		fail "the relay did not start: journalctl -u $serviceName says why.";
	echo "The relay is on: port $port, TCP and UDP, goes on to $server:$serverPort, now and after every restart.";
	echo "Give your users this machine's address and port $port. sudo vhrelay status shows the relay; -help, the rest.";
}

function relay_status() {
	local state boot count forward;
	[ -f "$unitFile" ] || { echo "No relay is installed here."; return; };
	state=$(systemctl is-active "$serviceName" 2>/dev/null);
	boot=$(systemctl is-enabled "$serviceName" 2>/dev/null);
	echo "Relay: port $(unit_value PORT), TCP and UDP, on to $(unit_value SERVER):$(unit_value SERVER_PORT)";
	if [ "$boot" = "enabled" ]; then boot="starts at boot"; else boot="does not start at boot"; fi
	echo "Service: $state, $boot";
	[ "$state" = "failed" ] && echo "         journalctl -u $serviceName says why.";
	# the rules only root can read
	if [ "$(id -u)" = "0" ]; then
		count=$(relay_rule_count);
		forward=$(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null);
		if [ "$count" = "$ruleCount" ] && [ "$forward" = "1" ]; then
			echo "Rules: in place";
		elif [ "$count" = "0" ] && [ "$state" != "active" ]; then
			echo "Rules: none, as the relay is off";
		else
			echo "Rules: $count of $ruleCount in place, forwarding $([ "$forward" = "1" ] && echo on || echo off). sudo vhrelay enable sets them again.";
		fi
	fi
}

# on, now and at boot; a relay that is on but has lost rules or forwarding gets them again
function enable_relay() {
	require_root;
	[ -f "$unitFile" ] || fail "no relay is installed here.";
	refuse_firewalld;
	systemctl enable "$serviceName" >/dev/null 2>&1 || fail "the relay could not be set to start at boot.";
	if systemctl is-active --quiet "$serviceName" && [ "$(relay_rule_count)" = "$ruleCount" ] &&
		[ "$(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = "1" ]; then
		echo "The relay is on, now and after every restart.";
		return;
	fi
	systemctl restart "$serviceName" >/dev/null 2>&1 || fail "the relay did not start: journalctl -u $serviceName says why.";
	echo "The relay is on, now and after every restart.";
}

function disable_relay() {
	require_root;
	[ -f "$unitFile" ] || fail "no relay is installed here.";
	systemctl disable --now "$serviceName" >/dev/null 2>&1;
	# what the service's stop left, by the relay's tag
	rules_down || fail "the relay is off, but some of its rules could not be removed: iptables -S lists them, with the comment $ruleTag.";
	systemctl is-enabled --quiet "$serviceName" 2>/dev/null && fail "the relay is off now, but could not be kept off after a restart.";
	echo "The relay is off, and stays off after a restart. sudo vhrelay enable turns it on again.";
	command -v conntrack >/dev/null || echo "Connections already open go on until they end by themselves.";
}

# Forwarding (net.ipv4.ip_forward) stays as it is: the relay never saved it, so the system's own setting comes back
# at the next restart, and another program may need it on until then.
function uninstall_relay() {
	local failed=0;
	require_root;
	if [ -f "$unitFile" ]; then
		systemctl disable --now "$serviceName" >/dev/null 2>&1;
	fi
	# what the service's stop left, by the relay's tag; while the service file still says which connections are its
	rules_down || failed=1;
	rm -f "$unitFile" || failed=1;
	systemctl daemon-reload >/dev/null 2>&1;
	rm -f "$commandFile" || failed=1;
	[ "$failed" = "0" ] || fail "the relay could not be removed whole: iptables -S lists its rules, with the comment $ruleTag.";
	echo "The relay is removed, with its rules and the vhrelay command.";
}

function main() {
	local action="" arg lastArg="";
	init_names;
	server=""; port=""; serverPort="";
	case "$1" in
		install|status|enable|disable|uninstall|rules-up|rules-down) action="$1"; shift;;
	esac

	for arg; do
		# an option takes two dashes too, as the GNU tools' long options do; a value is left as it is
		if [ -z "$lastArg" ] && [ "${arg:0:2}" = "--" ]; then
			arg="${arg:1}";
		fi
		if [ -n "$lastArg" ]; then
			case "$lastArg" in
				-server) server="$arg";;
				-port) port="$arg";;
				-serverPort) serverPort="$arg";;
			esac
			lastArg="";
		elif [ "$arg" = "-h" ] || [ "$arg" = "-help" ]; then
			show_help;
			exit 0;
		elif [[ "$arg" =~ ^-(server|port|serverPort)$ ]]; then
			lastArg="$arg";
		else
			echo "Unknown argument: $arg (-help lists the options)" >&2;
			exit 1;
		fi
	done
	[ -z "$lastArg" ] || fail "$lastArg needs a value.";

	# options alone install, as the release's script is run; nothing at all shows the relay
	if [ -z "$action" ]; then
		if [ -n "$server$port$serverPort" ]; then action="install"; else action="status"; fi
	fi
	if [ "$action" != "install" ] && [ -n "$server$port$serverPort" ]; then
		fail "$action takes no options.";
	fi

	case "$action" in
		install) install_relay;;
		status) relay_status;;
		enable) enable_relay;;
		disable) disable_relay;;
		uninstall) uninstall_relay;;
		rules-up) rules_up;;
		rules-down) require_root; rules_down || fail "some of the relay's rules could not be removed.";;
	esac
}

main "$@";
exit;
}
