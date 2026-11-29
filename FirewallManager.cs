namespace AppInternetBlocker;

public static class FirewallManager
{
    private const string Prefix = "AppInternetBlocker_";

    private static dynamic GetPolicy()
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!;
        return Activator.CreateInstance(type)!;
    }

    private static string RuleName(string direction, string exePath) =>
        $"{Prefix}{direction}_{exePath.ToLowerInvariant().GetHashCode():X8}";

    public static HashSet<string> GetBlockedExePaths()
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        dynamic policy = GetPolicy();

        foreach (dynamic rule in policy.Rules)
        {
            string name = rule.Name ?? "";
            if (name.StartsWith($"{Prefix}OUT_", StringComparison.OrdinalIgnoreCase) && rule.Enabled)
            {
                string appPath = rule.ApplicationName ?? "";
                if (!string.IsNullOrEmpty(appPath))
                    blocked.Add(appPath);
            }
        }
        return blocked;
    }

    public static void SetInternetBlocked(string exePath, bool block)
    {
        dynamic policy = GetPolicy();
        string outName = RuleName("OUT", exePath);
        string inName = RuleName("IN", exePath);

        try { policy.Rules.Remove(outName); } catch { }
        try { policy.Rules.Remove(inName); } catch { }

        if (!block) return;

        AddBlockRule(policy, outName, exePath, direction: 2); // 2 = Outbound
        AddBlockRule(policy, inName, exePath, direction: 1);  // 1 = Inbound
    }

    public static void BlockMany(IEnumerable<string> exePaths)
    {
        dynamic policy = GetPolicy();

        foreach (string exePath in exePaths)
        {
            if (string.IsNullOrWhiteSpace(exePath)) continue;

            string outName = RuleName("OUT", exePath);
            string inName = RuleName("IN", exePath);

            try { policy.Rules.Remove(outName); } catch { }
            try { policy.Rules.Remove(inName); } catch { }

            try
            {
                AddBlockRule(policy, outName, exePath, direction: 2);
                AddBlockRule(policy, inName, exePath, direction: 1);
            }
            catch { }
        }
    }

    public static void UnblockAll()
    {
        dynamic policy = GetPolicy();
        var toRemove = new List<string>();

        foreach (dynamic rule in policy.Rules)
        {
            string name = rule.Name ?? "";
            if (name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                toRemove.Add(name);
        }

        foreach (string name in toRemove)
        {
            try { policy.Rules.Remove(name); } catch { }
        }
    }

    private static void AddBlockRule(dynamic policy, string name, string exePath, int direction)
    {
        var ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule")!;
        dynamic rule = Activator.CreateInstance(ruleType)!;

        rule.Name = name;
        rule.Description = $"Internet block managed by App Internet Blocker for {exePath}";
        rule.ApplicationName = exePath;
        rule.Direction = direction;
        rule.Action = 0;             // 0 = Block
        rule.InterfaceTypes = "All"; // Blocks all network interfaces (Wi-Fi + Ethernet)
        rule.Profiles = 0x7FFFFFFF;  // Domain + Private + Public
        rule.Enabled = true;

        policy.Rules.Add(rule);
    }
}