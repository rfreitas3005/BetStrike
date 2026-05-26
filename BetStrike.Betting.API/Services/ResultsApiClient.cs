using BetStrike.Betting.API.Models;
using Microsoft.AspNetCore.WebUtilities;
using System.Net.Http.Json;
using System.Text.Json;

namespace BetStrike.Betting.API.Services
{
    public sealed class ResultsApiClient
    {
        private readonly HttpClient _http;
        private readonly IConfiguration _cfg;

        public ResultsApiClient(HttpClient http, IConfiguration cfg)
        {
            _http = http;
            _cfg = cfg;
        }

        private string BaseUrl => (_cfg["ResultsApi:BaseUrl"] ?? "http://localhost:8080").Trim().TrimEnd('/');

        private IEnumerable<string> BaseUrlCandidates
        {
            get
            {
                var isRunningInContainer = string.Equals(
                    Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
                    "true",
                    StringComparison.OrdinalIgnoreCase);

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var candidates = new List<string>();

                void AddIfValid(string? value)
                {
                    if (string.IsNullOrWhiteSpace(value)) return;
                    var normalized = value.Trim().TrimEnd('/');
                    if (seen.Add(normalized))
                        candidates.Add(normalized);
                }

                AddIfValid(BaseUrl);

                var configuredFallbacks = _cfg
                    .GetSection("ResultsApi:FallbackBaseUrls")
                    .Get<string[]>()
                    ?? Array.Empty<string>();

                foreach (var fallback in configuredFallbacks)
                    AddIfValid(fallback);

                AddIfValid("http://localhost:5283");

                if (!isRunningInContainer)
                {
                    AddIfValid("http://localhost:8080");
                    AddIfValid("http://localhost:8081");
                }

                AddIfValid("http://results-api:8080");

                return candidates;
            }
        }

        private static bool IsJsonResponse(HttpResponseMessage response)
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            return !string.IsNullOrWhiteSpace(mediaType)
                   && mediaType.Contains("json", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<HttpResponseMessage> SendWithFallbackAsync(
            Func<string, Task<HttpResponseMessage>> send,
            CancellationToken ct)
        {
            Exception? lastException = null;
            HttpResponseMessage? lastResponse = null;

            foreach (var baseUrl in BaseUrlCandidates)
            {
                try
                {
                    var response = await send(baseUrl);
                    if (response.IsSuccessStatusCode && IsJsonResponse(response))
                        return response;

                    lastResponse = response;
                }
                catch (HttpRequestException ex)
                {
                    lastException = ex;
                }
            }

            if (lastResponse is not null)
            {
                var body = await lastResponse.Content.ReadAsStringAsync(ct);
                throw new HttpRequestException(
                    $"Results API devolveu {(int)lastResponse.StatusCode} após tentar todos os endpoints. Corpo: {body}");
            }

            throw new HttpRequestException(
                "Não foi possível contactar a Results API em nenhum endpoint configurado.",
                lastException);
        }

        public async Task<List<ResultsGameDto>> ListarJogosFinalizadosAsync(CancellationToken ct = default)
        {
            var res = await SendWithFallbackAsync(async baseUrl =>
            {
                var url = QueryHelpers.AddQueryString($"{baseUrl}/api/Results", "estadoJogo", "3");
                return await _http.GetAsync(url, ct);
            }, ct);

            var json = await res.Content.ReadAsStringAsync(ct);
            return JsonGameParser.ParseGamesList(json);
        }

        public async Task<object?> ListarJogosAsync(DateTime? dataJogo = null, int? estadoJogo = null, CancellationToken ct = default)
        {
            var query = new Dictionary<string, string?>();
            if (dataJogo.HasValue) query["dataJogo"] = dataJogo.Value.ToString("yyyy-MM-dd");
            if (estadoJogo.HasValue) query["estadoJogo"] = estadoJogo.Value.ToString();

            var res = await SendWithFallbackAsync(async baseUrl =>
            {
                var url = $"{baseUrl}/api/Results";
                if (query.Count > 0) url = QueryHelpers.AddQueryString(url, query);
                return await _http.GetAsync(url, ct);
            }, ct);

            return await res.Content.ReadFromJsonAsync<object>(cancellationToken: ct);
        }

        public async Task<int?> ObterEstadoJogoAsync(string codigoJogo, CancellationToken ct = default)
        {
            HttpResponseMessage? res = null;
            foreach (var baseUrl in BaseUrlCandidates)
            {
                try
                {
                    var url = $"{baseUrl}/api/Results/{Uri.EscapeDataString(codigoJogo)}";
                    var attempt = await _http.GetAsync(url, ct);
                    if (attempt.IsSuccessStatusCode)
                    {
                        res = attempt;
                        break;
                    }

                    if (attempt.StatusCode == System.Net.HttpStatusCode.NotFound)
                        return null;
                }
                catch (HttpRequestException)
                {
                    // tenta próximo endpoint
                }
            }

            if (res is null)
                return null;

            var json = await res.Content.ReadFromJsonAsync<Dictionary<string, object?>>(cancellationToken: ct);
            if (json is null) return null;

            // suporta "Estado_Jogo" (C#) e "estado_Jogo" dependendo de settings
            if (json.TryGetValue("Estado_Jogo", out var v1) || json.TryGetValue("estado_Jogo", out v1) ||
                json.TryGetValue("Estado_Jogo".ToLowerInvariant(), out v1) || json.TryGetValue("estado_Jogo".ToLowerInvariant(), out v1))
            {
                if (v1 is System.Text.Json.JsonElement je && je.ValueKind == System.Text.Json.JsonValueKind.Number && je.TryGetInt32(out var i))
                    return i;
                if (v1 is int i2) return i2;
            }
            return null;
        }

        public async Task AtualizarJogoAsync(string codigoJogo, int novoEstado, int? golosCasa = null, int? golosFora = null, CancellationToken ct = default)
        {
            var payload = new
            {
                Novo_Estado = novoEstado,
                Golos_Casa = golosCasa,
                Golos_Fora = golosFora
            };

            var res = await SendWithFallbackAsync(async baseUrl =>
            {
                var url = $"{baseUrl}/api/Results/{Uri.EscapeDataString(codigoJogo)}";
                return await _http.PutAsJsonAsync(url, payload, ct);
            }, ct);

            res.EnsureSuccessStatusCode();
        }

        public async Task<object?> ListarEventosAsync(string codigoJogo, CancellationToken ct = default)
        {
            var res = await SendWithFallbackAsync(async baseUrl =>
            {
                var url = $"{baseUrl}/api/Results/{Uri.EscapeDataString(codigoJogo)}/eventos";
                return await _http.GetAsync(url, ct);
            }, ct);

            return await res.Content.ReadFromJsonAsync<object>(cancellationToken: ct);
        }

        public async Task InserirJogoAsync(string codigoJogo, DateTime dataJogo, TimeSpan horaInicio, string equipaCasa, string equipaFora, string tipoCompeticao, CancellationToken ct = default)
        {
            var payload = new
            {
                Codigo_Jogo = codigoJogo,
                Data_Jogo = dataJogo.ToString("yyyy-MM-dd"),
                Hora_Inicio = horaInicio.ToString(@"hh\:mm\:ss"),
                Equipa_Casa = equipaCasa,
                Equipa_Fora = equipaFora,
                Tipo_Competicao = tipoCompeticao
            };

            var res = await SendWithFallbackAsync(async baseUrl =>
            {
                var url = $"{baseUrl}/api/Results/inserir";
                return await _http.PostAsJsonAsync(url, payload, ct);
            }, ct);

            res.EnsureSuccessStatusCode();
        }
    }
}

