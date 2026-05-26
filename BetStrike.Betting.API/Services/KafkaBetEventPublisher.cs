using Confluent.Kafka;
using System.Text.Json;

namespace BetStrike.Betting.API.Services
{
    public class KafkaBetEventPublisher
    {
        private readonly IProducer<Null, string> _producer;
        private readonly ILogger<KafkaBetEventPublisher> _logger;
        private const string Topic = "bet-events";

        public KafkaBetEventPublisher(IProducer<Null, string> producer, ILogger<KafkaBetEventPublisher> logger)
        {
            _producer = producer;
            _logger = logger;
        }

        public async Task PublishBetCreatedAsync(
            int apostaId,
            int utilizadorId,
            string codigoJogo,
            string tipoAposta,
            decimal valor,
            decimal odd,
            CancellationToken ct = default)
        {
            var evento = new
            {
                eventType = "bet.created",
                ApostaId = apostaId,
                UtilizadorId = utilizadorId,
                CodigoJogo = codigoJogo,
                TipoAposta = tipoAposta,
                Valor = valor,
                Odd = odd,
                Timestamp = DateTime.UtcNow
            };

            var message = new Message<Null, string>
            {
                Value = JsonSerializer.Serialize(evento)
            };

            try
            {
                await _producer.ProduceAsync(Topic, message, ct);
                _logger.LogInformation(
                    "Bet event published: Aposta {ApostaId} on {Jogo} ({Tipo}) = €{Valor}",
                    apostaId, codigoJogo, tipoAposta, valor);
            }
            catch (ProduceException<Null, string> ex)
            {
                _logger.LogError(ex, "Failed to publish bet event for aposta {ApostaId}", apostaId);
            }
        }
    }
}
