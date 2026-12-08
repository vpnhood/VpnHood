using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace VpnHood.AppLogic.Test;

// This elevated process's token, changed to stand for another identity while a test impersonates it: what is made under
// it gets that identity's default security, and what it opens is checked against that identity's groups.
[SupportedOSPlatform("windows")]
internal static class WindowsTestTokens
{
    private const uint TokenAllAccess = 0xF01FF;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const int TokenDefaultDaclClass = 6;
    private const uint DisableMaxPrivilege = 0x1;

    // A service's: its new objects get the default security a Windows service gives them, full access for SYSTEM and
    // for the service itself, read-control for their owner, and nothing for Administrators
    public static SafeAccessTokenHandle CreateService()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var token = Duplicate();
        try {
            SetDefaultDacl(token, $"D:(A;;GA;;;SY)(A;;GA;;;{identity.User})(A;;RC;;;OW)");
            return token;
        }
        catch {
            token.Dispose();
            throw;
        }
    }

    // An administrator other than the one this process runs as: its user only denies, so what it reaches, it reaches as
    // a member of Administrators
    public static SafeAccessTokenHandle CreateOtherAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return CreateRestricted(identity.User ?? throw new InvalidOperationException("This process's token has no user."));
    }

    // A standard user's, or an administrator's that is not elevated: Administrators only denies
    public static SafeAccessTokenHandle CreateStandardUser()
    {
        return CreateRestricted(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
    }

    private static SafeAccessTokenHandle Duplicate()
    {
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.MaximumAllowed);
        if (!DuplicateTokenEx(identity.AccessToken, TokenAllAccess, IntPtr.Zero, SecurityImpersonation, TokenPrimary,
                out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not duplicate this process's token.");

        return token;
    }

    private static void SetDefaultDacl(SafeAccessTokenHandle token, string daclSddl)
    {
        var dacl = new RawSecurityDescriptor(daclSddl).DiscretionaryAcl
            ?? throw new ArgumentException("The SDDL has no DACL.", nameof(daclSddl));

        var aclBytes = new byte[dacl.BinaryLength];
        dacl.GetBinaryForm(aclBytes, 0);
        var pinnedAcl = GCHandle.Alloc(aclBytes, GCHandleType.Pinned);
        try {
            var defaultDacl = pinnedAcl.AddrOfPinnedObject();
            if (!SetTokenInformation(token, TokenDefaultDaclClass, ref defaultDacl, IntPtr.Size))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not set the token's default DACL.");
        }
        finally {
            pinnedAcl.Free();
        }
    }

    private static SafeAccessTokenHandle CreateRestricted(SecurityIdentifier sidToDisable)
    {
        using var token = Duplicate();
        var sidBytes = new byte[sidToDisable.BinaryLength];
        sidToDisable.GetBinaryForm(sidBytes, 0);
        var pinnedSid = GCHandle.Alloc(sidBytes, GCHandleType.Pinned);
        try {
            var sidsToDisable = new[] { new SidAndAttributes { Sid = pinnedSid.AddrOfPinnedObject() } };
            if (!CreateRestrictedToken(token, DisableMaxPrivilege, sidsToDisable.Length, sidsToDisable, 0, IntPtr.Zero,
                    0, IntPtr.Zero, out var restricted))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not make the restricted token.");

            return restricted;
        }
        finally {
            pinnedSid.Free();
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle existingToken, uint desiredAccess,
        IntPtr tokenAttributes, int impersonationLevel, int tokenType, out SafeAccessTokenHandle newToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int tokenInformationClass,
        ref IntPtr tokenInformation, int tokenInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CreateRestrictedToken(SafeAccessTokenHandle existingToken, uint flags,
        int disableSidCount, SidAndAttributes[] sidsToDisable, int deletePrivilegeCount, IntPtr privilegesToDelete,
        int restrictedSidCount, IntPtr sidsToRestrict, out SafeAccessTokenHandle newToken);

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }
}
