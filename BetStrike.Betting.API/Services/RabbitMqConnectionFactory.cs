using RabbitMQ.Client;

namespace BetStrike.Betting.API.Services
{
    public static class RabbitMqConnectionFactory
    {
        public static ConnectionFactory Create(IConfiguration configuration)
        {
            return new ConnectionFactory
            {
                HostName = configuration["RabbitMQ:Host"] ?? "localhost",
                UserName = configuration["RabbitMQ:User"] ?? "guest",
                Password = configuration["RabbitMQ:Password"] ?? "guest",
                Port = configuration.GetValue("RabbitMQ:Port", 5672)
            };
        }
    }
}
