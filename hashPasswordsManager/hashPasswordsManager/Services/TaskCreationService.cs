using Core.Interfaces;
using Core.Model;
using Core.Models;
using hashPasswordsManager.Services;
using Microsoft.Extensions.Logging;

namespace hashPasswordsManager.Tasks;

public class TaskCreationService
{
    private readonly ILogger<TaskCreationService> _logger;
    private readonly IHashedPasswordStorage _storage;
    private readonly IRabbitMqManagerService _rabbitMqService;
    private readonly RequestStatusService _statusService;
    private readonly IConfiguration _configuration;

    public TaskCreationService(
        ILogger<TaskCreationService> logger,
        IHashedPasswordStorage storage,
        IRabbitMqManagerService rabbitMqService,
        RequestStatusService statusService,
        IConfiguration configuration)
    {
        _logger = logger;
        _storage = storage;
        _rabbitMqService = rabbitMqService;
        _statusService = statusService;
        _configuration = configuration;
    }

    public async Task<TaskCreationResult> CreateTaskAsync(HashInfo hashInfo)
    {
        try
        {
            var workerCount = _configuration.GetValue<int>("WORKER_COUNT", 3);
            var (requestId, needWork) = _storage.CreateNew(hashInfo.Hash!, workerCount);

            _logger.LogInformation("ID созданной задачи: {RequestId}", requestId);

            if (needWork)
            {
                _statusService.RegisterRequest(requestId);
                await DistributeTasksToQueueAsync(requestId, hashInfo, workerCount);
            }

            return TaskCreationResult.Success(requestId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ошибка при создании задачи");
            return TaskCreationResult.Failure(ex.Message);
        }
    }

    private async Task DistributeTasksToQueueAsync(string requestId, HashInfo hashInfo, int partCount)
    {
        var alphabet = _configuration["EnglishAlphabet"]
            ?.Select(c => c.ToString())
            .ToList() ?? "abcdefghijklmnopqrstuvwxyz".Select(c => c.ToString()).ToList();

        var publishTasks = new List<Task>();

        for (int i = 0; i < partCount; i++)
        {
            var request = new CrackHashManagerRequest
            {
                RequestId = requestId,
                PartNumber = i,
                PartCount = partCount,
                Hash = hashInfo.Hash!,
                MaxLength = (int)hashInfo.MaxLength!,
                Alphabet = new Alphabet { Symbols = alphabet.ToArray() }
            };

            publishTasks.Add(_rabbitMqService.PublishTaskAsync(request));
        }

        await Task.WhenAll(publishTasks);
        _logger.LogInformation("Опубликовано {Count} задач в очередь hash.tasks", partCount);
    }


    public async Task ResumeIncompleteTasksAsync()
    {
        _logger.LogInformation("Запуск проверки незавершённых задач...");

        var incompleteRecords = _storage.GetIncompleteRecords();

        if (incompleteRecords.Count == 0)
        {
            _logger.LogInformation("Незавершённые задачи не найдены");
            return;
        }

        _logger.LogInformation("Найдено {Count} незавершённых записей", incompleteRecords.Count);

        foreach (var record in incompleteRecords)
        {
            var incompleteParts = _storage.GetIncompleteParts(record);
            if (incompleteParts.Count == 0) continue;

            _logger.LogInformation("Восстановление задачи {RequestId}: части [{Parts}]",
                record.Id, string.Join(", ", incompleteParts));

            var alphabet = _configuration["EnglishAlphabet"]
                ?.Select(c => c.ToString())
                .ToList() ?? "abcdefghijklmnopqrstuvwxyz".Select(c => c.ToString()).ToList();

            var publishTasks = new List<Task>();

            foreach (var partNumber in incompleteParts)
            {
                var request = new CrackHashManagerRequest
                {
                    RequestId = record.Id.ToString(),
                    PartNumber = partNumber,
                    PartCount = record.WorkerCompleted.Length,
                    Hash = record.Hash,
                    MaxLength = 5,
                    Alphabet = new Alphabet { Symbols = alphabet.ToArray() }
                };

                publishTasks.Add(_rabbitMqService.PublishTaskAsync(request));
                _logger.LogDebug("Переотправлена часть {PartNumber} задачи {RequestId}",
                    partNumber, record.Id);
            }

            await Task.WhenAll(publishTasks);

            // Опционально: обновить статус воркеров на "в процессе" (статус 0 или 2)
            foreach (var partNumber in incompleteParts)
            {
                _storage.SetWorkerCompleted(record.Id.ToString(), partNumber, null, 0);
            }
        }

        _logger.LogInformation("Завершена обработка незавершённых задач");
    }
}

public class TaskCreationResult
{
    public bool IsSuccess { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;

    public static TaskCreationResult Success(string requestId) => new() { IsSuccess = true, RequestId = requestId };
    public static TaskCreationResult Failure(string errorMessage) => new() { IsSuccess = false, ErrorMessage = errorMessage };
}