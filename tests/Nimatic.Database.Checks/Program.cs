using System.Reflection;
using System.Security.Claims;
using Backend.Controllers;
using Backend.Data;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

await using var testDatabase = await LocalTestDatabase.CreateAsync();
var connection = testDatabase.ConnectionString;
const string previousMigration = "20261018210819_AddUnitCustomerId";
const string newMigration = "20261227222940_AddMqttDeviceTelemetry";
const string accountMigration = "20261228010910_AddAccountLifecycle";
const string paginationMigration = "20261228015710_AddMeasurementHistoryPagination";
const string tankContentMigration = "20261228024156_AddUnitTankContent";
const string mac = "82C93FE80300";
const string newMac = "AABBCCDDEEFF";
const string legacy = """{"L":27,"C":6,"P":3.3,"T":19.2,"D":"82C93FE80300"}""";
const string full = """{"L":33,"C":5,"P":3.4,"T":23.5,"CSQ":20,"R":0,"D":"82C93FE80300","M":[1,0,1,5,0,1,0,110,9,10,0.5],"TS":[1,43200,110,900,15768000,110]}""";
int passed = 0; long tableCount = 0;
void Check(string name, bool condition)
{
    if (!condition) throw new Exception($"FAIL {name}");
    Console.WriteLine($"PASS {name}");
    passed++;
}
var oldId = Guid.NewGuid();
var oldMeasurementId = Guid.NewGuid();
var adminId = Guid.NewGuid();
var receivedAt = new DateTime(2026,12,27,10,0,0,DateTimeKind.Utc);

