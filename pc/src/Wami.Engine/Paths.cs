using System.Security.AccessControl;
using System.Security.Principal;

namespace Wami.Engine;

/// <summary>
/// Where WAMI keeps its data: C:\ProgramData\WAMI.
///
/// Security (audit H-2): standard users are allowed to create folders in C:\ProgramData, so someone
/// could create "WAMI" first (and stay its owner) or make it a junction pointing somewhere else.
/// Before WAMI uses the folder it checks that:
///   - it is a real folder, not a junction/symlink (reparse point), and
///   - its owner is SYSTEM or Administrators.
/// If not, the folder is moved aside (or the link removed) and a fresh one is created. Then the
/// access list is locked to SYSTEM + Administrators. If any of this fails, the engine refuses to
/// start instead of quietly using an unsafe folder.
/// </summary>
public static class Paths
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WAMI");

    public static string Database => Path.Combine(DataDir, "wami.db");

    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly object Lock = new();
    private static bool _ready;

    /// <summary>Set when an unsafe folder was moved aside; the engine writes it to the log once logging is up.</summary>
    public static string? Notice { get; private set; }

    public static void EnsureDataDir()
    {
        lock (Lock)
        {
            if (_ready) return;

            if (File.Exists(DataDir) || Directory.Exists(DataDir))
            {
                var problem = WhyUntrusted(DataDir);
                if (problem != null) MoveAside(problem);
            }

            Directory.CreateDirectory(DataDir);

            // Re-check after creating: we only ever continue with a folder we can trust.
            var after = WhyUntrusted(DataDir);
            if (after != null)
                throw new InvalidOperationException($"WAMI data folder {DataDir} is not safe to use ({after}). Refusing to start.");

            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inherit,
                PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(AdminsSid, FileSystemRights.FullControl, inherit,
                PropagationFlags.None, AccessControlType.Allow));

            // No more silent failure: if the folder can't be locked down, WAMI doesn't run.
            new DirectoryInfo(DataDir).SetAccessControl(sec);
            _ready = true;
        }
    }

    /// <summary>Null if the folder is safe to use, otherwise the reason it isn't.</summary>
    private static string? WhyUntrusted(string path)
    {
        if (File.Exists(path) && !Directory.Exists(path)) return "a file is in the way";

        var info = new DirectoryInfo(path);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return "it is a junction or link";

        SecurityIdentifier? owner;
        try
        {
            owner = info.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch (Exception) { return "its permissions can't be read"; }
        if (owner == null || !(owner.Equals(SystemSid) || owner.Equals(AdminsSid)))
            return "it is owned by " + (owner?.Value ?? "an unknown account");

        return null;
    }

    /// <summary>Gets an untrusted folder, link or file out of the way so a fresh folder can be made.</summary>
    private static void MoveAside(string reason)
    {
        var info = new DirectoryInfo(DataDir);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // Deleting a junction/symlink removes only the link, never the folder it points to.
            Directory.Delete(DataDir, recursive: false);
            Notice = $"SECURITY: the WAMI data folder was a junction/link ({reason}). The link was removed " +
                     "(the folder it pointed to was not touched) and a fresh, locked-down folder was created.";
            return;
        }

        var aside = $"{DataDir}.untrusted-{DateTime.UtcNow:yyyyMMddHHmmss}";
        if (File.Exists(DataDir) && !info.Exists) File.Move(DataDir, aside);
        else Directory.Move(DataDir, aside);

        Notice = $"SECURITY: the WAMI data folder was not safe ({reason}). It was moved to {aside} " +
                 "and a fresh, locked-down folder was created. The moved copy can be deleted.";
    }
}
