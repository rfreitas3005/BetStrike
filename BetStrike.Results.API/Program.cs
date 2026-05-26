using Confluent.Kafka;
using System.Text.Json;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<BetStrike.Results.API.Services.DatabaseInitializer>();
builder.Services.AddHostedService<BetStrike.Results.API.Services.GameSchedulerService>();
builder.Services.AddHostedService<BetStrike.Results.API.Services.GameSimulationService>();

builder.Services.AddHttpClient("BettingApi", (sp, client) =>
{
    var cfg = sp.GetRequiredService<IConfiguration>();
    var baseUrl = cfg["BettingApi:BaseUrl"] ?? "http://localhost:5000";
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod());
});

// --- CONFIGURAÇÃO KAFKA PRODUCER ---
var producerConfig = new ProducerConfig
{
    BootstrapServers = builder.Configuration["Kafka:BootstrapServers"] ?? "localhost:9092"
};
builder.Services.AddSingleton<IProducer<Null, string>>(x =>
    new ProducerBuilder<Null, string>(producerConfig).Build());

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// In Docker we typically expose only HTTP; avoid redirecting to HTTPS.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseCors();
app.UseHttpMetrics();
app.UseAuthorization();

try
{
    app.Services.GetRequiredService<BetStrike.Results.API.Services.DatabaseInitializer>().Initialize();
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    logger.LogWarning(ex, "Results DB initialization failed; continuing.");
}

app.MapControllers();
app.MapMetrics();

app.Run();
