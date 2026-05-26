namespace BetStrike.Betting.API.Models
{
    public sealed class ResultsGameDto
    {
        public string Codigo_Jogo { get; set; } = "";
        public int Estado_Jogo { get; set; }
        public int? Golos_Casa { get; set; }
        public int? Golos_Fora { get; set; }

        public string Codigo => Codigo_Jogo;
        public int Estado => Estado_Jogo;
        public int? GolosCasa => Golos_Casa;
        public int? GolosFora => Golos_Fora;
    }
}
