using Microsoft.AspNetCore.Mvc;
using BetStrike.Analytics.Services;

namespace BetStrike.Analytics.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AlertsController : ControllerBase
    {
        private readonly AlertService _alertService;
        private readonly ILogger<AlertsController> _logger;

        public AlertsController(AlertService alertService, ILogger<AlertsController> logger)
        {
            _alertService = alertService;
            _logger = logger;
        }

        [HttpGet("active")]
        public IActionResult GetActiveAlerts()
        {
            var alerts = _alertService.GetActiveAlerts();
            return Ok(new
            {
                count = alerts.Count,
                alerts = alerts
            });
        }

        [HttpGet]
        public IActionResult GetAllAlerts([FromQuery] int limit = 100)
        {
            var alerts = _alertService.GetAllAlerts(limit);
            return Ok(new
            {
                count = alerts.Count,
                alerts = alerts,
                timestamp = DateTime.UtcNow
            });
        }

        [HttpPost("{alertId}/acknowledge")]
        public IActionResult AcknowledgeAlert(string alertId, [FromBody] AcknowledgeRequest request)
        {
            var success = _alertService.AcknowledgeAlert(alertId, request.AcknowledgedBy ?? "system");

            if (success)
            {
                _logger.LogInformation("Alert {AlertId} acknowledged by {User}", alertId, request.AcknowledgedBy);
                return Ok(new { message = "Alert acknowledged" });
            }

            return NotFound(new { error = "Alert not found" });
        }

        [HttpDelete("old")]
        public IActionResult ClearOldAlerts([FromQuery] int hoursOld = 24)
        {
            _alertService.ClearOldAlerts(hoursOld);
            return Ok(new { message = $"Alerts older than {hoursOld} hours cleared" });
        }

        [HttpGet("stats")]
        public IActionResult GetAlertStats()
        {
            var allAlerts = _alertService.GetAllAlerts(1000);
            var critical = allAlerts.Count(a => a.Severity == AlertSeverity.Critical);
            var warning = allAlerts.Count(a => a.Severity == AlertSeverity.Warning);
            var info = allAlerts.Count(a => a.Severity == AlertSeverity.Info);

            return Ok(new
            {
                summary = new
                {
                    total = allAlerts.Count,
                    critical,
                    warning,
                    info,
                    acknowledged = allAlerts.Count(a => a.Acknowledged),
                    active = allAlerts.Count(a => !a.Acknowledged)
                },
                byType = allAlerts.GroupBy(a => a.AlertType)
                    .Select(g => new { type = g.Key, count = g.Count() })
            });
        }
    }

    public class AcknowledgeRequest
    {
        public string? AcknowledgedBy { get; set; }
    }
}
