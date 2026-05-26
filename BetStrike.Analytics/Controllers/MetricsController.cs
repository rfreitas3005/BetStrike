using Microsoft.AspNetCore.Mvc;
using BetStrike.Analytics.Services;

namespace BetStrike.Analytics.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class MetricsController : ControllerBase
    {
        private readonly AnalyticsService _analyticsService;

        public MetricsController(AnalyticsService analyticsService)
        {
            _analyticsService = analyticsService;
        }

        [HttpGet("games")]
        public IActionResult GetGameMetrics()
        {
            var metrics = _analyticsService.GetGameMetrics();
            return Ok(new
            {
                totalGames = metrics.Count,
                games = metrics.Values.OrderByDescending(g => g.UltimaAtualizacao)
            });
        }

        [HttpGet("competitions")]
        public IActionResult GetCompetitionMetrics()
        {
            var metrics = _analyticsService.GetCompetitionMetrics();
            return Ok(new
            {
                totalCompetitions = metrics.Count,
                competitions = metrics.Values
            });
        }

        [HttpGet("summary")]
        public IActionResult GetSummary()
        {
            var gameMetrics = _analyticsService.GetGameMetrics();

            var totalVolume = gameMetrics.Values.Sum(g => g.VolumeApostado);
            var totalExposure = gameMetrics.Values.Sum(g => g.ExposicaoFinanceira);
            var totalBets = gameMetrics.Values.Sum(g => g.TotalApostas);
            var totalWins = gameMetrics.Values.Sum(g => g.ApostasGanhas);
            var totalLosses = gameMetrics.Values.Sum(g => g.ApostasPerdidas);
            var totalCasa = gameMetrics.Values.Sum(g => g.ApostasCasa);
            var totalEmpate = gameMetrics.Values.Sum(g => g.ApostasEmpate);
            var totalFora = gameMetrics.Values.Sum(g => g.ApostasFora);
            var activeUsers = _analyticsService.GetActiveUsersCount();

            var winRate = totalBets > 0 ? (totalWins / (decimal)totalBets) * 100 : 0;

            return Ok(new
            {
                summary = new
                {
                    totalVolume,
                    totalExposure,
                    totalBets,
                    totalWins,
                    totalLosses,
                    winRate,
                    activeGames = gameMetrics.Count,
                    activeUsers,
                    averageExposure = gameMetrics.Count > 0 ? totalExposure / gameMetrics.Count : 0,
                    betTypeBreakdown = new
                    {
                        casa = totalCasa,
                        empate = totalEmpate,
                        fora = totalFora
                    }
                }
            });
        }


        [HttpGet("advanced")]
        public IActionResult GetAdvancedMetrics()
        {
            var advancedMetrics = _analyticsService.GetAdvancedMetrics();
            return Ok(new
            {
                advanced = advancedMetrics,
                timestamp = DateTime.UtcNow
            });
        }
    }
}
