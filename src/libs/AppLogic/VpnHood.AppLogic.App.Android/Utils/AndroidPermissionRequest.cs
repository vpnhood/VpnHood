using Android.Content.PM;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;

namespace VpnHood.AppLogic.App.Android.Utils;

/// <summary>
/// Asks Android for one permission, one request at a time: the system answers a request made over another at once, with
/// no result, so a caller that comes while a request is open waits for its answer.
/// </summary>
/// <remarks>
/// The request hears its answer itself, until the answer comes, its launch fails or its activity goes: a caller that
/// stops waiting must not leave the next one waiting for an answer already given. Each launch has a code of its own: the
/// late answer to an earlier launch, which the next activity gets once the one that asked is gone, is not the answer
/// to this one.
/// </remarks>
/// <param name="permission">The permission.</param>
/// <param name="requestCodeBase">The first of the 256 codes the launches take in turn.</param>
internal sealed class AndroidPermissionRequest(string permission, int requestCodeBase)
{
    private readonly Lock _lock = new();
    private Task<Permission?> _answer = Task.FromResult<Permission?>(null);
    private int _launchCount;

    /// <summary>Asks for the permission, or joins the request that is open.</summary>
    /// <param name="activityEvent">The activity that asks, which hears the answer.</param>
    /// <param name="isNew">Set to whether this call made the request; else it joined the one that was open.</param>
    /// <returns>
    /// A task whose result is the answer, or <see langword="null"/> where there is none: the system canceled the
    /// request, or the activity went first. A caller that cancels its wait ends that wait alone (WaitAsync), never the
    /// request.
    /// </returns>
    /// <exception cref="Exception">The system refused to launch the request.</exception>
    public Task<Permission?> Request(IActivityEvent activityEvent, out bool isNew)
    {
        lock (_lock) {
            isNew = _answer.IsCompleted;
            if (!isNew)
                return _answer;

            // AndroidX takes the low 16 bits only
            var requestCode = requestCodeBase + (++_launchCount & 0xFF);
            var answer = new TaskCompletionSource<Permission?>(TaskCreationOptions.RunContinuationsAsynchronously);
            activityEvent.RequestPermissionsResultEvent += OnResult;
            activityEvent.DestroyEvent += OnDestroy;

            // published before the launch: a caller that comes during an answer given inside it joins this request
            _answer = answer.Task;
            try {
                activityEvent.Activity.RequestPermissions([permission], requestCode);
            }
            catch {
                // a caller that joined it hears no answer, and the next caller asks again
                Unsubscribe();
                answer.TrySetResult(null);
                throw;
            }

            return answer.Task;

            void OnResult(object? sender, RequestPermissionsResultArgs e)
            {
                if (e.RequestCode != requestCode)
                    return;

                // a request the system canceled comes back with no result
                var index = Array.IndexOf(e.Permissions, permission);
                answer.TrySetResult(index != -1 && index < e.GrantResults.Length ? e.GrantResults[index] : null);
                Unsubscribe();
            }

            // the answer goes to the activity that comes after this one, if any, where this request hears nothing
            void OnDestroy(object? sender, EventArgs e)
            {
                answer.TrySetResult(null);
                Unsubscribe();
            }

            void Unsubscribe()
            {
                activityEvent.RequestPermissionsResultEvent -= OnResult;
                activityEvent.DestroyEvent -= OnDestroy;
            }
        }
    }
}
