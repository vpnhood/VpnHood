using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.Test;

namespace VpnHood.AppLogic.Test.Tests;

// A box with no screen's password file (RemoteAccessPassword): only a file that is not there opens the page. One that
// cannot be read was a password not set, which opened the page to the whole network.
[TestClass]
public class RemoteAccessPasswordTest
{
    public required TestContext TestContext { get; set; }

    [TestMethod]
    public async Task A_password_file_that_cannot_be_read_keeps_the_page_closed()
    {
        var folderPath = CreateFolder();
        var filePath = Path.Combine(folderPath, "remote-access-password");
        await File.WriteAllTextAsync(filePath, "{\"Iterations\":1,\"Salt\":\"x\",\"Hash\":\"y\",\"Session\":\"z\"}",
            TestContext.CancellationToken);

        var password = new RemoteAccessPassword(filePath);

        Assert.IsTrue(password.IsSet, "A file that cannot be read opened the page.");
        Assert.IsNull(await password.SignIn("any-password", TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            password.Set("new-password", null, TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task A_folder_at_the_password_path_keeps_the_page_closed()
    {
        var folderPath = CreateFolder();
        var filePath = Path.Combine(folderPath, "remote-access-password");
        Directory.CreateDirectory(filePath);

        var password = new RemoteAccessPassword(filePath);

        Assert.IsTrue(password.IsSet, "A folder at the password's path opened the page.");
        Assert.IsNull(await password.SignIn("any-password", TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task A_password_survives_a_restart_and_its_file_is_the_owners_alone()
    {
        var folderPath = CreateFolder();
        var filePath = Path.Combine(folderPath, "remote-access-password");
        var first = new RemoteAccessPassword(filePath);
        Assert.IsFalse(first.IsSet);

        await first.Set("first-password", null, TestContext.CancellationToken);
        var session = await first.SignIn("first-password", TestContext.CancellationToken);
        Assert.IsNotNull(session);

        var second = new RemoteAccessPassword(filePath);
        Assert.IsTrue(second.IsSession(session), "A restart signed the browser out.");
        Assert.IsNull(await second.SignIn("short", TestContext.CancellationToken));
        Assert.IsFalse(File.Exists(filePath + ".new"), "The new file was left beside the password.");
        if (!OperatingSystem.IsWindows())
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(filePath));

        // too short a new password is refused before anything is written
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => second.Set(
            new string('a', RemoteAccessPasswordRequest.MinPasswordLength - 1), "first-password",
            TestContext.CancellationToken));
        Assert.IsTrue(second.IsSession(session));
    }

    private static string CreateFolder()
    {
        var folderPath = Path.Combine(TestHelper.AssemblyWorkingPath,
            "remote-access-password-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folderPath);
        return folderPath;
    }
}
