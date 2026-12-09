# VpnHood.Net.Quic.MsQuic

The Windows and Linux implementation of `VpnHood.Net.Quic.Abstractions`, over .NET's `System.Net.Quic` and the
native MsQuic library: the QUIC client and server of [VpnHood](https://github.com/vpnhood/VpnHood)'s transport.

```bash
dotnet add package VpnHood.Net.Quic.MsQuic
```

## How it works

- `MsQuicClient` connects with TLS 1.3 and the ALPN token `h3`, and leaves the server's certificate to the
  connect options' `CertificateValidationCallback`. `MsQuicClient.IsSupported` tells whether the platform has
  QUIC.
- `MsQuicServer` listens; it takes its certificate from the listener options' `ServerCertificateSelector`. Its
  connections implement `IQuicServerConnection`, and their streams `IQuicStream`. `MsQuicServer.IsSupported`
  tells whether the platform can listen.
- `MsQuicClientFactory` is the platform's `IQuicClientFactory`, which makes `MsQuicClient`s.
- The native MsQuic library comes with the package: Windows' from `Microsoft.Native.Quic.MsQuic.OpenSSL`, and
  Linux's from `VpnHood.Net.Quic.MsQuic.LinuxNative`, for `linux-x64` and `linux-arm64` (glibc 2.27 and later) and
  `linux-musl-x64` and `linux-musl-arm64` (musl, as OpenWrt). A publish for one of these runtimes puts it in the
  app's folder, where `System.Net.Quic` loads it, so nothing has to be installed on the machine.

## Packages

- `VpnHood.Net.Quic.MsQuic` — this implementation
- `VpnHood.Net.Quic.Abstractions` — the contract; `VpnHood.Net.Quic.Android` and `VpnHood.Net.Quic.Ios` are the
  mobile clients

Requires .NET 11.
