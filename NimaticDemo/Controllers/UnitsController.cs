using Backend.Data;
using Backend.DTOs.Measurements;
using Backend.DTOs.Units;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nimatic.Shared;
using System.Text;

namespace Backend.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class UnitsController : ControllerBase
{
    private readonly AppDbContext _db;

    public UnitsController(AppDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> GetUnits()
    {
        var actor = await GetCurrentAccountAsync();
        var query = GetAccessibleUnitsQuery(actor);

        if (query == null)
            return Unauthorized();

        var units = await UnitOwnershipProjection.ReadAsync(query, actor!.Role);

        return Ok(units);
    }

    [HttpGet("{unitId:guid}")]
    public async Task<IActionResult> GetUnitById(Guid unitId)
    {
        var actor = await GetCurrentAccountAsync();
        var query = GetAccessibleUnitsQuery(actor);

        if (query == null)
            return Unauthorized();

        var unit = (await UnitOwnershipProjection.ReadAsync(query.Where(u => u.Id == unitId), actor!.Role)).SingleOrDefault();

        if (unit == null)
            return NotFound("Unit not found.");

        return Ok(unit);
    }

    [HttpGet("{unitId:guid}/device-status")]
    public async Task<IActionResult> GetDeviceStatus(Guid unitId)
    {
        var query = GetAccessibleUnitsQuery(await GetCurrentAccountAsync());
        if (query is null)
            return Unauthorized();

        var status = await query
            .Where(u => u.Id == unitId)
            .Select(u => new UnitDeviceStatusDto
            {
                UnitId = u.Id,
                LastSeenAt = u.DeviceState != null
                    ? u.DeviceState.LastSeenAt
                    : u.Measurements.Max(m => (DateTime?)m.MeasuredAt),
                RunMode = u.DeviceState != null ? u.DeviceState.RunMode : null,
                NextSleepSeconds = u.DeviceState != null ? u.DeviceState.NextSleepSeconds : null
            })
            .SingleOrDefaultAsync();

        if (status is null)
            return NotFound("Unit not found.");

        if (status.LastSeenAt is DateTime lastSeen && status.NextSleepSeconds is >= 0)
            status.ExpectedNextWakeAt = lastSeen.AddSeconds(status.NextSleepSeconds.Value);

        return Ok(status);
    }

    [Authorize(Roles = "Admin,Dealer,Salesperson")]
    [HttpGet("{unitId:guid}/device-configuration")]
    public async Task<IActionResult> GetDeviceConfiguration(Guid unitId)
    {
        var account = await GetCurrentAccountAsync();
        if (account is null)
            return Unauthorized();

        // Check the current database role too, rather than relying solely on a potentially stale JWT.
        if (account.Role is not (AccountRole.Admin or AccountRole.Dealer or AccountRole.Salesperson) ||
            !User.IsInRole(account.Role.ToString()))
            return Forbid();

        var query = GetAccessibleUnitsQuery(account);
        if (query is null)
            return Unauthorized();

        var configuration = await query
            .Where(u => u.Id == unitId)
            .Select(u => new
            {
                UnitId = u.Id,
                FirmwareEpoch = u.DeviceState != null ? u.DeviceState.FirmwareEpoch : null,
                ModeConfiguration = u.DeviceState != null ? u.DeviceState.ModeConfiguration : null,
                TimingConfiguration = u.DeviceState != null ? u.DeviceState.TimingConfiguration : null,
                ModeConfigurationReceivedAt = u.DeviceState != null ? u.DeviceState.ModeConfigurationReceivedAt : null,
                TimingConfigurationReceivedAt = u.DeviceState != null ? u.DeviceState.TimingConfigurationReceivedAt : null
            })
            .SingleOrDefaultAsync();

        if (configuration is null)
            return NotFound("Unit not found.");

        // Expose only documented configuration fields, never the original raw payload.
        return Ok(new UnitDeviceConfigurationDto
        {
            UnitId = configuration.UnitId,
            FirmwareEpoch = configuration.FirmwareEpoch,
            ModeConfigurationReceivedAt = configuration.ModeConfigurationReceivedAt,
            TimingConfigurationReceivedAt = configuration.TimingConfigurationReceivedAt,
            ModeConfiguration = DeviceConfigurationMapper.MapMode(configuration.ModeConfiguration),
            TimingConfiguration = DeviceConfigurationMapper.MapTiming(configuration.TimingConfiguration)
        });
    }

    [HttpGet("{unitId:guid}/latest")]
    public async Task<IActionResult> GetLatestMeasurement(Guid unitId)
    {
        var actor = await GetCurrentAccountAsync();
        var query = GetAccessibleUnitsQuery(actor);

        if (query == null)
            return Unauthorized();

        var ownsUnit = await query.AnyAsync(u => u.Id == unitId);

        if (!ownsUnit)
            return NotFound("Unit not found.");

        var measurement = await _db.Measurements
            .Where(m => m.UnitId == unitId && query.Any(u => u.Id == m.UnitId))
            .OrderByDescending(m => m.MeasuredAt)
            .ThenByDescending(m => m.Id)
            .Select(m => new MeasurementDto
            {
                Depth = m.Depth,
                Restarts = m.Restarts,
                Battery = m.Battery,
                Temperature = m.Temperature,
                SignalQuality = m.SignalQuality,
                NetworkRegistrationSeconds = actor!.Role == AccountRole.Customer ? null : m.NetworkRegistrationSeconds,
                RunMode = m.RunMode,
                NextSleepSeconds = m.NextSleepSeconds,
                MeasuredAt = m.MeasuredAt,
                FillPercentage = Math.Round(
                BarrelService.CalculateFillPercentage(m.Depth), 1),
                LevelStatus = BarrelService.GetLevelStatus(
                BarrelService.CalculateFillPercentage(m.Depth))
            })
            .FirstOrDefaultAsync();

        if (measurement == null)
            return NotFound("No measurements found for this unit.");

        return Ok(measurement);
    }

    [HttpGet("{unitId:guid}/measurements")]
    public async Task<IActionResult> GetMeasurements(Guid unitId)
    {
        var actor = await GetCurrentAccountAsync();
        var query = GetAccessibleUnitsQuery(actor);

        if (query == null)
            return Unauthorized();

        var ownsUnit = await query.AnyAsync(u => u.Id == unitId);

        if (!ownsUnit)
            return NotFound("Unit not found.");

        var measurements = await _db.Measurements
            .Where(m => m.UnitId == unitId && query.Any(u => u.Id == m.UnitId))
            .OrderByDescending(m => m.MeasuredAt)
            .ThenByDescending(m => m.Id)
            .Take(100)
            .Select(m => new MeasurementDto
            {
                Depth = m.Depth,
                Restarts = m.Restarts,
                Battery = m.Battery,
                Temperature = m.Temperature,
                SignalQuality = m.SignalQuality,
                NetworkRegistrationSeconds = actor!.Role == AccountRole.Customer ? null : m.NetworkRegistrationSeconds,
                RunMode = m.RunMode,
                NextSleepSeconds = m.NextSleepSeconds,
                MeasuredAt = m.MeasuredAt,
                FillPercentage = Math.Round(
                BarrelService.CalculateFillPercentage(m.Depth), 1),
                LevelStatus = BarrelService.GetLevelStatus(
                BarrelService.CalculateFillPercentage(m.Depth))
            })
            .ToListAsync();

        return Ok(measurements);
    }

    [HttpGet("{unitId:guid}/measurements/page")]
    public async Task<IActionResult> GetMeasurementPage(Guid unitId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        if (page < 1 || pageSize is not (10 or 25 or 50 or 100))
            return BadRequest("Page must be positive and page size must be 10, 25, 50 or 100.");

        var offset = ((long)page - 1) * pageSize;
        if (offset > int.MaxValue)
            return BadRequest("Requested page exceeds the supported range.");

        // Count and page use one PostgreSQL snapshot, even during MQTT inserts.
        await using var transaction = await _db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var actor = await GetCurrentAccountAsync();
        var query = GetAccessibleUnitsQuery(actor);
        if (query is null)
            return Unauthorized();
        if (!await query.AnyAsync(u => u.Id == unitId, cancellationToken))
            return NotFound("Unit not found.");

        var scopedMeasurements = _db.Measurements.AsNoTracking()
            .Where(m => m.UnitId == unitId && query.Any(u => u.Id == m.UnitId));
        var totalCount = await scopedMeasurements.LongCountAsync(cancellationToken);
        var totalPages = totalCount / pageSize + (totalCount % pageSize == 0 ? 0 : 1);
        var items = new List<MeasurementDto>();
        if (offset < totalCount)
        {
            items = await scopedMeasurements
                .OrderByDescending(m => m.MeasuredAt)
                .ThenByDescending(m => m.Id)
                .Skip((int)offset)
                .Take(pageSize)
                .Select(m => new MeasurementDto
                {
                    Depth = m.Depth,
                    Restarts = m.Restarts,
                    Battery = m.Battery,
                    Temperature = m.Temperature,
                    SignalQuality = m.SignalQuality,
                    NetworkRegistrationSeconds = actor!.Role == AccountRole.Customer ? null : m.NetworkRegistrationSeconds,
                    RunMode = m.RunMode,
                    NextSleepSeconds = m.NextSleepSeconds,
                    MeasuredAt = m.MeasuredAt,
                    FillPercentage = Math.Round(BarrelService.CalculateFillPercentage(m.Depth), 1),
                    LevelStatus = BarrelService.GetLevelStatus(BarrelService.CalculateFillPercentage(m.Depth))
                })
                .ToListAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return Ok(new MeasurementPageDto(items, page, pageSize, totalCount, totalPages));
    }

    [HttpGet("{unitId:guid}/measurements/export")]
    public async Task<IActionResult> ExportMeasurements(Guid unitId,
        [FromQuery] string timeZone = "Europe/Copenhagen", CancellationToken cancellationToken = default)
    {
        if (!MeasurementCsv.TryTimeZone(timeZone, out var zone))
            return BadRequest("Unsupported time zone.");

        await using var transaction = await _db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var actor = await GetCurrentAccountAsync();
        var scope = GetAccessibleUnitsQuery(actor);
        if (scope is null) return Unauthorized();
        if (!await scope.AnyAsync(u => u.Id == unitId, cancellationToken))
            return NotFound("Unit not found.");

        var technical = actor!.Role != AccountRole.Customer;
        var rows = _db.Measurements.AsNoTracking()
            .Where(m => m.UnitId == unitId && scope.Any(u => u.Id == m.UnitId))
            .OrderByDescending(m => m.MeasuredAt).ThenByDescending(m => m.Id)
            .Select(m => new { m.Depth, m.Restarts, m.Battery, m.Temperature, m.MeasuredAt,
                m.SignalQuality, m.RunMode, m.NextSleepSeconds,
                Registration = technical ? m.NetworkRegistrationSeconds : null });

        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"measurement-history-{unitId:N}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-all.csv\"";
        Response.Headers.CacheControl = "no-store";
        // Stream the database reader into a bounded writer, not a list or a
        // complete in-memory CSV. Cancellation propagates from HTTP to SQL.
        await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(true), 16384, leaveOpen: true);
        writer.NewLine = "\r\n";
        await writer.WriteLineAsync(MeasurementCsv.Header(technical).AsMemory(), cancellationToken);
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var line = MeasurementCsv.Row(Math.Round(BarrelService.CalculateFillPercentage(row.Depth), 1),
                row.Depth, row.Restarts, row.Battery, row.Temperature, row.MeasuredAt,
                row.SignalQuality, row.RunMode, row.NextSleepSeconds, row.Registration, zone, technical);
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }
        await writer.FlushAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new EmptyResult();
    }

