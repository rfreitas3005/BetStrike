namespace BetStrike.Betting.API.Messages
{
    public class ProcessarApostaCommand
    {
        public int ApostaId { get; set; }
        public int UtilizadorId { get; set; }
        public int JogoId { get; set; }
        public string Codigo_Jogo { get; set; }
        public decimal Montante { get; set; }
        public DateTime DataSubmissao { get; set; }
    }
}