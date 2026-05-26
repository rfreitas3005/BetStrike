using System.Collections.Concurrent;
using System.Text.Json;

namespace BetStrike.Analytics.Services
{
    public class Alert
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string AlertType { get; set; } = "";
        public string Message { get; set; } = "";
        public AlertSeverity Severity { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool Acknowledged { get; set; }
        public string? AcknowledgedBy { get; set; }
        public DateTime? AcknowledgedAt { get; set; }
    }

    public enum AlertSeverity
    {
        Info = 1,
        Warning = 2,
        Critical = 3
    }

    public class AlertService
    {
        private readonly ILogger<AlertService> _logger;
        private readonly IConfiguration _configuration;
        private readonly ConcurrentDictionary<string, Alert> _alerts = new();
        private readonly object _lockObj = new();

        // Limiares configuráveis — podem ser sobrescritos via appsettings
        private decimal ExposureThreshold => _configuration.GetValue<decimal>("Alerts:ExposureThreshold", 1000m);
        private int UnusualWinRatePct => _configuration.GetValue<int>("Alerts:UnusualWinRatePct", 80);
        private int HighBetVolumePerMinute => _configuration.GetValue<int>("Alerts:HighBetVolumePerMinute", 10);

        // Contador de apostas por minuto (janela deslizante)
        private readonly ConcurrentQueue<DateTime> _recentBetTimestamps = new();

        public AlertService(ILogger<AlertService> logger, IConfiguration configuration)
        {
            _logger = logger;
            _configuration = configuration;
        }