    [HttpDelete("{unitId:guid}/measurements")]
    public async Task<IActionResult> DeleteMeasurements(Guid unitId)
    {
        var actor = await GetCurrentAccountAsync();
        if (actor?.Role == AccountRole.Salesperson) return Forbid();
        var query = GetAccessibleUnitsQuery(actor);

        if (query == null)
            return Unauthorized();

        var unitExists = await query.AnyAsync(u => u.Id == unitId);

        if (!unitExists)
            return NotFound("Unit not found.");

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var deletedCount = await _db.Measurements
            .Where(m => m.UnitId == unitId && query.Any(u => u.Id == m.UnitId))
            .ExecuteDeleteAsync();

        // The latest raw message contains measurement data too. Keep technical
        // configuration and last-seen metadata, but clear the retained message.
        await _db.UnitDeviceStates
            .Where(s => s.UnitId == unitId && query.Any(u => u.Id == s.UnitId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.LastPayload, (string?)null));

        await transaction.CommitAsync();

        return Ok(new
        {
            DeletedCount = deletedCount
        });
    }

    [Authorize(Roles = "Admin")]
    [HttpPost]
    public async Task<IActionResult> CreateUnit([FromBody] CreateUnitDto dto)
    {
        var actor = await GetCurrentAccountAsync();
        if (actor?.Role != AccountRole.Admin) return Forbid();

        var mac = dto.MacAddress?.Trim().ToUpperInvariant() ?? "";
        if (!UnitAccess.IsValidMac(mac))
            return BadRequest("A 12-character hexadecimal MAC address is required.");

        if (await _db.Units.AnyAsync(u => u.MacAddress.ToUpper() == mac))
            return Conflict("A unit with this MAC address already exists.");

        // Manual registration, like MQTT registration, creates Nimatic inventory.
        var unit = new Unit
        {
            AccountId = actor.Id,
            MacAddress = mac,
            UnitName = string.IsNullOrWhiteSpace(dto.UnitName) ? null : dto.UnitName.Trim(),
            Location = string.IsNullOrWhiteSpace(dto.Location) ? null : dto.Location.Trim(),
            CreatedAt = DateTime.UtcNow
        };

        _db.Units.Add(unit);
        await _db.SaveChangesAsync();

        var created = (await UnitOwnershipProjection.ReadAsync(_db.Units.Where(u => u.Id == unit.Id), actor.Role)).Single();
        return CreatedAtAction(nameof(GetUnitById), new { unitId = unit.Id }, created);
    }

