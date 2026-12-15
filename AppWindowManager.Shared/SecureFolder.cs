using System.Security.AccessControl;
using System.Security.Principal;

namespace AppWindowManager.Shared;

/// <summary>
/// Folders only administrators and Windows itself can change, such as the install folder.
/// Anyone else can read them and run what's in them, but nobody else can swap in a file of their own.
/// </summary>
public static class SecureFolder
{
    /// <summary>Creates the folder, or locks down one that's there, with these rights only. Folders and files inside follow them.</summary>
    public static void Ensure(string path)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        // Owned by administrators too, as whoever owns a folder can change who may use it,
        // and a folder picked to install in may have been made by anyone.
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));

        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

        var directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            directory.SetAccessControl(security);
        }
        else
        {
            directory.Create(security);
        }
    }
}
