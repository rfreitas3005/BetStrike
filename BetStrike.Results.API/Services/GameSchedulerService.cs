using Microsoft.Extensions.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BetStrike.Results.API.Services
{
    public class GameSchedulerService : BackgroundService
    {
        private readonly ILogger<GameSchedulerService> _logger;
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;

        public GameSchedulerService(ILogger<GameSchedulerService> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("GameSchedulerService started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await CheckAndStartGamesAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in GameSchedulerService.");
                }

                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); // Verifica de 5 em 5 segundos
            }

            _logger.LogInformation("GameSchedulerService stopped.");
        }

        private async Task CheckAndStartGamesAsync(CancellationToken ct)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(ct);

            // Hora de referência = UTC + 1h (Portugal). Compara data+hora do jogo como um único instante.
            var query = @"
                SELECT Codigo_Jogo, Data_Jogo, Hora_Inicio
                FROM dbo.Jogos
                WHERE Estado_Jogo = 1
                  AND DATEADD(SECOND, DATEDIFF(SECOND, CAST('00:00:00' AS TIME), Hora_Inicio), CAST(Data_Jogo AS DATETIME2))
                      <= DATEADD(HOUR, 1, SYSUTCDATETIME())";

            using var cmd = new SqlCommand(query, conn);
            using var reader = await cmd.ExecuteReaderAsync(ct);

            var gamesToStart = new List<string>();
            while (await reader.ReadAsync(ct))
            {
                var codigo = reader.GetString(0);
                var data = reader.GetDateTime(1);
                var hora = reader.GetTimeSpan(2);
                _logger.LogInformation($"Game {codigo} scheduled for {data:yyyy-MM-dd} {hora} is ready.");
                gamesToStart.Add(codigo);
            }

            reader.Close();

            if (gamesToStart.Count == 0)
            {
                await using var countCmd = new SqlCommand(
                    "SELECT COUNT(*) FROM dbo.Jogos WHERE Estado_Jogo = 1", conn);
                var agendados = (int)(await countCmd.ExecuteScalarAsync(ct) ?? 0);
                if (agendados > 0)
                    _logger.LogDebug("Found 0 games to start now, but {Count} still scheduled for a future kickoff.", agendados);
                else
                    _logger.LogDebug("Found 0 games to start (none in scheduled state).");
            }
            else
            {
                _logger.LogInformation("Found {Count} games to start.", gamesToStart.Count);
            }

            foreach (var codigo in gamesToStart)
            {
                // Update to "Em Curso" (2)
                var updateCmd = new SqlCommand("sp_AtualizarJogo", conn);
                updateCmd.CommandType = System.Data.CommandType.StoredProcedure;
                updateCmd.Parameters.AddWithValue("@Codigo_Jogo", codigo);
                updateCmd.Parameters.AddWithValue("@Novo_Estado", 2);
                updateCmd.Parameters.AddWithValue("@Golos_Casa", DBNull.Value);
                updateCmd.Parameters.AddWithValue("@Golos_Fora", DBNull.Value);

                await updateCmd.ExecuteNonQueryAsync(ct);
                _logger.LogInformation($"Game {codigo} automatically started.");
            }
        }
    }
}