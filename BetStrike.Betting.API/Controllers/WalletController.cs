using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Security.Claims;

namespace BetStrike.Betting.API.Controllers
{
    public class AmountDto
    {
        public decimal Amount { get; set; }
    }

    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class WalletController : ControllerBase
    {
        private readonly string _connectionString;

        public WalletController(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        [HttpGet("balance")]
        public IActionResult GetBalance()
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId)) return Unauthorized();

            using var conn = new SqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT u.Saldo AS SaldoAtual FROM dbo.Utilizadores u WHERE u.Id = @UserId;";
            cmd.Parameters.AddWithValue("@UserId", userId);
            
            var saldoAtual = Convert.ToDecimal(cmd.ExecuteScalar());
            return Ok(new { saldoAtual, totalApostado = 0, saldoDisponivel = saldoAtual });
        }

        [HttpGet("history")]
        public IActionResult GetHistory()
        {
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId)) return Unauthorized();

            using var conn = new SqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Tipo_Transacao, Valor, Data_Transacao FROM dbo.Transacoes WHERE UtilizadorId = @UserId ORDER BY Id DESC;";
            cmd.Parameters.AddWithValue("@UserId", userId);

            var history = new List<object>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                history.Add(new {
                    tipo = reader["Tipo_Transacao"].ToString(),
                    valor = Convert.ToDecimal(reader["Valor"]),
                    data = Convert.ToDateTime(reader["Data_Transacao"])
                });
            }
            return Ok(history);
        }

        [HttpPost("deposit")]
        public IActionResult Deposit([FromBody] AmountDto dto)
        {
            if (dto.Amount <= 0) return BadRequest(new { erro = "Valor inválido." });
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId)) return Unauthorized();

            using var conn = new SqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE dbo.Utilizadores SET Saldo = Saldo + @Amount WHERE Id = @UserId; INSERT INTO dbo.Transacoes (UtilizadorId, Tipo_Transacao, Valor) VALUES (@UserId, 'DE', @Amount);";
            cmd.Parameters.AddWithValue("@Amount", dto.Amount);
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.ExecuteNonQuery();

            tx.Commit();
            return Ok(new { mensagem = $"Depositaste {dto.Amount:F2} €." });
        }

        [HttpPost("withdraw")]
        public IActionResult Withdraw([FromBody] AmountDto dto)
        {
            if (dto.Amount <= 0) return BadRequest(new { erro = "Valor inválido." });
            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId)) return Unauthorized();

            using var conn = new SqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction();

            using var checkCmd = conn.CreateCommand();
            checkCmd.Transaction = tx;
            checkCmd.CommandText = "SELECT Saldo FROM dbo.Utilizadores WHERE Id = @UserId";
            checkCmd.Parameters.AddWithValue("@UserId", userId);
            var balance = Convert.ToDecimal(checkCmd.ExecuteScalar());

            if (balance < dto.Amount) return BadRequest(new { erro = "Saldo insuficiente." });

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE dbo.Utilizadores SET Saldo = Saldo - @Amount WHERE Id = @UserId; INSERT INTO dbo.Transacoes (UtilizadorId, Tipo_Transacao, Valor) VALUES (@UserId, 'LV', @Amount);";
            cmd.Parameters.AddWithValue("@Amount", dto.Amount);
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.ExecuteNonQuery();

            tx.Commit();
            return Ok(new { mensagem = $"Levantaste {dto.Amount:F2} €." });
        }
    }
}