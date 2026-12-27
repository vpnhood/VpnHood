# v9.1.910

* Fix: On a Linux machine with neither iptables nor nftables, as some hosting companies' images come, the installer adds iptables, so the server's VPN adapter starts. Before, the server ran without it, by TCP forwarding alone, and VpnHood! MANAGER showed only "The OS tracks no connections here" under OS Errors. A server already installed is fixed by its next update #linux

# v9.1.908

* Update: The server counts its users' traffic with what the network adds to carry it: the encryption, the packet headers and the machine's own small traffic, as hosting companies and mobile carriers count it. It adds a fixed 12%, so your reports come close to your hosting company's own count, and an access key's traffic limit is used up that much sooner. Until all servers of a farm have this version, the others count without it

# v9.1.902

* Security: On Linux, QUIC has Microsoft's latest fixes, among them one that let anyone who reached the QUIC port run code on the server (CVE-2026-135352) #linux
* Feature: `BlockBitTorrent` in a server's NetFilter, off by default, refuses its users' BitTorrent on any port, as it can get a server's IP address reported for copyright. It knows it by how its messages begin and reads no domain or URL. It stops most of it, not all: some encrypted connections, for example, may still get through. While it sees a user running a torrent app, and for 10 minutes after, it also refuses that user's new TCP connections to ports from 1024 up that look encrypted from their first byte, as encrypted torrent connections do, so some proxies, other VPNs and cryptocurrency nodes may not connect meanwhile; apps that use TLS are not affected
* Update: The speed test page leads with its result: a live figure while it runs, then its verdict and the three measures people ask about (latency, download and upload), with Copy result as its first button and every measure under Details
* Update: The speed test page waits for its Start test button, and its user picks how much data it may use: up to 50, 100 or 200 MB
* Update: The speed test page comes in 13 languages and opens in the browser's; the copied result stays in English
* Update: The speed test page switches between light and dark mode, starting in the device's, and has an icon in the browser's tab
* Fix: On a healthy connection to a far server, the speed test no longer warns about its speed
* Fix: The speed test no longer reads the upload on 4 connections far too low when one of them ends late

# v9.1.897

* Feature: A speed test, on once `SpeedTestKey` is set: `https://<server>/speedtest/<key>/` opens a page that measures the connection to the server without the VPN, and curl can use its `ping`, `download` and `upload`. A key takes 4 characters or more. While it is on, apps can run it too with their access key, to diagnose their connection. Without a key, the server answers as before
* Update: The random download, `/downloads/random`, is gone: the speed test's download replaces it, and a file named `random` or `random.*` in the downloads folder is now served as it is
* Security: The server runs on .NET 11.0.1, which fixes a flaw that let anyone who reached it keep its CPU busy with a crafted request (CVE-2026-128145)
* Feature: With TrackLocalPort on, the track log has a line for the connections the server passes out through its VPN adapter, with the session and the source port each left the server by, marked `Nat`, every one, as the kernel or Windows' NAT tells them. It marks where it watched (`NatWatch On`, `Off` and `Lost`). An abuse report's time and port now lead to the sessions that used that port, whichever way the connection went, where the log had only the connections the server opens itself. A server with TrackLocalPort on records the connections through its adapter from this version, so its track log grows several times over. A released virtual IP rests an hour before it goes to another session, so a line names the session that made its connection. On OpenWrt it needs the kmod-nf-conntrack-netlink package
* Feature: The track log and session log are written compressed, `track.log.gz` and `sessions.log.gz` and their archives, in about a tenth of the disk they took; read them with `zcat` or `zgrep`. They are written once a second, so a crash loses at most that second. NLog.config can make them plain text again: their targets' type back to `File`, without the `.gz`
* Update: The server's logs give their times in UTC, as abuse reports do, and their archives are named by UTC too, where both followed the server's time zone
* Fix: A configured download answers as Kestrel does: the file's first bytes go with the reply's head, and the connection stays open after it unless the request asks to close it, where every download closed it. A reader that stops reading is cut off as Kestrel cuts it off, under 240 bytes a second after 5 seconds, where it held the connection and the file, and the file is closed as soon as it is sent
* Fix: A block of an address range or a port, and the abuse limits, now reach the users already connected, and a connection open to a newly blocked address is closed. So do the UDP and QUIC switches where a session's TCP goes by forwarding; one that carries TCP as packets keeps both until it connects again, as packet mode carries everything. How a session's TCP travels, StartPadding, the UDP and ICMP workers' limits and timeouts, MaxPacketChannelCount, TcpIdleTimeout and the forwarding's buffer sizes still apply to new sessions only
* Fix: On a server with its own access manager, a client whose key expired or ran out of traffic is told so, where it read "Invalid SessionKey"
* Fix: The server's replies no longer carry its access manager's own data for a session, and turning the log anonymizer on no longer logs the server's addresses once more

# v9.1.893

