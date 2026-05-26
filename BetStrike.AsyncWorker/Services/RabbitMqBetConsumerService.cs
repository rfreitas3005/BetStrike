using System.Text;
using System.Text.Json;
using BetStrike.AsyncWorker.Messages;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace BetStrike.AsyncWorker.Services
{
    public class RabbitMqBetConsumerService : BackgroundService
    {
        private readonly IConfiguration _configuration;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<RabbitMqBetConsumerService> _logger;

        public RabbitMqBetConsumerService(
            IConfiguration configuration,
            IServiceScopeFactory scopeFactory,
            ILogger<RabbitMqBetConsumerService> logger)
        {
            _configuration = configuration;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var factory = new ConnectionFactory
            {
                HostName = _configuration["RabbitMQ:Host"] ?? "rabbitmq",
                UserName = _configuration["RabbitMQ:User"] ?? "guest",
                Password = _configuration["RabbitMQ:Password"] ?? "guest",
                Port = _configuration.GetValue("RabbitMQ:Port", 5672)
            };

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                    await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                    await channel.QueueDeclareAsync(
                        queue: "processador-aposta",
                        durable: true,
                        exclusive: false,
                        autoDelete: false,
                        arguments: new System.Collections.Generic.Dictionary<string, object?> { ["x-max-priority"] = (object)20 },
                        cancellationToken: stoppingToken);

                    await channel.BasicQosAsync(0, 10, false, stoppingToken);

                    var consumer = new AsyncEventingBasicConsumer(channel);
                    consumer.ReceivedAsync += async (_, ea) =>
                    {
                        try
                        {
                            var json = Encoding.UTF8.GetString(ea.Body.ToArray());
                            var command = JsonSerializer.Deserialize<ProcessarApostaCommand>(json);
                            if (command == null)
                            {
                                await channel.BasicNackAsync(ea.DeliveryTag, false, false, stoppingToken);
                                return;
                            }

                            using var scope = _scopeFactory.CreateScope();
                            var settlement = scope.ServiceProvider.GetRequiredService<BetSettlementService>();
                            await settlement.ProcessarApostaAsync(command);

                            await channel.BasicAckAsync(ea.DeliveryTag, false, stoppingToken);
                            _logger.LogInformation("Aposta {ApostaId} processada", command.ApostaId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Erro ao processar mensagem RabbitMQ");
                            await channel.BasicNackAsync(ea.DeliveryTag, false, true, stoppingToken);
                        }
                    };

                    await channel.BasicConsumeAsync(
                        queue: "processador-aposta",
                        autoAck: false,
                        consumer: consumer,
                        cancellationToken: stoppingToken);

                    _logger.LogInformation("RabbitMQ consumer ativo na fila processador-aposta");

                    await Task.Delay(Timeout.Infinite, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ligação RabbitMQ perdida. A tentar de novo em 5s...");
                    await Task.Delay(5000, stoppingToken);
                }
            }
        }
    }
}
