namespace VpnHood.AppLogic.Test.Providers;

/// <summary>An upload the portal took: the code, and the account whose credential carried it.</summary>
internal record TestAccessCodeUpload(string? UserId, string? AccessCode);
