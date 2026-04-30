using System.Text;
using System.Xml.Serialization;
using Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Worker.Services;

public interface IRabbitMqWorkerService
{
    Task PublishResultAsync(CrackHashWorkerResponse response, CancellationToken ct = default);
    Task AckTaskAsync(ulong deliveryTag, CancellationToken ct = default);
}

public class RabbitMqWorkerService : IRabbitMqWorkerService, IHostedService
{
    private readonly IConfiguration _config;
    private readonly ILogger<RabbitMqWorkerService> _logger;
    private readonly WorkerTaskQueue _taskQueue;

    private IConnection? _connection;
    private IChannel? _channel;

    private const string ExchangeName = "hash.exchange";
    private const string TaskQueueName = "hash.tasks";
    private const string ResultQueueName = "hash.results";

    public RabbitMqWorkerService(
        IConfiguration config,
        ILogger<RabbitMqWorkerService> logger,
        WorkerTaskQueue taskQueue)
    {
        _config = config;
        _logger = logger;
        _taskQueue = taskQueue;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _config["RabbitMQ:HostName"],
            Port = _config.GetValue<int>("RabbitMQ:Port"),
            UserName = _config["RabbitMQ:UserName"],
            Password = _config["RabbitMQ:Password"]
        };

        int retryCount = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                _logger.LogInformation("Попытка подключения к RabbitMQ...");
                _connection = await factory.CreateConnectionAsync(cancellationToken: cancellationToken);
                _channel = await _connection.CreateChannelAsync(options: null, cancellationToken: cancellationToken);
                _logger.LogInformation("Успешно подключено к RabbitMQ");
                break;
            }
            catch (Exception ex)
            {
                retryCount++;
                _logger.LogWarning(ex, "Не удалось подключиться к RabbitMQ (попытка {RetryCount}). Повтор через 5 сек...", retryCount);
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            }
        }

        if (_channel == null) return;

        await _channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: cancellationToken);

        await _channel.ExchangeDeclareAsync(ExchangeName, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await _channel.QueueDeclareAsync(TaskQueueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await _channel.QueueBindAsync(TaskQueueName, ExchangeName, routingKey: "task", cancellationToken: cancellationToken);

        await _channel.QueueDeclareAsync(ResultQueueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await _channel.QueueBindAsync(ResultQueueName, ExchangeName, routingKey: "result", cancellationToken: cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (sender, ea) =>
        {
            try
            {
                var body = ea.Body.ToArray();
                var message = Encoding.UTF8.GetString(body);
                var serializer = new System.Xml.Serialization.XmlSerializer(typeof(CrackHashManagerRequest));
                using var reader = new StringReader(message);
                var request = (CrackHashManagerRequest)serializer.Deserialize(reader)!;

                _taskQueue.Enqueue(request, ea.DeliveryTag);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка получения задачи");
                await _channel.BasicNackAsync(ea.DeliveryTag, false, true, cancellationToken);
            }
        };

        await _channel.BasicConsumeAsync(queue: "hash.tasks", autoAck: false, consumer: consumer, cancellationToken: cancellationToken);
    }

    public async Task PublishResultAsync(CrackHashWorkerResponse response, CancellationToken ct = default)
    {
        if (_channel == null) throw new InvalidOperationException("Канал не инициализирован");

        var serializer = new XmlSerializer(typeof(CrackHashWorkerResponse));
        using var writer = new Utf8StringWriter();
        serializer.Serialize(writer, response);

        var body = Encoding.UTF8.GetBytes(writer.ToString());
        var props = new BasicProperties { Persistent = true };
        await WaitForConnectionRecoveryAsync(_connection, TimeSpan.FromSeconds(1000), ct);

        await _channel.BasicPublishAsync(
            exchange: ExchangeName,
            routingKey: "result",
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }

    public static async Task WaitForConnectionRecoveryAsync(
    IConnection connection,
    TimeSpan timeout,
    CancellationToken ct = default)
    {
        if (connection.IsOpen) return;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            while (!connection.IsOpen && !cts.Token.IsCancellationRequested)
            {
                await Task.Delay(500, cts.Token);
            }

            if (!connection.IsOpen)
                throw new TimeoutException($"Неполучилось не фартануло {timeout}.");
        }
        catch (OperationCanceledException ex) when (!cts.IsCancellationRequested)
        {
            throw new OperationCanceledException("Ждание закончено", ex);
        }
    }

    public async Task AckTaskAsync(ulong deliveryTag, CancellationToken ct = default)
    {
        if (_channel != null)
            await _channel.BasicAckAsync(deliveryTag, false, ct);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_channel != null) await _channel.CloseAsync(cancellationToken);
        if (_connection != null) await _connection.CloseAsync(cancellationToken);
    }
}

public class Utf8StringWriter : StringWriter
{
    public override Encoding Encoding => Encoding.UTF8;
}