        public async Task CheckAnomaliesAsync(JsonElement eventData)
        {
            try
            {
                var eventType = eventData.TryGetProperty("eventType", out var et) ? et.GetString() : null;

                if (eventType == "bet.created")
                {
                    await CheckBetAnomaliesAsync(eventData);
                }
                else if (eventType is "game.updated" or null)
                {
                    await CheckGameAnomaliesAsync(eventData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error checking for anomalies");
            }
        }

        private async Task CheckBetAnomaliesAsync(JsonElement ev)
        {
            var codigoJogo = GetString(ev, "CodigoJogo") ?? GetString(ev, "codigoJogo") ?? "?";
            var valor = GetDecimal(ev, "Valor") ?? 0m;
            var odd = GetDecimal(ev, "Odd") ?? 1.50m;
            var exposicao = valor * odd;

            // Alerta: Exposição de uma única aposta acima do limiar
            if (exposicao > ExposureThreshold)
            {
                await RaiseAlertAsync(
                    "HIGH_SINGLE_BET_EXPOSURE",
                    $"Aposta no jogo {codigoJogo}: exposição de €{exposicao:F2} (limiar: €{ExposureThreshold})",
                    AlertSeverity.Critical);
            }

            // Contagem de apostas por minuto (janela deslizante de 60s)
            _recentBetTimestamps.Enqueue(DateTime.UtcNow);
            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            while (_recentBetTimestamps.TryPeek(out var old) && old < cutoff)
                _recentBetTimestamps.TryDequeue(out _);

            var betsPerMin = _recentBetTimestamps.Count;
            if (betsPerMin > HighBetVolumePerMinute)
            {
                await RaiseAlertAsync(
                    "HIGH_BET_VOLUME",
                    $"Volume incomum de apostas: {betsPerMin}/min (limiar: {HighBetVolumePerMinute}/min)",
                    AlertSeverity.Warning);
            }

            await Task.CompletedTask;
        }

        private async Task CheckGameAnomaliesAsync(JsonElement ev)
        {
            var codigoJogo = GetString(ev, "CodigoJogo") ?? GetString(ev, "codigoJogo") ?? "";
            if (string.IsNullOrWhiteSpace(codigoJogo)) return;

            // Alerta legado: exposição financeira via campo directo
            if (ev.TryGetProperty("exposicaoFinanceira", out var exposicaoElem)
                && decimal.TryParse(exposicaoElem.GetString(), out var exposure)
                && exposure > ExposureThreshold)
            {
                await RaiseAlertAsync(
                    "HIGH_EXPOSURE",
                    $"Jogo {codigoJogo} tem exposição de €{exposure:F2} (limiar: €{ExposureThreshold})",
                    AlertSeverity.Critical);
            }

            // Alerta: taxa de vitória anormal
            if (ev.TryGetProperty("winRate", out var winRateElem)
                && int.TryParse(winRateElem.GetString(), out var winRate)
                && winRate > UnusualWinRatePct)
            {
                await RaiseAlertAsync(
                    "UNUSUAL_WIN_RATE",
                    $"Jogo {codigoJogo} tem taxa de vitória anormal: {winRate}% (limiar: {UnusualWinRatePct}%)",
                    AlertSeverity.Warning);
            }

            await Task.CompletedTask;
        }

        public void RaiseRepeatedFailureAlert(string operationType, int failureCount)
        {
            var severity = failureCount > 5 ? AlertSeverity.Critical : AlertSeverity.Warning;
            _ = RaiseAlertAsync(
                "REPEATED_FAILURES",
                $"Operação '{operationType}' falhou {failureCount} vezes consecutivas",
                severity);
        }

        private async Task RaiseAlertAsync(string alertType, string message, AlertSeverity severity)
        {
            // Evitar duplicados do mesmo tipo nos últimos 5 minutos
            var recentKey = $"{alertType}:{message}";
            var existingRecent = _alerts.Values.Any(a =>
                a.AlertType == alertType &&
                !a.Acknowledged &&
                a.CreatedAt > DateTime.UtcNow.AddMinutes(-5));

            if (existingRecent) return;

            var alert = new Alert
            {
                AlertType = alertType,
                Message = message,
                Severity = severity,
                CreatedAt = DateTime.UtcNow
            };

            lock (_lockObj)
            {
                _alerts[alert.Id] = alert;
            }

            var icon = severity switch
            {
                AlertSeverity.Critical => "🚨",
                AlertSeverity.Warning => "⚠️",
                _ => "ℹ️"
            };

            _logger.LogWarning("{Icon} ALERT [{AlertType}] ({Severity}): {Message}", icon, alertType, severity, message);
            await Task.CompletedTask;
        }

        public List<Alert> GetActiveAlerts()
        {
            lock (_lockObj)
                return _alerts.Values.Where(a => !a.Acknowledged).OrderByDescending(a => a.CreatedAt).ToList();
        }

        public List<Alert> GetAllAlerts(int limit = 100)
        {
            lock (_lockObj)
                return _alerts.Values.OrderByDescending(a => a.CreatedAt).Take(limit).ToList();
        }

        public bool AcknowledgeAlert(string alertId, string acknowledgedBy)
        {
            lock (_lockObj)
            {
                if (_alerts.TryGetValue(alertId, out var alert))
                {
                    alert.Acknowledged = true;
                    alert.AcknowledgedBy = acknowledgedBy;
                    alert.AcknowledgedAt = DateTime.UtcNow;
                    return true;
                }
                return false;
            }
        }

        public void ClearOldAlerts(int hoursOld = 24)
        {
            lock (_lockObj)
            {
                var cutoffTime = DateTime.UtcNow.AddHours(-hoursOld);
                var toRemove = _alerts
                    .Where(a => a.Value.CreatedAt < cutoffTime && a.Value.Acknowledged)
                    .Select(a => a.Key).ToList();

                foreach (var id in toRemove)
                    _alerts.TryRemove(id, out _);

                if (toRemove.Count > 0)
                    _logger.LogInformation("Cleared {Count} old alerts", toRemove.Count);
            }
        }

        // Helpers
        private static string? GetString(JsonElement el, string name)
        {
            if (el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String)
                return p.GetString();
            return null;
        }

        private static decimal? GetDecimal(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var p)) return null;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return d;
            if (p.ValueKind == JsonValueKind.String && decimal.TryParse(p.GetString(), out var ds)) return ds;
            return null;
        }
    }
}
