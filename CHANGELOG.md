# Latest

* Update: With Always On, the home page and Settings tell you when your disconnect has paused it #windows #linux
* Update: A new version is told in one line at the top of the home page, not in a big panel. Press the line for the details
* Fix: On the home page, a notice such as the Kill Switch's no longer covers the badges and Go Premium
* Fix: In the app from our website, buying Premium while you are signed out asks you to sign in, where it showed an error #connect #nostore
* Fix: In the app from our website, the plans no longer tell you to cancel in a store's settings #connect #nostore
* Fix: In Arabic and Persian, the Google and Apple logos on the sign-in buttons are no longer mirrored #connect
* Update: On Android TV and Apple TV, Sign in on your phone comes first, so you need not type with the remote #android #ios #connect

# v9.1.911

* Fix: The Windows app from our website installs again, where Windows could refuse 9.1.909 #windows #nostore
* Update: For now, the Windows app from our website has no digital signature, so Windows may warn you before you install it. Choose More info, then Run anyway #windows #nostore

# v9.1.909

* Update: The app says what data it uses and asks you to agree, once, as our website's version does #android #connect #store
* Fix: A button that opens a menu no longer closes the app, and a long press in a text box offers Paste again #android #store
* Fix: On Android 11 and earlier, the status bar and the navigation bar no longer turn black when you close the app with Back and open it again #android #nostore
* Fix: Diagnose repeats your last connection, with the same choice and location, so after Try Premium it tests premium, not the free servers
* Fix: When Try Premium can't connect, its message offers Diagnose, not Try Premium again
* Fix: With Always On, the VPN stays off after you disconnect, until you connect again or restart the computer. An update that installed after your disconnect could connect it again #windows #linux
* Fix: Disconnect also stops a connection that is just about to start, such as during a change of location, where the VPN could still connect after it
* Fix: In the Store edition on Windows, a disconnect just after the computer wakes from sleep stays, where the app could connect the VPN again #windows #store

# v9.1.908

* Update: The app opens faster, with no black screen between the logo and the home page #android #store
* Fix: On slow phones, the app answers sooner as it opens, so Android says less often that it isn't responding #android
* Fix: When you come back to the app, the home page no longer starts under the status bar and then moves down #android
* Fix: On slow phones, connecting no longer fails or closes the app while the VPN starts #android #store
* Fix: The Quick Settings tile no longer freezes on slow phones #android #store
* Fix: Sign in with Google works on Android 7 and 8 #android #connect #store
* Fix: The app opens again after a phone that went off right after its installation or update left some of its files damaged #android
* Fix: On slow phones, the first start after an update goes on where it stopped if you closed the app before it was ready #android
* Fix: Disconnect in the notification no longer shows an error when you press it while the app is connecting #android
* Fix: On a new phone, you stay signed in even when the network blocks our website until you connect #android #connect
* Fix: On Android TV, Go Premium at the end of the app's own ad opens the purchase page, where it did nothing #android #connect
* Fix: On a small phone or in a low window, nothing on the home page overlaps or is cut off
* Fix: The first connect after you add an access key no longer fails now and then on a slow device #nostore
* Update: The page that asks how to connect is clearer: how long each choice lasts, and how free and premium differ #android #windows #linux
* Fix: In some languages, the Upgrade button said Update, and a few other labels and help steps had the wrong words
* Update: You can close the app's own ad film after 14 seconds, without waiting for its end #android #connect
* Update: On Galaxy Store, the app's own ad is a short film, as on Google Play #android #connect
* Fix: On Android TV, and in countries our ad networks don't reach, a private DNS no longer stops the free servers, as there is no ad there for it to block #android #connect
* Fix: Cloudflare's and Quad9's other private DNS names no longer count as ad blockers #android #connect
* Fix: If you leave the app while it connects, its own ad waits until you come back, and no longer opens over another app #android #connect
* Fix: You can leave the app as soon as its own ad can be closed, and it still connects #android #connect
* Update: The traffic in Statistics includes what the network adds to carry it, close to what your mobile carrier counts, where the server has its new version

# v9.1.905

* Fix: The app no longer closes by itself as it opens, as it did on some phones #android #connect #store
* Fix: When you copy your apps to a new phone, you stay signed in, even if the old phone has no screen lock or Google backup #android #connect #store

# v9.1.900

* Security: The QUIC protocol has Microsoft's latest security fixes #android #windows #linux #openwrt
* Feature: On Apple TV, the app connects with the QUIC protocol too when you choose it, where it had TCP only #ios
* Update: Persian is shown in the Vazirmatn font, and Arabic in Noto Sans Arabic
* Fix: Several fixes to ads, Always On, Google sign-in and redeemed codes when the connection or the account changes
* Fix: On Linux, a disconnect no longer leaves DNS broken where its first try to restore it failed #linux
* Fix: The window opened from the tray shows the connection as it is at once, where for a second it showed an old state, which a press could act on #windows #linux
* Fix: On Windows, the setup no longer stops with "could not register its service" on a PC where others may change the app's folder #windows
* Fix: With the kill switch on, an address you exclude in Split IPs Via Device stays reachable even when it is your VPN server's own, as for SSH to the computer that runs your server #linux #windows
* Fix: Check for update no longer says it could not check when there is no newer version #store
* Fix: With the QUIC protocol on a network that blocks it, the app switches to TCP on its own, and back to QUIC once QUIC gets through again, where it stayed connected with nothing going through; meanwhile the Protocols page marks QUIC "Blocked on this network"
* Fix: On Android, when the store did not answer, the next purchase tries again, where every try failed until the app was restarted; the plans and Restore stop waiting after 30 seconds #android #store
* Fix: When someone else signs in on the same device, as from a paired phone on a TV, nothing of the earlier person's account stays, their premium and the prices in their currency included
* Fix: When the servers change what they offer, the connect page shows it at once, where the old choices stayed until the app was restarted

# v9.1.893

* Feature: On OpenWrt, the app connects with the QUIC protocol too, where a router had TCP and UDP alone #openwrt
* Update: On Linux, the app carries its own MsQuic for the QUIC protocol, so its installer no longer adds Microsoft's package source and MsQuic's package, and the app has QUIC on every distribution it runs on, Amazon Linux among them, where the installer could not add it #linux
* Feature: When you set the password of the app's page on a router or another device without a screen, an eye in the New password box shows what you type, and the Confirm box goes away while it does #linux #openwrt
* Fix: In the Store edition on Windows, the internet comes back as soon as you disconnect, where it was gone for about 3 seconds #windows #store
* Fix: On Android, opening the app again from the recent apps no longer chooses again the server of the link that first opened it #android
* Fix: On Android with the QUIC protocol, the last data a connection sends before it closes now reaches the server, where it could be cut off #android
* Fix: On Linux, while connected with Split DNS on Always use VPN, a rootless Podman container no longer asks a DNS server on your local network, which saw the names it looked up: its DNS goes through the VPN, with the kill switch on too, as a Docker container's does, and so does a lookup that a program you run sends to that server itself; lookups a container or program was already making when you connected stop reaching that server #linux
* Fix: On Linux, an update whose install was cut off no longer leaves the app installing, and refusing to connect, until it restarts #linux
* Fix: On Windows, another VPN or your administrator can add its own DNS rules while the app is connected and after, where the app's first connect on a computer that had none made Windows refuse them until a restart #windows
* Fix: On a network that has no IPv6, a local IPv6 network behind your router stays out of the VPN when your local network does, where it went through the VPN #ios #nostore

# v9.1.890

* Fix: A payment you finish in the store after leaving the purchase page still makes you Premium, and on Android a Google Play purchase that could not start no longer keeps the next ones from starting #store
* Fix: A rewarded ad you close before it rewards you now says it gave no reward, where another ad came right after #store
* Fix: On Android 14 and later, a language you choose in the app with a region or script, as Português (Brasil), now applies #android #store
* Fix: When the app cannot reach our server, Go Premium stops before the store asks you to pay, where an account already Premium on another device could pay twice
* Fix: On Android, where Google asks for your consent to ads, the settings offer to change your answer from the app's start, not only after its first ad #android
* Fix: On Android, an update from our website that fails after you confirm it says why, and one that could not start no longer stays at Installing #android #nostore
* Fix: In the app from our website, the Premium plans show in your own currency once you are signed in, and Buy no longer opens the website's checkout for an account that is already Premium #nostore
* Fix: On a Mac, the iPhone and iPad app no longer offers to manage your subscription, which Apple does not show there #ios
* Update: On OpenWrt, the router installs new versions each night at about 4 a.m. by its clock, even while the VPN is connected: the VPN connects again after, and your network waits for it meanwhile rather than using the internet without it. The app's settings say when #openwrt
* Feature: On OpenWrt, `vhuninstall` in the app's folder removes the app, as on Linux: your network gets its ordinary internet back, and your settings stay on the router for a later install unless you add `-purge` #openwrt

# v9.1.888

* Fix: On OpenWrt, the router installs new versions by itself, where its twice-daily check could not download them and a new version waited for you to choose Update on the app's page. A router with 9.1.885 needs that Update once #openwrt
* Fix: On Windows, Linux and OpenWrt, an update whose install never ends no longer keeps the app from connecting: after 30 minutes you can connect again, and an update you started shows as failed #windows #linux #openwrt
* Fix: On Windows, Linux and OpenWrt, an update's download that barely moves no longer holds the update until the computer restarts: after 2 hours it stops, and the next try goes on from where it stopped #windows #linux #openwrt
* Fix: On Android, the Go Premium page and a purchase no longer wait for good when the app cannot connect to Google Play: they stop after 30 seconds and say so #android

# v9.1.885

