using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VpnHood.Core.Client.Devices.WindowsTun.WinNative;

/// <summary>
/// Represents a private namespace whose boundary descriptor names the Administrators group, which keeps a standard user
/// from taking a name in it first, as one can in the Global namespace.
/// </summary>
/// <remarks>
/// The caller names it: the boundary's name, the same namespace in every session whichever process made it, and this
/// process's prefix for it. The namespace, and each mutex, event and semaphore made in it, give SYSTEM and
/// Administrators full access and nobody else any, so a service and an elevated app reach what the other made.
/// </remarks>
public sealed class AdministratorsNamespace : IDisposable
{
    private const int ErrorAlreadyExists = 183;
    private const int ErrorPathNotFound = 3;
    private const int OpenAttempts = 3;

    // The maker's default security would be its own token's, and SYSTEM's gives Administrators nothing: an elevated
    // app could not even open a namespace the service made.
    private const string SecuritySddl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)";

    private readonly string _name;
    private readonly IntPtr _boundary;
    private readonly IntPtr _handle;
    private int _disposed;

    private AdministratorsNamespace(string name, IntPtr boundary, IntPtr handle)
    {
        _name = name;
        _boundary = boundary;
        _handle = handle;
    }

    /// <summary>Makes the namespace, or enters it where another process made it first.</summary>
    /// <param name="name">The namespace's name, which is both its boundary's and this process's prefix for it.</param>
    /// <returns>The namespace, open in this process.</returns>
    /// <exception cref="Win32Exception">Windows refused the boundary or the namespace, as for a standard user.</exception>
    public static AdministratorsNamespace Open(string name)
    {
        var boundary = CreateBoundary(name);
        try {
            return new AdministratorsNamespace(name, boundary, CreateOrOpen(boundary, name));
        }
        catch {
            DeleteBoundaryDescriptor(boundary);
            throw;
        }
    }

    /// <summary>Makes a mutex in the namespace, or opens it where another process made it first.</summary>
    /// <param name="objectName">The mutex's name in the namespace.</param>
    /// <returns>The mutex, which this thread does not own.</returns>
    /// <exception cref="UnauthorizedAccessException">
    /// The mutex is there, and its security does not let this process open it, as one an older version made.
    /// </exception>
    /// <exception cref="WaitHandleCannotBeOpenedException">An object of another type has the name.</exception>
    public Mutex CreateMutex(string objectName)
    {
        var security = new MutexSecurity();
        security.SetSecurityDescriptorSddlForm(SecuritySddl);
        return MutexAcl.Create(initiallyOwned: false, Name(objectName), out _, security);
    }

    /// <summary>Makes an event in the namespace, not signaled, or opens it where another process made it first.</summary>
    /// <param name="objectName">The event's name in the namespace.</param>
    /// <param name="mode">Whether the event resets itself after it releases one thread, or stays signaled.</param>
    /// <returns>The event.</returns>
    /// <exception cref="UnauthorizedAccessException">
    /// The event is there, and its security does not let this process open it, as one an older version made.
    /// </exception>
    /// <exception cref="WaitHandleCannotBeOpenedException">An object of another type has the name.</exception>
    public EventWaitHandle CreateEvent(string objectName, EventResetMode mode)
    {
        var security = new EventWaitHandleSecurity();
        security.SetSecurityDescriptorSddlForm(SecuritySddl);
        return EventWaitHandleAcl.Create(initialState: false, mode, Name(objectName), out _, security);
    }

    /// <summary>Makes a semaphore in the namespace, or opens it where another process made it first.</summary>
    /// <param name="objectName">The semaphore's name in the namespace.</param>
    /// <param name="initialCount">The count a new semaphore starts at; one that is there keeps its own.</param>
    /// <param name="maximumCount">The highest count a new semaphore can reach.</param>
    /// <returns>The semaphore.</returns>
    /// <exception cref="UnauthorizedAccessException">
    /// The semaphore is there, and its security does not let this process open it, as one an older version made.
    /// </exception>
    /// <exception cref="WaitHandleCannotBeOpenedException">An object of another type has the name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="initialCount"/> is negative or above <paramref name="maximumCount"/>, or
    /// <paramref name="maximumCount"/> is not above zero.
    /// </exception>
    public Semaphore CreateSemaphore(string objectName, int initialCount, int maximumCount)
    {
        var security = new SemaphoreSecurity();
        security.SetSecurityDescriptorSddlForm(SecuritySddl);
        return SemaphoreAcl.Create(initialCount, maximumCount, Name(objectName), out _, security);
    }

    private string Name(string objectName)
    {
        return $@"{_name}\{objectName}";
    }

    // Made by whoever comes first, entered by the rest; one that goes as it is entered is made again.
    private static IntPtr CreateOrOpen(IntPtr boundary, string alias)
    {
        var descriptor = new RawSecurityDescriptor(SecuritySddl);
        var descriptorBytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(descriptorBytes, 0);
        var pinnedDescriptor = GCHandle.Alloc(descriptorBytes, GCHandleType.Pinned);
        try {
            var attributes = new SecurityAttributes {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = pinnedDescriptor.AddrOfPinnedObject()
            };

            for (var attempt = 0; ; attempt++) {
                var handle = CreatePrivateNamespace(ref attributes, boundary, alias);
                if (handle != IntPtr.Zero)
                    return handle;

                var error = Marshal.GetLastWin32Error();
                if (error != ErrorAlreadyExists)
                    throw new Win32Exception(error, $"Could not make the administrators' namespace {alias}.");

                handle = OpenPrivateNamespace(boundary, alias);
                if (handle != IntPtr.Zero)
                    return handle;

                error = Marshal.GetLastWin32Error();
                if (error != ErrorPathNotFound || attempt == OpenAttempts - 1)
                    throw new Win32Exception(error, $"Could not open the administrators' namespace {alias}.");
            }
        }
        finally {
            pinnedDescriptor.Free();
        }
    }

    private static IntPtr CreateBoundary(string name)
    {
        var boundary = CreateBoundaryDescriptor(name, 0);
        if (boundary == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not make the namespace's boundary.");

        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var sid = new byte[administrators.BinaryLength];
        administrators.GetBinaryForm(sid, 0);
        if (AddSIDToBoundaryDescriptor(ref boundary, sid))
            return boundary;

        var error = Marshal.GetLastWin32Error();
        DeleteBoundaryDescriptor(boundary);
        throw new Win32Exception(error, "Could not name Administrators in the namespace's boundary.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateBoundaryDescriptor(string name, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AddSIDToBoundaryDescriptor(ref IntPtr boundaryDescriptor, byte[] requiredSid);

    [DllImport("kernel32.dll")]
    private static extern void DeleteBoundaryDescriptor(IntPtr boundaryDescriptor);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreatePrivateNamespace(ref SecurityAttributes privateNamespaceAttributes,
        IntPtr boundaryDescriptor, string aliasPrefix);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenPrivateNamespace(IntPtr boundaryDescriptor, string aliasPrefix);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ClosePrivateNamespace(IntPtr handle, uint flags);

    /// <summary>
    /// Closes this process's handle on the namespace and deletes its boundary descriptor, once: a second close would
    /// free them again.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        ClosePrivateNamespace(_handle, 0);
        DeleteBoundaryDescriptor(_boundary);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }
}
