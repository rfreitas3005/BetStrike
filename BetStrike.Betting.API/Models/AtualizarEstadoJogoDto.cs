namespace BetStrike.Betting.API.Models
{
    public sealed class AtualizarEstadoJogoDto
    {
        public int Novo_Estado { get; set; }
        public int? Golos_Casa { get; set; }
        public int? Golos_Fora { get; set; }
    }
}

