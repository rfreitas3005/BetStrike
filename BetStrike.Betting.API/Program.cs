using Confluent.Kafka;
using BetStrike.Betting.API.Services;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSignalR();

builder.Services.AddSingleton<DatabaseInitializer>();
builder.Services.AddHttpClient<ResultsApiClient>();
builder.Services.AddSingleton<RabbitMqApostaPublisher>();
builder.Services.AddScoped<PriorityMessagePublisher>();

// Kafka Producer (para publicar eventos de apostas)
var producerConfig = new ProducerConfig
{
    BootstrapServers = builder.Configuration["Kafka:BootstrapServers"] ?? "localhost:9092",
    Acks = Acks.Leader,
    MessageTimeoutMs = 5000
};
builder.Services.AddSingleton<IProducer<Null, string>>(
    new ProducerBuilder<Null, string>(producerConfig).Build());
builder.Services.AddSingleton<KafkaBetEventPublisher>();

// Kafka Consumer (para receber eventos de jogos e fazer broadcast SignalR)
var consumerConfig = new ConsumerConfig
{
    BootstrapServers = builder.Configuration["Kafka:BootstrapServers"] ?? "localhost:9092",
    GroupId = "betstrike-betting-api",
    AutoOffsetReset = AutoOffsetReset.Earliest,
    EnableAutoCommit = true
};

builder.Services.AddSingleton<IConsumer<string, string>>(
    new ConsumerBuilder<string, string>(consumerConfig).Build());

builder.Services.AddHostedService<KafkaEventBroadcaster>();
builder.Services.AddHostedService<BetSettlementSyncService>();

builder.Services
    .AddAuthentication(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var cfg = builder.Configuration;
        var issuer = cfg["Jwt:Issuer"];
        var audience = cfg["Jwt:Audience"];
        var key = cfg["Jwt:Key"];

        options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
                System.Text.Encoding.UTF8.GetBytes(key ?? "")
            )
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseHttpMetrics();
app.UseAuthentication();
app.UseAuthorization();

app.UseDefaultFiles();
app.UseStaticFiles();

try
{
    app.Services.GetRequiredService<DatabaseInitializer>().Initialize();
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    logger.LogWarning(ex, "Database initialization failed; continuing without DB.");
}

app.MapMetrics();
app.MapControllers();
app.MapFallbackToFile("index.html");

app.MapHub<BetStrike.Betting.API.Hubs.LiveBetsHub>("/hub/live-bets");

app.Run();
