using Backend.Data;
using Backend.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

await using var database = await LocalTestDatabase.CreateAsync();
var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options;
const string telemetryMigration = "20261227222940_AddMqttDeviceTelemetry";
const string ownershipMigration = "20261227233422_AddUnitOwnershipAndSalesperson";
var at = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
var dealerA = Guid.NewGuid();
var dealerB = Guid.NewGuid();
var customerA = Guid.NewGuid();
var customerB = Guid.NewGuid();
var admin = Guid.NewGuid();
var dealerAccount = Guid.NewGuid();
var customerAccount = Guid.NewGuid();
var otherCustomer = Guid.NewGuid();
var orphanAccount = Guid.NewGuid();
var inventory = Guid.NewGuid();
var dealerStock = Guid.NewGuid();
var assigned = Guid.NewGuid();
var legacyCustomer = Guid.NewGuid();
var conflict = Guid.NewGuid();
var customerOnly = Guid.NewGuid();
var orphan = Guid.NewGuid();
var unassigned = Guid.NewGuid();
var measurement = Guid.NewGuid();
var salesperson = Guid.NewGuid();
var passed = 0;

void Check(string name, bool condition)
{
    if (!condition)
        throw new InvalidOperationException("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
    passed++;
}

await using (var baseline = new AppDbContext(options))
{
    await baseline.GetService<IMigrator>().MigrateAsync(telemetryMigration);
    Check("Pre-ownership schema ready",
        (await baseline.Database.GetAppliedMigrationsAsync()).Last() == telemetryMigration);

    await baseline.Database.ExecuteSqlInterpolatedAsync(
        $"""INSERT INTO "Dealers" ("Id","Name") VALUES ({dealerA},'Dealer A'),({dealerB},'Dealer B')""");
    await baseline.Database.ExecuteSqlInterpolatedAsync(
        $"""INSERT INTO "Customers" ("Id","Name","DealerId") VALUES ({customerA},'Customer A',{dealerA}),({customerB},'Customer B',{dealerB})""");

    // Use SQL against the previous schema; the current EF model already knows the new columns.
    async Task InsertAccount(Guid id, string role, Guid? dealer, Guid? customer)
    {
        await baseline.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "Accounts" ("Id","Name","Email","PasswordHash","Role","DealerId","CustomerId","PasswordResetRequired") VALUES ({id},{role},{id + "@example.invalid"},'test-only',{role},{dealer},{customer},false)""");
    }

    async Task InsertUnit(Guid id, Guid? account, Guid? customer)
    {
        var mac = "02" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        await baseline.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "Units" ("Id","MacAddress","AccountId","CustomerId","CreatedAt") VALUES ({id},{mac},{account},{customer},{at})""");
    }

    await InsertAccount(admin, "Admin", null, null);
    await InsertAccount(dealerAccount, "Dealer", dealerA, null);
    await InsertAccount(customerAccount, "Customer", dealerA, customerA);
    await InsertAccount(otherCustomer, "Customer", dealerB, customerB);
    await InsertAccount(orphanAccount, "Customer", null, null);

    await InsertUnit(inventory, admin, null);
    await InsertUnit(dealerStock, dealerAccount, null);
    await InsertUnit(assigned, customerAccount, customerA);
    await InsertUnit(legacyCustomer, customerAccount, null);
    await InsertUnit(conflict, otherCustomer, customerA);
    await InsertUnit(customerOnly, null, customerA);
    await InsertUnit(orphan, orphanAccount, null);
    await InsertUnit(unassigned, null, null);

    await baseline.Database.ExecuteSqlInterpolatedAsync(
        $"""INSERT INTO "Measurements" ("Id","UnitId","Battery","Depth","MeasuredAt","Restarts","Temperature","SignalQuality") VALUES ({measurement},{assigned},{3.6m},44,{at},1,{21.5m},25)""");
    await baseline.Database.ExecuteSqlInterpolatedAsync(
        $"""INSERT INTO "UnitDeviceStates" ("UnitId","LastSeenAt","FirmwareEpoch","RunMode","NextSleepSeconds","LastPayload") VALUES ({assigned},{at},819,1,120,'synthetic payload')""");

    await baseline.Database.MigrateAsync();
}

