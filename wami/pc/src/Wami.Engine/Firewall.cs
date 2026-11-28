using System.Runtime.InteropServices;

namespace Wami.Engine;

/// <summary>
/// Blocks apps with ordinary Windows Defender Firewall rules (the same ones you can see
/// in "Windows Defender Firewall with Advanced Security"). Every rule WAMI makes is in the
/// group "WAMI", and they're all removed when a mode is turned off and every time the
/// engine starts - so a restart always gives you a clean slate.
/// </summary>
public static class Firewall
{
    public const string Group = "WAMI";

    private const int ActionBlock = 0;
    private const int DirIn = 1, DirOut = 2;
    private const int AllProfiles = 0x7FFFFFFF;

    private static dynamic Policy() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;

    public static void Block(string exePath, string label)
    {
        dynamic policy = Policy();
        foreach (var dir in new[] { DirOut, DirIn })
        {
            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", throwOnError: true)!)!;
            rule.Name = $"WAMI block: {label}";
            rule.Description = "Added by WAMI (Who Ate My Internet). Removed automatically when the mode/pause ends or the PC restarts.";
            rule.ApplicationName = exePath;
            rule.Action = ActionBlock;
            rule.Direction = dir;
            rule.Profiles = AllProfiles;
            rule.Grouping = Group;
            rule.Enabled = true;
            policy.Rules.Add(rule);
        }
    }

    public static void Unblock(string exePath) => RemoveWhere(path => string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase));

    public static void RemoveAll() => RemoveWhere(_ => true);

    private static void RemoveWhere(Func<string?, bool> match)
    {
        dynamic policy = Policy();
        var names = new List<string>();
        foreach (dynamic rule in policy.Rules)
        {
            try
            {
                if ((string?)rule.Grouping == Group && match((string?)rule.ApplicationName))
                    names.Add((string)rule.Name);
            }
            finally { Marshal.FinalReleaseComObject(rule); }
        }
        // Rules.Remove deletes one rule per call, so names that appear twice (in + out) are removed twice.
        foreach (var n in names)
        {
            try { policy.Rules.Remove(n); } catch { }
        }
    }
}
