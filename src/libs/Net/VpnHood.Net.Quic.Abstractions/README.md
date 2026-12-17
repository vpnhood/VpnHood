# VpnHood.Net.Quic.Abstractions

A minimal abstraction over the QUIC surface VpnHood actually uses, so the rest of the codebase does
**not** depend on `System.Net.Quic`/MsQuic directly.

VpnHood uses QUIC purely as a transport (a custom protocol with the same binary framing as TCP — **not**
HTTP/3; `SslApplicationProtocol.Http3` is used only as the ALPN token). `System.Net.Quic` is a managed
wrapper over the native **MsQuic** library and is only officially supported on **Windows and Linux** —
on Android/iOS `QuicConnection.IsSupported`/`QuicListener.IsSupported` are `false` and the APIs throw.
This abstraction keeps MsQuic as one implementation beside the platform-specific ones for iOS and
Android.

This project is **BCL-only** (no VpnHood or native dependencies). `VpnHood.Net.Toolkit` does not reference
it: Toolkit references no other project.

## Surface

| Type | Role |
|------|------|
| `IQuicClientFactory` | A platform's QUIC — `IsSupported`, `CreateClient()` → `IQuicClient` |
| `IQuicClient` | Client connector — `ConnectAsync(QuicClientConnectOptions, ct)` → `IQuicConnection` |
| `IQuicServer` | Server listener factory — `ListenAsync(QuicListenerOptions, ct)` → `IQuicListener` |
| `IQuicListener` | Accepts inbound connections (server) — `AcceptConnectionAsync(ct)` |
| `IQuicConnection` | Opens (`OpenOutboundStreamAsync(ct)`) and accepts (`AcceptInboundStreamAsync(ct)`) streams as `System.IO.Stream`; both sides do both |
| `IQuicServerConnection` | A server's connection: also opens write-only streams (`OpenOutboundUnidirectionalStreamAsync(ct)`) and closes with an error code (`CloseAsync(errorCode, ct)`) |
| `IQuicStream` | The QUIC controls of a server's stream: `StreamId`, `AbortRead`/`AbortWrite` codes, `CompleteWrites`, `WriteFinal`, `ReadsClosed`/`WritesClosed` |
| `QuicClientConnectOptions` | `RemoteEndPoint`, `TargetHost`, `CertificateValidationCallback`, `MaxInboundBidirectionalStreams`, `AllowCertificateDownloads` |
| `QuicListenerOptions` | `ListenEndPoint`, `IdleTimeout`, `ServerCertificateSelector`, stream limits and default error codes |

The implementations set what VpnHood keeps constant, which is not exposed here: TLS 1.3, the `Http3` ALPN
token and `EncryptionPolicy.RequireEncryption`; MsQuic also sets `X509RevocationMode.NoCheck`. Each client leaves
the server's certificate to `CertificateValidationCallback`; none pins a certificate itself.

`AllowCertificateDownloads` tells whether a client may download a certificate for the server's chain, such as an
issuer the server did not send. It is `true` by default, which leaves the downloads to the platform; `false` sets
`X509ChainPolicy.DisableCertificateDownloads` on MsQuic and Android, and turns the trust's `NetworkFetchAllowed` off
on iOS. VpnHood's client sets it to `false`, as a certificate that someone on the way shows can name any address,
which the device would fetch outside the tunnel.

## How it is wired into VpnHood

Implementations:

- **`VpnHood.Net.Quic.MsQuic`** (Windows / Linux) — `MsQuicClient`, `MsQuicServer`,
  `MsQuicConnection`, `MsQuicListener`, `MsQuicClientFactory`. Owns the native packages: Microsoft's
  `Microsoft.Native.Quic.MsQuic.OpenSSL` for Windows, and VpnHood's own `VpnHood.Net.Quic.MsQuic.LinuxNative` for
  Linux. `MsQuicClient.IsSupported` / `MsQuicServer.IsSupported` report platform availability. Client **and** server.
- **`VpnHood.Net.Quic.Ios`** (iOS 15+, tvOS 17+) — `IosQuicClient`, `IosQuicConnection`, `IosQuicStream`,
  `IosQuicClientFactory`, built on Apple's Network.framework (`NWMultiplexGroup` /
  `NWConnectionGroup` / `NWProtocolQuicOptions`). **Client only** (iOS is never a server).
