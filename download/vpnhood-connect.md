# Download VpnHood! CONNECT

> **The official page is on the VpnHood website:** [Download VpnHood! CONNECT](https://www.vpnhood.com/free-vpn/download/),
> in 13 languages. This copy is for readers who cannot reach the website.

VpnHood! CONNECT is the ready-to-use VPN app, with servers of its own, so it needs no access key and takes none. To
connect to your own server, use [VpnHood! CLIENT](vpnhood-client.md).

<a href="https://play.google.com/store/apps/details?id=com.vpnhood.connect.android"><img src="../docs/images/stores/google-play.webp" width="200" alt="Get it on Google Play"></a>
<a href="https://galaxystore.samsung.com/detail/com.vpnhood.connect.android.samsung"><img src="../docs/images/stores/galaxy-store.webp" width="200" alt="Available on Galaxy Store"></a>
<a href="https://github.com/vpnhood/VpnHood.App.Connect/releases/latest/download/VpnHoodConnect-android-web-arm64.apk"><img src="../docs/images/stores/github-apk.webp" width="200" alt="Get the APK from GitHub"></a>
<a href="https://apps.apple.com/app/id6788259880"><img src="../docs/images/stores/app-store.webp" width="200" alt="Download on the App Store"></a>
<a href="https://github.com/vpnhood/VpnHood.App.Connect/releases/latest/download/VpnHoodConnect-win-x64.exe"><img src="../docs/images/stores/windows.webp" width="200" alt="Download for Windows"></a>
<a href="#linux"><img src="../docs/images/stores/linux.webp" width="200" alt="Get it on Linux"></a>

The free plan is only in the Android apps from Google Play and Galaxy Store. It is funded by ads, so it is not available in China, Russia
or other countries where ads are not served. The other versions, the Android app from GitHub included, have no free
servers: they need [Premium](https://www.vpnhood.com/free-vpn/go-premium/), which has no ads.

## Android and Android TV

Android 7.0 or later, on phones, tablets and Android TV. [Set it up on your TV](https://www.vpnhood.com/features/tv/).

Get it from Google Play or Galaxy Store when you can. The APK from GitHub uses neither store. It is the ARM64 version,
for most phones; for old phones and many Android TVs, download the
[universal version](https://github.com/vpnhood/VpnHood.App.Connect/releases/latest/download/VpnHoodConnect-android-web.apk).

## iPhone, iPad and Apple TV

iOS or iPadOS 18.0 or later, and tvOS 17.0 or later on Apple TV.
[Set it up on your TV](https://www.vpnhood.com/features/tv/).

## Windows

Windows 10 or later, x64. The app needs a processor with SSE4.2 and POPCNT, as every processor of the last ten years
has.

## Linux

Run this command, on x64 or ARM64:

```bash
sudo bash -c 'u=https://github.com/vpnhood/VpnHood.App.Connect/releases/latest/download/VpnHoodConnect-linux.sh; if command -v curl >/dev/null; then s=$(curl -fsSL $u); else s=$(wget -qO- $u); fi || { echo "Could not download $u" >&2; exit 1; }; bash -c "$s" vpnhood-install'
```

It supports Ubuntu 22.04 and later (Kubuntu and Lubuntu too), Debian 13 and Arch Linux; other distributions with systemd
should also work. The website has the rest: [install it on Linux](https://www.vpnhood.com/free-vpn/download/linux/).
