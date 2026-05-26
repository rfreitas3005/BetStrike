using Confluent.Kafka;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using BetStrike.Results.API.Models;
using System.Globalization;
using System.Threading.Tasks;

namespace BetStrike.Results.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ResultsController : ControllerBase
    {
        private readonly string _connectionString;
        private readonly IProducer<Null, string> _kafkaProducer;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ResultsController> _logger;

        private static (int? GolosCasa, int? GolosFora) ObterMarcador(SqlConnection conn, string codigoJogo)
        {
            using var cmd = new SqlCommand("sp_ObterJogo", conn);
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);

            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return (null, null);

            var hasGolosCasa = HasColumn(reader, "Golos_Casa");
            var hasGolosFora = HasColumn(reader, "Golos_Fora");

            int? golosCasa = hasGolosCasa && reader["Golos_Casa"] != DBNull.Value ? Convert.ToInt32(reader["Golos_Casa"]) : null;
            int? golosFora = hasGolosFora && reader["Golos_Fora"] != DBNull.Value ? Convert.ToInt32(reader["Golos_Fora"]) : null;
            return (golosCasa, golosFora);
        }

        private static bool TryParseGameSchedule(string? dataJogo, string? horaInicio, out DateTime data, out TimeSpan hora, out string error)
        {
            data = default;
            hora = default;
            error = "";

            if (string.IsNullOrWhiteSpace(dataJogo))
            {
                error = "Data do jogo é obrigatória.";
                return false;
            }

            if (!DateTime.TryParse(dataJogo, CultureInfo.InvariantCulture, DateTimeStyles.None, out data)
                && !DateTime.TryParse(dataJogo, new CultureInfo("pt-PT"), DateTimeStyles.None, out data))
            {
                error = "Data do jogo inválida.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(horaInicio))
            {
                error = "Hora de início é obrigatória.";
                return false;
            }

            var horaTexto = horaInicio.Trim();
            var parts = horaTexto.Split(':', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2
                && int.TryParse(parts[0], out var h)
                && int.TryParse(parts[1], out var m))
            {
                var s = parts.Length >= 3 && int.TryParse(parts[2], out var sec) ? sec : 0;
                if (h is >= 0 and < 24 && m is >= 0 and < 60 && s is >= 0 and < 60)
                {
                    hora = new TimeSpan(h, m, s);
                    return true;
                }
            }

            if (TimeSpan.TryParse(horaTexto, CultureInfo.InvariantCulture, out hora))
                return true;

            error = "Hora de início inválida.";
            return false;
        }

        private static bool HasColumn(SqlDataReader reader, string columnName)
        {
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (string.Equals(reader.GetName(i), columnName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static DateTime ReadDataJogo(SqlDataReader reader)
        {
            var value = reader["Data_Jogo"];
            if (value is DateTime dt) return dt.Date;
            if (DateTime.TryParse(value.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed.Date;
            return DateTime.Today;
        }

        private static TimeSpan ReadHoraInicio(SqlDataReader reader)
        {
            var value = reader["Hora_Inicio"];
            if (value is TimeSpan ts) return ts;
            if (value is DateTime dt) return dt.TimeOfDay;

            var text = value.ToString() ?? "00:00:00";
            if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
                return parsed;

            return TimeSpan.Zero;
        }

        // 2. Injetar o IProducer no construtor
        public ResultsController(
            IConfiguration configuration,
            IProducer<Null, string> kafkaProducer,
            IHttpClientFactory httpClientFactory,
            ILogger<ResultsController> logger)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
            _kafkaProducer = kafkaProducer;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        // ==========================================
        // 1. INSERIR JOGO (POST)
        // ==========================================
        [HttpPost("inserir")]
        public IActionResult InserirJogo([FromBody] JogoDto jogo)
        {
            try
            {
                if (!TryParseGameSchedule(jogo.Data_Jogo, jogo.Hora_Inicio, out var dataJogo, out var horaInicio, out var parseError))
                    return BadRequest(new { erro = parseError });

                using (SqlConnection conn = new SqlConnection(_connectionString))
                {
                    SqlCommand cmd = new SqlCommand("sp_InserirJogo", conn);
                    cmd.CommandType = CommandType.StoredProcedure;

                    cmd.Parameters.AddWithValue("@Codigo_Jogo", jogo.Codigo_Jogo);
                    cmd.Parameters.AddWithValue("@Data_Jogo", dataJogo.Date);
                    cmd.Parameters.AddWithValue("@Hora_Inicio", horaInicio);
                    cmd.Parameters.AddWithValue("@Equipa_Casa", jogo.Equipa_Casa);
                    cmd.Parameters.AddWithValue("@Equipa_Fora", jogo.Equipa_Fora);
                    cmd.Parameters.AddWithValue("@Tipo_Competicao", jogo.Tipo_Competicao);

                    conn.Open();
                    cmd.ExecuteNonQuery();
                    return Ok(new { mensagem = $"Jogo {jogo.Codigo_Jogo} inserido com sucesso!" });
                }
            }
            catch (SqlException ex) { return BadRequest(new { erro = ex.Message }); }
            catch (Exception ex) { return BadRequest(new { erro = ex.Message }); }
        }

        // ==========================================
        // 2. ATUALIZAR JOGO (PUT)
        // ==========================================
        // 3. Tornámos o método async Task para não bloquear a thread enquanto envia para o Kafka
        [HttpPut("{codigoJogo}")]
        public async Task<IActionResult> AtualizarJogo(string codigoJogo, [FromBody] AtualizarJogoDto atualizacao)
        {
            using (SqlConnection conn = new SqlConnection(_connectionString))
            {
                SqlCommand cmd = new SqlCommand("sp_AtualizarJogo", conn);
                cmd.CommandType = CommandType.StoredProcedure;

                cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);
                cmd.Parameters.AddWithValue("@Novo_Estado", atualizacao.Novo_Estado);
                cmd.Parameters.AddWithValue("@Golos_Casa", atualizacao.Golos_Casa.HasValue ? (object)atualizacao.Golos_Casa.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@Golos_Fora", atualizacao.Golos_Fora.HasValue ? (object)atualizacao.Golos_Fora.Value : DBNull.Value);

                try
                {
                    conn.Open();
                    cmd.ExecuteNonQuery();

                    // --- NOVO: PUBLICAR EVENTO LIVE NO KAFKA ---
                    // Criamos o objeto anónimo com a informação que queremos transmitir
                    var evento = new
                    {
                        eventType = "game.updated",
                        codigoJogo = codigoJogo,
                        CodigoJogo = codigoJogo,
                        NovoEstado = atualizacao.Novo_Estado,
                        GolosCasa = atualizacao.Golos_Casa,
                        GolosFora = atualizacao.Golos_Fora,
                        Timestamp = DateTime.UtcNow
                    };

                    // Serializamos para JSON
                    var mensagem = new Message<Null, string>
                    {
                        Value = JsonSerializer.Serialize(evento)
                    };

                    // --- ERROR HANDLING: Kafka is fire-and-forget (doesn't block HTTP response) ---
                    // We log errors but don't throw exceptions; live updates are non-critical
                    try
                    {
                        await _kafkaProducer.ProduceAsync("live-game-updates", mensagem);
                    }
                    catch (ProduceException<Null, string> ex)
                    {
                        // Log Kafka errors but continue; game update already persisted in DB
                        _logger.LogError(ex, "Failed to publish game update to Kafka for game {GameCode}", codigoJogo);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Unexpected error publishing to Kafka for game {GameCode}", codigoJogo);
                    }

                    if (atualizacao.Novo_Estado is 3 or 4 or 5)
                        await NotificarBettingApiAsync(codigoJogo, atualizacao.Novo_Estado, atualizacao.Golos_Casa, atualizacao.Golos_Fora);

                    return Ok(new { mensagem = $"Jogo {codigoJogo} atualizado com sucesso e transmitido via stream." });
                }
                catch (SqlException ex) { return BadRequest(new { erro = ex.Message }); }
            }
        }

        private async Task NotificarBettingApiAsync(string codigoJogo, int novoEstado, int? golosCasa, int? golosFora)
        {
            try
            {
                var client = _httpClientFactory.CreateClient("BettingApi");
                var body = new { Novo_Estado = novoEstado, Golos_Casa = golosCasa, Golos_Fora = golosFora };
                var response = await client.PutAsJsonAsync($"api/Games/{Uri.EscapeDataString(codigoJogo)}", body);
                if (!response.IsSuccessStatusCode)
                {
                    var err = await response.Content.ReadAsStringAsync();
                    _logger.LogWarning("Betting API notify failed for {Game}: {Status} {Body}", codigoJogo, response.StatusCode, err);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not notify Betting API for game {GameCode}", codigoJogo);
            }
        }

        // ==========================================
        // 3. LISTAR TODOS OS JOGOS (GET)
        // ==========================================
        [HttpGet]
        public IActionResult ListarJogos([FromQuery] string? dataJogo, [FromQuery] int? estadoJogo)
        {
            DateTime? dataFiltro = null;
            if (!string.IsNullOrWhiteSpace(dataJogo))
            {
                if (!DateTime.TryParse(dataJogo, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    && !DateTime.TryParse(dataJogo, new CultureInfo("pt-PT"), DateTimeStyles.None, out parsed))
                    return BadRequest(new { erro = "Data de filtro inválida." });
                dataFiltro = parsed.Date;
            }

            List<JogoDetalheDto> listaJogos = new List<JogoDetalheDto>();

            using (SqlConnection conn = new SqlConnection(_connectionString))
            {
                SqlCommand cmd = new SqlCommand("sp_ListarJogos", conn);
                cmd.CommandType = CommandType.StoredProcedure;

                cmd.Parameters.AddWithValue("@Data_Jogo", dataFiltro.HasValue ? (object)dataFiltro.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("@Estado_Jogo", estadoJogo.HasValue ? (object)estadoJogo.Value : DBNull.Value);

                conn.Open();
                var needsScoreHydration = false;
                using (SqlDataReader reader = cmd.ExecuteReader())
                {
                    var hasGolosCasa = HasColumn(reader, "Golos_Casa");
                    var hasGolosFora = HasColumn(reader, "Golos_Fora");
                    needsScoreHydration = !hasGolosCasa || !hasGolosFora;

                    while (reader.Read())
                    {
                        listaJogos.Add(new JogoDetalheDto
                        {
                            Codigo_Jogo = reader["Codigo_Jogo"].ToString() ?? "",
                            Data_Jogo = ReadDataJogo(reader),
                            Hora_Inicio = ReadHoraInicio(reader),
                            Equipa_Casa = reader["Equipa_Casa"].ToString() ?? "",
                            Equipa_Fora = reader["Equipa_Fora"].ToString() ?? "",
                            Tipo_Competicao = reader["Tipo_Competicao"].ToString() ?? "",
                            Estado_Jogo = Convert.ToInt32(reader["Estado_Jogo"]),
                            Golos_Casa = hasGolosCasa && reader["Golos_Casa"] != DBNull.Value ? Convert.ToInt32(reader["Golos_Casa"]) : null,
                            Golos_Fora = hasGolosFora && reader["Golos_Fora"] != DBNull.Value ? Convert.ToInt32(reader["Golos_Fora"]) : null
                        });
                    }
                }

                if (needsScoreHydration)
                {
                    foreach (var jogo in listaJogos)
                    {
                        var (golosCasa, golosFora) = ObterMarcador(conn, jogo.Codigo_Jogo);
                        jogo.Golos_Casa = golosCasa;
                        jogo.Golos_Fora = golosFora;
                    }
                }
            }
            return Ok(listaJogos);
        }

        // ==========================================
        // 4. OBTER DETALHES DE UM JOGO (GET)
        // ==========================================
        [HttpGet("{codigoJogo}")]
        public IActionResult ObterJogo(string codigoJogo)
        {
            using (SqlConnection conn = new SqlConnection(_connectionString))
            {
                SqlCommand cmd = new SqlCommand("sp_ObterJogo", conn);
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);

                try
                {
                    conn.Open();
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            var hasGolosCasa = HasColumn(reader, "Golos_Casa");
                            var hasGolosFora = HasColumn(reader, "Golos_Fora");

                            var jogo = new JogoDetalheDto
                            {
                                Codigo_Jogo = reader["Codigo_Jogo"].ToString() ?? "",
                                Data_Jogo = ReadDataJogo(reader),
                                Hora_Inicio = ReadHoraInicio(reader),
                                Equipa_Casa = reader["Equipa_Casa"].ToString() ?? "",
                                Equipa_Fora = reader["Equipa_Fora"].ToString() ?? "",
                                Tipo_Competicao = reader["Tipo_Competicao"].ToString() ?? "",
                                Estado_Jogo = Convert.ToInt32(reader["Estado_Jogo"]),
                                Golos_Casa = hasGolosCasa && reader["Golos_Casa"] != DBNull.Value ? Convert.ToInt32(reader["Golos_Casa"]) : null,
                                Golos_Fora = hasGolosFora && reader["Golos_Fora"] != DBNull.Value ? Convert.ToInt32(reader["Golos_Fora"]) : null
                            };
                            return Ok(jogo);
                        }
                        return NotFound(new { erro = "Jogo não encontrado." });
                    }
                }
                catch (SqlException ex) { return BadRequest(new { erro = ex.Message }); }
            }
        }

        // ==========================================
        // 5. ELIMINAR JOGO (DELETE)
        // ==========================================
        [HttpDelete("{codigoJogo}")]
        public IActionResult EliminarJogo(string codigoJogo)
        {
            using (SqlConnection conn = new SqlConnection(_connectionString))
            {
                SqlCommand cmd = new SqlCommand("sp_EliminarJogo", conn);
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);

                try
                {
                    conn.Open();
                    cmd.ExecuteNonQuery();
                    return Ok(new { mensagem = $"Jogo {codigoJogo} removido com sucesso." });
                }
                catch (SqlException ex) { return BadRequest(new { erro = ex.Message }); }
            }
        }

        // ==========================================
        // 6. INSERIR EVENTO DE JOGO (POST)
        // ==========================================
        [HttpPost("{codigoJogo}/eventos")]
        public IActionResult InserirEventoJogo(string codigoJogo, [FromBody] EventoJogoDto evento)
        {
            using (SqlConnection conn = new SqlConnection(_connectionString))
            {
                SqlCommand cmd = new SqlCommand("sp_InserirEventoJogo", conn);
                cmd.CommandType = CommandType.StoredProcedure;

                cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);
                cmd.Parameters.AddWithValue("@Minuto", evento.Minuto);
                cmd.Parameters.AddWithValue("@Tipo_Evento", evento.Tipo_Evento);
                cmd.Parameters.AddWithValue("@Equipa", evento.Equipa ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@Jogador", evento.Jogador ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@Descricao", evento.Descricao ?? (object)DBNull.Value);

                try
                {
                    conn.Open();
                    cmd.ExecuteNonQuery();
                    return Ok(new { mensagem = $"Evento inserido no jogo {codigoJogo}!" });
                }
                catch (SqlException ex) { return BadRequest(new { erro = ex.Message }); }
            }
        }

        // ==========================================
        // 7. LISTAR EVENTOS DE UM JOGO (GET)
        // ==========================================
        [HttpGet("{codigoJogo}/eventos")]
        public IActionResult ListarEventosJogo(string codigoJogo)
        {
            List<object> listaEventos = new List<object>();

            using (SqlConnection conn = new SqlConnection(_connectionString))
            {
                SqlCommand cmd = new SqlCommand("sp_ListarEventosJogo", conn);
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.AddWithValue("@Codigo_Jogo", codigoJogo);

                try
                {
                    conn.Open();
                    using (SqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            listaEventos.Add(new
                            {
                                Id = Convert.ToInt32(reader["Id"]),
                                Codigo_Jogo = reader["Codigo_Jogo"].ToString(),
                                Minuto = Convert.ToInt32(reader["Minuto"]),
                                Tipo_Evento = reader["Tipo_Evento"].ToString(),
                                Equipa = reader["Equipa"] != DBNull.Value ? reader["Equipa"].ToString() : null,
                                Jogador = reader["Jogador"] != DBNull.Value ? reader["Jogador"].ToString() : null,
                                Descricao = reader["Descricao"] != DBNull.Value ? reader["Descricao"].ToString() : null,
                                Data_Evento = Convert.ToDateTime(reader["Data_Evento"])
                            });
                        }
                    }
                }
                catch (SqlException ex) { return BadRequest(new { erro = ex.Message }); }
            }
            return Ok(listaEventos);
        }
    }
}