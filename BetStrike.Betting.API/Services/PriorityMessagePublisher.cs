using BetStrike.Betting.API.Messages;

namespace BetStrike.Betting.API.Services
{
    public class PriorityMessagePublisher
    {
        private readonly RabbitMqApostaPublisher _publisher;
        private readonly ILogger<PriorityMessagePublisher> _logger;

        public PriorityMessagePublisher(
            RabbitMqApostaPublisher publisher,
            ILogger<PriorityMessagePublisher> logger)
        {
            _publisher = publisher;
            _logger = logger;
        }

        public async Task PublishApostaAsync(ProcessarApostaCommand command, MessagePriority priority, CancellationToken ct = default)
        {
            _logger.LogInformation(
                "Publishing aposta {ApostaId} with priority {Priority}",
                command.ApostaId,
                priority);

            await _publisher.PublishApostaAsync(command, (byte)priority, ct);
        }
    }

    public enum MessagePriority
    {
        Low = 1,
        Normal = 5,
        High = 10,
        Critical = 20
    }
}
