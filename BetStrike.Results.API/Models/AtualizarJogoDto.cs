namespace BetStrike.Results.API.Models
{
    public class AtualizarJogoDto
    {
        public int Novo_Estado { get; set; }

        // Usamos int? (anulável) porque podemos querer mudar o estado
        // de Agendado (1) para Em Curso (2) sem enviar golos ainda.
        public int? Golos_Casa { get; set; }
        public int? Golos_Fora { get; set; }
    }
}