* Feature: On OpenWrt, the server takes the QUIC protocol too, on a UDP port of its own: 443 where LuCI's HTTPS moved the server to 8443, else the next of 443, 8443 and 9443 that is free. Its first start writes it into its settings and its firewall rules open it while it runs; a server installed before keeps its settings, where `"QuicEndPoints": [ "0.0.0.0:443", "[::]:443" ]` turns it on #openwrt
* Update: On Linux, the server carries its own MsQuic for QUIC, so its installer no longer adds Microsoft's package source and MsQuic's package, nor the Docker image's build MsQuic's, and a server installed without root has MsQuic too, for a QUIC port it may take #linux
* Fix: On an OpenWrt router with IPv6 from its provider, the server's users now reach IPv6 sites; their IPv6 went nowhere, and sites with IPv6 alone failed. The server adds a route for its users while it runs and changes none of the router's settings #openwrt
* Fix: On Linux with IPv6 turned off in the kernel (ipv6.disable=1), the server no longer logs an error at each start for its VPN adapter's IPv6 address, which it cannot have there: it notes that the system has no IPv6 #linux
* Update: On OpenWrt, the server installs new versions each night at about 4 a.m. by the router's clock, where it checked twice a day at any hour, so its restart for an update falls in the night #openwrt

# v9.1.890

* Feature: On OpenWrt, `/opt/vpnhood-server/vhuninstall` removes the server, as on Linux: its settings and access keys stay for a later install unless you add `-purge`

# v9.1.887

* Feature: A package for OpenWrt 25.12 routers, x86-64 and ARM64 (`VpnHoodServer-openwrt-<architecture>.apk`): its first start takes port 443, or 8443 where the router's own web page holds 443, and while it runs the router's firewall lets the internet reach the ports it listens on, never one another program holds, and passes its users' traffic out to the internet. Its users reach the router's own network and the router itself, as at home, unless its settings' NetFilter has IncludeLocalNetwork set to false. It updates itself twice a day, unless `/opt/vpnhood-server/update.off` is there
* Feature: VpnHood! MANAGER installs the OpenWrt package as a managed server with one command its install dialog shows, on port 8443, which its access points name too
* Fix: A Linux VpnHoodServer reads its swap from the kernel's list, so on a machine whose swapon has no --show, as OpenWrt's, it no longer warns at every configure and reports its swap
* Feature: On a Linux machine without iptables, as an OpenWrt router, the server's VPN adapter translates its users' traffic with nftables, where it failed to start and its users' apps had to use Cloak Mode
* Feature: A relay for a server that a firewall blocks: on a Linux machine on the users' side of it, the release's `VpnHoodServer-linux-relay.sh -server <address>` passes the server's port, TCP and UDP, on to the server, now and after every restart, beside ufw and Docker. The users' apps connect to the relay instead, and `vhrelay status`, `enable`, `disable` and `uninstall` manage it
* Fix: On Linux, the installer runs only a whole download of itself, where a download cut short and tried again could run as two copies joined together; the install command it suggests stops when its download fails and says so, with the reason where curl is installed, where it could end with nothing done and no error, or with only "curl: command not found"
* Fix: A VpnHoodServer restarted with sessions under way holds them to its filters and settings, where those it recovered at its start had no filter for as long as they lasted: their users could reach the server's own loopback, its private networks and a cloud's instance metadata, and the session settings they took, such as TcpIdleTimeout, were the defaults
* Fix: A session the server let go while idle recovers at its next request after its access manager failed one recovery, or after someone's request with its ID and a wrong key, where the server dropped its record and the session ended
* Fix: A forwarded TCP connection that ended no longer counts against its session's MaxTcpChannelCount for up to half a minute, which refused a session of many short connections well under its limit
* Fix: A VpnHoodServer serves a download whose name its URL escapes, such as one with a space, where it found no such file, and names a file beyond ASCII in UTF-8 too, which every browser reads
* Update: TcpIdleTimeout of zero or less in a server's SessionOptions is no limit, where it closed each forwarded TCP connection at the next look
* Fix: TcpConnectTimeout, ChannelIdleTimeout and NetScanTimeout in a server's SessionOptions take a number of seconds, as its other times do, where one given so failed the whole configuration; a server's times take a number in quotes as seconds too, where "30" read as 30 days
* Fix: With LogAnonymizer off, a VpnHoodServer's log of its settings no longer shows its ServerSecret
* Fix: A Windows VpnHoodServer reads its memory and processors' use through the system's own calls, not its performance counters, so one whose counters are broken starts and reports both, where it stopped; a reading that fails is unknown, with one warning, where one failure made the memory unknown and the processors' use 0 and logged a warning at every status
* Fix: A Linux VpnHoodServer reports its memory in full, total and available, where it reported each 2.3% low
* Fix: `gen` refuses a negative -maxTraffic or -maxClient, where the key it made was refused at every connect

# v9.1.878

