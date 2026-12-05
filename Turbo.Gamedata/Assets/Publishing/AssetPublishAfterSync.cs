using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Turbo.Gamedata.Configuration;
using Turbo.Primitives.Gamedata;
using Turbo.Primitives.Gamedata.Enums;
using Turbo.Primitives.Gamedata.Snapshots;
using Turbo.Primitives.Players;

namespace Turbo.Gamedata.Assets.Publishing;

/// <summary>
/// With <see cref="AssetBundleConfig.PublishAfterSync"/> on, a sync the release timer started is
/// followed by a publish to every target, one after another, so what Habbo released reaches the
/// asset host without staff pressing Publish. It waits for the sync to end and goes on only if it
/// finished; a publish that does not start (another job took the slot) or fails is logged, and the
/// next sync tries again. A follow-up still running when the timer syncs again is left to finish.
/// </summary>
internal sealed class AssetPublishAfterSync(
    IAssetPublishService publish,
    IAssetJobs jobs,
    IOptions<AssetBundleConfig> config,
    ILogger<AssetPublishAfterSync> logger
)
{
    private static readonly TimeSpan POLL = TimeSpan.FromSeconds(5);

    private Task _following = Task.CompletedTask;

    /// <summary>Follows <paramref name="sync"/> in the background; returns at once.</summary>
    public void Follow(AssetJobSnapshot? sync, PlayerId player, CancellationToken ct)
    {
        if (sync is null || !config.Value.PublishAfterSync || !_following.IsCompleted)
            return;

        _following = Task.Run(() => RunAsync(sync.Id, player, ct), CancellationToken.None);
    }

    private async Task RunAsync(Guid syncId, PlayerId player, CancellationToken ct)
    {
        try
        {
            var sync = await WaitAsync(syncId, ct).ConfigureAwait(false);

            if (sync?.Status != AssetJobStatus.Done)
            {
                logger.LogInformation(
                    "No publish after the asset sync {JobId}: it ended {Status}",
                    syncId,
                    sync?.Status
                );

                return;
            }

            foreach (var target in await publish.ListTargetsAsync(ct).ConfigureAwait(false))
            {
                var job = await publish
                    .PublishAsync(target.Id, dryRun: false, deleteRemoved: false, player, ct)
                    .ConfigureAwait(false);

                if (job is null)
                    continue;

                logger.LogInformation(
                    "Publishing to {Target} after the asset sync {JobId}",
                    target.Name,
                    syncId
                );

                var done = await WaitAsync(job.Id, ct).ConfigureAwait(false);

                logger.LogInformation(
                    "The publish to {Target} after the asset sync ended {Status}: {Result}",
                    target.Name,
                    done?.Status,
                    done?.Result ?? done?.Error
                );
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Publishing after the asset sync {JobId} failed", syncId);
        }
    }

    // The job as it ended; null once another job has taken its place (its end was not seen).
    private async Task<AssetJobSnapshot?> WaitAsync(Guid id, CancellationToken ct)
    {
        while (true)
        {
            var current = jobs.Current;

            if (current is null || current.Id != id)
                return null;

            if (current.Status != AssetJobStatus.Running)
                return current;

            await Task.Delay(POLL, ct).ConfigureAwait(false);
        }
    }
}
