using Microsoft.Data.SqlClient;
using System.Text.Json;
using BetStrike.Analytics.Models;
using System.Collections.Concurrent;

namespace BetStrike.Analytics.Services
{
    public class AnalyticsService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<AnalyticsService> _logger;
        private readonly object _lockObj = new();

        // Métricas por jogo — dados REAIS acumulados dos eventos Kafka
        private readonly Dictionary<string, GameMetrics> _gameMetrics = new();
        private readonly Dictionary<string, CompetitionMetrics> _competitionMetrics = new();
        private readonly ConcurrentQueue<MetricsWindow> _metricsHistory = new();

        // Utilizadores activos (apostas nas últimas 24h)
        private readonly HashSet<int> _activeUsers = new();

        public class GameMetrics
        {
            public string CodigoJogo { get; set; } = "";
            public int TotalApostas { get; set; }
            public decimal VolumeApostado { get; set; }
            public int ApostasCasa { get; set; }
            public int ApostasEmpate { get; set; }
            public int ApostasFora { get; set; }
            public int ApostasGanhas { get; set; }
            public int ApostasPerdidas { get; set; }
            public int ApostasAnuladas { get; set; }
            public decimal ExposicaoFinanceira { get; set; }
            public decimal OddMedia { get; set; }
            public int EstadoJogo { get; set; }
            public DateTime UltimaAtualizacao { get; set; }
        }

        public class CompetitionMetrics
        {
            public string Competicao { get; set; } = "";
            public int TotalApostas { get; set; }
            public decimal VolumeTotal { get; set; }
            public decimal MargemMedia { get; set; }
            public DateTime UltimaAtualizacao { get; set; }
        }