* Fix: A session goes on with the time it had when its access manager refuses the rewarded ad of an extension, where the server ended it while the app still showed it connected
* Fix: On Windows, a VpnHoodServer that keeps its access keys in files no longer refuses one of a key's connects made at the same moment, where Windows refused to save the key's usage while the file was held for a moment
* Feature: VpnHoodServer installs on Linux without root, for one user in their home folder, by its release's `VpnHoodServer-linux-noroot.sh`, and starts at boot and updates itself as an install by root does, through the user's own systemd services or, where those cannot run at boot, cron. Its apps always use Cloak Mode, as only root can make the server's VPN adapter, and it listens on a port above 1023, 8443 unless set
* Feature: The Linux installer can keep the machine patched: with `-osupdate`, or a yes to its new question, the operating system's own updater installs its security fixes every night and restarts the machine then when a fix needs it. It is off unless chosen, an update of the server leaves the machine's own setting alone, and uninstalling the server leaves the updates on and shows how to stop them
* Fix: A key made with `gen -maxTraffic` above 2,147 MB, such as the guide's 50000, gets that quota, where it wrapped round to a negative one and the key was refused at its first connect
* Fix: A VpnHoodServer serves files from its downloads folder alone, where a request could climb into a folder beside it whose name begins the same, such as downloads-private
* Fix: A self-hosted VpnHoodServer restarted with sessions under way keeps their keys' speed limits, where it ran them with none
* Fix: A VpnHoodServer with no VPN adapter refuses settings that turn off AllowTcpForwarding, with an error at its configuration, where its users' sessions connected and then had no way for TCP
* Update: MinCompletionPortThreads and MaxCompletionPortThreads in a server's settings are gone, as .NET has ignored both numbers since .NET 7; a settings file that has them still loads
* Fix: A Windows VpnHoodServer that cannot read its memory reports it as unknown, where it reported 0
* Update: With LogAnonymizer on, a VpnHoodServer's log of its settings hides its QUIC endpoints too, as it does its TCP and UDP ones
* Fix: With LogAnonymizer on, a VpnHoodServer's log hides the destination in a rare UDP forwarding error, where it showed its address
* Fix: A VpnHoodServer closes a forwarded TCP connection that passed nothing either way for an hour, where one whose destination never answered, or whose phone changed networks, stayed open as long as its session; TcpIdleTimeout in its SessionOptions sets the time
* Update: TcpTimeout in a server's SessionOptions is gone, as nothing read it; a settings file that has it still loads, and to keep a time set there, set TcpIdleTimeout
* Fix: Where a VpnHoodServer forwards UDP and pings through sockets of its own, as for an IP version its VPN adapter's NAT does not take, its net-scan protection holds for them: a destination it refused is checked again at the next packet, where that packet went through unchecked
* Fix: A VpnHoodServer that forwards pings through sockets of its own no longer closes their workers at each cleanup whatever their use, which lost the reply of a ping under way
* Update: In a VpnHoodServer's track log, a ping's line shows no source port (-), as a ping has no socket of its own, where it showed 0; a ping writes its line for a new destination alone, so with destination tracking off it writes none
* Update: Apps download no missing certificate of a server's chain, so a server behind a reverse proxy needs the proxy to send its certificate's full chain, as Cloudflare does; a key that carries the certificate's hash is taken whatever its chain. A VpnHoodServer sends its chain itself
* Update: With IncludeLocalNetwork off, a VpnHoodServer leaves only the private and link-local IPv6 networks, fc00::/7 and fe80::/10, out of its users' VPN, as it does for IPv4, where it left out every IPv6 address outside 2000::/3; the rest reaches the server, which blocks what is not public.
* Fix: On Linux, a VpnHoodServer that translates IPv6 no longer makes its host lose the IPv6 routes it has from router advertisements. Turning on IPv6 forwarding dropped those routes and stopped the host taking advertisements; the server now first sets `accept_ra` to 2 on each interface that takes them, which is one that does not forward yet and has it at 1
* Fix: A VpnHoodServer whose access manager stops in the middle of an answer gives that call up at its timeout and goes on, where it waited for ever, sent no more status, and stayed lost to the manager until a restart
* Fix: A VpnHoodServer on a poor link to its access manager no longer shows as lost for a moment each time one status goes unanswered: it gives a status up after 30 seconds, where it waited 100 and sent the next one too late
* Fix: On Linux, a busy VpnHoodServer no longer drops new connections, its users' and its own, once the system's list of tracked connections is full: the list holds 1,048,576, and a connection that sends nothing leaves it after 1 hour, where Linux kept one for 5 days. ConnectionTrackingMax and ConnectionTrackingTcpIdleTimeout change them
* Update: The server's settings have a group for what it sets on its OS, Os: TcpCongestionControl, SwapMemorySizeMb and AddListenerIpsToNetwork go there, beside the two new ones. A settings file or an access manager that names those three outside it still works. Setting 0 for the two new ones, or * for TcpCongestionControl, puts back the system's own value the server had changed, as a restart of the machine does, and a server without admin rights changes none of them. Setting TcpCongestionControl no longer changes the system's default packet queue, `net.core.default_qdisc`
* Fix: A server whose appsettings.json holds a ServerConfig section over its access manager's settings keeps the access manager's TcpCongestionControl where that section leaves it out, where it turned it to bbr
* Update: A server tells its access manager at each status the system settings of its Os group as it finds them, and why it left any of them: a setting the system does not support, a value that is not valid, no admin rights, or a failure
* Update: On Linux, VpnHoodServer keeps its NAT rules in chains of its own, named `vpnhood_nat_` and its adapter's name, in the nat and filter tables of `iptables` and `ip6tables`, and removes those alone when it stops, or when it starts again after a crash. It used to delete every rule with the same text as its own, a firewall's or an administrator's too. Rules a server before this version left after a crash stay until the next boot
* Fix: On Linux, a VpnHoodServer whose start is cut short and that starts again at once no longer gets a second copy of a NAT rule from the first start: its cleanup waits, up to 10 seconds, for that start's last command to end
* Fix: On Linux, VpnHoodServer turns on forwarding only for the IP versions it translates, and sends IPv6 out by the interface of the IPv6 default route, where it used the IPv4 route's for both
* Fix: On Windows, a VpnHoodServer whose adapter stops taking packets starts it again, where it stayed up and dropped every packet without a word
* Fix: VpnHoodServer no longer lets its users reach the addresses of its own machine and network that are not public: its loopback, where a program may listen for the machine alone, the carriers' shared space `100.64.0.0/10`, where some clouds keep an instance's metadata, multicast, and the reserved IPv4 networks. It blocked the private networks (`10.x`, `172.16.x`, `192.168.x`), the link-local one and the local IPv6 space, but not these. `IncludeLocalNetwork` opens all of them, as it opens the private networks; a DNS server at such an address needs it
* Update: An IPv4-mapped IPv6 entry in an IP range setting, such as `::ffff:10.0.0.0/104`, counts as the IPv4 addresses it carries, in every setting alike. In `ExcludeIpRanges` it did nothing before, so take `::ffff:0:0/96` out of it, which lists of IPv6 bogons hold: it is every IPv4 address now
* Fix: On Linux and Windows, the installer stops on a machine whose processor lacks SSE4.2 and POPCNT, such as a VPS on a basic virtual processor, and says so, instead of installing a server that cannot start; an installed server keeps running
* Fix: An HTTP request whose target holds a raw `#` gets a 400 and its connection closes, as Kestrel answers it since .NET 11.0.0

