using BetStrike.AsyncWorker.Messages;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace BetStrike.AsyncWorker.Services
{
    public class BetSettlementService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<BetSettlementService> _logger;

        public BetSettlementService(IConfiguration configuration, ILogger<BetSettlementService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public async Task ProcessarApostaAsync(ProcessarApostaCommand command)
        {
            var connectionString = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("Connection string not configured");

            using var conn = new SqlConnection(connectionString);
            await conn.OpenAsync();

            using var cmd = new SqlCommand(@"
                UPDATE dbo.Apostas
                SET Estado = 1
                WHERE Id = @ApostaId AND Estado = 1", conn);

            cmd.Parameters.AddWithValue("@ApostaId", command.ApostaId);

            try
            {
                await cmd.ExecuteNonQueryAsync();
                _logger.LogInformation("Bet settlement completed for ApostaId {ApostaId}", command.ApostaId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to settle bet {ApostaId}", command.ApostaId);
                throw;
            }
        }
    }
}
