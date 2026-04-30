using System.Text;
using System.Xml.Serialization;
using Core.Interfaces;
using Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace hashPasswordsManager.Services;

public interface IRabbitMqManagerService
{
    Task PublishTaskAsync(CrackHashManagerRequest request, CancellationToken ct = default);
}

public class RabbitMqManagerService : IRabbitMqManagerService, IHostedService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<RabbitMqManagerService> _logger;
    private readonly IHashedPasswordStorage _storage;

    private IConnection? _connection;
    private IChannel? _channel;

    private const string ExchangeName = "hash.exchange";
    private const string TaskQueueName = "hash.tasks";
    private const string ResultQueueName = "hash.results";

    public RabbitMqManagerService(
        IConfiguration configuration,
        ILogger<RabbitMqManagerService> logger,
        IHashedPasswordStorage storage)
    {
        _configuration = configuration;
        _logger = logger;
        _storage = storage;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _configuration["RabbitMQ:HostName"],
            Port = _configuration.GetValue<int>("RabbitMQ:Port"),
            UserName = _configuration["RabbitMQ:UserName"],
            Password = _configuration["RabbitMQ:Password"]
        };

        _connection = await factory.CreateConnectionAsync(cancellationToken);
        _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);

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

                var serializer = new XmlSerializer(typeof(CrackHashWorkerResponse));
                using var reader = new StringReader(message);
                var response = (CrackHashWorkerResponse)serializer.Deserialize(reader)!;

                var filteredWords = response.Answers?.Words?.Where(w => !string.IsNullOrEmpty(w)).ToArray();
                _storage.SetWorkerCompleted(response.RequestId, response.PartNumber, filteredWords, 1);

                await _channel.BasicAckAsync(ea.DeliveryTag, false, cancellationToken);
                _logger.LogInformation("Получен результат: {RequestId}[{PartNumber}]", response.RequestId, response.PartNumber);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка обработки результата от воркера");
                await _channel.BasicNackAsync(ea.DeliveryTag, false, true, cancellationToken);
            }
        };
        await _channel.BasicConsumeAsync(queue: ResultQueueName, autoAck: false, consumer: consumer, cancellationToken: cancellationToken);
        _logger.LogInformation("RabbitMQ Manager Service запущен. Подписка на {QueueName}", ResultQueueName);
    }

    public async Task PublishTaskAsync(CrackHashManagerRequest request, CancellationToken ct = default)
    {
        if (_channel == null) throw new InvalidOperationException("RabbitMQ канал не инициализирован");

        var serializer = new XmlSerializer(typeof(CrackHashManagerRequest));
        using var writer = new Utf8StringWriter();
        serializer.Serialize(writer, request);

        var body = Encoding.UTF8.GetBytes(writer.ToString());
        var props = new BasicProperties { Persistent = true };

        await _channel.BasicPublishAsync(
         exchange: ExchangeName,
         routingKey: "task",
         mandatory: false,
         basicProperties: props,
         body: body,
         cancellationToken: ct);
        _logger.LogDebug("Задача опубликована: {RequestId}[{PartNumber}]", request.RequestId, request.PartNumber);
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