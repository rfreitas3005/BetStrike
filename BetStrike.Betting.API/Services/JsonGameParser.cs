using System.Text.Json;
using BetStrike.Betting.API.Models;

namespace BetStrike.Betting.API.Services
{
    public static class JsonGameParser
    {
        public static List<ResultsGameDto> ParseGamesList(string json)
        {
            var list = new List<ResultsGameDto>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in doc.RootElement.EnumerateArray())
                list.Add(ParseGame(item));

            return list;
        }

        public static ResultsGameDto ParseGame(JsonElement item) => new()
        {
            Codigo_Jogo = GetString(item, "Codigo_Jogo", "codigo_Jogo") ?? "",
            Estado_Jogo = GetInt(item, "Estado_Jogo", "estado_Jogo") ?? 0,
            Golos_Casa = GetInt(item, "Golos_Casa", "golos_Casa"),
            Golos_Fora = GetInt(item, "Golos_Fora", "golos_Fora")
        };

        public static bool TryParseCreateGame(JsonElement body, out CriarJogoDto dto, out string error)
        {
            dto = new CriarJogoDto
            {
                Codigo_Jogo = GetString(body, "Codigo_Jogo", "codigo_Jogo") ?? "",
                Data_Jogo = GetString(body, "Data_Jogo", "data_Jogo") ?? "",
                Hora_Inicio = GetString(body, "Hora_Inicio", "hora_Inicio") ?? "",
                Equipa_Casa = GetString(body, "Equipa_Casa", "equipa_Casa") ?? "",
                Equipa_Fora = GetString(body, "Equipa_Fora", "equipa_Fora") ?? "",
                Tipo_Competicao = GetString(body, "Tipo_Competicao", "tipo_Competicao") ?? ""
            };

            if (string.IsNullOrWhiteSpace(dto.Codigo_Jogo))
            {
                error = "Código do jogo é obrigatório.";
                return false;
            }

            error = "";
            return true;
        }

        private static string? GetString(JsonElement el, string name1, string name2)
        {
            if (el.TryGetProperty(name1, out var p1) && p1.ValueKind == JsonValueKind.String)
                return p1.GetString();
            if (el.TryGetProperty(name2, out var p2) && p2.ValueKind == JsonValueKind.String)
                return p2.GetString();
            return null;
        }

        private static int? GetInt(JsonElement el, string name1, string name2)
        {
            if (TryGetInt(el, name1, out var v1)) return v1;
            if (TryGetInt(el, name2, out var v2)) return v2;
            return null;
        }

        private static bool TryGetInt(JsonElement el, string name, out int value)
        {
            value = 0;
            if (!el.TryGetProperty(name, out var p)) return false;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out value)) return true;
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out value)) return true;
            return false;
        }
    }
}