* Feature: The app runs on OpenWrt 25.12 routers, x86-64 and ARM64, as the VPN of every device on the router's network: installing its package makes the router the network's VPN, then you set it up from a browser on a phone or computer on that network. `gateway off` and `gateway on` give the network its ordinary internet back and take it through the VPN again, and a router setting that would let devices around the VPN, such as flow offloading, stops the connect and the page says what to change #linux #openwrt
* Feature: On a router or another computer with no screen, `remote-access reset-password` clears a forgotten password at the device's own command line, and the sign-in page names the command #linux #windows #openwrt
* Feature: On OpenWrt, the app updates itself: it downloads a new version when the router has room for it and for its install, installs it while the VPN is disconnected, or when you choose Install on its page, and deletes the download once it is installed. `update` installs it at once #openwrt
* Update: On Windows and Linux, Update first checks there is room for the download and its install, and says how much it needs where there is not #windows #linux
* Fix: On a computer with no region set, as a router, `status` shows no country, where it named an "Invariant Country" #linux #openwrt
* Feature: The menu has a Credits page, which credits VpnHood! ENGINE, the open-source engine the app is built on, and IP2Location, for the country data the app uses #store
* Feature: On Linux and Windows, the `remote-access on` command lets a phone or computer on the same network open the app in its browser and drive it, as a phone drives the app on a TV, so a computer with no screen can be set up without the command line; on Windows it also prints the command that lets them through the firewall #linux #windows
* Fix: Back on a page that asks before it closes is no longer ignored after another such page was left for the home page while it asked
* Feature: On Windows, while you are connected, the home page tells you when Windows has a proxy set, as apps that use it may connect through it instead of the VPN #windows
* Update: Where the app's icon is too small for its name to be read, as in the tray, the taskbar or a small menu, it shows without the ribbon that carries the name #windows #linux
* Fix: While you are not connected, a change that makes the app prepare your split tunneling again no longer shows the app as starting, which hid why the last connection failed #store
* Feature: In the Galaxy Store app, Premium is bought through Galaxy Store's own checkout, with the payment methods of your Samsung account, and managed in Galaxy Store #android
* Feature: In the Galaxy Store app, you can sign in with your Google account, as in the Google Play app, and a new phone that takes your apps from the old one signs you back in by itself #android
* Fix: When the store offers none of the Premium plans, the Go Premium page now says online purchase is not available, with Try again, instead of showing no plans and no word

# v9.1.882

* Update: The proxy settings no longer offer System. If you chose it, the app now tries to connect directly; if your network needs a proxy, add it under Manual
* Fix: A request that runs out of time, as a sign-in on a slow network, says so, where it ended with no word
* Fix: On Android, connecting again just as a connection ends is far less likely to end the new connection with it #android #store
* Fix: On Android, a connect no longer waits for the notification permission where the system dropped the question #android
* Fix: On a phone paired with the app, a language you pick shows also where its words did not load at the first try, and the VPN's notification follows it, where both could stay in the old language #nostore
* Fix: The offer to extend a session by an ad says what the ad gives, as the server tells it: more free time in a free session, more premium in a premium one, with its minutes, where it always offered premium, with premium's minutes, and offered 0 minutes for no limit
* Update: On Android 17, the app asks you to allow Nearby devices where it needs your local network: for the phone pairing screen, and for a server or proxy on your own network. Without it, the app says what to allow, where a server on your network looked unreachable #android
* Fix: On Linux, the installer runs only a whole download of itself, where a download cut short and tried again could run as two copies joined together; the install command it suggests stops when its download fails and says so, with the reason where curl is installed, where it could end with nothing done and no error, or with only "curl: command not found" #linux
* Fix: A promotion shows from its start until its end, where it showed only before it started #store
* Fix: On Linux, an update the system could not start no longer leaves the app installing, and refusing to connect, until it restarts #linux
* Fix: On Windows, an update that installed nothing says why from its own try, where it could give an earlier try's words #windows
* Fix: On Windows and Linux, a connect made just as the app was about to install a downloaded update is no longer cut off by the install #windows #linux
* Fix: When another VPN app built on VpnHood takes the VPN over, a change of this app's kill switch already under way is given up to 10 seconds to end before the other app takes over, where it could land after the other app's own, and this app shows the VPN off only once it has let go #windows #linux
* Fix: In the Store edition on Windows, opening the app again while its window waits, hidden, for the VPN to go off no longer closes it #windows #store
* Fix: On a narrow, tall screen, the window opens as wide as the screen at most, where it could open wider #windows #linux
* Fix: In the Store edition on Windows, an access key's link that opens the app no longer leaves the key in the app's window log on your computer #windows #store #client
* Fix: On Windows, the app opens at its first start after an install or an update, where a virus scanner that held one of its new files for a moment could stop it #windows
* Fix: A phone paired with the app can no longer turn on the developer's always-open remote access, which asks for no pairing
* Fix: A phone paired with the app can no longer turn off the log's hiding of your network addresses
* Feature: For a support case, the /log:show-ips debug command keeps the network addresses in the app's log, which it otherwise hides
* Fix: When a disconnect fails, as where the VPN does not stop or the system refuses the kill switch's change, the app says so, where it looked done
* Fix: On a premium server whose locations are all free, the app connects to the location you chose, where it took one itself and forgot yours
* Fix: The phone pairing screen shows its address once the network is there, also where it opened without one or lost it, where it kept an error or an address nothing answered
* Fix: Leaving the phone pairing screen turns the remote access off, where a check the screen made at that moment could turn it on again
* Fix: On Android, CLIENT offers to reconnect for a setting that needs it, such as the split tunneling, also at the first change after it opened, where it offered nothing then #android
* Fix: Disconnecting while the VPN is still starting stops it, where it could come up and connect after you disconnected #store
* Fix: With always on, a VPN that another app took over just as your connection ended stays with that app, where always on could take it back #windows #linux
* Fix: With an account, a code you type while the app hands another to your account still goes to your account, also where the account's answer comes meanwhile, where it could be replaced, or taken for the account's and leave at a sign-out #connect
* Fix: When a connect is canceled while the app's own ad shows, the ad closes, where its page stayed #connect
* Fix: Leaving the app's own ad with Back once its time has run closes the ad, where the connection kept waiting for it with no page #connect
* Fix: A new promotion shows its own image only, where it could show the last promotion's until its own came #connect
* Fix: A profile you deleted no longer comes back when its server's update arrives late #nostore
* Fix: A setting whose change did not reach the app shows its old value again, and settings that could not be read are read again at once, where both stayed until the next change, as on a TV paired with your phone #nostore
* Fix: On a TV, a change from your phone that hides the row the remote's focus is on moves the focus to the page, where it was left on nothing #nostore
* Fix: The connection's state no longer goes back to an older one for a moment, where two quick changes could show in the wrong order #nostore
* Fix: A language you pick for the app in your phone's settings stays, where changing any setting in the app could put the old one back #android

# v9.1.880

