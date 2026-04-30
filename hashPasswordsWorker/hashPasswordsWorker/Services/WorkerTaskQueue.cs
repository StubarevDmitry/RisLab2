using System.Collections.Concurrent;
using Core.Models;

namespace Worker.Services;

public class WorkerTaskQueue
{
    private readonly ConcurrentQueue<RabbitTaskWrapper> _tasks = new();
    private readonly SemaphoreSlim _signal = new(0);

    public void Enqueue(CrackHashManagerRequest request, ulong deliveryTag)
    {
        _tasks.Enqueue(new RabbitTaskWrapper(request, deliveryTag));
        _signal.Release();
    }

    public async Task<RabbitTaskWrapper?> DequeueAsync(CancellationToken cancellationToken)
    {
        await _signal.WaitAsync(cancellationToken);
        _tasks.TryDequeue(out var task);
        return task;
    }
}