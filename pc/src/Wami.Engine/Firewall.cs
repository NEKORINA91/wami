using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Wami.Engine;

/// <summary>
/// Blocks apps with ordinary Windows Defender Firewall rules (the same ones you can see
/// in "Windows Defender Firewall with Advanced Security"). Every rule WAMI makes is in the
/// group "WAMI" and its name starts with "WAMI block:", and they're all removed when a profile is
/// turned off and every time the engine starts - so a restart always gives you a clean slate.
///
/// Audit M-6: each rule has a UNIQUE name - file name + a short fingerprint of the full path +
/// direction - e.g. "WAMI block: launcher.exe [3f9a1c2e] out". So two different apps that share a
/// file name (two launcher.exe in different folders) can never be mixed up when unblocking.
/// </summary>
public static class Firewall
{
    public const string Group = "WAMI";
    private const string Prefix = "WAMI block: ";

    private const int ActionBlock = 0;
    private const int DirIn = 1, DirOut = 2;
    private const int AllProfiles = 0x7FFFFFFF;

    private static dynamic Policy() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;

    /// <summary>Short fingerprint of a full path (case-insensitive, like Windows paths).</summary>
    public static string Fingerprint(string exePath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(exePath.ToUpperInvariant()));
        return Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
    }

    public static string RuleName(string exePath, int direction) =>
        $"{Prefix}{Path.GetFileName(exePath)} [{Fingerprint(exePath)}] {(direction == DirIn ? "in" : "out")}";

    public static void Block(string exePath)
    {
        dynamic policy = Policy();
        foreach (var dir in new[] { DirOut, DirIn })
        {
            var name = RuleName(exePath, dir);
            try { policy.Rules.Remove(name); } catch { } // never leave duplicates behind

            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", throwOnError: true)!)!;
            rule.Name = name;
            rule.Description = "Added by WAMI (Who Ate My Internet). Removed automatically when the profile/pause ends or the PC restarts.";
            rule.ApplicationName = exePath;
            rule.Action = ActionBlock;
            rule.Direction = dir;
            rule.Profiles = AllProfiles;
            rule.Grouping = Group;
            rule.Enabled = true;
            policy.Rules.Add(rule);
        }
    }

    /// <summary>Removes exactly this app's two rules - by their unique names.</summary>
    public static void Unblock(string exePath)
    {
        dynamic policy = Policy();
        foreach (var dir in new[] { DirOut, DirIn })
        {
            var name = RuleName(exePath, dir);
            // Only touch it if it really is WAMI's rule. The name already contains this app's
            // path fingerprint, so checking the group is enough (Windows may store the path
            // in a different spelling, e.g. with %ProgramFiles%).
            if (FindRule(policy, name) is { } rule)
            {
                bool ours;
                try { ours = (string?)rule.Grouping == Group; }
                finally { Marshal.FinalReleaseComObject(rule); }
                if (ours) { try { policy.Rules.Remove(name); } catch { } }
            }
        }
    }

    /// <summary>Removes every rule WAMI made: group "WAMI" AND name starting with "WAMI block:".</summary>
    public static void RemoveAll()
    {
        dynamic policy = Policy();
        var names = new List<string>();
        foreach (dynamic rule in policy.Rules)
        {
            try
            {
                var name = (string?)rule.Name;
                if ((string?)rule.Grouping == Group && name != null && name.StartsWith(Prefix, StringComparison.Ordinal))
                    names.Add(name);
            }
            finally { Marshal.FinalReleaseComObject(rule); }
        }
        // Names are unique per rule, but loop anyway in case an older WAMI left duplicates.
        foreach (var n in names)
        {
            try { policy.Rules.Remove(n); } catch { }
        }
    }

    /// <summary>True when both of this app's rules (in + out) are really in Windows Firewall.</summary>
    public static bool HasRules(string exePath)
    {
        dynamic policy = Policy();
        foreach (var dir in new[] { DirOut, DirIn })
        {
            if (FindRule(policy, RuleName(exePath, dir)) is not { } rule) return false;
            Marshal.FinalReleaseComObject(rule);
        }
        return true;
    }

    private static dynamic? FindRule(dynamic policy, string name)
    {
        try { return policy.Rules.Item(name); }
        catch { return null; } // not found
    }
}