* Fix: A rewarded ad that fails before the VPN connects is tried again once the VPN is up, where the connect stopped at the first failure #android #ios #connect
* Fix: When the server does not accept the ad you watched, the app tells you so and asks for no second one #android #ios #connect
* Fix: With a Private DNS ad blocker, the connection stops before the VPN comes up, where it came up for a moment and dropped #android #connect
* Fix: When a Private DNS ad blocker stops the ad you chose to watch for more time, or you leave the app while it loads, all your traffic goes through the VPN again at once, where new connections could keep going around it #android #connect
* Fix: The button to watch an ad for more time shows only where an ad can play in your country #android #connect
* Fix: Connecting right after disconnecting waits for the last connection to close, where it could start while that one was still closing and fail #nostore
* Fix: Disconnecting while the VPN is still connecting shows no error, where the app could show the connection as canceled #nostore
* Fix: When a connection ends with an error just as it disconnects, the app shows that error, where it could show none #nostore
* Fix: When the VPN stops answering the app, the app shows it stopped within seconds, where its status froze and Disconnect did nothing #store
* Fix: Disconnect reaches the VPN while the app waits for a slow answer from it, where it could run out of time and leave the VPN on #nostore
* Fix: A connect right after a disconnect is no longer ended by that disconnect, where the app could show it stopped while it ran #nostore
* Fix: Switching servers while the VPN is still connecting no longer stops or replaces the new connection, where the old connect could end it, by failing or by finishing late
* Fix: When another VPN app takes over the VPN and you connect again at once, the new connection stays, where it could end with the old one #windows #linux
* Fix: With the kill switch on, switching servers keeps the block set for the new connection, where a late word from the old one could set it by the old connection's routes #windows #linux
* Fix: With the kill switch on, a connection never goes on without its block, where switching servers as the old connection failed could leave the block down #windows #linux
* Fix: When another VPN app takes over the VPN while it is still connecting, it stops connecting and the app says why, where it could come up for a moment beside the other app, or show a canceled connection #windows #linux
* Fix: Connecting again right after a connect failed, or while one still takes over the VPN from another app, no longer reports that another VPN app took over #windows #linux
* Fix: With the kill switch on, disconnecting, or another VPN app taking over, just as the VPN changes its block no longer leaves the block up after the app lifts it, with no internet #windows #linux
* Fix: When part of closing a connection fails, the rest of the close goes on, so the VPN goes down and the app sees it stopped, where the VPN could stay up and the app wait #nostore
* Fix: With the kill switch on, a server that has only an IPv6 address is reached #nostore
* Update: The app takes an access key's updates only from a secure (https) link, where a plain http link could bring an update from anyone on the way, which could send you to their server
* Fix: After the VPN crashed, a custom server address you set is the one the app connects to, where it could first connect to the server it was on before #nostore
* Fix: Turning the kill switch on takes effect while the VPN connects, and after the system refused it once or failed to turn it off, where the app took it for on #nostore
* Fix: The kill switch shows on only while it blocks, where after a restart it showed on before the block was back #linux
* Fix: Your proxies' ratings are no longer reset each time the VPN starts from Quick Settings or Always-on after you reset them once, and a reset you ask for while the VPN connects is no longer lost #nostore
* Update: The usage data the app sends, where you allow it, no longer holds your server's address #client #nostore
* Update: Block QUIC and Block UDP work only while Cloak Mode is on, by your switch or by the server's, and then for IPv4 and IPv6 alike; where only your domain rules or the server's setup hold Cloak Mode on, the Protocols page shows them locked off, with the reason #nostore
* Fix: On a device set to Turkish, server locations whose code has an "i", as Iran or Italy, show and connect right
* Fix: When a connect fails before the VPN opens, iPhone and Apple TV hear of it at once, where they kept waiting #ios
* Fix: Connecting right after disconnecting waits for the last tunnel to stop #ios #nostore
* Fix: Stopping the VPN as it starts stops it, where it could come up after, or keep iPhone and Apple TV waiting #ios
* Fix: After you switch servers while connected, the VPN can still find its server when it restarts after a crash #windows
* Fix: Disconnect is sent once, where after an answer that failed it went again and could end your next connection #windows
* Fix: When your server's dynamic name gets a new address, a connection over IPv6 follows it too, as does one whose server moved to the other IP version where your network has that version, where it kept waiting #nostore
* Fix: When your server's dynamic name gets a new address, the app finds it without waiting on a DNS server your network cannot reach, as an IPv6 one where your network has no IPv6 #android
* Fix: Canceling a connect while Android asks for the VPN permission cancels it, where the app reported a timeout #android
* Fix: The system's own start of the VPN, as Always-on's, no longer cancels or stops a connection you began or have, where it could take its place and fail, or stop the VPN #android
* Fix: The VPN's notification no longer comes back for a few seconds after the VPN stops #android
* Fix: With proxies on, the whole tunnel goes through them, over TCP, whatever the Tunnel protocol setting, where with UDP or QUIC it went straight to the server, around the proxies #nostore
* Fix: HTTPS proxies work, where the tunnel went around the proxy's own encryption and failed. An HTTPS proxy needs a certificate your device trusts for the proxy's name or address, as your proxy user name and password go inside that connection; a self-signed one works only once your device trusts it. An HTTPS proxy the app turned off before stays off until you turn it on; one from a list at a bare IP address, with no user name, comes back with the list's next update as an HTTP proxy #nostore
* Update: The app checks your proxies by reaching your VPN server through them, and no one else, where it reached Cloudflare through each; a proxy that shows a certificate of its own for your server fails the check. A proxy whose check fails stays on, where a failed secure handshake, or an HTTP proxy's refusal of your server's port, turned it off for good #nostore
* Improve: With a list of proxies, the app connects as soon as one of them reaches your server, and checks the rest in the background, where it checked the whole list first
* Fix: When none of your proxies works, the app says so, where a proxy that was turned off or never tried, or one that refused its user name and password, made it blame the server; when your server is down behind proxies that work, the app says the server cannot be reached
* Fix: A proxy you turn off while connected stays off, where the VPN could turn it on again #nostore
* Fix: Your proxy list is no longer emptied when the app opens it while the VPN is busy with it, nor when the app and the VPN make it at the same moment #nostore
* Fix: An update of the proxy list from its URL keeps a proxy you have once, where it kept it twice and pushed others out of the list, and keeps its user name and password where the list gives none #nostore
* Improve: The proxy list takes more: addresses parted from their ports by a space, as `1.2.3.4 8080`, with the protocol's name before or after them, as tables give it, IPv6 addresses, `socks://` addresses, read as SOCKS5, and URLs with a query. `http://host:80` keeps port 80, where it became 8080, and the user name and password in an address are kept. In the form for one proxy, a password with characters such as `/`, `#` or `?` works #nostore
* Fix: With your proxies on and none to use, as before your list's first download, the app waits for the list and connects through a proxy, where it connected straight to your server; with no proxy to use at all, Manual proxies with none listed too, it says that no proxy can be reached. A list whose update is set to never still downloads once while it has no proxy to use. With Manual proxies on, the home screen shows Proxies even with none listed #nostore
* Fix: With the kill switch on, the VPN downloads your proxy list from its URL when you connect, where it could not look up the list's address #nostore
* Update: An HTTPS proxy in a list at a bare IP address, with no user name, is used as an HTTP proxy: such a proxy rarely has a certificate your device trusts for its address, and lists say HTTPS for HTTP proxies that carry HTTPS sites #nostore
* Fix: While it connects, the app no longer fetches an address that your server's certificate names, which a certificate shown on the way, by a proxy too, could make any address, reached outside the VPN #nostore
* Fix: When your local network stays out of the VPN, only its IPv6 addresses do, as with IPv4, and the kill switch lets no more through. Other IPv6 addresses that are not public, such as those of a carrier's IPv6-to-IPv4 gateway, went around the VPN. #nostore
* Fix: With Split Domains on, DNS lookups no longer stall: about half of them were held back, and an app waited for its own retry #store
* Fix: With Split Domains on, an app whose server speaks first, as with SMTP, FTP or MySQL, connects after a second, where it waited until it gave up
* Fix: A domain you include in Split Domains goes through the VPN even where Split IPs blocks its address, as the include promises, where its connections were dropped, but for HTTP/3 ones #nostore
* Update: A domain you exclude in Split Domains goes around the VPN even where Split IPs blocks its address, as its HTTP/3 connections did #nostore
* Fix: A site blocked in Split Domains is no longer reachable while an ad shows #nostore
* Fix: Split Domains no longer lets a site's HTTP/3 connection through without its rule when the start of it is late or not whole; that start is dropped, and read again when the app sends it again #nostore
* Update: With Split Domains on, a change to Split IPs or Split Domains while connected ends the apps' open TCP connections, so they connect again under the new rules; an HTTP/3 connection keeps its rule until it ends #nostore
* Fix: Split Domains no longer lets a blocked site through, or an included site out of the VPN, when an app reaches it over HTTP/3 from the same port as another site at the same address, as sites on one content network share an address #nostore
* Fix: A DNS lookup over TCP or over TLS no longer goes outside the VPN while an ad shows, nor, with Split DNS on Always use VPN, where Split IPs excludes your DNS server #nostore
* Fix: With Split DNS on Always use VPN, a name under your network's own DNS domain is no longer looked up outside the VPN. A name that only your network's DNS server knows, such as `nas.lan`, no longer resolves while connected; choose Allow Bypass VPN if you need such names. Where the system does not let the app do this, as Ubuntu 20.04 and 22.04 on a network of that kind that systemd-networkd manages, the app still connects, and those names are looked up outside the VPN #linux
* Fix: The app no longer shows Connected while IPv6 goes outside the VPN: on a computer that has IPv6 but refuses the VPN its IPv6 address, the app does not connect and says why, and it disconnects when such a computer moves to a network with IPv6. A computer with no IPv6 connects as before #windows #linux
* Fix: With Split DNS on Always use VPN, a DNS domain that your network sets while you are connected, as when it renews your address, no longer sends the names under it outside the VPN: the app takes it off within a moment, where the system lets it #linux
* Fix: With Split IPs Via Device, on a network that has no IPv6, IPv6 traffic follows your list, where all of it went through the VPN #ios #nostore
* Update: Split Domains takes no `*`: `example.com` covers the domain and all its subdomains, as `*.example.com` did, and a `*` anywhere else, as `*ads.example.com`, never matched anything. A list with one is refused when you save it, and the app says which entry. A list saved before loses the `*.` at the start of its entries, which changes nothing
* Update: In Split Domains, the most specific domain wins, so you can make exceptions: with `google.com` excluded and `mail.google.com` included, mail goes through the VPN and the rest of Google around it, and a site under a blocked domain can be excluded or included. Block > Exclude > Include decides only for the same domain
* Fix: In Split Domains, an entry that ends with a dot, as `mail.example.com.`, matches its domain, where it matched nothing #nostore
* Fix: A split list that is refused when you save no longer saves the lists above it on the same page #nostore
* Improve: When a split list refuses an entry, the app says why in your language and names the entry; an IP list no longer refuses a comment line that starts with spaces
* Improve: When an ad fails, or the server's address cannot be found, the app says so in your language, where it showed a technical message in English
* Update: The app has a new icon, its name on a ribbon across the top #store
* Feature: The menu links to VpnHood on Facebook, beside LinkedIn, Instagram and X #nostore
* Improve: On Remote Access, you can paste into every box, IP and proxy lists included, a password manager can fill in your sign-in, and any character you type shows
* Fix: On Linux, the VPN no longer fails to start on a network that has only IPv6, where it said it found no network interface #linux
* Fix: On Linux, connecting no longer turns on packet forwarding for the whole computer #linux
* Fix: A split tunneling rule for a domain no longer misses a connection whose first message arrives in parts, as a browser's large TLS hello can #nostore
* Update: On Windows and Linux, the app needs a processor with SSE4.2 and POPCNT, as every processor of the last ten years has; on an older one, the installer stops and says so #windows #linux
* Fix: The VPN no longer stays on Waiting after your device moves to a network that cannot reach the server's address, such as a Wi-Fi without IPv6 after mobile data: it connects again by itself within about a minute

# v9.1.872