        public AnalyticsService(IConfiguration configuration, ILogger<AnalyticsService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        /// <summary>
        /// Processa qualquer evento Kafka (bet.created ou game.updated)
        /// </summary>
        public async Task ProcessEventAsync(JsonElement eventData)
        {
            try
            {
                var eventType = eventData.TryGetProperty("eventType", out var evTypeElem)
                    ? evTypeElem.GetString()
                    : null;

                if (eventType == "bet.created")
                    ProcessBetCreatedEvent(eventData);
                else if (eventType is "game.updated" or "game.event"
                         || eventData.TryGetProperty("NovoEstado", out _))
                    ProcessGameUpdatedEvent(eventData);

                await PersistMetricsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing analytics event");
            }
        }

        private void ProcessBetCreatedEvent(JsonElement ev)
        {
            var codigoJogo = GetString(ev, "CodigoJogo") ?? GetString(ev, "codigoJogo") ?? "";
            var tipoAposta = (GetString(ev, "TipoAposta") ?? GetString(ev, "tipoAposta") ?? "").ToUpperInvariant();
            var valor = GetDecimal(ev, "Valor") ?? GetDecimal(ev, "valor") ?? 0m;
            var odd = GetDecimal(ev, "Odd") ?? GetDecimal(ev, "odd") ?? 1.50m;
            var utilizadorId = GetInt(ev, "UtilizadorId") ?? GetInt(ev, "utilizadorId") ?? 0;

            if (string.IsNullOrWhiteSpace(codigoJogo) || valor <= 0) return;

            lock (_lockObj)
            {
                if (!_gameMetrics.TryGetValue(codigoJogo, out var metric))
                {
                    metric = new GameMetrics { CodigoJogo = codigoJogo };
                    _gameMetrics[codigoJogo] = metric;
                }

                metric.TotalApostas++;
                metric.VolumeApostado += valor;
                metric.ExposicaoFinanceira += valor * odd; // potencial pagamento

                // Acumular média de odds: (media_antiga * (n-1) + new_odd) / n
                metric.OddMedia = ((metric.OddMedia * (metric.TotalApostas - 1)) + odd) / metric.TotalApostas;

                switch (tipoAposta)
                {
                    case "CASA": metric.ApostasCasa++; break;
                    case "EMPATE": metric.ApostasEmpate++; break;
                    case "FORA": metric.ApostasFora++; break;
                }

                if (utilizadorId > 0) _activeUsers.Add(utilizadorId);

                metric.UltimaAtualizacao = DateTime.UtcNow;

                // Janela histórica para médias móveis (dado real)
                _metricsHistory.Enqueue(new MetricsWindow
                {
                    Timestamp = DateTime.UtcNow,
                    BetsCount = 1,
                    TotalVolume = valor,
                    WinCount = 0,
                    LossCount = 0,
                    DrawCount = 0
                });

                // Manter apenas última hora
                var cutoff = DateTime.UtcNow.AddHours(-1);
                while (_metricsHistory.TryPeek(out var oldest) && oldest.Timestamp < cutoff)
                    _metricsHistory.TryDequeue(out _);
            }

            _logger.LogDebug("Bet event processed: {Jogo} | {Tipo} | €{Valor}", codigoJogo, tipoAposta, valor);
        }

        private void ProcessGameUpdatedEvent(JsonElement ev)
        {
            var codigoJogo = GetString(ev, "CodigoJogo") ?? GetString(ev, "codigoJogo") ?? "";
            if (string.IsNullOrWhiteSpace(codigoJogo)) return;

            var novoEstado = GetInt(ev, "NovoEstado") ?? GetInt(ev, "novoEstado") ?? 0;
            var golosCasa = GetInt(ev, "GolosCasa") ?? GetInt(ev, "golosCasa");
            var golosFora = GetInt(ev, "GolosFora") ?? GetInt(ev, "golosFora");

            lock (_lockObj)
            {
                if (!_gameMetrics.TryGetValue(codigoJogo, out var metric))
                {
                    metric = new GameMetrics { CodigoJogo = codigoJogo };
                    _gameMetrics[codigoJogo] = metric;
                }

                metric.EstadoJogo = novoEstado;
                metric.UltimaAtualizacao = DateTime.UtcNow;

                // Quando jogo termina (estado 3), resolver apostas nas métricas
                if (novoEstado == 3 && golosCasa.HasValue && golosFora.HasValue)
                {
                    int casa = golosCasa.Value, fora = golosFora.Value;
                    // Apostas CASA ganham se Casa > Fora
                    var winnerType = casa > fora ? "CASA" : (casa < fora ? "FORA" : "EMPATE");

                    metric.ApostasGanhas = winnerType switch
                    {
                        "CASA" => metric.ApostasCasa,
                        "EMPATE" => metric.ApostasEmpate,
                        "FORA" => metric.ApostasFora,
                        _ => 0
                    };
                    metric.ApostasPerdidas = metric.TotalApostas - metric.ApostasGanhas - metric.ApostasAnuladas;
                }
                else if (novoEstado is 4 or 5) // Cancelado / Adiado
                {
                    metric.ApostasAnuladas = metric.TotalApostas;
                    metric.ApostasGanhas = 0;
                    metric.ApostasPerdidas = 0;
                }
            }
        }

        public AdvancedMetrics GetAdvancedMetrics()
        {
            lock (_lockObj)
            {
                var metrics = new AdvancedMetrics { CalculatedAt = DateTime.UtcNow };

                if (_metricsHistory.Count == 0)
                    return metrics;

                var historyList = _metricsHistory.ToList();

                // Média móvel de 5 minutos
                var last5min = historyList.Where(h => h.Timestamp > DateTime.UtcNow.AddMinutes(-5)).ToList();
                if (last5min.Count > 0)
                {
                    metrics.BetsPerMinute_5min = last5min.Sum(h => h.BetsCount) / 5m;
                    metrics.VolumePerMinute_5min = last5min.Sum(h => h.TotalVolume) / 5m;
                }

                // Média móvel de 15 minutos
                var last15min = historyList.Where(h => h.Timestamp > DateTime.UtcNow.AddMinutes(-15)).ToList();
                if (last15min.Count > 0)
                {
                    metrics.BetsPerMinute_15min = last15min.Sum(h => h.BetsCount) / 15m;
                }

                // Taxa de vitórias reais por tipo de aposta
                var totalGanhas = _gameMetrics.Values.Sum(g => g.ApostasGanhas);
                var totalPerdidas = _gameMetrics.Values.Sum(g => g.ApostasPerdidas);
                var totalAnuladas = _gameMetrics.Values.Sum(g => g.ApostasAnuladas);
                var totalCasa = _gameMetrics.Values.Sum(g => g.ApostasCasa);
                var totalEmpate = _gameMetrics.Values.Sum(g => g.ApostasEmpate);
                var totalFora = _gameMetrics.Values.Sum(g => g.ApostasFora);
                var grandTotal = totalCasa + totalEmpate + totalFora;

                if (grandTotal > 0)
                {
                    metrics.WinRate_Casa = (totalCasa / (decimal)grandTotal) * 100;
                    metrics.WinRate_Empate = (totalEmpate / (decimal)grandTotal) * 100;
                    metrics.WinRate_Fora = (totalFora / (decimal)grandTotal) * 100;
                }

                // Extremos na última hora
                if (last15min.Count > 0)
                {
                    metrics.MaxExposure_1hour = last15min.Max(h => h.TotalVolume);
                    metrics.MinExposure_1hour = last15min.Min(h => h.TotalVolume);
                    metrics.MaxBets_1hour = last15min.Max(h => h.BetsCount);
                }

                return metrics;
            }
        }

        public Dictionary<string, GameMetrics> GetGameMetrics()
        {
            lock (_lockObj) { return new Dictionary<string, GameMetrics>(_gameMetrics); }
        }

        public Dictionary<string, CompetitionMetrics> GetCompetitionMetrics()
        {
            lock (_lockObj) { return new Dictionary<string, CompetitionMetrics>(_competitionMetrics); }
        }

        public int GetActiveUsersCount()
        {
            lock (_lockObj) { return _activeUsers.Count; }
        }

        private async Task PersistMetricsAsync()
        {
            var connectionString = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString)) return;

