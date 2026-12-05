using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.WebHosting;

/// <summary>
/// Provides the password that remote access asks a browser for on a box with no screen, such as a router
/// (<see cref="AppOptions.IsRemoteAccessKept"/>): none at first, so the person who sets the box up opens its page and
/// sets one, then the one they set, kept in the app's storage as a salted hash, with the session that a browser carries
/// once it has signed in.
/// </summary>
/// <remarks>
/// A browser signs in once and keeps its session until the password is set again, which signs every browser out. One
/// password is checked at a time, and a wrong one costs a second, which bounds a guesser and the processor time the hash
/// takes. Its file is the owner's alone. One that is not there is a password not set; one that cannot be read keeps the
/// page closed, as a password nobody knows, while the app goes on: a router's VPN keeps its network protected until the
/// person deletes the file from its command line.
/// </remarks>
public sealed class RemoteAccessPassword
{
    private const string PasswordFileName = "remote-access-password";
    private const int MinLength = RemoteAccessPasswordRequest.MinPasswordLength;
    private const int MaxLength = RemoteAccessPasswordRequest.MaxPasswordLength;
    private const int Iterations = 600_000; // OWASP's for PBKDF2 with HMAC-SHA256
    private const int MinIterations = 100_000; // a file's own count, within these: more would stall a router's sign-in
    private const int MaxIterations = 10_000_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int SessionSize = 32;
    private const int MaxSignInWaiters = 8; // a flood waits nowhere: past these, a sign-in is refused at once
    private static readonly TimeSpan WrongPasswordDelay = TimeSpan.FromSeconds(1);

    // A sign-in waits this long for those being checked, as a second press of its button does, or a few quick retries,
    // each a hash and a second when wrong; a flood meets the cap on waiters instead
    private static readonly TimeSpan SignInWait = TimeSpan.FromSeconds(15);

    private readonly string _filePath;
    private readonly bool _isUnreadable;
    private readonly AsyncLock _lock = new();
    private volatile RemoteAccessPasswordFile? _file;
    private int _signInWaiters;

    /// <summary>
    /// Initializes a new instance of the <see cref="RemoteAccessPassword"/> class with the password kept in its file,
    /// where there is one; a file that cannot be read is logged, and keeps the page closed.
    /// </summary>
    /// <param name="filePath">The file the password is kept in, in the app's storage.</param>
    public RemoteAccessPassword(string filePath)
    {
        _filePath = filePath;
        try {
            _file = Read(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidDataException) {
            VhLogger.Instance.LogError(ex,
                "The remote access password's file cannot be read, so the page asks for a password nobody knows. " +
                "Delete the file to set a new one. File: {FilePath}", filePath);
            _isUnreadable = true;
        }
    }

    /// <summary>Gets a value indicating whether a password is set; until one is, remote access asks for none.</summary>
    public bool IsSet => _file != null || _isUnreadable;

    internal static string GetPath(string storagePath) => Path.Combine(storagePath, PasswordFileName);

    /// <summary>Removes the remote access password and invalidates all browser sessions at the next service start.</summary>
    /// <param name="storagePath">The app's storage folder.</param>
    /// <remarks>Call only while the app is stopped, since a running app keeps the password in memory.</remarks>
    /// <exception cref="IOException">A password file could not be deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller cannot delete a password file.</exception>
    public static void ClearFromStorage(string storagePath)
    {
        var passwordPath = GetPath(storagePath);
        File.Delete(passwordPath + ".new");
        File.Delete(passwordPath);
    }

    /// <summary>Determines whether a browser carries the session a sign-in with the current password gave.</summary>
    /// <param name="session">The session the browser carries, or <see langword="null"/>.</param>
    /// <returns>
    /// <see langword="true"/> if it is the current password's session; otherwise, <see langword="false"/>, as always
    /// while no password is set.
    /// </returns>
    public bool IsSession(string? session)
    {
        return _file is { } file && session != null &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(session),
                   Encoding.UTF8.GetBytes(file.Session));
    }

    /// <summary>Signs a browser in with a password.</summary>
    /// <param name="password">The password the browser sent.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is the session for the browser to carry; or <see langword="null"/> where the password is
    /// wrong, none is set, or too many sign-ins are being checked.
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<string?> SignIn(string password, CancellationToken cancellationToken)
    {
        // one no password can be is no guess worth the hash
        if (password.Length is < MinLength or > MaxLength)
            return null;

        if (Interlocked.Increment(ref _signInWaiters) > MaxSignInWaiters) {
            Interlocked.Decrement(ref _signInWaiters);
            return null;
        }

        try {
            using var scope = await _lock.LockAsync(SignInWait, cancellationToken).Vhc();
            if (!scope.Succeeded || _file is not { } file)
                return null;

            if (Verify(file, password))
                return file.Session;

            await Task.Delay(WrongPasswordDelay, cancellationToken).Vhc();
            return null;
        }
        finally {
            Interlocked.Decrement(ref _signInWaiters);
        }
    }

