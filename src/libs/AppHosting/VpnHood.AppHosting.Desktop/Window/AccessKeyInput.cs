using System.CommandLine;

namespace VpnHood.AppHosting.Desktop.Window;

// An access key as a command line gives it: the key itself, or the path of a file holding one. "profile
// add" takes it as its argument; a window's launch as --access-key, which is what opening an access
// key's file runs (the website edition's Windows file association), as does a vh: link (the Store
// package's scheme), and which the window imports.
internal static class AccessKeyInput
{
    // For that association, not for a person, so help leaves it out.
    public static Option<string> CreateOption()
    {
        return new Option<string>("--access-key") {
            Description = "An access key (vh:...), or the path of a file holding one, to add and choose.",
            Hidden = true
        };
    }

    // A key on the command line is in that person's shell history and in ps; a file is how a
    // script should pass one, so both are taken and the file wins when the argument names one.
    public static string Read(string keyOrPath)
    {
        return File.Exists(keyOrPath) ? File.ReadAllText(keyOrPath).Trim() : keyOrPath.Trim();
    }

    // A window's launch: a head that takes no keys reads no file it names, whatever it holds, and is told so before
    // anything else of the launch runs.
    public static string ReadForLaunch(string keyOrPath, bool isAddAccessKeySupported)
    {
        return isAddAccessKeySupported
            ? Read(keyOrPath)
            : throw new NotSupportedException("This app takes no access keys.");
    }
}
