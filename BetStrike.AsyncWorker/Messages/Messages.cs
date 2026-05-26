namespace BetStrike.AsyncWorker.Messages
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

    public class ApostaProcessadaEvent
    {
        public int ApostaId { get; set; }
        public int UtilizadorId { get; set; }
        public string Codigo_Jogo { get; set; }
        public bool Sucesso { get; set; }
        public string Motivo { get; set; }
        public DateTime DataProcessamento { get; set; }
    }
}