# v9.1.872

* Improve: VpnHoodServer logs a warning while advanced probe resistance is off, that is, while `MinClientProtocolVersion` is below 15. Protocol 14 and older are supported until April 2027, so update all apps and servers by then
* Improve: A new VpnHoodServer makes up its certificate's name in no fixed shape: of any length, on a host such as `cdn.`, under a common ending, so new servers' names no longer follow one pattern a network could match. A server already installed keeps its certificate.
* Fix: On Alpine and other Linux systems built on musl, the installer stops and says to run VpnHoodServer in Docker, where it said it had installed a server that cannot start
* Fix: On Linux, the installer for the wrong CPU stops and says which one to download, instead of installing a server that cannot start
* Fix: On Windows 10 and 11, running the installer again stops VpnHoodServer by its stop command, instead of ending it by force and printing a warning
* Improve: The install commands work without wget, as on Arch and the base systems of Fedora and its family: they download with curl, and the Linux installer adds wget

# v9.1.866

* Fix: Online games that send large packets, such as Counter-Strike 2 and Dota 2 on Steam, work through VpnHoodServer; it dropped every packet over 1280 bytes. The apps need their next release for it; older apps work as before
* Improve: VpnHoodServer sends its status to its access manager over IPv4 and IPv6 in turn, so the manager sees when either of the server's addresses changes, as a home connection's often does

# v9.1.864

