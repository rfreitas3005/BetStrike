using Confluent.Kafka;
using System.Text.Json;

namespace BetStrike.Analytics.Services
{
    public class GameEventConsumer : BackgroundService
    {
        private readonly IConsumer<string, string> _consumer;
        private readonly AnalyticsService _analyticsService;
        private readonly AlertService _alertService;
        private readonly ILogger<GameEventConsumer> _logger;

        // Tópicos a subscrever: eventos de jogo (game.updated) e eventos de apostas (bet.created)
        private static readonly string[] Topics = ["live-game-updates", "bet-events"];

        public GameEventConsumer(
            IConsumer<string, string> consumer,
            AnalyticsService analyticsService,
            AlertService alertService,
            ILogger<GameEventConsumer> logger)
        {
            _consumer = consumer;
            _analyticsService = analyticsService;
            _alertService = alertService;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _consumer.Subscribe(Topics);
            _logger.LogInformation(
                "GameEventConsumer started, listening to topics: {Topics}",
                string.Join(", ", Topics));

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var result = _consumer.Consume(stoppingToken);
                    if (result == null) continue;

                    var message = result.Message.Value;
                    _logger.LogDebug("Received event from [{Topic}]: {Message}", result.Topic, message);

                    try
                    {
                        var jsonDoc = JsonDocument.Parse(message);
                        await _analyticsService.ProcessEventAsync(jsonDoc.RootElement);
                        await _alertService.CheckAnomaliesAsync(jsonDoc.RootElement);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing event from topic {Topic}", result.Topic);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in consumer loop");
                    await Task.Delay(1000, stoppingToken);
                }
            }

            _consumer.Close();
        }
    }
}
