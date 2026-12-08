using System.Net;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Net.VpnAdapters.WinTun.WinNative;

// A rule of Windows' name resolution policy (NRPT) for every name, as Add-DnsClientNrptRule writes it: the DNS client
// asks only its servers, within a moment of the write. A list of Group Policy, where there is one, replaces every
// local rule, an empty list too, as a GPO leaves once its rules are removed (seen on Windows 11: the effective policy
// is empty while the local rule is there).
[SupportedOSPlatform("windows")]
internal static class NrptRule
{
    private const string LocalRulesPath = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig";
    private const string GroupPolicyRulesPath = @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig";

    public static bool IsSetByGroupPolicy {
        get {
            using var key = Registry.LocalMachine.OpenSubKey(GroupPolicyRulesPath);
            return key != null;
        }
    }

    // Volatile, so one a crash left goes with the next boot, if no run replaces or removes it before. Its parent is made
    // first, lasting, as Windows makes it: one made volatile with it would refuse every lasting rule under it, another
    // VPN's or an administrator's, until the next boot.
    public static void Set(Guid ruleId, IEnumerable<IPAddress> dnsServers, string comment)
    {
        const int version = 2;
        const int configOptionsGenericDnsServers = 8;

        using var rules = Registry.LocalMachine.CreateSubKey(LocalRulesPath, writable: true);
        using var key = rules.CreateSubKey($"{ruleId:B}", writable: true, RegistryOptions.Volatile);
        key.SetValue("Version", version, RegistryValueKind.DWord);
        key.SetValue("Name", new[] { "." }, RegistryValueKind.MultiString);
        key.SetValue("GenericDNSServers", string.Join(";", dnsServers), RegistryValueKind.String);
        key.SetValue("ConfigOptions", configOptionsGenericDnsServers, RegistryValueKind.DWord);
        key.SetValue("IPSECCARestriction", "", RegistryValueKind.String);
        key.SetValue("Comment", comment, RegistryValueKind.String);
    }

    public static void Remove(Guid ruleId)
    {
        Registry.LocalMachine.DeleteSubKeyTree($@"{LocalRulesPath}\{ruleId:B}", throwOnMissingSubKey: false);
    }

    // The namespaces of the local rules but this one, "." left out: the most specific namespace wins, so Windows asks
    // those rules' own servers for the names under them. A rule that cannot be read is left out, as the list feeds a
    // warning alone; its caller guards the whole read too.
    public static IReadOnlyList<string> GetOtherNamespaces(Guid ruleId)
    {
        using var rules = Registry.LocalMachine.OpenSubKey(LocalRulesPath);
        if (rules == null)
            return [];

        var namespaces = new List<string>();
        foreach (var keyName in rules.GetSubKeyNames()) {
            if (Guid.TryParse(keyName, out var otherRuleId) && otherRuleId == ruleId)
                continue;

            try {
                using var rule = rules.OpenSubKey(keyName);
                IReadOnlyList<string> ruleNamespaces = rule?.GetValue("Name") switch {
                    string[] names => names,
                    string name => [name],
                    _ => []
                };

                namespaces.AddRange(ruleNamespaces.Where(x => x != "." && !string.IsNullOrWhiteSpace(x)));
            }
            catch (Exception ex) {
                VhLogger.Instance.LogDebug(ex, "Could not read a local NRPT rule. Rule: {Rule}", keyName);
            }
        }

        return namespaces;
    }
}
