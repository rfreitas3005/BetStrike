namespace BetStrike.Results.API.Models
{
    public class EventoJogoDto
    {
        public int Minuto { get; set; }
        public string Tipo_Evento { get; set; } = "";
        public string? Equipa { get; set; }
        public string? Jogador { get; set; }
        public string? Descricao { get; set; }
    }
}