    [HttpPost("claim")]
    public IActionResult ClaimUnit() =>
        StatusCode(410, "Direct claims by MAC address are disabled. Devices must be allocated by Admin.");

    [Authorize(Roles = "Admin,Dealer,Salesperson")]
    [HttpPatch("{unitId:guid}/details")]
    public async Task<IActionResult> UpdateDetails(Guid unitId, [FromBody] UpdateUnitDetailsDto dto)
    {
        var actor = await GetCurrentAccountAsync();
        if (actor is null) return Unauthorized();
        if (actor.Role is not (AccountRole.Admin or AccountRole.Dealer or AccountRole.Salesperson))
            return Forbid();

        var unit = await UnitAccess.Scope(_db, actor).AsNoTracking().SingleOrDefaultAsync(u => u.Id == unitId);
        if (unit is null) return NotFound("Unit not found.");

        var name = dto.UnitName is null ? unit.UnitName : string.IsNullOrWhiteSpace(dto.UnitName) ? null : dto.UnitName.Trim();
        var location = dto.Location is null ? unit.Location : string.IsNullOrWhiteSpace(dto.Location) ? null : dto.Location.Trim();
        var updated = await UnitAccess.Scope(_db, actor).Where(u => u.Id == unitId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.UnitName, name).SetProperty(u => u.Location, location));
        return updated == 1 ? NoContent() : NotFound("Unit not found.");
    }

    [Authorize(Roles = "Admin,Dealer,Salesperson")]
    [HttpPatch("{unitId:guid}/tank-content")]
    public async Task<IActionResult> UpdateTankContent(Guid unitId, [FromBody] UpdateTankContentDto dto)
    {
        var actor = await GetCurrentAccountAsync();
        if (actor is null) return Unauthorized();
        if (actor.Role is not (AccountRole.Admin or AccountRole.Dealer or AccountRole.Salesperson))
            return Forbid();

        var scope = UnitAccess.Scope(_db, actor).Where(u => u.Id == unitId);
        var unit = await scope.AsNoTracking().SingleOrDefaultAsync();
        if (unit is null) return NotFound("Unit not found.");

        // Verify the same ownership snapshot when reading and writing. A stock
        // unit or unresolved legacy assignment must first be assigned correctly.
        var unchanged = scope.Where(u => u.DealerId == unit.DealerId && u.CustomerId == unit.CustomerId &&
            u.AccountId == unit.AccountId && u.SalespersonAccountId == unit.SalespersonAccountId &&
            u.TankContent == unit.TankContent);
        var details = (await UnitOwnershipProjection.ReadAsync(unchanged, actor.Role)).SingleOrDefault();
        if (details is null) return Conflict("Unit assignment changed. Refresh and retry.");
        if (details.OwnershipStatus != "CustomerAssigned")
            return Conflict("Tank content can only be set for a unit assigned to a customer.");
        if (!TankContentRules.TryNormalize(dto.TankContent, out var content))
            return BadRequest(TankContentRules.ValidationMessage);

        var updated = await unchanged.Where(u => _db.Accounts.Any(a => a.Id == actor.Id &&
                a.IsActive && !a.PasswordResetRequired && a.TokenVersion == actor.TokenVersion))
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.TankContent, content));
        return updated == 1 ? NoContent() : Conflict("Unit assignment or tank content changed. Refresh and retry.");
    }

    private Task<Account?> GetCurrentAccountAsync() => UnitAccess.CurrentAccountAsync(_db, User);

    private IQueryable<Unit>? GetAccessibleUnitsQuery(Account? account) =>
        account is null ? null : UnitAccess.Scope(_db, account);
}
