namespace VpnHood.Core.Client.ConnectorServices;

// A pooled QUIC connection that went while a request waited for it: given up by the request before, or closed. The
// factory takes another for the request, as a handshake on it would make a connection that no pool holds
internal sealed class QuicConnectionGoneException()
    : InvalidOperationException("The QUIC connection went while the request waited for it.");