- **`VpnHood.Net.Quic.Android`** — `AndroidQuicClient`, `AndroidQuicConnection`, `AndroidQuicStream`,
  `AndroidQuicClientFactory`, over a `libmsquic.so` built for Android (see that project's README).
  **Client only**.

### Where QUIC runs

| Platform | Implementation | Native QUIC |
|----------|----------------|-------------|
| Windows | `VpnHood.Net.Quic.MsQuic` | Microsoft's `msquic.dll` (`Microsoft.Native.Quic.MsQuic.OpenSSL`) |
| Linux, x64 and arm64: glibc 2.27 and later, and musl (OpenWrt, Alpine) | `VpnHood.Net.Quic.MsQuic` | VpnHood's `libmsquic.so.2` (`VpnHood.Net.Quic.MsQuic.LinuxNative`) |
| Android: arm64-v8a, armeabi-v7a, x86_64 | `VpnHood.Net.Quic.Android` | VpnHood's `libmsquic.so` (`VpnHood.Net.Quic.MsQuic.AndroidNative`) |
| iOS 15 and later | `VpnHood.Net.Quic.Ios` | Apple's Network.framework |

VpnHood builds MsQuic itself for Linux and Android, in
[its fork of msquic](https://github.com/vpnhood/VpnHood.Net.Quic.MsQuic.AndroidNative): Microsoft ships no build for
Android or musl, and for Linux only packages of some distributions, from a package feed of its own that an installer
had to add as root. Every Linux publish carries the library in the app's folder, where `System.Net.Quic` loads it
before any copy the system has, so the Linux packages, the OpenWrt packages and the server's Docker image need nothing
installed, and a server installed without root has QUIC too. Each build is checked before it is published, on x64 and
arm64, in 14 glibc distributions and Alpine; the fork's `linux/README.md` says why and how, and what it gives up: a fix
to MsQuic or its OpenSSL reaches the apps with a VpnHood release, not with the system's updates. No Dependabot alert
can name a library built there, so the `msquic_security_check` workflow reads Microsoft's MsQuic security advisories
every day and fails when one is newer than the fork's last merge of Microsoft's code.

### Client — the QUIC of the client's socket factory
`IQuicClientFactory` is the platform's QUIC:

```csharp
bool IsSupported { get; }
IQuicClient CreateClient(); // throws NotSupportedException when !IsSupported
```

The per-platform `VpnService` hands `VpnServiceHost` one `IClientSocketFactory` (VpnHood.Core.Client): a
`ClientSocketFactory` of a `SystemSocketFactory` for its sockets and the platform's QUIC client factory, which is the
seam that decides QUIC support:

- Windows / Linux `VpnService` → `new MsQuicClientFactory()`.
- iOS `VpnService` → `new IosQuicClientFactory(…)` (iOS 15+, tvOS 17+).
- Android `VpnService` → `new AndroidQuicClientFactory()` (wherever the native library loads).
- null: no QUIC; the client keeps to TCP.

It flows `VpnServiceHost → VpnHoodClient → ClientSessionBuilder → ConnectorService`, where
`QuicStreamConnectionFactory` is built from `CreateClient()` (only when `IsSupported`). The client wraps the
sockets (protection, binding, configuring) and keeps the QUIC client factory as it is: those wrappers know nothing
of QUIC.

### Server — explicit on `VpnHoodServer`
The server QUIC listener provider is passed explicitly (not via `ISocketFactory`):
`ServerOptions.QuicServer` → `VpnHoodServer` → `ServerHost` → `QuicListenerHost`. `ServerApp` sets it
to `MsQuicServer.IsSupported ? new MsQuicServer() : null`.

## Adding another platform

1. Implement `IQuicClient` + `IQuicConnection` over the platform's QUIC, as `VpnHood.Net.Quic.Ios`
   does over Network.framework and `VpnHood.Net.Quic.Android` over a self-built `libmsquic.so`.
2. Expose it through an `IQuicClientFactory` whose `IsSupported` is `true` and whose `CreateClient()`
   returns your `IQuicClient`.
3. Have that platform's `VpnService` hand `VpnServiceHost` a `ClientSocketFactory` with that factory as its
   `quicClientFactory`.

No other VpnHood code needs to change — the abstraction is the single seam.
