// ATENÇÃO: Se o teu projeto tiver outro nome, muda aqui! (Ex: namespace Solution1.Models)
namespace BetStrike.Results.API.Models
{
    public class JogoDto
    {
        public string Codigo_Jogo { get; set; } = string.Empty;
        public string Data_Jogo { get; set; } = string.Empty;
        public string Hora_Inicio { get; set; } = string.Empty;
        public string Equipa_Casa { get; set; } = string.Empty;
        public string Equipa_Fora { get; set; } = string.Empty;
        public string Tipo_Competicao { get; set; } = string.Empty;
    }
}