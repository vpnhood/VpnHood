namespace VpnHood.Core.Client.ConnectorServices;

// A QUIC connection to the server that could not be made: its handshake failed, or did not end in time. The caller's
// own cancel is no such failure, and stays an OperationCanceledException
internal sealed class QuicConnectException(string message, Exception innerException)
    : IOException(message, innerException);
