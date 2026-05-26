namespace BetStrike.Betting.API.Models
{
    public sealed class CriarJogoDto
    {
        public string Codigo_Jogo { get; set; } = string.Empty;
        public string Data_Jogo { get; set; } = string.Empty;
        public string Hora_Inicio { get; set; } = string.Empty;
        public string Equipa_Casa { get; set; } = string.Empty;
        public string Equipa_Fora { get; set; } = string.Empty;
        public string Tipo_Competicao { get; set; } = string.Empty;
    }
}
