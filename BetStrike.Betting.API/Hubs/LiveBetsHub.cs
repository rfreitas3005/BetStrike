using Microsoft.AspNetCore.SignalR;

namespace BetStrike.Betting.API.Hubs
{
    public class LiveBetsHub : Hub
    {
        private readonly ILogger<LiveBetsHub> _logger;

        public LiveBetsHub(ILogger<LiveBetsHub> logger)
        {
            _logger = logger;
        }

        public override async Task OnConnectedAsync()
        {
            _logger.LogInformation("Client connected: {ConnectionId}", Context.ConnectionId);
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            _logger.LogInformation("Client disconnected: {ConnectionId}", Context.ConnectionId);
            await base.OnDisconnectedAsync(exception);
        }

        public async Task SubscribeToGame(string codigoJogo)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"game-{codigoJogo}");
            _logger.LogInformation("Client {ConnectionId} subscribed to game {CodigoJogo}", Context.ConnectionId, codigoJogo);
        }

        public async Task UnsubscribeFromGame(string codigoJogo)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"game-{codigoJogo}");
        }
    }
}