* Feature: The app runs on Android TV, and Remote Access lets you set it up from a phone or computer on the same network #android #store
* Feature: The app runs on Apple TV, and Remote Access lets you set it up from a phone or computer on the same network #ios
* Update: UDP has a new protocol; on a server that has not updated to it yet, the app connects without UDP
* Improve: The Android app starts two to four times faster, most of all on budget phones #android #store
* Improve: The Split Apps page opens much faster on phones with many apps, and the app no longer freezes while it loads #android
* Improve: The app draws its screens itself rather than as a web page, and text is easier to read, with more contrast
* Improve: The app no longer needs Android System WebView #android
* Feature: VpnHood! CONNECT works on a computer with no desktop: `sign-in` signs in to your account, asking for your password or reading it from standard input, `sign-out` signs out, and `premium-code` sets a premium code; `connect` then says what is missing rather than the server's refusal #connect #windows #linux
* Feature: Always On comes to Windows and Linux: switch it on in Settings, or with the `always-on on` command on a computer with no desktop, and the VPN connects as the computer starts, before anyone signs in. While the server is out of reach it tries again, waiting longer each time. It stops when you disconnect, when another VPN app takes over, or when the server refuses the connection, and the app says why. On VpnHood! CONNECT it needs premium #windows #linux
* Feature: The report has a Share button on phones and tablets, a Copy button on a computer and a Download button in a browser on Remote Access, so it is easy to send to support
* Update: On Windows the VPN runs as a service: it starts with Windows, the connection no longer depends on the window, and the window and its tray no longer ask for administrator rights. The first time you open this version, your settings, profiles, split lists and sign-in move into the service, and your device keeps its identity #windows
* Fix: On Linux, the app no longer connects while /etc/resolv.conf goes around the VPN's DNS, where a DNS server on the local network saw the names you looked up; the installer and the updater link it, and the app's error says what to do #linux
* Fix: On Linux, a Docker container no longer asks a DNS server on the local network while the VPN is connected, where that server saw the names it looked up: its DNS goes through the VPN #linux
* Fix: On Linux, the installer stops on Alpine and other systems built on musl, where the app cannot run, instead of saying it is installed #linux
* Fix: On Linux, the installer for the wrong CPU stops and says which one to download, instead of installing an app that cannot start #linux
* Improve: On Linux, the installer adds systemd-resolved where the system has no way to set the VPN's DNS, and turns it on where it comes installed and off, as on Arch, as the app cannot connect without one, and keeps the machine's own DNS server; when the app cannot set its DNS, running the install command again fixes it, as its error now says #linux
* Improve: On Linux, the install command works without wget, as on Arch and the base systems of Fedora and its family: it downloads with curl, and the installer adds wget #linux
* Improve: On Linux, the installer adds the libraries the window needs on Fedora, openSUSE, Arch and the distributions built on them too, where it only named what was missing #linux
* Update: On Windows and Linux only an administrator can use the app; on a standard account its window says so #windows #linux
* Update: On Windows and Linux, one VPN app made with VpnHood is connected at a time: connecting another - VpnHood! CLIENT and VpnHood! CONNECT, say - disconnects the first, which says another VPN app took over and stays off, even with Always On, until you connect it again #windows #linux
* Feature: On Windows and Linux, the app from our website updates itself: it downloads each new version in the background and installs it while the VPN is disconnected; Settings > Automatic Updates turns this off. With Always On, the app tells you after a few days, and its Install updates it at once; on a computer with no desktop, the `update` command does the same #windows #linux
* Feature: The Android app from our website updates itself: "Update now" downloads the version made for your phone's processor, with its progress, and the download goes on while the app is closed; then "Install". Android asks once to let the app install apps. An app installed from a store keeps updating there #android
* Feature: An access key's file (.cdy) and its link (vh:...) open in VpnHood! CLIENT, which adds its server, chooses it and says so #client #ios
* Feature: On Windows, an access key's file (.cdy) and its link (vh:...) open in VpnHood! CLIENT, which adds its server, chooses it and says so, as on Android #client #windows
* Update: Access keys start with vh: rather than vh://, so their links open on iPhone and Mac too; a key given out before still works everywhere, and as a link everywhere but on iPhone and Mac #client
* Feature: On Linux desktops that show tray icons (KDE, or GNOME with the AppIndicator extension), the app sits in the tray: it shows the connection, connects and disconnects, and closing the window keeps the app there. The tray icon is the app's own, with the connection's state on its corner #windows #linux
* Feature: On Linux the app has an uninstaller: Uninstall on its menu entry's right-click menu, or `sudo /opt/VpnHoodClient/vhuninstall` (`/opt/VpnHoodConnect/vhuninstall` for CONNECT). Settings and profiles stay for a later install unless you add `-purge` #linux
* Feature: In the EEA, the UK and Switzerland, the app asks in Google's own form before its ads use your data, and Settings > Privacy > Ad privacy choices changes your answer #android #connect #store
* Feature: In the EEA, the UK and Switzerland, usage data stays off until you agree: the first-run page asks once, with a box you tick yourself, on Google Play and after this update too #android #windows #linux
* Update: VpnHood! CLIENT on Windows, on Linux and from our website shares anonymous usage data as its Google Play build does, and shows the switch that turns it off in Settings > Privacy #client #windows #linux #android
* Update: The Android app from our website no longer contains AppsFlyer, so it no longer reports which link it was installed from #android #connect
* Update: The app's name on iOS is written as on its other platforms, VpnHood! CONNECT #ios #connect
* Update: On a plan with a speed limit, the first megabytes after a pause go at full speed, so pages load quickly, and only steady heavy use is held to the limit
* Improve: Buying on the website opens the checkout in the app's language #connect
* Feature: In Cloak Mode, the Protocols page has Block UDP in other apps, which stops all UDP except DNS; voice and video calls and games that need UDP stop working with it
* Update: The Protocols page tells two QUICs apart: the switch is now Block QUIC in other apps, and TCP, UDP and QUIC sit under a heading of their own, Tunnel protocol
* Fix: The home page shows CLOAK whenever Cloak Mode is on, also when the server or the Split Domain settings turn it on, and no longer shows it when the server keeps it off
* Fix: Split Local Network does what it says: on, local devices such as a printer or a TV are reached directly; off, their traffic stays in the VPN. It did the opposite while Allow Split Tunneling was off, or on a server that carries local addresses
* Fix: With "Share anonymous usage data" off, the app no longer reports each start, nor the VPN each connection and its usage, and turning it off while connected stops the VPN's reports at once #android
* Fix: Where the app asks you to accept its terms at first run, it sends no usage data before you accept them #android #windows #linux
* Fix: A VPN started without opening the app - always-on, the quick-settings tile, the phone's VPN settings, or the system restarting it - follows your latest settings, "Share anonymous usage data" among them, and the server and location you chose, never a server you removed #android #ios
* Fix: Where Google Play works only through the VPN, the app's update now comes once you connect #android #store
* Fix: "Check for update" always answers - you have the latest version, or it could not check - and shows the update's notice even after you chose Later #android #ios #windows
* Fix: The app's language can be set in your device's settings as well as in the app, and each shows the other's choice; the app no longer puts back its own at the next start #android
* Fix: The app's language can be set in your device's settings as well as in the app, and each shows the other's choice: the app's page in Settings has a Language row when the device has more than one language #ios
* Fix: On Android 13 and older, the app connects to a server whose certificate is one of Let's Encrypt's new ones; its certificate check refused it #android
* Fix: On Android 7.0 to 8.1, the app no longer closes at once every time it starts, and on 7.0 it can check for updates, and the app from our website can download them #android
* Fix: On Android, the app no longer closes when you connect or disconnect just as a connection is ending, when you connect again right after a disconnect or a failed connect, or, on Android 12 and older, when Android's quick settings restart just as they show the app's tile #android
* Fix: On Android, going back after an access key's link opened the app over itself no longer leaves the app unable to ask for the VPN permission ("Please open the app and grant VPN permission"), to sign in, to buy or to show ads #android
* Fix: On some phones, the quick-settings tile and the app no longer stall as they start, where Android could say the app isn't responding #android
* Improve: The Quick Settings tile no longer starts Firebase in its own process, so it appears faster on low-end devices #android #connect
* Fix: On Android, a server added from a link or a key file shows on the home page at once and stays selected, and its message no longer says "updated" for a new one; a link that opens the app before you have accepted its terms adds its server once you accept #android
* Fix: When the app was updated while connected, it now opens on Disconnected instead of saying "VPN service encountered an issue" #ios
* Fix: When the app was updated or force stopped while connected, or the phone restarted, it now opens on Disconnected instead of saying "VPN service encountered an issue" #android
* Fix: On Android, Cancel on the system's VPN connection request now stops connecting, instead of showing the request again #android
* Fix: On Android, the VPN connects when your split by IP addresses on the device leaves out a range that ends just before 127.0.0.0, such as 126.0.0.0/8; it failed with "Bad address" #android
* Fix: Your settings and servers now go into your phone's backup and come back on a new phone - the backup used to be too big for Google's limit - while your sign-in, the app's logs and its unpacked files stay on the phone they belong to #android
* Fix: Your settings and servers now go into your phone's backup and come back on a new phone, while your sign-in, the app's logs and its unpacked files stay on the phone they belong to #ios
* Fix: On a slow connection, an ad you chose to watch - Watch Ad, Free Server by Ad, or more minutes for your session - is no longer cut off while it is still loading #android #connect
* Fix: "Forgot password" on the sign-in form opens the account website's password reset page; it opened the site's home page #connect
* Fix: After you delete your account, a device still signed in to it signs out, rather than quietly signing in again and making you a new account #connect
* Fix: The Connect APK from GitHub now applies the app's remote settings, as every other Connect build does #android #connect
* Fix: A big upload over a slow connection no longer holds up the device's other traffic, such as browsing
* Fix: A connection whose VPN adapter stops on its own, or is disabled under it, now ends with an error, instead of staying connected in name while the device's traffic goes around the VPN; on Windows, disconnecting or the reconnect after a network change could rarely crash while traffic was flowing #windows #linux
* Fix: On Linux without systemd-resolved, the VPN never set its DNS servers, so DNS went around the VPN, and its DNS server stayed in resolv.conf after disconnecting; resolvconf now sets and removes them, and where it cannot - NetworkManager without systemd-resolved, as Arch-based systems have by default - connecting stops with an error that says what to turn on #linux
* Fix: On Linux, signing in and buying from the app's window work, and the checkout opens in your own browser #linux #connect
* Fix: On Linux desktops such as Lubuntu, connecting and disconnecting no longer pop up network notices, one of them saying your Ethernet connection was lost #linux
* Fix: On Linux, the installer sets up MsQuic, for the QUIC channel - it never found MsQuic's installer, and the app used TCP - on more distributions too: openSUSE, Arch-based ones such as EndeavourOS and Manjaro, and those built on Ubuntu, Debian or RHEL, such as Linux Mint, Pop!_OS, Rocky Linux and AlmaLinux. It installs ICU where it is missing, as on Debian 13's cloud image, where the app did not start #linux
* Fix: On Linux, the app's installed files belong to root; they kept the user id of the machine that built them, so an account with that id could replace what the VPN service runs as root #linux
* Fix: On Linux, the install command in the Linux guide works (sudo su -c "bash <(…)"; the installer prints it when run without root); installing or updating removes the downloaded package, an update keeps only the three newest versions and no longer leaves the VPN service stopped when its package does not unpack, and a no to starting at boot no longer turns off updates #linux
* Fix: The system could kill the app ten seconds after a refused VPN service start instead of the service stopping cleanly #client #android #store
* Fix: Online games that send large packets, such as Counter-Strike 2 and Dota 2 on Steam, work through the VPN; every packet over 1280 bytes was dropped. A VpnHoodServer of your own needs this release too
* Improve: When a server on a dynamic DNS name gets a new address while you are connected, the app finds the new address and connects again by itself, unless it is set to UDP #android #ios #windows #linux