    /// <summary>
    /// Sets the password, and with it a new session, which signs every browser out, the one that set it too.
    /// </summary>
    /// <param name="newPassword">The new password.</param>
    /// <param name="currentPassword">
    /// The password set now, which a change asks for; none is asked while no password is set.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="newPassword"/> has fewer than <see cref="RemoteAccessPasswordRequest.MinPasswordLength"/> or more
    /// than <see cref="RemoteAccessPasswordRequest.MaxPasswordLength"/> characters.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// A password is set, and <paramref name="currentPassword"/> is not it.
    /// </exception>
    /// <exception cref="InvalidOperationException">The password's file cannot be read: it is deleted first.</exception>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task Set(string newPassword, string? currentPassword, CancellationToken cancellationToken)
    {
        if (newPassword.Length is < MinLength or > MaxLength)
            throw new ArgumentException($"A password has {MinLength} to {MaxLength} characters.", nameof(newPassword));

        if (_isUnreadable)
            throw new InvalidOperationException(
                "The remote access password's file cannot be read. Delete it to set a new one.");

        // the check and the write under one lock, so two first passwords cannot both find none set
        using var scope = await _lock.LockAsync(cancellationToken).Vhc();
        if (_file is { } file && (currentPassword == null || !Verify(file, currentPassword))) {
            await Task.Delay(WrongPasswordDelay, cancellationToken).Vhc();
            throw new UnauthorizedAccessException("The current password is not the one set.");
        }

        // the owner's alone from its first byte, then moved over the old one, so no reader meets it half written and
        // the new password applies once it is there
        var newFile = Create(newPassword);
        var tempPath = _filePath + ".new";
        try {
            await WriteFile(tempPath, newFile, cancellationToken).Vhc();
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally {
            File.Delete(tempPath); // a write cut short leaves no hash beside the password
        }

        _file = newFile;
    }

    // Only a file that is not there is a password not set: File.Exists says no for a folder too, and for a path it may
    // not look at, which would have opened the page.
    private static RemoteAccessPasswordFile? Read(string filePath)
    {
        var json = TryReadAllText(filePath);
        if (json == null)
            return null;

        return JsonSerializer.Deserialize<RemoteAccessPasswordFile>(json) is { } file && IsValid(file)
            ? file
            : throw new InvalidDataException("The remote access password's file holds no password this app wrote.");
    }

    private static string? TryReadAllText(string filePath)
    {
        try {
            return File.ReadAllText(filePath);
        }
        catch (FileNotFoundException) {
            return null;
        }
    }

    // JSON can carry a null the type does not allow, which is no password this app wrote
    private static bool IsValid(RemoteAccessPasswordFile file)
    {
        return file is { Salt: not null, Hash: not null, Session: not null } &&
               file.Iterations is >= MinIterations and <= MaxIterations &&
               IsBase64Of(file.Salt, SaltSize) && IsBase64Of(file.Hash, HashSize) &&
               file.Session.Length == SessionSize * 2 && file.Session.All(char.IsAsciiHexDigitLower);
    }

    private static bool IsBase64Of(string value, int size)
    {
        var bytes = new byte[size + 1];
        return Convert.TryFromBase64String(value, bytes, out var count) && count == size;
    }

    private static async Task WriteFile(string filePath, RemoteAccessPasswordFile file,
        CancellationToken cancellationToken)
    {
        File.Delete(filePath); // a file left there keeps its mode, which a new one is given
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        await using var stream = new FileStream(filePath, options);
        await JsonSerializer.SerializeAsync(stream, file, cancellationToken: cancellationToken).Vhc();

        // on the flash before it replaces the password, or a power cut could leave neither
        stream.Flush(flushToDisk: true);
    }

    private static RemoteAccessPasswordFile Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        return new RemoteAccessPasswordFile {
            Iterations = Iterations,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations,
                HashAlgorithmName.SHA256, HashSize)),
            Session = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(SessionSize))
        };
    }

    private static bool Verify(RemoteAccessPasswordFile file, string password)
    {
        if (password.Length > MaxLength)
            return false;

        var hash = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(file.Salt), file.Iterations,
            HashAlgorithmName.SHA256, HashSize);
        return CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(file.Hash));
    }
}
