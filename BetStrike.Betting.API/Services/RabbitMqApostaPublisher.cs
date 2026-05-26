using System.Text;
using System.Text.Json;
using BetStrike.Betting.API.Messages;
using RabbitMQ.Client;

namespace BetStrike.Betting.API.Services
{
    public class RabbitMqApostaPublisher : IAsyncDisposable
    {
        public const string QueueName = "processador-aposta";

        private readonly ConnectionFactory _factory;
        private readonly ILogger<RabbitMqApostaPublisher> _logger;
        private IConnection? _connection;
        private readonly SemaphoreSlim _connectLock = new(1, 1);

        public RabbitMqApostaPublisher(IConfiguration configuration, ILogger<RabbitMqApostaPublisher> logger)
        {
            _factory = RabbitMqConnectionFactory.Create(configuration);
            _logger = logger;
        }

        public async Task PublishApostaAsync(ProcessarApostaCommand command, byte priority = 5, CancellationToken ct = default)
        {
            await EnsureConnectedAsync(ct);

            await using var channel = await _connection!.CreateChannelAsync(cancellationToken: ct);
            await channel.QueueDeclareAsync(
                queue: QueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: new System.Collections.Generic.Dictionary<string, object?> { ["x-max-priority"] = (object)20 },
                cancellationToken: ct);

            var json = JsonSerializer.Serialize(command);
            var body = Encoding.UTF8.GetBytes(json);

            var props = new BasicProperties { Persistent = true, Priority = priority };

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: QueueName,
                mandatory: false,
                basicProperties: props,
                body: body,
                cancellationToken: ct);

            _logger.LogInformation("Aposta {ApostaId} publicada na fila {Queue}", command.ApostaId, QueueName);
        }

        private async Task EnsureConnectedAsync(CancellationToken ct)
        {
            if (_connection is { IsOpen: true }) return;

            await _connectLock.WaitAsync(ct);
            try
            {
                if (_connection is { IsOpen: true }) return;
                _connection?.Dispose();
                _connection = await _factory.CreateConnectionAsync(ct);
            }
            finally
            {
                _connectLock.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_connection != null)
            {
                await _connection.CloseAsync();
                _connection.Dispose();
            }
            _connectLock.Dispose();
        }
    }
}