* Update: VpnHoodServer runs on .NET 11, which needs an x64 processor with SSE4.2 and POPCNT (x86-64-v2), as every x64 processor of the last ten years has. Some VPS providers hide them behind a basic virtual processor, which Linux names "Common KVM processor"; there the server stops as soon as it starts, with "The current CPU is missing one or more of the following instruction sets". `grep -qw sse4_2 /proc/cpuinfo && grep -qw popcnt /proc/cpuinfo && echo Supported || echo "Not supported"` checks a machine; on "Not supported", ask the provider to set the CPU type to `host` or `x86-64-v2`. ARM64 is not affected.
* Feature: VpnHoodServer blocks its users' TCP to port 25 by default, so one user's spam no longer gets the server's IP reported and its mail port cut by the host; mail apps send on 587 or 465 and are not affected. `BlockTcpPorts` and `BlockUdpPorts` in the NetFilter options list the destination ports or ranges to block (`"25"`, `"6881-6889"`); a list that is set replaces the default, and `[]` blocks none.
* Improve: VpnHoodServer drops a packet its NetFilter blocks without an error for each one; its log counts them per session and names the first one's protocol and port in each report.
* Improve: VpnHoodServer prepares each certificate's chain once, as Kestrel does, rather than on every TLS connection: about 2 ms less CPU per connection with a Let's Encrypt ECDSA certificate.
* Feature: VpnHoodServer verifies a protocol-15 HTTP request's proof of the access key's farm secret before reading its body or accepting a WebSocket upgrade. Servers and apps update in either order, as an updated app falls back to the old protocol on a server not yet updated; set `MinClientProtocolVersion` to 15 once users' apps are updated.
* Update: The 9.0.860 server prerelease and NuGet packages used an earlier protocol-15 proof containing a hostname. Clients and servers using that format must update together; mixed formats cannot authenticate. The server-first rollout above applies to clients still using HTTP versions 8–14.
* Feature: VpnHoodServer's QUIC port handles anonymous HTTP/3 requests and malformed input through an engine tested against Kestrel, without an ASP.NET Core dependency; only an app's protocol-15 proof opens a tunnel there. This does not make the endpoint indistinguishable: some response timing differences remain under review. Apps before protocol 15 are offered no QUIC port and go on over TCP. The server's TCP replies don't advertise HTTP/3 (Alt-Svc), so browsers keep fetching its downloads over TCP.
* Feature: Experimental `StartPadding` in the session options adds bounded padding to the start of each WebSocket TCP proxy stream, in both directions and again on reuse. It defaults off and requires an updated server and app; packet channels and ordinary HTTP streams are unchanged. Keep it off for broad deployment until native platform captures and realistic bandwidth measurements are complete.
* Update: The access keys VpnHoodServer prints start with vh: rather than vh://, the standard form of a link that carries data; apps read both
* Feature: VpnHoodServer limits each session's DNS over UDP, by default to 200 packets a second (`MaxUdpDnsPacketsPerSecond` in the session options), and drops the excess, so one client can no longer flood a DNS server through it and get the server's address reported for abuse. Its log names the session that reached the limit.
* Feature: VpnHoodServer limits the TCP connections each session opens, by default to 200 a second (`MaxTcpConnectsPerSecond` in the session options), whether through its TUN adapter or its proxy, and `NetScanLimit` now covers the TCP connections through its TUN adapter too, where it saw only those through its proxy.
* Update: The install scripts no longer take -autostart and -autoupdate, the default since v9.0.856, nor -restBaseUrl, -restAuthorization and -secret, the 2023 names of -httpBaseUrl, -httpAuthorization and -managementSecret. A server still on a release before v9.0.856 no longer updates itself; run its install command again.
* Fix: The Docker install script asks about installing Docker only when Docker or its compose plugin is missing, with Enter for yes, and takes Y and yes as yes; it used to ask every time, and took anything but a lowercase y as no. Finding no Docker when it is not to install it, it stops at once and says so; it used to fail at the container's start.
* Improve: The install scripts and the uninstaller list their options with -help, --help or -h; the Docker install script had no help. Every option takes one dash or two: --noautoupdate is -noautoupdate.
* Fix: An install started while VpnHoodServer updates itself waits for the update to finish, so its choices stand; the update could undo them, turning updates back on after -noautoupdate. The uninstaller waits too.
* Feature: For a censored network, VpnHoodServer can stop carrying its users' own QUIC and UDP, which would show through: `AllowQuicPacket` and `AllowUdpPacket` in the session options, on by default; turned off, they take effect only with `AllowTcpPacket` off, which is Cloak Mode for everyone. The server tells the apps, which drop that traffic on the device, and drops what an older app sends anyway; DNS always passes.
* Improve: VpnHoodServer refuses settings that turn off both `AllowTcpPacket` and `AllowTcpProxy`, which leave TCP no way through, and says why in its log, rather than taking connections whose TCP then fails.
* Feature: `MinClientProtocolVersion` in the session options raises the oldest protocol an app may connect with above VpnHoodServer's own, 8. Below 15, HTTP versions 8–14 enter as before and an older app is told to update after its key is checked; at 15 or higher, older HTTP versions are refused before a body or upgrade with a plain 401 and no update message.
* Feature: The install scripts ask for the minimum client protocol version on a server that keeps its own access keys, or take it as `-minClientProtocolVersion`: 8, the oldest supported and the default, keeps the gate open to every app; 15 resists probes, and older apps cannot connect. Enter keeps the server's own. A server managed by an access manager takes it from its server profile.
* Improve: VpnHoodServer takes the client's IP from `X-Forwarded-For` only from a reverse proxy, so a client can no longer pass for another IP. By default that is Cloudflare, whose published addresses the server fetches at start and daily, though not a Cloudflare Worker's request, and any proxy listed in `ReverseProxyIpRanges`. `ReverseProxyProviders` names the providers, `Cloudflare` and `CloudFront`, and `[]` names none; CloudFront is not trusted by default, as edge code on any AWS account can write the header. A server behind another proxy lists it, or takes the proxy for every client; its log names a proxy it ignores.
* Improve: A request with VpnHoodServer's own headers in a form no app sends gets the same 401 as any request it does not take, rather than a 400 that set the server apart.
* Improve: Ordinary HTTP requests get the headers, parsing limits, timeouts and keep-alive behavior of ASP.NET Core's Kestrel behind a token check: a 401 except for configured downloads, which return 200. Port 80 answers certificate challenges and redirects other valid requests to the address's TLS port, choosing 443 when present; it used to answer with a 400 that named the challenge and the caller's address, and `HEAD /` with 200.
* Fix: HTTP parsing follows Kestrel for malformed UTF-8, Host ports and brackets, header tokens and incomplete chunk framing. Chunk framing counts toward the body limit; buffered reads drain large bodies and leading blank lines promptly while preserving pipelined client requests.
* Fix: A zero byte in an HTTP request line is refused immediately, while a TLS start without one waits for the request timeout; port 80 answers the exact first HTTP/2 preface with Kestrel's GOAWAY. The HTTP read-ahead buffer returns to its pool once the tunnel consumes it, instead of staying allocated for the connection's lifetime.
* Feature: `MaxUnauthenticatedConnectionCount` in the session options caps the connections that haven't proven a key yet, over TCP, port 80's included, and over QUIC, by default at 1,000. Above the cap, or when it is lowered, the address that holds the most loses its oldest, so a flood from one machine costs that machine first.