await using (var db = new AppDbContext(options))
{
    Check("Ownership migration applied",
        (await db.Database.GetAppliedMigrationsAsync()).Contains(ownershipMigration));
    var units = await db.Units.ToDictionaryAsync(unit => unit.Id);
    Check("All legacy units preserved", units.Count == 8);
    Check("Admin inventory remains unassigned", units[inventory].DealerId is null && units[inventory].AccountId == admin);
    Check("Unassigned stock remains unassigned", units[unassigned].DealerId is null);
    Check("Dealer stock gains correct organization", units[dealerStock].DealerId == dealerA);
    Check("Consistent customer assignment gains correct dealer", units[assigned].DealerId == dealerA && units[assigned].CustomerId == customerA);
    Check("Legacy customer account identifies dealer without changing customer link",
        units[legacyCustomer].DealerId == dealerA && units[legacyCustomer].CustomerId is null && units[legacyCustomer].AccountId == customerAccount);
    Check("Customer-only assignment resolves to its dealer", units[customerOnly].DealerId == dealerA);
    Check("Conflicting cross-dealer assignment remains unresolved",
        units[conflict].DealerId is null && units[conflict].CustomerId == customerA && units[conflict].AccountId == otherCustomer);
    Check("Missing organization remains unresolved", units[orphan].DealerId is null && units[orphan].AccountId == orphanAccount);
    Check("No salesperson invented for existing devices", units.Values.All(unit => unit.SalespersonAccountId is null));
    Check("Historical measurement preserved", await db.Measurements.AnyAsync(m => m.Id == measurement && m.SignalQuality == 25 && m.Depth == 44));
    Check("Existing device telemetry preserved", await db.UnitDeviceStates.AnyAsync(s => s.UnitId == assigned && s.FirmwareEpoch == 819 && s.LastPayload == "synthetic payload"));

    db.Accounts.Add(new Account
    {
        Id = salesperson, DealerId = dealerA, Role = AccountRole.Salesperson,
        Name = "Test salesperson", Email = "salesperson@example.invalid", PasswordHash = "test-only"
    });
    units[dealerStock].SalespersonAccountId = salesperson;
    units[assigned].SalespersonAccountId = salesperson;
    await db.SaveChangesAsync();
}

await using (var db = new AppDbContext(options))
{
    Check("Salesperson role persisted", await db.Accounts.AnyAsync(a => a.Id == salesperson && a.Role == AccountRole.Salesperson));
    Check("One salesperson may handle multiple units", await db.Units.CountAsync(u => u.SalespersonAccountId == salesperson) == 2);
    await db.Accounts.Where(a => a.Id == salesperson).ExecuteDeleteAsync();
}

await using (var db = new AppDbContext(options))
{
    var unit = await db.Units.SingleAsync(u => u.Id == assigned);
    Check("Removing salesperson clears responsibility, not ownership",
        unit.SalespersonAccountId is null && unit.DealerId == dealerA && unit.CustomerId == customerA);
    await db.Accounts.Where(a => a.Id == customerAccount).ExecuteDeleteAsync();
}

await using (var db = new AppDbContext(options))
{
    var unit = await db.Units.SingleAsync(u => u.Id == assigned);
    Check("Removing legacy owner account preserves unit and customer/dealer",
        unit.AccountId is null && unit.DealerId == dealerA && unit.CustomerId == customerA);
    Check("Account removal preserves historical measurements and telemetry",
        await db.Measurements.AnyAsync(m => m.Id == measurement) &&
        await db.UnitDeviceStates.AnyAsync(s => s.UnitId == assigned));
    // Isolate the dealer FK restriction from existing customer relationships.
    var emptyDealer = new Dealer { Name = "Dealer with only stock" };
    var stock = new Unit { DealerId = emptyDealer.Id, MacAddress = "02" + Guid.NewGuid().ToString("N")[..10] };
    db.AddRange(emptyDealer, stock);
    await db.SaveChangesAsync();
    var restricted = false;
    try { await db.Dealers.Where(d => d.Id == emptyDealer.Id).ExecuteDeleteAsync(); }
    catch (Npgsql.PostgresException ex) when (ex.SqlState == "23503") { restricted = true; }
    Check("Dealer deletion blocked while stock is assigned", restricted);
}

Console.WriteLine($"Ownership migration checks passed: {passed}");