            Dictionary<string, GameMetrics> snapshot;
            lock (_lockObj) { snapshot = new Dictionary<string, GameMetrics>(_gameMetrics); }

            try
            {
                using var conn = new SqlConnection(connectionString);
                await conn.OpenAsync();

                foreach (var metric in snapshot.Values)
                {
                    using var cmd = new SqlCommand(@"
                        IF NOT EXISTS (SELECT 1 FROM dbo.AnalyticsGames WHERE Codigo_Jogo = @Codigo)
                        BEGIN
                            INSERT INTO dbo.AnalyticsGames
                                (Codigo_Jogo, TotalApostas, VolumeApostado, ApostasGanhas, ApostasPerdidas,
                                 ApostasCasa, ApostasEmpate, ApostasFora, ExposicaoFinanceira, Data_Registro)
                            VALUES
                                (@Codigo, @Total, @Volume, @Ganhas, @Perdidas,
                                 @Casa, @Empate, @Fora, @Exposicao, SYSUTCDATETIME())
                        END
                        ELSE
                        BEGIN
                            UPDATE dbo.AnalyticsGames
                            SET TotalApostas = @Total, VolumeApostado = @Volume,
                                ApostasGanhas = @Ganhas, ApostasPerdidas = @Perdidas,
                                ApostasCasa = @Casa, ApostasEmpate = @Empate, ApostasFora = @Fora,
                                ExposicaoFinanceira = @Exposicao, Data_Atualizacao = SYSUTCDATETIME()
                            WHERE Codigo_Jogo = @Codigo
                        END", conn);

                    cmd.Parameters.AddWithValue("@Codigo", metric.CodigoJogo);
                    cmd.Parameters.AddWithValue("@Total", metric.TotalApostas);
                    cmd.Parameters.AddWithValue("@Volume", metric.VolumeApostado);
                    cmd.Parameters.AddWithValue("@Ganhas", metric.ApostasGanhas);
                    cmd.Parameters.AddWithValue("@Perdidas", metric.ApostasPerdidas);
                    cmd.Parameters.AddWithValue("@Casa", metric.ApostasCasa);
                    cmd.Parameters.AddWithValue("@Empate", metric.ApostasEmpate);
                    cmd.Parameters.AddWithValue("@Fora", metric.ApostasFora);
                    cmd.Parameters.AddWithValue("@Exposicao", metric.ExposicaoFinanceira);

                    await cmd.ExecuteNonQueryAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to persist analytics metrics");
            }
        }

        // ---- Helpers ----
        private static string? GetString(JsonElement el, string name)
        {
            if (el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String)
                return p.GetString();
            return null;
        }

        private static decimal? GetDecimal(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var p)) return null;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return d;
            if (p.ValueKind == JsonValueKind.String && decimal.TryParse(p.GetString(), out var ds)) return ds;
            return null;
        }

        private static int? GetInt(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var p)) return null;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i)) return i;
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var is2)) return is2;
            return null;
        }
    }
}
