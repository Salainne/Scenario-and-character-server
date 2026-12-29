namespace ScenarioServer;

// Archiving is local housekeeping. It must run even without Open WebUI or story automation.
internal sealed class ScenarioArchiveService(ActiveScenarios chats, TimeProvider clock,
    ILogger<ScenarioArchiveService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMinutes(1);
            try
            {
                // Check on startup, then wake for the nearest deadline or a newly created chat.
                delay = chats.ArchiveExpired(logger, stoppingToken) - clock.GetUtcNow();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Automatisk arkivering afbrudt ({ErrorType}).", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 1, 60)), clock, stoppingToken);
        }
    }
}