// Fail closed before any database mutation: only the named empty test database.
await using (var probe = new NpgsqlConnection(connection))
{
    await probe.OpenAsync();
    await using var target = new NpgsqlCommand("SELECT current_database(), current_user, (SELECT count(*) FROM information_schema.tables WHERE table_schema='public')",probe);
    await using var reader = await target.ExecuteReaderAsync();
    await reader.ReadAsync();
    Check("Verified isolated test database and user",reader.GetString(0)==testDatabase.Name && reader.GetString(1)=="nimatic_test");
    tableCount=reader.GetInt64(2); await reader.CloseAsync(); if(tableCount>0){ await using var emptyRows = new NpgsqlCommand("""SELECT (SELECT count(*) FROM "Units")+(SELECT count(*) FROM "Measurements")+(SELECT count(*) FROM "Accounts")""",probe); Check("Prepared test database has no business rows",Convert.ToInt64(await emptyRows.ExecuteScalarAsync())==0); } else Check("Test database initially empty",true);
}
var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
await using (var baseline = new AppDbContext(options))
{
    var applied = (await baseline.Database.GetAppliedMigrationsAsync()).ToArray(); Check("Empty schema or prepared baseline only", (tableCount==0 && applied.Length==0) || (tableCount>0 && applied.LastOrDefault()==previousMigration)); await baseline.GetService<IMigrator>().MigrateAsync(previousMigration);
    Check("All earlier migrations applied", (await baseline.Database.GetAppliedMigrationsAsync()).Last()==previousMigration);
    // Insert via the old schema before the new nullable fields exist.
    await baseline.Database.ExecuteSqlInterpolatedAsync($"""INSERT INTO "Units" ("Id","MacAddress","CreatedAt","AccountId") VALUES ({oldId},{mac},{receivedAt},NULL)""");
    await baseline.Database.ExecuteSqlInterpolatedAsync($"""INSERT INTO "Measurements" ("Id","UnitId","Battery","Depth","MeasuredAt","Restarts","Temperature") VALUES ({oldMeasurementId},{oldId},{3.6m},{44},{receivedAt},{1},{21.5m})""");
    await baseline.Database.MigrateAsync();
    Check("Tank content migration applied", (await baseline.Database.GetAppliedMigrationsAsync()).Contains(tankContentMigration));
    Check("Tank content column is nullable and limited to 120 characters",
        await baseline.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'Units' AND column_name = 'TankContent' AND is_nullable = 'YES' AND character_maximum_length = 120""").SingleAsync() == 1);
    Check("Legacy unit receives no invented tank content", await baseline.Units.AnyAsync(u => u.Id == oldId && u.TankContent == null));
    var content = new string('A', 120);
    await baseline.Units.Where(u => u.Id == oldId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TankContent, content));
    Check("Tank content persists at the maximum length", await baseline.Units.AnyAsync(u => u.Id == oldId && u.TankContent == content));
    await baseline.GetService<IMigrator>().MigrateAsync(paginationMigration);
    Check("Tank content rollback removes only the added column and preserves existing rows",
        await baseline.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'Units' AND column_name = 'TankContent'""").SingleAsync() == 0 &&
        await baseline.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM \"Units\"").SingleAsync() == oldId &&
        await baseline.Measurements.AnyAsync(m => m.Id == oldMeasurementId));
    await baseline.Database.MigrateAsync();
    Check("Tank content can be migrated again without modifying legacy rows", await baseline.Units.AnyAsync(u => u.Id == oldId && u.TankContent == null));
    Check("Telemetry migration applied", (await baseline.Database.GetAppliedMigrationsAsync()).Contains(newMigration));
    Check("History pagination migration applied", (await baseline.Database.GetAppliedMigrationsAsync()).Contains(paginationMigration));
    var index = await baseline.Database.SqlQueryRaw<string>("""SELECT indexdef AS "Value" FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'IX_Measurements_UnitId_MeasuredAt_Id'""").SingleAsync();
    Check("History index matches unit and descending timestamp/id ordering", index.Contains("(\"UnitId\", \"MeasuredAt\" DESC, \"Id\" DESC)"));
    await baseline.GetService<IMigrator>().MigrateAsync(accountMigration);
    Check("Pagination rollback restores old index without changing rows", await baseline.Measurements.AnyAsync(m => m.Id == oldMeasurementId) &&
        (await baseline.Database.SqlQueryRaw<string>("""SELECT indexname AS "Value" FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'IX_Measurements_UnitId_MeasuredAt'""").ToListAsync()).Count == 1);
    await baseline.Database.MigrateAsync();
}
await using (var verification = new AppDbContext(options))
{
    var m=await verification.Measurements.SingleAsync(x=>x.Id==oldMeasurementId);
    Check("Existing measurement preserved after migration",m.UnitId==oldId && m.Depth==44 && m.Battery==3.6m && m.Temperature==21.5m && m.Restarts==1);
    Check("Existing optional fields remain null",m.SignalQuality==null && m.NetworkRegistrationSeconds==null && m.RunMode==null && m.NextSleepSeconds==null);
    Check("Existing unit preserved and no fabricated state",await verification.Units.AnyAsync(x=>x.Id==oldId) && !await verification.UnitDeviceStates.AnyAsync());
    var missingBootstrapRejected = false;
    try { await SeedData.InitializeAsync(verification, new ConfigurationBuilder().Build()); }
    catch (InvalidOperationException) { missingBootstrapRejected = true; }
    Check("Empty database fails closed without explicit bootstrap credentials", missingBootstrapRejected && !await verification.Accounts.AnyAsync());
    var bootstrapPassword = "Test!" + Guid.NewGuid().ToString("N");
    var bootstrap = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["BootstrapAdmin:Email"] = "  Bootstrap@invalid.example  ",
        ["BootstrapAdmin:Password"] = "Admin123!",
        ["AdminAccountId"] = adminId.ToString()
    }).Build();
    var weakRejected = false;
    try { await SeedData.InitializeAsync(verification, bootstrap); }
    catch (InvalidOperationException) { weakRejected = true; }
    Check("Bootstrap rejects legacy default password", weakRejected && !await verification.Accounts.AnyAsync());
    bootstrap["BootstrapAdmin:Password"] = bootstrapPassword;
    bootstrap["AdminAccountId"] = Guid.Empty.ToString();
    var invalidIdRejected = false;
    try { await SeedData.InitializeAsync(verification, bootstrap); }
    catch (InvalidOperationException) { invalidIdRejected = true; }
    Check("Bootstrap rejects empty inventory admin identifier", invalidIdRejected && !await verification.Accounts.AnyAsync());
    bootstrap["AdminAccountId"] = adminId.ToString();
    await SeedData.InitializeAsync(verification, bootstrap);
    var seeded = await verification.Accounts.SingleAsync();
    Check("Bootstrap creates only the configured admin with required password change and hashed secret",
        seeded.Id == adminId && seeded.Role == AccountRole.Admin && seeded.Email == "bootstrap@invalid.example" &&
        seeded.PasswordResetRequired && seeded.IsActive && seeded.PasswordHash != bootstrapPassword && BCrypt.Net.BCrypt.Verify(bootstrapPassword, seeded.PasswordHash));
    Check("Bootstrap does not invent dealer/customer organizations", !await verification.Dealers.AnyAsync() && !await verification.Customers.AnyAsync());
    // Simulate the bootstrap admin's completed password change for the remaining fixture.
    seeded.PasswordResetRequired = false;
    seeded.PasswordHash = BCrypt.Net.BCrypt.HashPassword("Changed!" + Guid.NewGuid().ToString("N"));
    await verification.SaveChangesAsync();
    var preservedHash = seeded.PasswordHash;
    verification.ChangeTracker.Clear();
    bootstrap["BootstrapAdmin:Email"] = "another@invalid.example";
    bootstrap["BootstrapAdmin:Password"] = "Changed!" + Guid.NewGuid().ToString("N");
    bootstrap["AdminAccountId"] = Guid.NewGuid().ToString();
    await SeedData.InitializeAsync(verification, bootstrap);
    await SeedData.InitializeAsync(verification, new ConfigurationBuilder().Build());
    var existing = await verification.Accounts.SingleAsync();
    Check("Existing database ignores bootstrap configuration and preserves accounts/passwords", existing.Id == adminId && existing.PasswordHash == preservedHash && !existing.PasswordResetRequired);
    Check("Repeated bootstrap preserves the existing unit and measurement", await verification.Units.AnyAsync(u => u.Id == oldId) && await verification.Measurements.AnyAsync(m => m.Id == oldMeasurementId));
}
var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["AdminAccountId"]=adminId.ToString()}).Build();
var services = new ServiceCollection();
services.AddSingleton<IConfiguration>(configuration);
services.AddLogging();
services.AddDbContext<AppDbContext>(o=>o.UseNpgsql(connection));
services.AddSignalR();
services.AddScoped<EmailService>();
services.AddSingleton<MqttBackgroundService>();
await using var provider=services.BuildServiceProvider();
var mqtt=provider.GetRequiredService<MqttBackgroundService>();
var save=typeof(MqttBackgroundService).GetMethod("SaveMeasurementAsync",BindingFlags.Instance|BindingFlags.NonPublic) ?? throw new Exception("Save method unavailable");
async Task Send(string json,string topic,DateTime time)
{
    if(!MqttPayloadParser.TryParse(json,topic,out var payload,out var error)) throw new Exception(error);
    await (Task)(save.Invoke(mqtt,new object[]{payload,json,time,CancellationToken.None}) ?? throw new Exception("No task"));
}
await Send(full,"IOT/"+mac,receivedAt.AddMinutes(1));
await using (var db=new AppDbContext(options))
{
    var m=await db.Measurements.SingleAsync(x=>x.UnitId==oldId && x.MeasuredAt==receivedAt.AddMinutes(1));
    var state=await db.UnitDeviceStates.SingleAsync(x=>x.UnitId==oldId);
    Check("New MQTT payload persisted from ingestion path",m.Depth==33 && m.SignalQuality==20 && m.NetworkRegistrationSeconds==0 && m.RunMode==1 && m.NextSleepSeconds==110);
    Check("Device state stored exactly once",state.RunMode==1 && state.NextSleepSeconds==110 && state.FirmwareEpoch==9 && state.LastSeenAt==receivedAt.AddMinutes(1) && state.LastPayload==full);
    using var mode=System.Text.Json.JsonDocument.Parse(state.ModeConfiguration!);
    using var timing=System.Text.Json.JsonDocument.Parse(state.TimingConfiguration!);
    Check("PostgreSQL JSONB round-trips both arrays",mode.RootElement.GetArrayLength()==11 && mode.RootElement[10].GetDecimal()==0.5m && timing.RootElement[5].GetInt32()==110);
}
await Send(legacy,"IOT",receivedAt.AddMinutes(2));
await Send(full,"IOT/"+mac,receivedAt.AddSeconds(90));
await using (var db=new AppDbContext(options))
{
    var m=await db.Measurements.SingleAsync(x=>x.UnitId==oldId && x.MeasuredAt==receivedAt.AddMinutes(2));
    var state=await db.UnitDeviceStates.SingleAsync(x=>x.UnitId==oldId);
    Check("Legacy payload stored without invented values",m.Depth==27 && m.SignalQuality==null && m.RunMode==null && m.NextSleepSeconds==null);
    Check("Last known configuration retained on legacy message",state.FirmwareEpoch==9 && state.ModeConfiguration!=null && state.TimingConfiguration!=null);
    Check("Older event does not overwrite recent state",state.LastSeenAt==receivedAt.AddMinutes(2) && state.LastPayload==legacy);
    Check("All four historical measurements retained",await db.Measurements.CountAsync(x=>x.UnitId==oldId)==4);
}
await Send(full.Replace(mac,newMac),"IOT/"+newMac,receivedAt.AddMinutes(3));
Guid newId;
await using (var db=new AppDbContext(options))
{
    var unit=await db.Units.SingleAsync(x=>x.MacAddress==newMac);
    newId=unit.Id;
    Check("New hardware automatically registered to test admin",unit.AccountId==adminId);
    Check("Initial measurement and state created",await db.Measurements.CountAsync(x=>x.UnitId==newId)==1 && await db.UnitDeviceStates.CountAsync(x=>x.UnitId==newId)==1);
    // Test existing history deletion endpoint directly through an authenticated admin context.
    var controller=new UnitsController(db){ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,adminId.ToString()),new Claim(ClaimTypes.Role,"Admin"),new Claim(TokenService.TokenVersionClaim,"1")},"IntegrationTest"))}}};
    Check("History delete returns success",await controller.DeleteMeasurements(oldId) is OkObjectResult);
}
await using (var db=new AppDbContext(options))
{
    var state=await db.UnitDeviceStates.SingleAsync(x=>x.UnitId==oldId);
    Check("History delete clears measurements and raw payload while preserving configuration", !await db.Measurements.AnyAsync(x=>x.UnitId==oldId) && state.LastPayload==null && state.FirmwareEpoch==9 && state.ModeConfiguration!=null);
    Check("Other unit measurements unaffected",await db.Measurements.CountAsync(x=>x.UnitId==newId)==1);
    await db.Units.Where(u=>u.Id==newId).ExecuteDeleteAsync();
    Check("Unit deletion cascades to measurement and state",!await db.Measurements.AnyAsync(x=>x.UnitId==newId) && !await db.UnitDeviceStates.AnyAsync(x=>x.UnitId==newId));
}
Console.WriteLine($"Integration checks passed: {passed}");


