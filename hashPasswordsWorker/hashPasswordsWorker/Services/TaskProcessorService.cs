using Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using Worker.Services;

namespace Worker.Services;

public record RabbitTaskWrapper(CrackHashManagerRequest Request, ulong DeliveryTag);

public class TaskProcessorService : BackgroundService
{
    private readonly ILogger<TaskProcessorService> _logger;
    private readonly WorkerTaskQueue _taskQueue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRabbitMqWorkerService _rabbitMqService;

    public TaskProcessorService(
        ILogger<TaskProcessorService> logger,
        WorkerTaskQueue taskQueue,
        IServiceScopeFactory scopeFactory,
        IRabbitMqWorkerService rabbitMqService)
    {
        _logger = logger;
        _taskQueue = taskQueue;
        _scopeFactory = scopeFactory;
        _rabbitMqService = rabbitMqService;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var wrappedTask = await _taskQueue.DequeueAsync(stoppingToken);
                if (wrappedTask != null)
                    await ProcessTaskAsync(wrappedTask, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Ошибка выполнения"); }
        }
    }

    private async Task ProcessTaskAsync(RabbitTaskWrapper wrappedTask, CancellationToken cancellationToken)
    {
        var request = wrappedTask.Request;
        var deliveryTag = wrappedTask.DeliveryTag;
        bool taskCompletedSuccessfully = false;

        using var scope = _scopeFactory.CreateScope();
        var hashService = scope.ServiceProvider.GetRequiredService<HashService>();

        try
        {
            _logger.LogInformation("Начало работы над {RequestId}[{PartNumber}]", request.RequestId, request.PartNumber);

            var alphabet = request.Alphabet?.Symbols?.ToList() ?? new List<string>();

            var results = hashService.FindMatches(
                request.Hash, alphabet, request.MaxLength,
                request.PartNumber, request.PartCount, cancellationToken);

            var response = new CrackHashWorkerResponse
            {
                RequestId = request.RequestId,
                PartNumber = request.PartNumber,
                Answers = new Answers { Words = [.. results, string.Empty] }
            };

            await _rabbitMqService.PublishResultAsync(response, cancellationToken);
            taskCompletedSuccessfully = true;
            _logger.LogInformation("Результат отправлен для {RequestId}[{Part}]", request.RequestId, request.PartNumber);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Задача {RequestId}[{Part}] упала с ошибкой", request.RequestId, request.PartNumber);
            taskCompletedSuccessfully = false;
        }
        finally
        {
            if (taskCompletedSuccessfully)
            {
                await _rabbitMqService.AckTaskAsync(deliveryTag, cancellationToken);
            }
        }
    }
}