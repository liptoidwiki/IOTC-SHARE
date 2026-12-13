namespace IOTC_Share.Core;

public sealed class TransferQueue
{
    private readonly SemaphoreSlim _slots;
    public TransferQueue(int maxParallel) => _slots = new SemaphoreSlim(Math.Max(1, maxParallel));

    public async Task RunAsync(Func<CancellationToken, Task> work, CancellationToken token)
    {
        await _slots.WaitAsync(token);
        try { await work(token); }
        finally { _slots.Release(); }
    }
}
