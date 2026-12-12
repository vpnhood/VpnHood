using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Stores.AppStore.Billing;

// Apple's payment sheet, waited for until its deadline whether or not the bridge watches its token: one that does not
// would hold the purchase for good. An answer after the deadline is logged, never finished, so a payment made stays
// StoreKit's, for a Restore to present
internal static class PaymentSheetWait
{
    public static async Task<T> WaitAsync<T>(Task<T> sheetTask, CancellationToken sheetToken)
    {
        try {
            return await sheetTask.WaitAsync(sheetToken).Vhc();
        }
        catch (OperationCanceledException) when (sheetToken.IsCancellationRequested) {
            _ = LogLateAnswer(sheetTask);
            throw;
        }
    }

    private static async Task LogLateAnswer<T>(Task<T> sheetTask)
    {
        try {
            await sheetTask.Vhc();
            VhLogger.Instance.LogWarning(
                "Apple's payment sheet answered after the app stopped waiting; a Restore delivers a payment made.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Apple's payment sheet failed after the app stopped waiting.");
        }
    }
}
