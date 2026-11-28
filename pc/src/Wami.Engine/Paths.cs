using System.Security.AccessControl;
using System.Security.Principal;

namespace Wami.Engine;

/// <summary>
/// Where WAMI keeps its data: C:\ProgramData\WAMI.
/// The folder is locked to SYSTEM + Administrators, so a normal (non-admin) Windows
/// account can't read your history or reset your owner PIN by deleting files.
/// </summary>
public static class Paths
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WAMI");

    public static string Database => Path.Combine(DataDir, "wami.db");

    public static void EnsureDataDir()
    {
        var dir = Directory.CreateDirectory(DataDir);

        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

        try { dir.SetAccessControl(sec); }
        catch { /* not fatal: e.g. running unelevated while testing */ }
    }
}
