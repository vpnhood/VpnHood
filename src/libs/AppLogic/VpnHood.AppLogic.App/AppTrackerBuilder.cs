using Ga4.Trackers;
using VpnHood.AppLogic.Abstractions.Ads;

namespace VpnHood.AppLogic.App;

internal static class AppTrackerBuilder
{
    private static TrackEvent BuildAdFailed(string eventName, string? adNetwork,
        string errorMessage, string? countryCode, bool isPreload)
    {
        if (string.IsNullOrWhiteSpace(countryCode)) countryCode = "(vh_unknown)";
        if (string.IsNullOrWhiteSpace(errorMessage)) errorMessage = "(vh_unknown)";

        return new TrackEvent {
            EventName = eventName,
            Parameters = new Dictionary<string, object?> {
                { "ad_network", adNetwork ?? "(vh_unknown)" },
                { "error", errorMessage },
                { "country", countryCode },
                { "is_preload", isPreload }
            }
        };
    }

    public static TrackEvent BuildAdFailed(string? adNetwork, string errorMessage,
        string? countryCode, bool isPreload)
    {
        return BuildAdFailed(eventName: "vh_ad_failed", adNetwork: adNetwork,
            errorMessage: errorMessage, countryCode: countryCode, isPreload: isPreload);
    }

    public static TrackEvent BuildLoadAdFailed(string adNetwork, string errorMessage,
        string? countryCode, bool isPreload)
    {
        return BuildAdFailed(eventName: "vh_ad_load_failed", adNetwork: adNetwork,
            errorMessage: errorMessage, countryCode: countryCode, isPreload: isPreload);
    }

    public static TrackEvent BuildShowAdFailed(string? adNetwork, string errorMessage,
        string? countryCode, bool isPreload)
    {
        return BuildAdFailed(eventName: "vh_ad_show_failed", adNetwork: adNetwork,
            errorMessage: errorMessage, countryCode: countryCode, isPreload: isPreload);
    }

    public static TrackEvent BuildShowAdOk(string adNetwork, string? countryCode, bool isPreload,
        ShowAdResult showAdResult)
    {
        if (countryCode?.Trim() is null or "") countryCode = "(vh_unknown)";

        return new TrackEvent {
            EventName = "vh_ad_show_ok",
            Parameters = new Dictionary<string, object?> {
                { "ad_network", adNetwork },
                { "country", countryCode },
                { "is_preload", isPreload },
                { "action", showAdResult }
            }
        };
    }

    public static TrackEvent BuildFirstLaunch(string deviceId, string countryCode)
    {
        return new TrackEvent {
            EventName = "vh_first_launch",
            Parameters = new Dictionary<string, object?> {
                { "deviceId", deviceId },
                { "country", countryCode }
            }
        };
    }

    // A step that did not come is left out
    public static TrackEvent BuildStart(AppStartTimes startTimes)
    {
        var parameters = new Dictionary<string, object?> {
            { "app_ms", ToStartValue(startTimes.App) },
            { "is_cold", startTimes.IsCold }
        };

        if (startTimes.Window is { } window)
            parameters.Add("window_ms", ToStartValue(window));
        if (startTimes.Page is { } page)
            parameters.Add("page_ms", ToStartValue(page));
        if (startTimes.Left is { } left)
            parameters.Add("left_ms", ToStartValue(left));

        return new TrackEvent { EventName = "vh_app_start", Parameters = parameters };
    }

    // In milliseconds, to a tenth of a second and up to a minute, as a process Android froze in the background comes back
    // hours later: few enough values for Google Analytics to keep each apart, and to read a percentile from
    private static int ToStartValue(TimeSpan time)
    {
        return (int)Math.Round(Math.Min(time.TotalSeconds, 60) * 10, MidpointRounding.AwayFromZero) * 100;
    }

    public static TrackEvent BuildUserReview(int rating, string reviewText)
    {
        return new TrackEvent {
            EventName = "vh_user_review",
            Parameters = new Dictionary<string, object?> {
                { "rating", rating },
                { "review_text", string.IsNullOrWhiteSpace(reviewText) ? "(vh_notset)" : reviewText }
            }
        };
    }
}