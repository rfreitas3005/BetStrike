namespace BetStrike.Betting.API.Models
{
    public sealed class CriarApostaDto
    {
        public string Codigo_Jogo { get; set; } = string.Empty;
        public string Tipo_Aposta { get; set; } = string.Empty; // "CASA" | "EMPATE" | "FORA"
        public decimal Valor { get; set; }
    }
}