# v8.1.851

* Fix: Rare crash after a cancelled Google sign-in or when the VPN service answered late #android #connect #store
* Fix: The system could kill the app ten seconds after a refused VPN service start instead of the service stopping cleanly #android #store
* Fix: Crash when Google Play reported a purchase result without a purchase #android #connect #store
* Fix: Sign in with Apple could occasionally never finish #ios #connect

# v8.1.849

* Improve: Much faster download speed #ios #store
* Improve: Terms of Use and Privacy Policy are now reachable from the subscription screen, not only from Settings #store
* Improve: Legal links across the app now use the standard open-in-new-window icon, and the two links on the first-run screen are no longer crowded together
* Improve: Speed and stability #store

# v8.1.846

* Feature: Support QUIC on all platforms #store
* Feature: Split DNS — DNS queries now follow your split tunneling rules, so bypassed apps and sites resolve outside the tunnel #store
* Feature: Unrouted IP protection — choose to block or bypass destinations the server cannot route, so traffic never leaks silently
* Feature: Split tunneling master switch — one tap keeps all traffic inside the VPN and blocks what the server cannot carry
* Feature: IPv6 option to block or bypass IPv6 when the server does not support it
* Feature: Built-in report viewer — view and share diagnostic reports right inside the app
* Improve: Sign out, delete account and remove premium code now show progress while they work #connect
* Improve: Shorter first-run privacy summary, now translated into every supported language #connect
* Improve: Quick Launch tile reliability #android
* Improve: Split tunneling
* Improve: Initialization speed when using split tunneling by country
* Improve: SOCKS & HTTP proxies stability
* Improve: Memory usage & stability #store
* Fix: Deleting your account on one device left it visible, and still signed in, on your other devices #connect
* Fix: Signing out could take away an access code that was still paid for #connect
* Fix: Premium features stayed unlocked locally after a subscription had expired
* Fix: Windows and Linux shipped without the default server, leaving the server list empty on first run #connect #windows #linux
* Fix: A stray UDP packet could permanently stop unrelated UDP flows sharing the same server port
* Fix: UDP flows sending without replies for over a minute could no longer receive responses
* Update: Removed the legacy UDP proxy and the server's UseUdpProxy2 option; the shared UDP proxy is now always used and behaves as a port-restricted NAT
* Update: Changing split-country, split-ip and split-domain filters no longer needs a reconnect

# v7.9.811

* Update: Huge performance improvement in Cloak Mode
* Fix: Lost connection after switching from mobile data to Wi-Fi on Android
* Improve: Speed and stability

# v7.8.802

* Feature: Split Tunneling by Domain 
* Fix: Minor UI issues and performance improvements

# v7.7.799

* Fix: freeze connection after network change or restroe from hypernation

# v7.7.798

* Fix: Could not establish certain connections in Cloak Mode, such as FTPS

# v7.7.797

* Update: Allow retrieving premium code after in-app purchase via Google Play
* Fix: UDP protocol issues on certain networks and devices
* Fix: Google Play premium purchase issues
* Fix: Installation failure on some Android devices due to missing CPU architecture support

# v7.7.792

* Fix: Crash on some Android devices at startup
* Fix: Reconnection required after network failure when using the TCP protocol
* Update: Translate country names

# v7.6.787

* Fix: Android: UDP issue on Android
* Fix: Android: Added "Android Auto" to the supported apps list
* Update: UDP protocol updated; clients must upgrade to the latest version
* Feature: Split Countries by Exclusion List
* Feature: Protocol Version 11 � updated UDP protocol
* Feature: Support for HTTP, HTTPS, SOCKS5, and SOCKS4 relay proxies

# v7.5.780

* Fix: Unable to connect to some servers when the client has IPv6 enabled

# v7.5.779

* Fix: Android: Backbutton does not work on some Android devices
* Fix: PrivateDNS
* Fix: Crashed after disconnecting on some devices

# v7.5.776

* Fix: Android: Crash on some Android devices

# v7.5.771

* Fix: Diagnoser shows a wrong NoErrorFoundException
* Fix: Android: Back button does not work on some pages
* Update: Upgrade to .NET 10
* Improve: Speed and stability

# v7.3.767

* Fix: Remove premium code
* Fix: The unstable status #

# v7.3.766

* Fix: Windows: Clean up and disconnect on pressing the exit menu
* Fix: Linux: Adapter issue on EndeavourOS
* Fix: Linux: Could not start on some linux distributions
* Fix: Auto Cloak mode when the server enforces it
* Update: Protocol Page
* Update: Improve pages & UI

# v7.3.759

* Fix: Linux: Client stops after 60 minutes
* Fix: Linux: Prevent multiple instances
* Feature: Add French & Italian languages
* Feature: Android: Detect when the VPN is disconnected by another VPN app
* Feature: Add Badge Information Page on home screen
* Update: Improve pages & UI

# v7.3.752

* Fix: Unable to close the Quick Launch pop-up on Android
* Fix: False positive ad blocker detection on some devices
* Fix: Negative speed issue
* Fix: Restoring the notification icon on Windows after restarting Windows Explorer
* Fix: Access to the local network when IncludeLocalNetwork is enabled
* Fix: Freeze on loading Ad on some devices
* Feature: Internal Ad Provider
* Feature: Show more details in connection progress
* Feature: Allow setting custom DNS servers
* Feature: Add remote access to the VpnHood Client by debug commands

# v7.3.748

* Fix: Minor UI issues and translations

# v7.3.748

* Feature: Detect device ad blocker using DNS over TLS  
* Feature: Allow to disable VpnHood Cloak mode
* Feature: Smart prompt for user reviews  
* Update: Improved ad loading performance  
* Update: Load ads when DNS is configured  
* Update: Increase connection timeout
* Fix: InAppReview
* Fix: UDP Channel on android

# v7.3.737

* Fix: Preload ad in some regions
* Fix: Critical issue: Random inability to connect at startup
* Fix: Internal crash in logger when closing the service
* Fix: VpnService is unreachable
* Fix: Android: Always-on VPN
* Feature: Show unstable connection
* Feature: Custom Server Address for each access token
* Update: Android: Postpone asking for QuickLaunch

# v7.3.734

* Fix: Drop brodcast packets
* Fix: Memory Leak!
* Fix: Could not start VpnService
* Improve: Windows: Faster connection
* Improve: Some error messages
* Improve: Ad management

# v7.2.728

* Feature: Linux Client

# v7.1.725

* Feature: Support reserve proxies like Cloudflare
* Improve: Performance and stability
* Fix: Windows: Windows 10 Compatibility

# v7.1.713

* Fix: Android: Fix a crash on a few devices at startup
* Fix: Exclude local network on some devices
* Feature: Windows: Digitally sign the installer
* Improve: Logging & Disconnection messages

# v7.1.712

* Improve: Improve performance and stability
* Improve: Windows: Digitally sign the installer
* Update: Remove legacy protocol

# v7.0.708

* Fix: IPv6 ping
* Improve: Drastically improve performance and stability
* Improve: Drastically reduce memory usage
* Update: User WinTun as the default tun driver for Windows

# v6.0.702

* Fix: Update url for VpnHoodConnect app #connect

# v6.0.701

* Fix: Windows: Add Firewall rules on startup
* Fix: Android: Shows premium servers in the free section

# v6.0.696

* Fix: Instability of pressing the connect and disconnect buttons
* Fix: Up speed and down speed show in the wrong place
* Fix: Android: VpnKey remains connected after disconnect
* Feature: Windows: Allow use IPv6 even when client does not have IPv6
* Improve: Watching media streaming
* Improve: Performance and stability
* Improve: UDP Speed

# v6.0.676

* Fix: Improve security by blocking multicast traffic
* Fix: No internet connection on some devices
* Fix: Android: Menu goes beneath system tray
* Fix: Some ANR and crashes
* Fix: Connect/Disconnect issues
* Feature: Android: Using a separate process for VPN service
* Feature: Android: Edge-to-Edge UI
* Improve: virtual ip allocation
* Improve: UI

# v5.1.654

* Fix: IPv6 ping
* Fix: Playing animation while login with Google
* Fix: Connection is already in progress by changing the location

# v5.0.645

* Improve: Improve performance by reducing memory allocation
* Improve: Improve UI
* Feature: Add statistics page

