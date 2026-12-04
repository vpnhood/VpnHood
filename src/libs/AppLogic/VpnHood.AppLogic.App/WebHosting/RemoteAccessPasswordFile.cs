namespace VpnHood.AppLogic.App.WebHosting;

// What RemoteAccessPassword keeps in the app's storage: PBKDF2 with HMAC-SHA256 of the password, and the session a
// browser carries once signed in. Its own iterations, so a later count reads an older file.
internal sealed class RemoteAccessPasswordFile
{
    public int Iterations { get; init; }
    public string Salt { get; init; } = "";
    public string Hash { get; init; } = "";
    public string Session { get; init; } = "";
}
