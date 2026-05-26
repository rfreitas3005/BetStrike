using BetStrike.Betting.API.Messages;
using BetStrike.Betting.API.Models;
using BetStrike.Betting.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Security.Claims;

namespace BetStrike.Betting.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class BetsController : ControllerBase
    {
        private readonly string _connectionString;
        private readonly ResultsApiClient _results;
        private readonly PriorityMessagePublisher _publisher;
        private readonly KafkaBetEventPublisher _kafkaPublisher;
        private readonly ILogger<BetsController> _logger;

        public BetsController(
            IConfiguration configuration,
            ResultsApiClient results,
            PriorityMessagePublisher publisher,
            KafkaBetEventPublisher kafkaPublisher,
            ILogger<BetsController> logger)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
            _results = results;
            _publisher = publisher;
            _kafkaPublisher = kafkaPublisher;
            _logger = logger;
        }

        [HttpPost]
        public async Task<IActionResult> Criar([FromBody] CriarApostaDto aposta, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
                return Problem("Connection string DefaultConnection não configurada.");

            if (string.IsNullOrWhiteSpace(aposta.Codigo_Jogo))
                return BadRequest(new { erro = "Codigo_Jogo é obrigatório." });

            var tipo = (aposta.Tipo_Aposta ?? "").Trim().ToUpperInvariant();
            
            // Aceita os formatos 1, X, 2 e converte para o formato interno se necessário
            if (tipo == "1") tipo = "CASA";
            if (tipo == "X") tipo = "EMPATE";
            if (tipo == "2") tipo = "FORA";

            if (tipo is not ("CASA" or "EMPATE" or "FORA"))
                return BadRequest(new { erro = "Tipo_Aposta inválido. Usa CASA | EMPATE | FORA (ou 1, X, 2)." });

            if (aposta.Valor <= 0)
                return BadRequest(new { erro = "Valor tem de ser > 0." });

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
                return Unauthorized(new { erro = "Sessão inválida." });

            // Valida o estado do jogo na Results API antes de apostar
            var estado = await _results.ObterEstadoJogoAsync(aposta.Codigo_Jogo, ct);
            if (estado is null)
                return BadRequest(new { erro = "Jogo não encontrado na Results API." });
            if (estado is 3 or 4 or 5)
                return BadRequest(new { erro = "Não é permitido apostar em jogos Finalizados/Cancelados/Adiados." });

            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_InserirAposta", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;

            // Parâmetros de Entrada
            cmd.Parameters.AddWithValue("@UtilizadorId", userId);
            cmd.Parameters.AddWithValue("@Codigo_Jogo", aposta.Codigo_Jogo);
            cmd.Parameters.AddWithValue("@Tipo_Aposta", tipo);
            cmd.Parameters.AddWithValue("@Valor", aposta.Valor);
            cmd.Parameters.AddWithValue("@Odd", 1.50m); // Fixamos odd provisoriamente, pode ser alterado depois

            // Parâmetros de Saída (Output)
            var pNovoId = cmd.Parameters.Add("@NovoId", System.Data.SqlDbType.Int);
            pNovoId.Direction = System.Data.ParameterDirection.Output;
            
            var pEstado = cmd.Parameters.Add("@Estado", System.Data.SqlDbType.Int);
            pEstado.Direction = System.Data.ParameterDirection.Output;
            
            var pCriadaEm = cmd.Parameters.Add("@CriadaEm", System.Data.SqlDbType.DateTime2);
            pCriadaEm.Direction = System.Data.ParameterDirection.Output;

            try
            {
                conn.Open();
                cmd.ExecuteNonQuery();

                var apostaId = (int)pNovoId.Value;
                try
                {
                    await _publisher.PublishApostaAsync(new ProcessarApostaCommand
                    {
                        ApostaId = apostaId,
                        UtilizadorId = userId,
                        Codigo_Jogo = aposta.Codigo_Jogo,
                        Montante = aposta.Valor,
                        DataSubmissao = DateTime.UtcNow
                    }, MessagePriority.Normal, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Aposta {ApostaId} guardada mas falhou publicação RabbitMQ", apostaId);
                }

                // Publicar evento real no Kafka para Analytics
                try
                {
                    await _kafkaPublisher.PublishBetCreatedAsync(
                        apostaId, userId, aposta.Codigo_Jogo, tipo, aposta.Valor, 1.50m, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Aposta {ApostaId} guardada mas falhou publicação Kafka", apostaId);
                }

                return Accepted(new
                {
                    mensagem = "Aposta recebida com sucesso.",
                    Id = apostaId,
                    UtilizadorId = userId,
                    Codigo_Jogo = aposta.Codigo_Jogo,
                    Tipo_Aposta = tipo,
                    Valor = aposta.Valor,
                    Estado = (int)pEstado.Value,
                    Criada_Em = (DateTime)pCriadaEm.Value
                });
            }
            catch (SqlException ex) when (ex.Number == 50001 || ex.Number == 50002)
            {
                // Captura os erros personalizados lançados pela Stored Procedure (ex: Saldo insuficiente)
                return BadRequest(new { erro = ex.Message });
            }
            catch (Exception ex)
            {
                return Problem("Erro interno ao registar aposta: " + ex.Message);
            }
        }

        [HttpGet]
        public IActionResult Listar([FromQuery] string? codigoJogo = null)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
                return Problem("Connection string DefaultConnection não configurada.");

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
                return Unauthorized(new { erro = "Sessão inválida." });

            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_ListarApostas", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;

            cmd.Parameters.AddWithValue("@UtilizadorId", userId);
            cmd.Parameters.AddWithValue("@Codigo_Jogo", string.IsNullOrWhiteSpace(codigoJogo) ? (object)DBNull.Value : codigoJogo);

            var list = new List<object>();
            
            try
            {
                conn.Open();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new
                    {
                        Id = Convert.ToInt32(reader["Id"]),
                        Codigo_Jogo = reader["Codigo_Jogo"].ToString(),
                        Tipo_Aposta = reader["Tipo_Aposta"].ToString(),
                        Valor = Convert.ToDecimal(reader["Valor"]),
                        Estado = Convert.ToInt32(reader["Estado"]),
                        Criada_Em = Convert.ToDateTime(reader["Criada_Em"])
                    });
                }

                return Ok(list);
            }
            catch (Exception ex)
            {
                return Problem("Erro interno ao listar apostas: " + ex.Message);
            }
        }

        [HttpDelete("{id}")]
        public IActionResult Cancelar(int id)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
                return Problem("Connection string não configurada.");

            var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
                return Unauthorized(new { erro = "Sessão inválida." });

            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_CancelarAposta", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;

            cmd.Parameters.AddWithValue("@Id", id);
            cmd.Parameters.AddWithValue("@UtilizadorId", userId);

            try
            {
                conn.Open();
                cmd.ExecuteNonQuery();
                return Ok(new { mensagem = $"Aposta {id} cancelada com sucesso. O valor foi devolvido ao saldo." });
            }
            catch (SqlException ex) when (ex.Number >= 50004 && ex.Number <= 50006)
            {
                // Apanha as regras de negócio atiradas pela base de dados (ex: aposta não existe, ou jogo já começou)
                return BadRequest(new { erro = ex.Message });
            }
            catch (Exception ex)
            {
                return Problem("Erro ao cancelar aposta: " + ex.Message);
            }
        }
    }
}