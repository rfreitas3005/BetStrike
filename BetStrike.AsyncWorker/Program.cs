using BetStrike.AsyncWorker.Services;
using Microsoft.Data.SqlClient;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddScoped<BetSettlementService>();
builder.Services.AddHostedService<RabbitMqBetConsumerService>();

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

for (var attempt = 1; attempt <= 30; attempt++)
{
    try
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        logger.LogInformation("Database connection successful");
        break;
    }
    catch (Exception ex)
    {
        if (attempt >= 30)
        {
            logger.LogError(ex, "Failed to connect to database after 30 attempts");
            throw;
        }

        logger.LogWarning("Database connection attempt {Attempt} failed: {Error}. Retrying...", attempt, ex.Message);
        await Task.Delay(2000);
    }
}

logger.LogInformation("AsyncWorker starting...");
await host.RunAsync();