# v5.0.635

* Fix: Sign-out from account
* Improve: Optimizing CPU and GPU usage during the playback of Ads and animations
* Feature: Add AppIpFilters to the settings page
* Feature: Add VpnAdapterIpFilters to the settings page
* Update: Improve ping performance
* Update: Add Profile Name as session name in android VpnService
* Update: Automatically disconnect when a change in settings requires reconnection

# v5.0.630

* Fix: Show old tokens

# v5.0.629

### Client

* Update: Improve logging by showing memory usage
* Fix: Startup crash on some devices
* Fix: Diagnostic could not be canceled
* Fix: Could not postpone update on web distribution
* Fix: Default device language auto-detection
* Fix: Could not select some token
* Fix: Detect client country to exclude my country

### Server

* Update: Move server's releases repository to https://github.com/vpnhood/VpnHood.App.Server/releases

# v5.0.622

### Client

* Feature: Improve premium sessions
* Feature: Update server token from multiple URLs
* Feature: Handle Trial Session
* Feature: Drop QUIC in protocol
* Feature: Protocol Version 6
* Feature: Add Portuguese (Brazil) language
* Improve: Add a search box to the app filter page
* Improve: Enhance support for legacy WebView
* Improve: Improve initialization speed to exclude my country
* Improve: Diagnostic wrongly reports your internet may not be stable
* Improve: Check for the latest version after the connection is established
* Update: Translate many error messages
* Update: Add token tags
* Update: Add server tags
* Update: Generate anonymous client ID from device ID
* Update: Detect client country to exclude my country
* Fix: Startup crash on some Android devices
* Fix: IPv6 Ping

### Server

* Fix: Server listening to a test IP
* Fix: IpV6 Subnet in auto IP configuration
* Fix: IPv6 Ping
* Feature: Allow to config swap file size
* Feature: Allow to config UdpClient buffer size
* Feature: Protocol Version 6
* Feature: Allow to config TcpCongestionControl on Linux
* Update: File server-internal token format
* Improve: Bulk sync to AccessManager

### Development

* Update: Migrate to .NET 9.0
* Update: Use composite API for SPA


# v4.6.557

### Client

* Fix: ADs providers
* Feature: Implement InMobi ads

### Server

* Fix: Wrong IP in Default FileAccessServer Endpoints
* Fix: Could not use UDP when listening to all IPs

# v4.6.553

### Client

* Fix: Could not open websites on some devices
* Fix: "Connection is already in progress" error when the connection is already established
* Fix: Android: IPv6 over IPv4

### Server

* Feature: Linux: Add or remove listener IPs on the server at runtime via "AddListenerIpsToNetwork"
* Fix: DNS list

# v4.6.546

### Server

* Fix: AddressFamilyNotSupported error when server does not have IPv6

# v4.6.544

### Client

* Fix: App Filter does not work when no app is selected
* Fix: Exclude the ad tracker from the tunnel
* Fix: Exclude My Country
* Fix: Could not set MTU error
* Fix: Android: InApp Update 
* Fix: Android: VPN Service remains in memory after disconnect
* Feature: Report unreachable servers
* Feature: Add domain filtering to engine
* Feature: Add log to Android logcat
* Feature: Try to find a reachable server among endpoints
* Feature: Implement ChartBoost ads
* Update: Improve performance and memory usage
 
### Server

* Feature: Support multiple redirect endpoints
* Update: Use Cloudflare for detecting the server's public IP
* Update: Improve performance and memory usage

# v4.5.535

### Client

* Improve: App Filter page
* Improve: Android TV
* Update: Use Interstitial Ad instead of rewarded
* Update: Show client country when Exclude My Country is enabled
* Feature: Support multiple ad networks
* Feature: Add Turkey, German, and Hindi languages
* Fix: Some error message after disconnection
* Fix: Disconnect button doesn't work while connecting

# v4.5.522

### Client

* Update: Disable "Exclude My Country" when unable to load the IP location database
* Update: Automatically disconnect client after changing exclude my country settings
* Improve: Performance & Speed on the connection when the user has selected exclude my country
* Fix: Freeze network on some situation

### Server

* Update: Improve performance

# v4.5.520

### Client

* Feature: Allow to select servers by country if the server supports it
* Feature: Auto pause and resume when the server is not reachable
* Update: User IncludeIpRanges and ExcludeIpRanges in settings instead of CustomIpRanges
* Update: Try to fix accesskey when it is not valid by missing the padding characters
* Update: Countries IP ranges
* Fix: Some wrong message in disconnect

### Server

* Improve: Optimize server reconfiguration at runtime
* Feature: Support selecting server location when controlled by HttpAccessManager
* Feature: Enable hot restart for FileAccessManager
* Deprecate: ServerProtocol Version 2 (451) is deprecated and no longer supported

# v4.4.506

### Client

* Update: Android: Show Notification & QuickLaunch Request after connect
* Update: Display AD without VPN
* Fix: Android: Crash when starting as always-on, but there is no selected server
* Fix: Android: importing access key by file
* Fix: minor issue in disconnect messages
* Deprecate: ServerProtocol Version 2 (451) is deprecated and no longer supported

### Server

* Update: Support Flexible Ad

# v4.4.500 

### Client

* Update: Retry failed connection if the access token is updated from the server token URL
* Update: Move VpnHood Public Servers to VpnHood Connect App
* Fix: Ad service
* Fix: Sometimes the connect button didn't disconnect the current connection
* Fix: Android: Crash on disconnect
* Fix: Android: Diagnoser mistakenly shows "Connection is not stable"
* Fix: Android: Google Play Update
* Update: Android: Improve Android TV

### Server

* Feature: Ad reward service

# v4.3.485

### Client

* Feature: Accept DNS Servers from the connected Server
* Feature: Multi-language Support (Arabic, Chinese, English, Persian, Portuguese, Russian, Spanish)
* Feature: Support Billing integration
* Feature: Implement Google Billing
* Feature: Support Interface for Account integration
* Feature: Implement VpnHood Store Account
* Update: Improve UDP performance
* Update: Prepare to migrate VpnHood public servers to VpnHood Connect

### Server

* Feature: Configure DNS Servers for the connected clients
* Update: Support multiple certificates
* Update: Configure timeout for HTTP-01 DNS challenge 
* Update: Faster shutdown

# v3.3.475

### Client

* Feature: Update UI when the server does not support UDP tunnel
* Fix: Crash when pressing "Disconnect" while connecting
* Fix: Remove the "No data has been received" message before the connection is established
* Update: Protocol Changed: Server sends UdpPort instead of UdpEndPoints

### Server

* Fix: Crash when pressing "Disconnect" while connecting
* Update: Protocol Changed: Server sends UdpPort instead of UdpEndPoints
* Feature: Support HTTP-01 DNS challenge to auto-verify domains

# v3.3.463

### Client

* Fix: The "Connect" button for free public servers does not work under certain circumstances

# v3.3.462

### Client

* Fix: Pull the recent tokens from the server & URL

### Server

* Fix: Push the recent tokens to clients

# v3.3.454

### Client

* Update: New Access Token format
* Update: Use OS encryption for TLS
* Feature: Enable updating server endpoints by Url
* Feature: Display token expiration if it exists
* Feature: Update server token URL from the server
* Feature: Android: Prompt for the update by Google Play if possible
* Feature: Android: Support opening (KEY) as VpnHood Key file
* Fix: Windows: Freeze network after auto-reconnect redirects to a new server
* Deprecate: Server ProtocolVersion 3 is deprecated and no longer supported

### Server

* Feature: Generate encrypted server token to client update server endpoint from a URL
* Update: Move some File Access Manager options from the gen command to config
* Update: Return 401 instead of 400 for invalid request
* Update: Use OS encryption for TLS
* Update: Redact more data in server logs
* Deprecate: Server ProtocolVersion 3 is deprecated and no longer supported

# v3.2.439

### Client

* Update: Improve Performance
* Feature: Add the initializing state to the connection state
* Feature: Android Set the navigation button background color

### Server

* Update: Improve Performance
* Update: Improve error reporting to access manager
* Update: Improve reporting state to access manager
* Fix: Server doesn't start when there is no local IpV6
* Fix: Server freezes when default UDP port is not available
* Fix: Send status even if server configuration is not successful
* Security: Updating AccessManaget token

### Developer

* Upgrade to .NET 8
* Android: Migrate from Xamarin to .NET Android Application
* Android: Upgrade to Android API 34

# v3.1.436 

### Client

* Update: Improve UI
* Fix: Android: Keyboard cover input fields in the UI
* Fix: Android: Frequently asking to add the system tile

# v3.1.430 

### Client

* Update: Improve UI
* Update: Windows: Remove from the taskbar on minimize
* Update: Android: Ask for notification permission
* Update: Android: Add compatibility to Android 6 & 14
* Feature: Android: Register vh and vhkey intent for importing access key
* Feature: Android: Add quick settings tile
* Fix: Android: Requesting permission for notification
* Fix: Windows: Restore Windows state to normal when user clicks on the system tray icon
* Fix: Improve disconnecting speed

### Developement

* Client: Update SPA to VUE 3 and TypeScript
* Client: Create Api.ts generated for TypeScript by nswag

# v3.0.429

### Client

* Android: Fix not showing apps in AppFilter

# v3.0.428

### Server

* Fix: Certificate was not updated immediately by Access Manager
* Fix: AutoUpdater

# v3.0.427

### Client

* Feature: Android: Support opening (key) as VpnHood Key file
* Update: Windows: Fix Windows Firewall Configuration
* Update: Windows: Set fixed window size

# v3.0.423

### Client

* Feature: Android: Support opening Cinderella file (CDY) as VpnHood Key file
* Feature: Android: Changing file signature for no-google-store APK
* Update: Remove the legacy Protocol Version 3
* Update: Improve performance and battery usage
* Update: Android: Minimum requirement has been increased to Android 6.0 (Marshmallow)
 
