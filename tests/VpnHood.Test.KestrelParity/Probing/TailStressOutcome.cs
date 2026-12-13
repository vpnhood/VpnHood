namespace VpnHood.Test.KestrelParity.Probing;

// What a request a long tail follows may draw over TLS, where the tail's arrival can reset the connection before the
// rejection reaches the prober, on Kestrel too: the whole rejection and the connection's end, or no reply at all and a
// reset. Anything else, a part of a reply, another reply, another error or a connection left open, is no such race
internal static class TailStressOutcome
{
    public const string Accepted = "= the whole rejection, or a reset";

    // The comparison's line where the observation is one of the two, else null. The observation is a probe
    // connection's log: its replies as "< " lines, escaped, and its end as "= " lines
    public static string? Classify(string observation, string expectedReply)
    {
        var lines = observation.Split('\n').Select(x => x.TrimEnd('\r')).ToArray();
        var reply = string.Concat(lines.Where(x => x.StartsWith("< ", StringComparison.Ordinal)).Select(x => x[2..]));
        var end = lines.FirstOrDefault(x => x.StartsWith("= ", StringComparison.Ordinal));
        var isClosed = end?.StartsWith("= closed ", StringComparison.Ordinal) == true;
        var isReset = end?.StartsWith("= reset ", StringComparison.Ordinal) == true;

        if (reply == expectedReply && (isClosed || isReset))
            return Accepted;

        return reply.Length == 0 && isReset ? Accepted : null;
    }
}
