using System.Collections.Concurrent;

record VerificationEmailJob(string ToEmail, string Name, string VerifyUrl);
sealed class EmailVerificationQueue
{
    private readonly ConcurrentQueue<VerificationEmailJob> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);

    public void Enqueue(VerificationEmailJob job)
    {
        _queue.Enqueue(job);
        _signal.Release();
    }

    public async Task<VerificationEmailJob> DequeueAsync(CancellationToken ct)
    {
        await _signal.WaitAsync(ct);
        _queue.TryDequeue(out var job);
        return job!;
    }
}