using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.Platforms.Linux;

// one direction of a conntrack entry: the original as the source sent it, or the reply as the destination sends it back
internal readonly record struct ConntrackTuple(IpProtocol Protocol, IpEndPointValue Source, IpEndPointValue Destination);
