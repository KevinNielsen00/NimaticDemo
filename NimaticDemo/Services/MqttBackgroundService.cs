using Backend.Data;
using Backend.Hubs;
using Backend.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using MQTTnet;
using System.Text;

namespace Backend.Services;

public class MqttBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MqttBackgroundService> _logger;
    private readonly IHubContext<MeasurementHub> _hubContext;
    private IMqttClient? _mqttClient;

    public MqttBackgroundService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<MqttBackgroundService> logger,
        IHubContext<MeasurementHub> hubContext)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
        _hubContext = hubContext;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new MqttClientFactory();
        _mqttClient = factory.CreateMqttClient();

        _mqttClient.ApplicationMessageReceivedAsync += async e =>
        {
            try
            {
                var receivedAt = DateTime.UtcNow;
                var payloadString = Encoding.UTF8.GetString(e.ApplicationMessage.Payload);

                _logger.LogInformation(
                    "MQTT message received on topic {Topic}: {Payload}",
                    e.ApplicationMessage.Topic,
                    payloadString);

                if (!MqttPayloadParser.TryParse(payloadString, e.ApplicationMessage.Topic, out var payload, out var error))
                {
                    _logger.LogWarning("Invalid MQTT payload on topic {Topic}: {Reason}", e.ApplicationMessage.Topic, error);
                    return;
                }

                await SaveMeasurementAsync(payload, payloadString, receivedAt, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while processing MQTT message.");
            }
        };

        var broker = _configuration["Mqtt:Broker"] ?? "localhost";
        var port = _configuration.GetValue<int?>("Mqtt:Port") ?? 1883;
        var username = _configuration["Mqtt:Username"];
        var password = _configuration["Mqtt:Password"];

        var optionsBuilder = new MqttClientOptionsBuilder()
            .WithTcpServer(broker, port);

        if (!string.IsNullOrWhiteSpace(username))
        {
            optionsBuilder.WithCredentials(username, password);
        }

        var options = optionsBuilder.Build();

        await _mqttClient.ConnectAsync(options, stoppingToken);

        _logger.LogInformation(
            "Connected to MQTT broker: {Broker}",
            broker);

        // IOT/# matches both IOT itself and all subtopics. Overlapping
        // subscriptions may deliver a legacy IOT publication twice.
        await _mqttClient.SubscribeAsync("IOT/#", cancellationToken: stoppingToken);

        _logger.LogInformation("Subscribed to topic: IOT/#");

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(1000, stoppingToken);
        }
    }

    private async Task SaveMeasurementAsync(
        MqttPayload payload,
        string rawPayload,
        DateTime receivedAt,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var mac = payload.GetMacAddress();

        var emailService = scope.ServiceProvider.GetRequiredService<EmailService>();

        _logger.LogInformation("Processing unit with MAC: {Mac}", mac);

        var unit = await db.Units
            .FirstOrDefaultAsync(
                u => u.MacAddress == mac,
                cancellationToken);

        var isNewUnit = unit is null;

        if (unit is null)
        {
            var adminAccountIdConfig = _configuration["AdminAccountId"];

            if (string.IsNullOrWhiteSpace(adminAccountIdConfig) ||
                !Guid.TryParse(adminAccountIdConfig, out var adminAccountId))
            {
                _logger.LogWarning(
                    "Unit not found and AdminAccountId is missing/invalid. MAC: {Mac}",
                    mac);

                return;
            }

            var adminAccountExists = await db.Accounts
                .AnyAsync(
                    a => a.Id == adminAccountId && a.Role == AccountRole.Admin,
                    cancellationToken);

            if (!adminAccountExists)
            {
                _logger.LogWarning(
                    "AdminAccountId does not match an Admin account. AdminAccountId: {AdminAccountId}",
                    adminAccountId);

                return;
            }

            unit = new Unit
            {
                AccountId = adminAccountId,
                MacAddress = mac,
                UnitName = $"Unit-{mac}",
                CreatedAt = receivedAt
            };

            db.Units.Add(unit);
        }

        db.Measurements.Add(MqttTelemetryMapper.CreateMeasurement(unit.Id, payload, receivedAt));

        var state = await db.UnitDeviceStates.FindAsync(new object[] { unit.Id }, cancellationToken);
        if (state is null)
        {
            state = new UnitDeviceState { UnitId = unit.Id };
            db.UnitDeviceStates.Add(state);
        }

        MqttTelemetryMapper.UpdateDeviceState(state, payload, rawPayload, receivedAt);

        await db.SaveChangesAsync(cancellationToken);

        if (isNewUnit)
            _logger.LogInformation("New unit auto-created and linked to admin. MAC: {Mac}", mac);

        var recipientAccounts = await UnitAccess.MeasurementRecipients(db, unit.Id)
            .Select(a => new { a.Id, a.Role, a.TokenVersion }).ToListAsync(cancellationToken);
        var groups = recipientAccounts.Select(a => MeasurementHub.AccountGroup(a.Id, a.Role, a.TokenVersion)).ToList();
        if (groups.Count > 0)
            await _hubContext.Clients.Groups(groups).SendAsync("MeasurementUpdated", unit.Id, cancellationToken);

        _logger.LogInformation(
            "Measurement saved for unit {Mac}",
            mac);
    }

}
