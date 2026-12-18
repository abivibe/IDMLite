namespace IDMLite.Core;

/// <summary>Plans a bounded set of logical parts and transfers them concurrently.</summary>
public sealed class AdaptiveTransferEngine
{
    public static List<DownloadSegment> Plan(long size, int connections) => RustEngine.Plan(size, connections);

    public Task TransferAsync(IEnumerable<DownloadSegment> segments, int connections,
        Func<DownloadSegment, CancellationToken, Task> transfer, CancellationToken ct) =>
        Parallel.ForEachAsync(segments.Where(s => !s.IsCompleted), new ParallelOptions {
            MaxDegreeOfParallelism = Math.Clamp(connections, 1, 32), CancellationToken = ct
        }, (segment, workerToken) => new ValueTask(transfer(segment, workerToken)));
}