### Server

* Update: Remove the legacy Protocol Version 3
* Fix: Collection was modified error, which caused connection freeze temporary
 
# v3.0.416

### Client

* Feature: Offer Premium if VpnHood Public server selected

# v3.0.412

### Client

* Fix: Invalid UDP packet signature
* Fix: Android: setMetered error

### Server

* Fix: Invalid UDP packet signature
* Update: Reduce server default logging

# v3.0.411

### Client

* Feature: Client Protocol Version 4 
* Feature: TCP connection reuse
* Feature: Allow Drop UDP packets
* Feature: Add IPv6 support to country exclusion/inclusion
* Update: Improve reliability
* Update: Improve logging by adding channel Id
* Update: Include internal exception messages and stack trace in the diagnostic file
* Update: Improve connection speed
* Fix: Some UDP Packet loss
* Fix: Android: VpnHood system notification
* Fix: Remain in Disconnecting state
* Fix: Windows: VpnHood Window display can't reach this page instead of UI
* Warning: Preparing to deprecate v2.8.361 (Protocol Version 3)

### Server

* Feature: Server Protocol Version 4 
* Feature: TCP connection reuse
* Update: Improve reliability
* Update: Improve logging by adding channel Id
* Update: Returns bad request for any unknown or unauthorized access
* Fix: Server Kernel SendBufferSize
* Fix: ClientCount report 0 in the FileAccessManager log
* Fix: Some UDP Packet loss
* Fix: Reporting CPU usage
* Warning: Preparing to deprecate v2.8.361 (Protocol Version 3)

### Development

* Update: Use IAsyncDisposable
* Update: Improve tests and make them faster
* Feature: Add graceful disconnection


# v2.9.370

### Server

* Fix: Restart listener on servers by UdpEndPoints changes

# v2.9.369

### Client & Server

* Feature: Use shared UDP port 
* Feature: Improve protocol anonymity and anti-fingerprinting for UDP 
* Feature: Add Server Secret in addition to session secret
* Update: Improve security, performance, and battery usage
* Update: Remove excessive error logs on disconnecting
* Update: 64-bit session Id
* Update: Client Protocol Version 3
* Update: Server Protocol Version 3

# v2.8.361

### Server

* Feature: Enable hot reconfigure for VpnHood Server TCP listener to avoid unnecessary restarts on unchanged endpoints
* Update: Replace AllowIpV6 to BlockIpV6
* Update: Improve server security 

# v2.8.360

### Client

* Fix: Used traffic was not displayed correctly

### Server

* Fix: Used traffic was not reported correctly

# v2.7.357

### Client

* Fix: Windows: Too long filter expression error

# v2.7.356

### Client

* Feature: Windows: Add "Open in Browser" item to system menu
* Update: windows: ""Open in browser" if WebView is not initialized properly

### Server

* Feature: Merge Server Configuration
* Fix: Setting TCP kernel buffer
* Fix: Error in parsing IPNetwork as Range
* Update: Move NetFilter event from log to track
* Update: Set Send Kernel TCP buffer sizes
* Update: Use 24h in filename in track archives

# v2.7.350

### Client

* Feature: Follow server-supported networks by IP range
* Update: Performance improvement
* Windows: Fix Auto Updater

### Server

* Feature: Filter server local networks
* Feature: Filter networks by IP ranges
* Fix: Missing some NetProtector log
* Fix: Windows: AutoUpdater
* Security: Always block access to loopback addresses
* Update: log file archive format

# v2.6.346

### Client

* Update: Improve stability when using no UDP mode

### Server

* Feature: Improve stability by adding lifetime to TcpPacketChannel
* Fix: IpV6 detection

# v2.6.342

### Client

* Fix: UDP port memory leak
* Feature: Notify when a new version is available
* Update: Add the build version on the top right of the screen
* Update: Windows: Switch to MSI package to prevent False positive virus detection

### Server

* Fix: UDP port memory leak
* Update: Separate new/close session logs
* Update: Improve log format
* Update: Change log files extension from txt to log

# v2.6.339

### Server

* Feature: Report server public IPs to log
* Update: Improve IPv6 stability

### Server

* Fix: It doesn't generate log
* Feature: Add Linux-arm64 installation

# v2.6.336

### Client

* Update: Optimizing UDP Processing
* Update: Improving Garbage Collector
* Update: Async Disposal
* Update: Windows: Upgrade WinDiver to 2.2.2
* Update: Improve performance

### Server

* Feature: Allow disabling LogAnonymizer in the server config
* Feature: NetScanner protector
* Feature: Access ServerConfig overwrite
* Feature: UdpProxyPoolEx
* Update: Optimizing UDP Processing
* Update: Reporting improved; prevent too many duplicate errors
* Update: Windows updater write its log
* Update: Improve performance
* Update: Add NetScan to Track log
* Update: Improve the Tracer Log File format
* Fix: File Access Server throw access volatile randomly
* Fix: Disconnecting Idle users after an hour of inactivity of FileAccess Server
* Fix: Linux Auto Installation
* Fix: Too many session recoveries after hot restart

# v2.6.329

### Server

* Fix: Report CPU Usage on Linux
* Fix: Windows Server Auto Update
* Fix: Windows Auto Install
* Fix: Stop accepting connection on specific errors
* Update: Report more config on start up

# v2.6.327

### Server

* Fix: Error on centos
* Feature: Report CPU usage to access server
* Feature: Add TcpConnectWait control
* Feature: Add TcpChannelCount control

# v2.6.326

### Client

* Feature: Windows: Compile as Win-x64. NET runtime is not required anymore
* Feature: Windows: WebView2 is optional. Run UI in the default web browser if WebView2 was not installed
* Fix: Unable to connect to IpV6 supported site on chrome when server IpV6 is not configured
* Fix: Hold some TCP connections
* Fix: The client tries to connect to the IPv6 endpoint regardless of its connectivity
* Fix: Show Blank screen
* Update: Restore auto-reconnect
* Update: Improve performance and memory usage
* Update: Windows x86 (32-bit) is not supported anymore

### Server

* Feature: Report IPv6 support to client
* Feature: Add -domain to File AccessManager to set access-key endpoint will set to certificate domain
* Fix: Update Script doesn't work
* Fix: Hold some TCP connections
* Fix: Delay in showing command-line helps for File Access Server
* Fix: "Sequence contains no elements" Error when could not find any Public IP
* Update: Improve performance and memory usage
* Update: Improve Logging
* Update: Change config JSON property name for SessionOptions and TrackingOptions

# v2.5.323

### Client

* Update: Improve messages of disconnection reason
* Feature: Replace Always ON with auto-reconnect
* Fix: Anonymize VpnHood Server IP in diagnose  
* Fix: Windows Installer

### Server

* Update: Improve Log for AccessManager API CALL
* Update: Port Tracker
* Update: Improve session recovery
* Fix: Critical bug that consume much resources

# v2.4.321

### Server

* Update: Remove extra trace log from OS

# v2.4.320

### Client

* Update: Upgrade to .NET 7

### Server

* Feature: Compile as a self-contained; No need for .Net Framework Runtime
* Update: Upgrade to .NET 7
* Update: New Installation For Linux 
* Update: New Installation For Windows Server
* Update: New Installation For Docker
* Update: Improve logging
* Update: Removing App Launcher project
* Fix: Error on Windows Server. unsupported option or level was specified in a getsockopt or setsockopt call
* Fix: Archiving the log file when another instance of the server is already running
* Fix: Preventing running multiple instances from once location

# v2.4.318

### Client

* Feature: Show a message a device disconnected by your device
* Feature: Android TV support
* Update: Updating IP Location Database
* Update: Improve Client Battery Usage
* Update: Show SupportId (sid) to servers list
* Update: Remove Legacy AccessKey support
* Fix: Randomly select previous profile in UI

# v2.4.310

### Client

* Update: Removing Google Ads

# v2.4.307

### Client

* Feature: Add basic advertising support. Ouch!
* Update: Upgrade to android 12.1

# v2.4.304

### Client

* Fix: Trimming AccessKey
* Update: Improve detecting countries

### Server

* Fix: Nlog doesn't log some events
* Fix: Docker Installation on ubuntu
* Update: Add destination port in tracking

# v2.4.303

### Client

* Update: Simplify Client's Country exclusion

### Server

* Update: Improve Session Management

### Developer

* Update: Move VpnHood.Core.Client.WebUI to a standalone repo

# v2.4.299

### Client

* Fix: Windows: Installation Package

# v2.4.297

### Server

* Fix: Reporting Negative usage

# v2.4.296

### Client

* Fix: Windows: WebView2 could not be installed on some devices

### Server

* Feature: Add Linux docker package
* Update: Sync all active sessions to access the server every few minutes
* Fix: Maintenance mode detection
* Fix: Synching sessions to access server on shut down

# v2.4.295

### Client

* Update: Tune TCP connections for games
* Fix: Error when setting VpnAdapter include filter

### Server

* Feature: Server sends its last config error to access server
* Fix: TcpHost is already Started error
* Fix: Linux installation on some distribution
* Fix: LogLevel.Trace in DiagnoseMode

# v2.4.292

### Client

* Update: Improve stability and memory usage

### Server

* Update: Use keep-alive for TCP timeout
* Fix: Double Configure at startup
* Fix: Sending multiple requests to access server for session recovery
* Fix: Memory leak! Some dead sessions remain in memory
* Fix: Memory leak! TcpProxy remains in memory when just one peer has gone
* Fix: Memory leak! UdpProxy remains in memory
* Fix: Unusual Thread creation
* Fix: UDP Packet loss

# v2.3.291

### Client

* Fix: Android: Improve performance and stability in Android
* Fix: Add time-stamp to logger

### Server

