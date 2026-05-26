using System.Text.Json;

namespace BetStrike.Analytics.Models
{
    public class MetricsWindow
    {
        public DateTime Timestamp { get; set; }
        public int BetsCount { get; set; }
        public decimal TotalVolume { get; set; }
        public int WinCount { get; set; }
        public int LossCount { get; set; }
        public int DrawCount { get; set; }
    }

    public class AdvancedMetrics
    {
        // Moving averages
        public decimal BetsPerMinute_5min { get; set; }
        public decimal BetsPerMinute_15min { get; set; }
        public decimal VolumePerMinute_5min { get; set; }

        // Win rates by type
        public decimal WinRate_Casa { get; set; }
        public decimal WinRate_Empate { get; set; }
        public decimal WinRate_Fora { get; set; }

        // Extremes
        public decimal MaxExposure_1hour { get; set; }
        public decimal MinExposure_1hour { get; set; }
        public int MaxBets_1hour { get; set; }

        // Aggregates
        public DateTime CalculatedAt { get; set; }
    }
}
