using System.Globalization;

namespace BetStrike.Betting.API.Models
{
    public static class GameDateTimeParser
    {
        public static bool TryParse(string? dataJogo, string? horaInicio, out DateTime data, out TimeSpan hora, out string error)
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
                error = "Data do jogo inválida. Usa o formato AAAA-MM-DD.";
                return false;
            }

            if (!TryParseHora(horaInicio, out hora, out error))
                return false;

            return true;
        }

        public static bool TryParseHora(string? horaInicio, out TimeSpan hora, out string error)
        {
            hora = default;
            error = "";

            if (string.IsNullOrWhiteSpace(horaInicio))
            {
                error = "Hora de início é obrigatória.";
                return false;
            }

            var horaTexto = horaInicio.Trim();

            // Corrige "14:49:00:00" (browser + JS a acrescentar :00)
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

            error = "Hora de início inválida. Usa o formato HH:mm.";
            return false;
        }
    }
}