* Update: Move Sessions options to AccessManager via ServerConfig
* Fix: Catch a lost packet when removing TcpPacketChannel

# v2.3.290

### Client

* Fix: Crash on Android 12

### Server

* Feature: LocalPort and ClientIP Tracking Options
* Update: Set default port for -ep command
* Update: Use NLog.config in app binary folder if it does not exists in working folder

# v2.3.289

### Client

* Update: Add Logging Policy Warning
* Update: Create Private Server Link

### Server

* Update: Linux: Some issue in installation
* Fix: Maintenance mode detection

# v2.3.287

### Client

* Update: Upgrade to .NET 6
* Update: Diagnose just check some HTTPS sites to check internet connectivity
* Update: Windows: Disable right click on App WebView
* Fix: Not a valid calendar for the given culture

### Server

* Update: Upgrade to .NET 6
* Update: Configuration by access server
* Feature: Close session faster by handling client bye request
* Fix: Redact IP addresses in the log 

# v2.2.283

### Client

* Feature: Allow to have multi-endpoints in AccessToken
* Feature: Create IPv6 tunnel when a client has access to a server by IPv6
* Feature: Add "Exclude Local Network" to UI settings
* Fix: UDP Channel

### Server

* Feature: Dynamic configuration from AccessManager
* Feature: Multi listeners for different EndPoints
* Fix: Few bug in disposing
* Fix: Linux: systemctl restart VpnHoodServer 

# v2.1.276

* Feature: IPv6 Support
* Fix: Some packet loss in ping 

# v2.1.276

* Feature: IPv6 Support
* Fix: Some packet loss in ping 

# v2.0.272

* Feature: Block all IPv6 Global Unicast to prevent leak 
* Fix: Android: Vpn Connection keeps open after disconnecting
* Fix: Android: Crash in android 5.1
* Fix: IpFilter miss some IPs of countries
* Update: Improve the speed of establishing the connection

# v2.0.271

### Client

* Feature: Server Redirection
* Feature: Server Maintenance mode detection
* Feature: Validate packets integrity in UdpChannel
* Update: Android: Hide notification icon on the lock screen
* Update: Improve Performance and Memory usage
* Change: Stop supporting the old version
* Fix: Instability in reconnecting and disconnecting
* Fix: IpFilter didn't work properly when more than one country was selected
* Fix: Android: System Notification remain connected after disconnect
* Fix: Android: Some Apps were not shown in the AppFilter list (Require Permission: QUERY_ALL_PACKAGES)
* Fix: Android: Crash if a selected app in AppFilter does not exist anymore
* Fix: Android: Crash after disconnect

### Server

* Feature: Host Restart with REST access server (No UDP yet)
* Feature: Validate packets integrity in UdpChannel
* Update: Stop supporting the old version
* Update: Improve Performance and Memory usage
* Update: New REST AccessManager protocol
* Change: Stop supporting the old version

### Developer

* Update: Respect C# Nullable Reference Types
* Update: Mass Code cleanup
* Update: Decouple access manager from server to access server

# v1.3.254

### Client

* Feature: Android: Add Manage button to the system notification
* Fix: Casual packet loss!
* Fix: Empty error message after immediate disconnection
* Fix: Could not open the Protocol page
* Fix: Android: No window open by pressing menu items
* Fix: Windows: Could not load WinDivert

### Server

* Fix: Casual packet loss!

# v1.3.253

### Client

* Feature: IpFilter by countries
* Feature: Android: Exclude local networks from VPN
* Feature: Android: Add disconnect to device notification bar
* Update: Improve Performance and Memory usage
* Update: Reduce number of Public Server hints
* Fix: Windows: Didn't bypass Some local network traffics

### Server

* Update: Improve Performance and Memory usage

# v1.2.250

### Client

* Update: Display error for unsupported client
* Fix: Random Crash!
* Fix: No error message when Client lost the connection

### Server

* Update: Check session id for each UdpPacket
* Update: Reject unSupported client
* Fix: Updater on Linux
* Fix: Nlog maxArchiveDays maxArchiveFiles

# v1.2.249

* Feature: Reset apps TCP connections immediately after VPN get connected
* Update: Significantly optimize performance & stability
* Update: Improve power usage

### Client

* Fix: Attempting to connect after stopping the VPN

# v1.2.248

### Client

* Feature: Windows 7 Support
* Feature: Add "What's New" link in the main menu
* Fix: Windows: Display Main window location depending on TaskBar position
* Fix: Freeze network after auto reconnect
* Fix: Freeze network when UDP connection lost
* Fix: Freeze network after network lost
* Fix: Selecting current active server causes disconnection

### Developer

* Fix: Public Server in Android Sample

# v1.2.247

* Feature: Add UDP Protocol
* Update: Improve datagram performance
* Update: Improve overall performance
* Update: Improve messaging security
* Update: Improve Stability
* Fix: Problem in sending some UDP packets
* Fix: Json length is too big

### Developer

* Upgrade to SharpPcap 6.0

# v1.1.242

### Client

* Update: Windows: Installer check for new updates before installation

# v1.1.241

### Client

* Fix: Freeze in Disconnecting state
* Fix: Reconnection

# v1.1.240

### Client

* Fix: Diagnostic report "No Internet", when there is internet 
* Update: Windows: Change Updater

# v1.1.238

### Client

* Feature: Set allowed or disallowed Apps that can use VPN
* Update: Windows & Linux: Check TargetFramework before update
* Update: Show warning for Public Server

# v1.1.236

### Client

* Fix: Android: Crash when sending feedback on Android 11
* Fix: Connection already in progress error when changing server
* Update: Show traffic speed

### Server

* Update: Auto restart if VpnHoodServer stops unexpectedly
* Fix: Typo error in default.pfx filename for FileAccessManager
* Fix: Linux: Stop working after server update

# v1.1.235

### Client

* New: New public server
* New: Windows: Bypass local network from tunneling

# v1.1.232

### Client

* New: Android: Prevent landscape orientation
* Update: Significantly improve speed and stability
* Update: Automatically remove profiles when token does not exist
* Update: add some log EventId
* Fix: UDP loss in mass UDP traffic

### Server

* New: Send ClientVersion to AccessManager
* Update: drop Hello version 1 support
* Update: Significantly improve speed and stability
* Update: Automatically remove profiles when token does not exist
* Update: add some log EventId
* Fix: token is ignored when created by FileAccessManager
* Fix: UDP loss in mass UDP traffic

# v1.1.217

### Server

* New: Rest server validate Self-Signed certificates by RestCertificateThumbprint property in appsettings

# v1.1.216

* New: Updater has completely changed

### Server

* New: Add stop command to stop all server instance
* New: Linux: Add installation script
* New: Linux: Run server as a service
* Change: rename "run" command to "start"

# v1.1.202

### Client

* New: Change server list page
* New: Android: Change system status bar color to match UI
* New: Windows: Change icon on notification area by connection status
* Fix: Big UI on some devices
* Update: Change Public Server Name

### Server

* Update: Start new log file on every run

# v1.1.197

### Client

* Fix: rejecting AccessKey with vh://

### Server

* New: Report Linux Distribution info
* New: Report connected ClientVersion
* Fix: "Permission Denied" error in Linux while sending some UDP packets

# v1.1.195

### Client

* Feature: Modern UI
* Feature: Show usage if there is any limitation
* Feature: Windows: reconnect last connection after auto update
* Fix: Windows: Fix main window size
* Fix: Windows: launch application after installation

### Server

* Fix: Use last command line argument after auto update

# v1.1.187

### Client

* Feature: Windows: Use new standalone UI
* Feature: Windows: Add Context menu to system tray
* Update: Add Microsoft WebView2 Edge to Windows Installer prerequisites
* Update: Send ClientVersion to server
* Fix: AccessKey prefix

### Server

* Fix: Reading server port number from appsettings.json
* Update: Support multiple public IP and Amazon ElasticIP

# v1.1.184

### Client

* Feature: Auto Configure Windows Defender Firewall
* Update: Improve diagnosing
* Fix: Significantly Improve connection stability & speed
* Fix: Displaying connection state

### Server

* Fix: Unhandled NullReferenceException on ping packets
* Fix: Improve server memory cleanup
* Fix: Prevent new connection after session disposed
* Fix: Speed Monitor and connection idle state
* Fix: Improve connection stability and lost packets
* Feature: ICMP logging for client and server with IsDiagnoseMode
* Feature: Use NLog for logging
* Feature: Auto initialize NLog config and appsettings.json

# v1.1.177

* Fix: Client close the entire VPN connection when a requested site refuse a connection

# v1.1.176

* Feature: Client can detect its expired session

### Client

* Change: Always Open the main window at start if App is already running

### Developer

* Change: Update TcpDatagramHeader from binary to TcpPacketChannelRequest json
* Change: Move IDevice and IVpnAdapter to VpnHood.Core.Client.Device module
* Developer: Add Simple Sample for Windows Client usage
* Developer: Fix PublishApps.ps1 scripts to create publish folder when it does not exist

# v1.1.138

* Fix: Checking update from the Internet

### Server

* Update: add subdomain when creating self-signed certificates with random CN

# v1.1.91

* Fix: AppUpdater throw error if UpdateUrl in publish.json was empty string

### Client

* Update: Add client prefix to Bug Report File Name
* Update: Close Bug Report bottom page after sending report
* Update: Separate SPA from VpnHood.AppLib.UI. Make it easier for developers to use custom SPA
* Update: Change Anonymous IP masking from *.*.x.x to "*.x.x.*"
* Update: Diagnose set Last error to "Diagnose has been finished" if there is not other error
* Fix: Dark Icon
* Fix: Open BugReport page on external web browser
* Fix: Disable Diagnose button when a connection already diagnosing
* Fix: Reporting .NET version instead of App Version

# v1.1.75

* Initial Release
