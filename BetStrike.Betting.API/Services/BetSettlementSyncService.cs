using BetStrike.Betting.API.Models;
using Microsoft.Data.SqlClient;
using System.Data;

namespace BetStrike.Betting.API.Services
{
    /// <summary>
    /// Garante que apostas pendentes são resolvidas quando o jogo termina na Results API,
    /// mesmo que a notificação HTTP falhe no momento do apito final.
    /// </summary>
    public class BetSettlementSyncService : BackgroundService
    {
        private readonly IConfiguration _configuration;
        private readonly ResultsApiClient _results;
        private readonly ILogger<BetSettlementSyncService> _logger;

        public BetSettlementSyncService(
            IConfiguration configuration,
            ResultsApiClient results,
            ILogger<BetSettlementSyncService> logger)
        {
            _configuration = configuration;
            _results = results;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("BetSettlementSyncService started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SyncFinishedGamesAsync(stoppingToken);
                }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Bet settlement sync skipped this cycle.");
            }

                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        private async Task SyncFinishedGamesAsync(CancellationToken ct)
        {
            var connectionString = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString)) return;

            var jogosFinalizados = await _results.ListarJogosFinalizadosAsync(ct);
            if (jogosFinalizados.Count == 0) return;

            await using var conn = new SqlConnection(connectionString);
            await conn.OpenAsync(ct);

            foreach (var jogo in jogosFinalizados)
            {
                if (string.IsNullOrWhiteSpace(jogo.Codigo)) continue;

                await using var countCmd = new SqlCommand(
                    "SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo AND Estado = 1", conn);
                countCmd.Parameters.AddWithValue("@Codigo", jogo.Codigo);
                var pendentes = (int)(await countCmd.ExecuteScalarAsync(ct) ?? 0);
                if (pendentes == 0) continue;

                var golosCasa = jogo.GolosCasa ?? 0;
                var golosFora = jogo.GolosFora ?? 0;

                await using var updateLocal = new SqlCommand("sp_AtualizarJogoLocal", conn)
                {
                    CommandType = CommandType.StoredProcedure
                };
                updateLocal.Parameters.AddWithValue("@Codigo_Jogo", jogo.Codigo);
                updateLocal.Parameters.AddWithValue("@Novo_Estado", 3);
                updateLocal.Parameters.AddWithValue("@Golos_Casa", golosCasa);
                updateLocal.Parameters.AddWithValue("@Golos_Fora", golosFora);
                await updateLocal.ExecuteNonQueryAsync(ct);

                await using var resolveCmd = new SqlCommand("sp_ResolverApostasJogo", conn)
                {
                    CommandType = CommandType.StoredProcedure
                };
                resolveCmd.Parameters.AddWithValue("@Codigo_Jogo", jogo.Codigo);
                resolveCmd.Parameters.AddWithValue("@Novo_Estado", 3);
                resolveCmd.Parameters.AddWithValue("@Golos_Casa", golosCasa);
                resolveCmd.Parameters.AddWithValue("@Golos_Fora", golosFora);
                await resolveCmd.ExecuteNonQueryAsync(ct);

                _logger.LogInformation(
                    "Resolved {Count} pending bets for finished game {Game} ({Home}-{Away})",
                    pendentes, jogo.Codigo, golosCasa, golosFora);
            }
        }
    }
}
