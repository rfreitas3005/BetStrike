using BetStrike.Betting.API.Services;
using BetStrike.Betting.API.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Text.Json;

namespace BetStrike.Betting.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class GamesController : ControllerBase
    {
        private readonly ResultsApiClient _results;
        private readonly string _connectionString;

        public GamesController(ResultsApiClient results, IConfiguration configuration)
        {
            _results = results;
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        [HttpGet]
        public async Task<IActionResult> Listar([FromQuery] DateTime? dataJogo, [FromQuery] int? estadoJogo, CancellationToken ct)
        {
            try
            {
                var jogos = await _results.ListarJogosAsync(dataJogo, estadoJogo, ct);
                return Ok(jogos);
            }
            catch (Exception ex)
            {
                return BadRequest(new { erro = ex.Message });
            }
        }

        [HttpGet("{codigoJogo}/eventos")]
        public async Task<IActionResult> ListarEventos(string codigoJogo, CancellationToken ct)
        {
            try
            {
                var eventos = await _results.ListarEventosAsync(codigoJogo, ct);
                return Ok(eventos);
            }
            catch (Exception ex)
            {
                return BadRequest(new { erro = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> Criar([FromBody] JsonElement body, CancellationToken ct)
        {
            try
            {
                if (!JsonGameParser.TryParseCreateGame(body, out var dto, out var bindError))
                    return BadRequest(new { erro = bindError });

                if (!GameDateTimeParser.TryParse(dto.Data_Jogo, dto.Hora_Inicio, out var dataJogo, out var horaInicio, out var parseError))
                    return BadRequest(new { erro = parseError });

                // 1. Cria na Results API (Federação)
                await _results.InserirJogoAsync(dto.Codigo_Jogo, dataJogo, horaInicio, dto.Equipa_Casa, dto.Equipa_Fora, dto.Tipo_Competicao, ct);

                // 2. Guarda a réplica na nossa base de dados local de Apostas
                using var conn = new SqlConnection(_connectionString);
                using var cmd = new SqlCommand("sp_InserirJogoLocal", conn);
                cmd.CommandType = System.Data.CommandType.StoredProcedure;
                
                cmd.Parameters.AddWithValue("@Codigo_Jogo", dto.Codigo_Jogo);
                cmd.Parameters.AddWithValue("@Data_Jogo", dataJogo.Date);
                cmd.Parameters.AddWithValue("@Hora_Inicio", horaInicio);
                cmd.Parameters.AddWithValue("@Equipa_Casa", dto.Equipa_Casa);
                cmd.Parameters.AddWithValue("@Equipa_Fora", dto.Equipa_Fora);
                cmd.Parameters.AddWithValue("@Tipo_Competicao", dto.Tipo_Competicao);

                conn.Open();
                cmd.ExecuteNonQuery();

                return Ok(new { ok = true, mensagem = $"Jogo {dto.Codigo_Jogo} criado com sucesso!" });
            }
            catch (Exception ex)
            {
                var detail = ex.InnerException?.Message;
                return BadRequest(new { erro = detail ?? ex.Message });
            }
        }

        [HttpPut("{codigoJogo}")]
        public async Task<IActionResult> Atualizar(string codigoJogo, [FromBody] AtualizarEstadoJogoDto dto, CancellationToken ct)
        {
            try
            {
                // 1. Atualiza na Results API (para a federação)
                await _results.AtualizarJogoAsync(codigoJogo, dto.Novo_Estado, dto.Golos_Casa, dto.Golos_Fora, ct);

                using var conn = new SqlConnection(_connectionString);
                conn.Open();

                // 2. Atualiza o estado do jogo (e o resultado final) na nossa BD local
                using (var cmdUpdateLocal = new SqlCommand("sp_AtualizarJogoLocal", conn))
                {
                    cmdUpdateLocal.CommandType = System.Data.CommandType.StoredProcedure;
                    cmdUpdateLocal.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);
                    cmdUpdateLocal.Parameters.AddWithValue("@Novo_Estado", dto.Novo_Estado);
                    cmdUpdateLocal.Parameters.AddWithValue("@Golos_Casa", dto.Golos_Casa.HasValue ? (object)dto.Golos_Casa.Value : DBNull.Value);
                    cmdUpdateLocal.Parameters.AddWithValue("@Golos_Fora", dto.Golos_Fora.HasValue ? (object)dto.Golos_Fora.Value : DBNull.Value);
                    cmdUpdateLocal.ExecuteNonQuery();
                }

                // 3. Se o jogo Terminou (3), foi Cancelado (4) ou Adiado (5), resolvemos as apostas locais
                if (dto.Novo_Estado is 3 or 4 or 5)
                {
                    using (var cmdResolveBets = new SqlCommand("sp_ResolverApostasJogo", conn))
                    {
                        cmdResolveBets.CommandType = System.Data.CommandType.StoredProcedure;
                        cmdResolveBets.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);
                        cmdResolveBets.Parameters.AddWithValue("@Novo_Estado", dto.Novo_Estado);
                        cmdResolveBets.Parameters.AddWithValue("@Golos_Casa", dto.Golos_Casa.HasValue ? (object)dto.Golos_Casa.Value : DBNull.Value);
                        cmdResolveBets.Parameters.AddWithValue("@Golos_Fora", dto.Golos_Fora.HasValue ? (object)dto.Golos_Fora.Value : DBNull.Value);
                        cmdResolveBets.ExecuteNonQuery();
                    }
                }

                return Ok(new { ok = true, mensagem = $"Estado do jogo {codigoJogo} atualizado." });
            }
            catch (Exception ex)
            {
                return BadRequest(new { erro = ex.Message });
            }
        }

        [HttpGet("{codigoJogo}/estatisticas")]
        public IActionResult EstatisticasJogo(string codigoJogo)
        {
            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_EstatisticasJogo", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;
            cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);

            try
            {
                conn.Open();
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return NotFound(new { erro = "Estatísticas não encontradas." });

                return Ok(new
                {
                    TotalApostado = Convert.ToDecimal(reader["TotalApostado"]),
                    MargemPlataforma = Convert.ToDecimal(reader["MargemPlataforma"]),
                    ApostasCasa = Convert.ToInt32(reader["ApostasCasa"]),
                    ApostasEmpate = Convert.ToInt32(reader["ApostasEmpate"]),
                    ApostasFora = Convert.ToInt32(reader["ApostasFora"]),
                    Pendentes = Convert.ToInt32(reader["Pendentes"]),
                    Ganhas = Convert.ToInt32(reader["Ganhas"]),
                    Perdidas = Convert.ToInt32(reader["Perdidas"]),
                    Anuladas = Convert.ToInt32(reader["Anuladas"])
                });
            }
            catch (Exception ex)
            {
                return Problem("Erro ao obter estatísticas: " + ex.Message);
            }
        }

        [HttpGet("estatisticas/competicao/{competicao}")]
        public IActionResult EstatisticasCompeticao(string competicao)
        {
            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_EstatisticasCompeticao", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;
            cmd.Parameters.AddWithValue("@Tipo_Competicao", competicao);

            try
            {
                conn.Open();
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return NotFound();

                return Ok(new
                {
                    MediaGolosPorJogo = Convert.ToDecimal(reader["MediaGolosPorJogo"]),
                    VolumeTotalApostado = Convert.ToDecimal(reader["VolumeTotalApostado"]),
                    TaxaVitoriaCasa = Convert.ToDecimal(reader["TaxaVitoriaCasa"]),
                    TaxaEmpate = Convert.ToDecimal(reader["TaxaEmpate"]),
                    TaxaVitoriaFora = Convert.ToDecimal(reader["TaxaVitoriaFora"])
                });
            }
            catch (Exception ex)
            {
                return Problem("Erro ao obter estatísticas da competição: " + ex.Message);
            }
        }
    }
}