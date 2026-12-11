namespace VpnHood.AppLogic.Test.Providers;

/// <summary>An upload the portal took: the code, and the user whose account got it.</summary>
internal record TestAccessCodeUpload(string? UserId, string? AccessCode);