# v9.0.859

* Update: UDP has a new protocol; VpnHoodServer offers it to clients that have it, and older clients keep the old one for now.
* Update: A self-hosted VpnHoodServer now serves UDP by default, on the addresses it listens on for TCP and on a port it picks at its first start and keeps; its log names that port at each start. Allow the port for UDP in the server's firewall and the hosting provider's, as an app set to UDP gets no traffic through a blocked port, or turn UDP off with `"UdpEndPoints": []`.
* Improve: VpnHoodServer stops with one line and exit code 1 when its settings cannot be read - appsettings.json, naming the file and where its JSON breaks, or VH_APPSETTINGS - rather than crashing with a stack trace and dumping core at each restart.
* Fix: VpnHoodServer finishes a stop within 30 seconds, so a slow stop is no longer killed by systemd or Docker before it removes the server's network adapter and NAT rules.
* Fix: The Docker install script makes the server's storage folder, with its settings, certificates and tokens, readable by root alone, as a native install does; it was open to every account on the host. A quote or a backslash in a value given to it no longer breaks the settings file.
* Fix: A prerelease's Docker install script installs that prerelease's image; it used to install the latest stable one.
* Improve: In Docker, VpnHoodServer leaves the TCP congestion control to the host and says so, rather than warning at each start that it could not set it.
* Improve: A self-hosted VpnHoodServer no longer warns at each start that its local settings overwrote its remote configuration; the settings file it ships held only defaults there.

# v9.0.856

