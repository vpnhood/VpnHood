using Ga4.Trackers;
using VpnHood.Core.Client.VpnServices.Abstractions.Tracking;

namespace VpnHood.Test.Providers;

public class TestTrackerFactory : ITrackerFactory
{
    public ITracker CreateTracker(TrackerCreateParams createParams)
    {
        return new TestTracker { IsEnabled = createParams.IsEnabled };
    }
}