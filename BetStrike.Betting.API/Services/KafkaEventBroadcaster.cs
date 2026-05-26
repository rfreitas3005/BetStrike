using Confluent.Kafka;
using Microsoft.AspNetCore.SignalR;
using BetStrike.Betting.API.Hubs;
using System.Text.Json;

namespace BetStrike.Betting.API.Services
{
    public class KafkaEventBroadcaster : BackgroundService
    {
        private readonly IConsumer<string, string> _consumer;
        private readonly IHubContext<LiveBetsHub> _hubContext;
        private readonly ILogger<KafkaEventBroadcaster> _logger;

        public KafkaEventBroadcaster(
            IConsumer<string, string> consumer,
            IHubContext<LiveBetsHub> hubContext,
            ILogger<KafkaEventBroadcaster> logger)
        {
            _consumer = consumer;
            _hubContext = hubContext;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _consumer.Subscribe("live-game-updates");
            _logger.LogInformation("KafkaEventBroadcaster started");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var result = _consumer.Consume(stoppingToken);
                    if (result == null) continue;

                    var message = result.Message.Value;
                    _logger.LogDebug("Broadcasting event: {Message}", message);

                    try
                    {
                        var jsonDoc = JsonDocument.Parse(message);
                        var root = jsonDoc.RootElement;

                        if (root.TryGetProperty("CodigoJogo", out var codigoElem))
                        {
                            var codigoJogo = codigoElem.GetString() ?? "";
                            var groupName = $"game-{codigoJogo}";

                            await _hubContext.Clients.Group(groupName).SendAsync("GameUpdated", message, stoppingToken);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error broadcasting event");
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in broadcaster loop");
                    await Task.Delay(1000, stoppingToken);
                }
            }

            _consumer.Close();
        }
    }
}
