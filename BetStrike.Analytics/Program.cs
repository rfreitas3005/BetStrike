using Confluent.Kafka;
using BetStrike.Analytics.Services;
using Prometheus;


var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<BetStrike.Analytics.Services.DatabaseInitializer>();

var consumerConfig = new ConsumerConfig
{
    BootstrapServers = builder.Configuration["Kafka:BootstrapServers"] ?? "localhost:9092",
    GroupId = "betstrike-analytics",
    AutoOffsetReset = AutoOffsetReset.Earliest,
    EnableAutoCommit = true
};

builder.Services.AddSingleton<IConsumer<string, string>>(
    new ConsumerBuilder<string, string>(consumerConfig).Build());

builder.Services.AddSingleton<AnalyticsService>();
builder.Services.AddSingleton<AlertService>();
builder.Services.AddHostedService<GameEventConsumer>();

var app = builder.Build();

try
{
    app.Services.GetRequiredService<BetStrike.Analytics.Services.DatabaseInitializer>().Initialize();
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    logger.LogWarning(ex, "Analytics DB initialization failed; continuing.");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpMetrics();
app.UseAuthorization();
app.MapControllers();
app.MapMetrics();

app.Run();
