using System.Security.AccessControl;
using System.Security.Principal;
using VpnHood.Core.Client.Devices.WindowsTun.WinNative;

namespace VpnHood.AppLogic.Test.Tests;

// What is made in an administrators' namespace is SYSTEM's and Administrators' alone, whichever of them made it: a
// service and an elevated app reach each other's, and a standard user reaches neither.
[TestClass]
public class AdministratorsNamespaceTest
{
    [TestMethod]
    public void Its_objects_give_SYSTEM_and_Administrators_full_access_and_nobody_else_any()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
            Assert.Inconclusive("Windows, elevated: only SYSTEM or an administrator makes the namespace.");

        var name = $"VpnHood.Test.{Guid.CreateVersion7():N}";
        using var administratorsNamespace = AdministratorsNamespace.Open(name);
        using var mutex = administratorsNamespace.CreateMutex("mutex");
        using var ask = administratorsNamespace.CreateEvent("event", EventResetMode.AutoReset);
        using var semaphore = administratorsNamespace.CreateSemaphore("semaphore", 1, 1);
        AssertSystemAndAdministratorsAlone(mutex.GetAccessControl(), (int)MutexRights.FullControl);
        AssertSystemAndAdministratorsAlone(ask.GetAccessControl(), (int)EventWaitHandleRights.FullControl);
        AssertSystemAndAdministratorsAlone(semaphore.GetAccessControl(), (int)SemaphoreRights.FullControl);

        // the names reach them through this process's namespace; a standard user's token is refused all the same
        using var standardUser = WindowsTestTokens.CreateStandardUser();
        WindowsIdentity.RunImpersonated(standardUser, () => {
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Mutex.OpenExisting($@"{name}\mutex"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => EventWaitHandle.OpenExisting($@"{name}\event"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Semaphore.OpenExisting($@"{name}\semaphore"));
        });
    }

    private static void AssertSystemAndAdministratorsAlone(NativeObjectSecurity security, int fullControl)
    {
        Assert.AreEqual($"D:P(A;;0x{fullControl:x};;;SY)(A;;0x{fullControl:x};;;BA)",
            security.GetSecurityDescriptorSddlForm(AccessControlSections.Access));
    }
}