* Fix: A connection to VpnHoodServer no longer ends two days after it began while still in use. The server now reports an active session's traffic to its access manager every sync interval (20 minutes by default), not only once the session goes quiet, and a self-hosted server's session times out 48 hours after its last use.
* Fix: A restart or an update of a self-hosted VpnHoodServer no longer ends a connected device's session as suppressed by another session, which could happen when that device had connected before in the last two days.
* Update: VpnHoodServer passes each new session's analytics choice, which the client now sends in its hello, to the access manager (`SessionRequestEx.AllowAnonymousTracker`), so an access manager can report only the sessions that allow it. A client before this sends none, which reads as no.
* Fix: VpnHoodServer's tracking log writes no destination address when destination tracking is off; when it is on, it writes a token in place of each address, even with the log anonymizer off. Its ICMP lines follow the ICMP switch; they used to follow the UDP one.
* Fix: VpnHoodServer's logs redact NAT64 addresses, which carry the IPv4 address they reach: those in 64:ff9b::/96 as that address, those in 64:ff9b:1::/48 whole. They used to be written as they were.
* Update: VpnHoodServer's console no longer prints the session lines, which carry the client IP; they stay in server.log and sessions.log.
* Update: VpnHoodServer's server.log starts a new file every day as well as at 10 MB, and the shipped NLog.config keeps every archive 28 days, so no line is older than 30 days when it goes.
* Fix: When its NLog.config cannot be used, VpnHoodServer's fallback log leaves out the tracking and session lines, which carry client IPs; that log never rolls, so each start begins it anew.
* Update: The Docker compose file caps the container's console log at three files of 10 MB.
* Fix: VpnHoodServer shuts down cleanly on systemctl stop, docker stop, Ctrl+C or a dropped terminal, as on its stop command: it sends its last usage report and removes its tun and NAT rules, which a signal used to leave behind, and a stop no longer closes a self-hosted server's sessions for good. The stop command now returns once the server has exited, and a stop sent while the server is starting is no longer lost.
* Update: On Linux, an installed VpnHoodServer stays down after its stop command; a crash or a failed start still restarts it, and `systemctl restart` restarts it by hand. A crash at start-up is now in its journal (`journalctl -u VpnHoodServer`).
* Fix: VpnHoodServer exits with code 1 when a command fails; it used to exit 0 after printing the error. A broken NLog.config no longer silences the server: it logs to its console and to storage/logs/server.log, and names the problem.
* Fix: VpnHoodServer never bills a client's traffic twice: reports to the access server no longer cross, and when one fails its traffic is dropped rather than sent again, so the client has it free.
* Fix: VpnHoodServer reports a client's disconnect to the access server once, even when another report crosses it, and does not report back a session the access server closed itself.
* Fix: A rewarded ad's reward is no longer undone by a usage report that crossed it on the server, which could end the session early.
* Fix: VpnHoodServer no longer fails a connection when two clients connect at the same moment, nor a client that comes back while its idle session is being removed.
* Fix: VpnHoodServer removes the saved records of sessions whose clients never came back; they used to pile up in its internal/sessions folder.
* Update: The installer asks about updating apart from starting at boot, and both are on by default: `-noautostart` and `-noautoupdate` turn them off, `-autostart` is no longer needed, and an update keeps the choices made at install. Every earlier option still works, `-restBaseUrl`, `-restAuthorization` and `-secret` again among them; `-help` lists them.
* Fix: On Windows, an install or update unpacks the new version before it stops the server, and starts the server again if anything fails after the stop, so a failed download or update no longer leaves the server down. The updater's own scheduled task is never stopped or replaced by an install.
* Update: The installer notes an active firewall - firewalld or ufw on Linux, Windows Firewall on Windows - since clients reach the server only through the ports it allows; opening them stays the administrator's.
* Feature: On Linux the installer sets up MsQuic, so the server can take QUIC, on more distributions: openSUSE and SLES, Arch-based ones such as EndeavourOS and Manjaro, and those built on Ubuntu, Debian or RHEL, such as Rocky Linux and AlmaLinux. They used to get none.
* Feature: VpnHoodServer has an uninstaller: `sudo /opt/VpnHoodServer/vhuninstall` on Linux; on Windows it is listed in Installed apps, or run `vhuninstall.ps1` in its folder. Its settings and certificates stay for a later install unless you add `-purge`. An install gets it with its next update.
* Fix: A self-hosted VpnHoodServer no longer logs an error at start for each session that closed in the last day; it skips them, as they are not to be recovered.
* Fix: Session timeouts and cleanup no longer drift with the server's time zone or a daylight-saving change.
* Fix: On Linux, the server no longer runs proxy-only when a firewall or Docker holds the iptables lock as it starts; it waits up to 5 seconds for the lock.
* Fix: On Linux, a tun left down by a killed server is cleared at the next start; the server used to refuse it and run proxy-only, with an error suggesting another VPN held it.
* Fix: On Linux, a stop during an address change no longer leaves a tun or a NAT rule behind.
* Update: The installed server keeps its versions in the install's bin folder, and an update removes old ones: the three newest stay, and any installed in the last 30 days or still running
* Fix: Installing or updating no longer leaves the downloaded package behind, and removes the one earlier updates left: VpnHoodServer-linux.tar.gz in / on Linux, VpnHoodServer-win.zip in C:\Windows\System32 on Windows
* Update: The Docker server updates itself, with no Watchtower container: it checks for a new release at start and every 12 hours and installs it in the container, as an installed server does; VH_AUTO_UPDATE=0 turns that off. A release that needs a new image is not installed; the log says "Pull the latest image!". Watchtower, archived, could no longer run on a recent Docker and never updated the server. A server installed with the Docker install script: run the script again, which takes the new image and removes the VpnHoodUpdater container. A container you created yourself: pull the latest image and create it again.
* Fix: The Docker install script's -install-docker works on Debian and on Ubuntu's and Debian's derivatives, and leaves an installed Docker alone; it used Ubuntu's repository and sudo. The script needs root. A compose file that fails to download no longer replaces the one in place, -composeFile is no longer ignored, and settings given with -httpBaseUrl reach a server that is already running.
* Fix: The install scripts stop at an unknown option or one missing its value; a last one used to be ignored.
* Fix: On Linux, the installed server's files belong to root; they kept the user id of the machine that built them, so an account with that id could replace what the server runs as root. The storage folder is root's alone, so appsettings.json, with the management secret, is no longer readable by every account, and a quote or a backslash in a value given to the install script no longer breaks that file.
* Fix: On Linux, the install script stops at once when not run as root, and removes Microsoft's package feed again after installing MsQuic, unless the feed was there before. After a boot the updater's first check waits for the network; it used to fail and wait 12 hours.
* Fix: With no token in its store, VpnHoodServer names the command that creates one as it is run here, such as /opt/VpnHoodServer/vhserver gen; it said dotnet VpnHoodServer.dll gen.
* Fix: On Windows 10 and 11, the installed server updates itself; its updater task stopped at Windows' default script policy on every run. Windows Server was not affected. A server installed before this updates once by hand: run its vhupdate.ps1, or install the new release.
* Fix: The session log shows a new session's virtual IP and its OS each under its own name; the two were swapped.
* Feature: VpnHoodServer takes its settings from the VH_APPSETTINGS environment variable when it is set: the content of an appsettings.json, which then replaces the file, for a Docker-only service with no file to edit. The log names where the settings came from. In a container, run gen and the other token commands with docker exec, as docker exec VpnHoodServer /app/vhsupervisor gen, so they read the same settings.
* Feature: On Windows Server, VpnHoodServer forwards its clients' traffic through its own adapter and Windows' NAT, as it does on Linux, so clients may send TCP as packets, not only through the TCP proxy. Windows' NAT carries IPv4 only, so IPv6 TCP still goes through the TCP proxy; an older client's IPv6 TCP does not work there, and its device falls back to IPv4. Where the adapter cannot start, the server runs as before, with the TCP proxy only.
* Fix: When its adapter fails to start again after a network change, VpnHoodServer brings it back by itself and offers new clients the TCP proxy meanwhile; it used to stay without the adapter until restarted, and clients that sent TCP as packets lost their TCP. It also notices an adapter that the system disabled or took down under it, and brings it back the same way.
* Fix: On Linux, an installed VpnHoodServer waits for the network at boot (network-online.target, where the system's wait-online service is enabled). It could start before the default route existed, find no network adapter, and then run without its tun (TCP by the TCP proxy only) until restarted by hand.
* Update: VpnHoodServer holds a speed-limited session to its limit in one place for all its traffic: after a pause about 10 MB goes at full speed, then packets wait in a short queue, about a quarter second of the limit, where they used to wait seconds; a session idle for a long time no longer gets unlimited speed for its saved allowance. A client's upload is checked at 1.2 times its limit, with a 12 MB burst.
* Fix: The Docker server no longer logs errors at start about a network interface it could not find: it says once that it runs as a proxy, since a container has no TUN device.
* Fix: On Linux the installer installs ICU where it is missing, as on Debian 13's cloud image: VpnHoodServer did not start without it.
* Fix: VpnHoodServer starts on openSUSE Tumbleweed; it stopped at start on a comment line in /etc/os-release.

# v8.1.849

* Fix: UDP channel stops working for all sessions after a closing session's packet arrives late

# v8.1.837

* Fix: QUIC server stops after some errors

# v8.0.815

* Feature: Support QUIC on Windows and Linux
* Fix: Exceeding the 7-day threshold error

# v7.9.813

* Feature: Pause zombie servers for a while to save resources
* Feature: Traffic throttling

# v7.8.801

* Fix: IPv6 UDP listener may stop working after a while

# v7.7.796

* Fix: UDP protocol on some networks and devices
* Update: Detect when UDP protocol is not available due to reverse proxy

# v7.7.795

* Fix: Auto public IP resolution returning 104.18.0.0

# v7.7.792

* Fix: Reconnection required after network failure when using the TCP protocol

# v7.5.777

* Update: Upgrade to .NET 10
* Update: Update HTTP01 handling for valid SSL certs

# v7.3.766

Fix: Set DNS on some Linux distros

# v7.3.762

* Fix: Access to local network when IncludeLocalNetwork is enabled

# v7.3.751

* Fix: Negative speed issue

# v7.3.742

* Feature: Extract Client IP from reserve proxies
* Feature: Add AllowTcpProxy option
* Feature: Add AllowTcpPacket option
* Fix: Block Stream Proxy requests by NetFilter

# v7.3.739

* Feature: Handle UserReview recommendation

# v7.2.732

* Fix: Reconnecting especially when using torrent clients
* Update: Tune memory usage

# v7.2.729

* Fix: Memory Leak!

# v7.1.725

* Feature: Support reserve proxies like Cloudflare

# v7.1.724

* Improve: Speed and stability
* Update: Improve session management
* Update: Move libraries to .NET 8.0

# v7.1.716

* Fix: IPv6
* Fix: Memory leak
* Improve: Drastically improve performance and stability
* Improve: Drastically reduce memory usage

# v6.0.696

* Improve: Watching media streaming
* Improve: Performance and stability
* Fix: Network Isolation
* Fix: Some Android devices could not open websites after connecting

# v6.0.689

* Fix: Calculate UDP checksum and DNS response

# v6.0.680

* Fix: Pause server while configuring swap file on Linux
* Feature: Use TunAdapter on Linux, improve performance

# v6.0.656

* Update: Improve virtual IP allocation
* Fix: Some Android devices could not open website after connect

# v5.1.647

* Fix: Ping IPv6 

# v5.1.642

* Update: Improve ping performance

# v5.0.629

* Update: Move releases repo from https://github.com/vpnhood/VpnHood/releases

# v5.0.629

Old log: https://github.com/vpnhood/VpnHood/blob/main/CHANGELOG.md
