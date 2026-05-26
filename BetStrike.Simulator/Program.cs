using System.Collections.Concurrent;
using System.Net.Http.Json;

namespace BetStrike.Simulator
{
    class Program
    {
        private const string DefaultApiUrl = "http://localhost:5001/api/Results";
        private const int TotalGames = 9;

        private static readonly HttpClientHandler handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) => true
        };
        private static readonly HttpClient client = new HttpClient(handler);

        private static readonly ConcurrentDictionary<string, byte> _simulacoesAtivas = new();
        private static readonly ConcurrentDictionary<string, byte> _jogosTerminados = new();

        static async Task Main(string[] args)
        {
            Console.WriteLine("========================================");
            Console.WriteLine(" BETSTRIKE SIMULATOR - INICIAR");
            Console.WriteLine("========================================\n");

            List<string> equipas = new List<string> {
                "FC Porto", "Benfica", "Sporting CP", "Braga", "Vitória SC",
                "Moreirense", "Arouca", "Famalicão", "Casa Pia", "Farense",
                "Rio Ave", "Gil Vicente", "Estoril", "Boavista", "Estrela Amadora",
                "Portimonense", "Chaves", "Vizela"
            };
            equipas = equipas.OrderBy(_ => Random.Shared.Next()).ToList();

            List<string> codigosJogos = new List<string>();

            for (int i = 0; i < TotalGames; i++)
            {
                string codigoJogo = $"FUT-2026-01{i + 1:D2}";
                codigosJogos.Add(codigoJogo);

                var novoJogo = new
                {
                    Codigo_Jogo = codigoJogo,
                    Data_Jogo = DateTime.Now.ToString("yyyy-MM-dd"),
                    Hora_Inicio = "20:00:00",
                    Equipa_Casa = equipas[i * 2],
                    Equipa_Fora = equipas[(i * 2) + 1],
                    Tipo_Competicao = "Primeira Liga"
                };

                var response = await client.PostAsJsonAsync($"{DefaultApiUrl}/inserir", novoJogo);
                if (response.IsSuccessStatusCode)
                    Console.WriteLine($"[AGENDADO] {codigoJogo}: {novoJogo.Equipa_Casa} vs {novoJogo.Equipa_Fora}");
            }

            Console.WriteLine("\nCalendario publicado. A arrancar simulacao dos jogos...");
            await Task.Delay(500);

            Console.WriteLine("\n========================================");
            Console.WriteLine(" FASE 2: JOGOS EM CURSO (EM PARALELO)");
            Console.WriteLine("========================================\n");

            List<Task> simulacoes = new List<Task>();
            foreach (var codigo in codigosJogos)
            {
                simulacoes.Add(SimularJogoUnico(codigo, forcarArranque: true));
            }

            await Task.WhenAll(simulacoes);

            Console.WriteLine("\n========================================");
            Console.WriteLine(" FIM DA JORNADA! MODO OLHEIRO ATIVADO");
            Console.WriteLine(" (So simula de novo se mudares manualmente para 'Em curso' no site)");
            Console.WriteLine("========================================");

            while (true)
            {
                await Task.Delay(2000);
                try
                {
                    var jogosEmCurso = await client.GetFromJsonAsync<List<JogoApiDto>>($"{DefaultApiUrl}?estadoJogo=2");
                    if (jogosEmCurso == null) continue;

                    foreach (var j in jogosEmCurso)
                    {
                        if (_jogosTerminados.ContainsKey(j.Codigo_Jogo))
                            continue;

                        if (_simulacoesAtivas.ContainsKey(j.Codigo_Jogo))
                            continue;

                        Console.WriteLine($"\n[RESTART] Jogo {j.Codigo_Jogo} em curso — a simular...");
                        _ = SimularJogoUnico(j.Codigo_Jogo, forcarArranque: false);
                    }
                }
                catch { }
            }
        }

        static async Task SimularJogoUnico(string codigoJogo, bool forcarArranque)
        {
            if (!_simulacoesAtivas.TryAdd(codigoJogo, 0))
            {
                Console.WriteLine($"[SKIP] {codigoJogo} já está a ser simulado.");
                return;
            }

            try
            {
                var jogo = await ObterJogoApi(codigoJogo);

                if (jogo?.Estado_Jogo == 3)
                {
                    _jogosTerminados.TryAdd(codigoJogo, 0);
                    Console.WriteLine($"[SKIP] {codigoJogo} já terminou.");
                    return;
                }

                int golosCasa = jogo?.Golos_Casa ?? 0;
                int golosFora = jogo?.Golos_Fora ?? 0;

                if (jogo == null || jogo.Estado_Jogo == 1 || forcarArranque)
                {
                    await AtualizarJogoApi(codigoJogo, 2, golosCasa, golosFora);
                    Console.WriteLine($"[APITO INICIAL] {codigoJogo} arrancou! ({golosCasa}-{golosFora})");
                }
                else if (jogo.Estado_Jogo != 2)
                {
                    return;
                }
                else
                {
                    Console.WriteLine($"[CONTINUA] {codigoJogo} em curso ({golosCasa}-{golosFora})");
                }

                for (int checkpoint = 10; checkpoint <= 90; checkpoint += 10)
                {
                    await Task.Delay(10000);

                    var estadoAtual = await ObterEstadoJogoAsync(codigoJogo);
                    if (estadoAtual != 2)
                    {
                        Console.WriteLine($"[PARAR] {codigoJogo} deixou de estar em curso (estado {estadoAtual}).");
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

                        await PostarEventoApi(codigoJogo, evento.Minuto, evento.Tipo_Evento, evento.Equipa, evento.Jogador, evento.Descricao);
                        Console.WriteLine($"[{evento.Tipo_Evento} {evento.Minuto}'] {codigoJogo} -> {golosCasa} - {golosFora} ({evento.Descricao})");
                    }

                    await AtualizarJogoApi(codigoJogo, 2, golosCasa, golosFora);
                    await PostarEventoApi(codigoJogo, checkpoint, "RESUMO", null, null, $"Resultado atual: {golosCasa} - {golosFora}");
                    Console.WriteLine($"[RESUMO {checkpoint}'] {codigoJogo} -> Resultado: {golosCasa} - {golosFora}");
                }

                await AtualizarJogoApi(codigoJogo, 3, golosCasa, golosFora);
                _jogosTerminados.TryAdd(codigoJogo, 0);
                Console.WriteLine($"[APITO FINAL] {codigoJogo} terminou: {golosCasa} - {golosFora}");
            }
            finally
            {
                _simulacoesAtivas.TryRemove(codigoJogo, out _);
            }
        }

        static async Task<JogoApiDto?> ObterJogoApi(string codigoJogo)
        {
            try
            {
                return await client.GetFromJsonAsync<JogoApiDto>($"{DefaultApiUrl}/{codigoJogo}");
            }
            catch
            {
                return null;
            }
        }

        static async Task<int?> ObterEstadoJogoAsync(string codigoJogo)
        {
            var jogo = await ObterJogoApi(codigoJogo);
            return jogo?.Estado_Jogo;
        }

        static SimulatedEvent GerarEvento(int minuto)
        {
            double prob = Random.Shared.NextDouble();
            string equipa = Random.Shared.NextDouble() < 0.5 ? "Casa" : "Fora";
            string jogador = $"Jogador {Random.Shared.Next(1, 12)}";

            if (prob < 0.35)
                return new SimulatedEvent { Minuto = minuto, Tipo_Evento = "GOLO", Equipa = equipa, Jogador = jogador, Descricao = $"Golo de {jogador} ({equipa})!" };
            if (prob < 0.65)
                return new SimulatedEvent { Minuto = minuto, Tipo_Evento = "CARTÃO AMARELO", Equipa = equipa, Jogador = jogador, Descricao = $"Cartão amarelo para {jogador}." };
            return new SimulatedEvent { Minuto = minuto, Tipo_Evento = "CANTO", Equipa = equipa, Jogador = null, Descricao = $"Canto para a equipa da {equipa}." };
        }

        class SimulatedEvent
        {
            public int Minuto { get; set; }
            public string Tipo_Evento { get; set; } = string.Empty;
            public string? Equipa { get; set; }
            public string? Jogador { get; set; }
            public string? Descricao { get; set; }
        }

        class JogoApiDto
        {
            public string Codigo_Jogo { get; set; } = string.Empty;
            public int Estado_Jogo { get; set; }
            public int? Golos_Casa { get; set; }
            public int? Golos_Fora { get; set; }
        }

        static async Task AtualizarJogoApi(string codigoJogo, int estado, int golosCasa, int golosFora)
        {
            var atualizacao = new { Novo_Estado = estado, Golos_Casa = golosCasa, Golos_Fora = golosFora };

            await client.PutAsJsonAsync($"{DefaultApiUrl}/{codigoJogo}", atualizacao);

            if (estado == 3)
            {
                string bettingApiUrl = "http://localhost:5000/api/Games";
                var response = await client.PutAsJsonAsync($"{bettingApiUrl}/{codigoJogo}", atualizacao);

                if (response.IsSuccessStatusCode)
                    Console.WriteLine($"[PAGAMENTOS] O jogo {codigoJogo} encerrou e os prémios foram pagos!");
                else
                {
                    var erro = await response.Content.ReadAsStringAsync();
                    Console.WriteLine($"[ERRO PAGAMENTOS] Falha ao pagar o jogo {codigoJogo}: {response.StatusCode} - {erro}");
                }
            }
        }

        static async Task PostarEventoApi(string codigoJogo, int minuto, string tipoEvento, string? equipa = null, string? jogador = null, string? descricao = null)
        {
            var evento = new { Minuto = minuto, Tipo_Evento = tipoEvento, Equipa = equipa, Jogador = jogador, Descricao = descricao };
            await client.PostAsJsonAsync($"{DefaultApiUrl}/{codigoJogo}/eventos", evento);
        }
    }
}
