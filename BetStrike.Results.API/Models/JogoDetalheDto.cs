namespace BetStrike.Results.API.Models
{
    public class JogoDetalheDto
    {
        public string Codigo_Jogo { get; set; } = string.Empty;
        public DateTime Data_Jogo { get; set; }
        public TimeSpan Hora_Inicio { get; set; }
        public string Equipa_Casa { get; set; } = string.Empty;
        public string Equipa_Fora { get; set; } = string.Empty;
        public string Tipo_Competicao { get; set; } = string.Empty;
        public int Estado_Jogo { get; set; }

        // Os golos podem ser nulos se o jogo ainda não tiver começado
        public int? Golos_Casa { get; set; }
        public int? Golos_Fora { get; set; }
    }
}