using System.Collections.Concurrent;
using Confluent.Kafka;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;

namespace BetStrike.Results.API.Services
{
    /// <summary>
    /// Simula golos, cartões e resumos para jogos em estado "Em curso" (2).
    /// Substitui a necessidade de correr o BetStrike.Simulator em separado.
    /// </summary>
    public class GameSimulationService : BackgroundService
    {
        private readonly ILogger<GameSimulationService> _logger;
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IProducer<Null, string> _kafkaProducer;
        private readonly string _connectionString;
        private readonly ConcurrentDictionary<string, byte> _activeSimulations = new();

        public GameSimulationService(
            ILogger<GameSimulationService> logger,
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory,
            IProducer<Null, string> kafkaProducer)
        {
            _logger = logger;
            _configuration = configuration;
            _httpClientFactory = httpClientFactory;
            _kafkaProducer = kafkaProducer;
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("GameSimulationService started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await DiscoverAndSimulateAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in GameSimulationService loop.");
                }

                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }

        private async Task DiscoverAndSimulateAsync(CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_connectionString)) return;

            var gamesInProgress = new List<string>();

            await using (var conn = new SqlConnection(_connectionString))
            {
                await conn.OpenAsync(ct);
                await using var cmd = new SqlCommand(
                    "SELECT Codigo_Jogo FROM dbo.Jogos WHERE Estado_Jogo = 2", conn);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    gamesInProgress.Add(reader.GetString(0));
            }

            foreach (var codigo in gamesInProgress)
            {
                if (_activeSimulations.ContainsKey(codigo)) continue;

                _activeSimulations.TryAdd(codigo, 0);
                _ = Task.Run(() => SimulateGameAsync(codigo), ct);
            }
        }

        private async Task SimulateGameAsync(string codigoJogo)
        {
            try
            {
                var delaySeconds = _configuration.GetValue("Simulation:CheckpointDelaySeconds", 10);
                var delay = TimeSpan.FromSeconds(Math.Max(2, delaySeconds));

                var (estadoInicial, golosCasaIni, golosForaIni) = await ObterEstadoEMarcadorAsync(codigoJogo);
                if (estadoInicial == 3)
                {
                    _logger.LogInformation("Game {GameCode} already finished; skipping.", codigoJogo);
                    return;
                }

                int golosCasa = golosCasaIni ?? 0;
                int golosFora = golosForaIni ?? 0;

                if (estadoInicial == 1)
                    await AtualizarJogoAsync(codigoJogo, 2, golosCasa, golosFora);

                _logger.LogInformation("Starting simulation for game {GameCode} ({Home}-{Away})", codigoJogo, golosCasa, golosFora);

                for (int checkpoint = 10; checkpoint <= 90; checkpoint += 10)
                {
                    await Task.Delay(delay);

                    if (!await IsGameStillInProgressAsync(codigoJogo))
                    {
                        _logger.LogInformation("Game {GameCode} no longer in progress; stopping simulation.", codigoJogo);
                        return;
                    }

                    if (Random.Shared.NextDouble() < 0.5)
                    {
                        int minutoEvento = checkpoint - Random.Shared.Next(0, 9);
                        var evento = GerarEvento(minutoEvento);

                        if (evento.Tipo_Evento == "GOLO")
                        {
                            if (string.Equals(evento.Equipa, "Casa", StringComparison.OrdinalIgnoreCase))
                                golosCasa++;
                            else
                                golosFora++;
                        }

                        await InserirEventoAsync(codigoJogo, evento);
                        _logger.LogInformation("[{Tipo} {Minuto}'] {Jogo} -> {Casa}-{Fora}",
                            evento.Tipo_Evento, evento.Minuto, codigoJogo, golosCasa, golosFora);
                    }

                    await AtualizarJogoAsync(codigoJogo, 2, golosCasa, golosFora);
                    await InserirEventoAsync(codigoJogo, new SimulatedEvent
                    {
                        Minuto = checkpoint,
                        Tipo_Evento = "RESUMO",
                        Descricao = $"Resultado atual: {golosCasa} - {golosFora}"
                    });
                }

                await AtualizarJogoAsync(codigoJogo, 3, golosCasa, golosFora);
                await NotifyBettingApiAsync(codigoJogo, golosCasa, golosFora);
                _logger.LogInformation("Game {GameCode} finished: {Home}-{Away}", codigoJogo, golosCasa, golosFora);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Simulation failed for game {GameCode}", codigoJogo);
            }
            finally
            {
                _activeSimulations.TryRemove(codigoJogo, out _);
            }
        }

        private async Task<bool> IsGameStillInProgressAsync(string codigoJogo)
        {
            var (estado, _, _) = await ObterEstadoEMarcadorAsync(codigoJogo);
            return estado == 2;
        }

        private async Task<(int estado, int? golosCasa, int? golosFora)> ObterEstadoEMarcadorAsync(string codigoJogo)
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new SqlCommand(
                "SELECT Estado_Jogo, Golos_Casa, Golos_Fora FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo", conn);
            cmd.Parameters.AddWithValue("@Codigo", codigoJogo);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
                return (-1, null, null);

            var estado = reader.GetInt32(0);
            int? casa = reader.IsDBNull(1) ? null : reader.GetInt32(1);
            int? fora = reader.IsDBNull(2) ? null : reader.GetInt32(2);
            return (estado, casa, fora);
        }

        private async Task AtualizarJogoAsync(string codigoJogo, int estado, int golosCasa, int golosFora)
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new SqlCommand("sp_AtualizarJogo", conn) { CommandType = CommandType.StoredProcedure };
            cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);
            cmd.Parameters.AddWithValue("@Novo_Estado", estado);
            cmd.Parameters.AddWithValue("@Golos_Casa", golosCasa);
            cmd.Parameters.AddWithValue("@Golos_Fora", golosFora);
            await cmd.ExecuteNonQueryAsync();

            await PublishGameUpdateAsync(codigoJogo, estado, golosCasa, golosFora);
        }

        private async Task InserirEventoAsync(string codigoJogo, SimulatedEvent evento)
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = new SqlCommand("sp_InserirEventoJogo", conn) { CommandType = CommandType.StoredProcedure };
            cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);
            cmd.Parameters.AddWithValue("@Minuto", evento.Minuto);
            cmd.Parameters.AddWithValue("@Tipo_Evento", evento.Tipo_Evento);
            cmd.Parameters.AddWithValue("@Equipa", evento.Equipa ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@Jogador", evento.Jogador ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@Descricao", evento.Descricao ?? (object)DBNull.Value);
            await cmd.ExecuteNonQueryAsync();

            var payload = new
            {
                eventType = "game.event",
                codigoJogo = codigoJogo,
                minuto = evento.Minuto,
                tipoEvento = evento.Tipo_Evento,
                timestamp = DateTime.UtcNow
            };
            await PublishKafkaAsync("live-game-updates", payload);
        }

        private async Task PublishGameUpdateAsync(string codigoJogo, int estado, int golosCasa, int golosFora)
        {
            var payload = new
            {
                eventType = "game.updated",
                codigoJogo = codigoJogo,
                CodigoJogo = codigoJogo,
                NovoEstado = estado,
                GolosCasa = golosCasa,
                GolosFora = golosFora,
                Timestamp = DateTime.UtcNow
            };
            await PublishKafkaAsync("live-game-updates", payload);
        }

        private async Task PublishKafkaAsync(string topic, object payload)
        {
            try
            {
                var message = new Message<Null, string>
                {
                    Value = JsonSerializer.Serialize(payload)
                };
                await _kafkaProducer.ProduceAsync(topic, message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to publish to Kafka topic {Topic}", topic);
            }
        }

        private async Task NotifyBettingApiAsync(string codigoJogo, int golosCasa, int golosFora)
        {
            var baseUrl = _configuration["BettingApi:BaseUrl"];
            if (string.IsNullOrWhiteSpace(baseUrl)) return;

            try
            {
                var client = _httpClientFactory.CreateClient("BettingApi");
                var body = new { Novo_Estado = 3, Golos_Casa = golosCasa, Golos_Fora = golosFora };
                var response = await client.PutAsJsonAsync($"api/Games/{codigoJogo}", body);
                if (!response.IsSuccessStatusCode)
                {
                    var err = await response.Content.ReadAsStringAsync();
                    _logger.LogWarning("Betting API notify failed for {Game}: {Status} {Body}",
                        codigoJogo, response.StatusCode, err);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not notify Betting API for game {GameCode}", codigoJogo);
            }
        }

        private static SimulatedEvent GerarEvento(int minuto)
        {
            double prob = Random.Shared.NextDouble();
            string equipa = Random.Shared.NextDouble() < 0.5 ? "Casa" : "Fora";
            string jogador = $"Jogador {Random.Shared.Next(1, 12)}";

            if (prob < 0.35)
                return new SimulatedEvent { Minuto = minuto, Tipo_Evento = "GOLO", Equipa = equipa, Jogador = jogador, Descricao = $"Golo de {jogador} ({equipa})!" };
            if (prob < 0.65)
                return new SimulatedEvent { Minuto = minuto, Tipo_Evento = "CARTÃO AMARELO", Equipa = equipa, Jogador = jogador, Descricao = $"Cartão amarelo para {jogador}." };
            return new SimulatedEvent { Minuto = minuto, Tipo_Evento = "CANTO", Equipa = equipa, Descricao = $"Canto para a equipa da {equipa}." };
        }

        private sealed class SimulatedEvent
        {
            public int Minuto { get; set; }
            public string Tipo_Evento { get; set; } = "";
            public string? Equipa { get; set; }
            public string? Jogador { get; set; }
            public string? Descricao { get; set; }
        }
    }
}
