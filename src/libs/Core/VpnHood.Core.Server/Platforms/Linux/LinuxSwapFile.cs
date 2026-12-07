namespace VpnHood.Core.Server.Platforms.Linux;

// a line of /proc/swaps, in bytes
internal readonly record struct LinuxSwapFile(string FilePath, long Size, long Used);
