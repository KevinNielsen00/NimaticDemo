using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Encodings.Web;
using Backend.Controllers;
using Backend.Data;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

await using var testDatabase = await LocalTestDatabase.CreateAsync();
var connection = testDatabase.ConnectionString;
int passed=0;
void Check(string name,bool ok){ if(!ok) throw new Exception("FAIL "+name); Console.WriteLine("PASS "+name); passed++; }
await using(var probe=new NpgsqlConnection(connection)){
    await probe.OpenAsync();
    await using var q=new NpgsqlCommand("SELECT current_database(), current_user",probe);
    await using var r=await q.ExecuteReaderAsync();
    await r.ReadAsync();
    Check("Using isolated test database",r.GetString(0)==testDatabase.Name&&r.GetString(1)=="nimatic_test");
}
var options=new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
var da=new Dealer{Name="TEST API dealer A"};
var dbb=new Dealer{Name="TEST API dealer B"};
var ca=new Customer{Name="TEST customer A",DealerId=da.Id};
var cb=new Customer{Name="TEST customer B",DealerId=dbb.Id};
var ca2 = new Customer { Name = "TEST customer A2", DealerId = da.Id };
Account Make(AccountRole role, Guid? dealer=null,Guid? customer=null)=>new(){Id=Guid.NewGuid(),Name="TEST API "+role,Role=role,Email=Guid.NewGuid()+"@invalid.example",PasswordHash="test-only",DealerId=dealer,CustomerId=customer};
var admin=Make(AccountRole.Admin);
var dealerA=Make(AccountRole.Dealer,da.Id);
var dealerB=Make(AccountRole.Dealer,dbb.Id);
var customerA=Make(AccountRole.Customer,null,ca.Id);
var customerB=Make(AccountRole.Customer,null,cb.Id);
var secondCustomer = Make(AccountRole.Customer, da.Id, ca2.Id);
var sameCustomer = Make(AccountRole.Customer, da.Id, ca.Id);
var sellerA = Make(AccountRole.Salesperson, da.Id);
var otherSellerA = Make(AccountRole.Salesperson, da.Id);
var sellerB = Make(AccountRole.Salesperson, dbb.Id);
sellerA.Name = "TEST Alice seller A";
otherSellerA.Name = "TEST Bob seller A";
sellerB.Name = "TEST Carol seller B";
Unit MakeUnit(Account account)=>new(){Id=Guid.NewGuid(),MacAddress=Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),AccountId=account.Id,CustomerId=account.CustomerId,DealerId=account.CustomerId==ca.Id?da.Id:dbb.Id,UnitName="TEST API unit"};
var current=MakeUnit(customerA);
var old=MakeUnit(customerA);
var empty=MakeUnit(customerA);
var other=MakeUnit(customerB);
current.SalespersonAccountId = sellerA.Id;
other.SalespersonAccountId = sellerB.Id;
var inventory = new Unit { AccountId = admin.Id, MacAddress = "02" + Guid.NewGuid().ToString("N")[..10] };
var legacyCustomer = MakeUnit(customerA);
legacyCustomer.CustomerId = null;
var unresolved = MakeUnit(customerA);
unresolved.DealerId = null;
var inconsistent = MakeUnit(customerA);
inconsistent.DealerId = dbb.Id;
var bareInventory = new Unit { MacAddress = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant() };
var dealerStock = new Unit { MacAddress = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(), DealerId = da.Id, AccountId = dealerA.Id };
var customerOnly = new Unit { MacAddress = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(), DealerId = da.Id, CustomerId = ca.Id };
var wrongSeller = MakeUnit(customerA);
wrongSeller.SalespersonAccountId = sellerB.Id;
var wrongAccount = MakeUnit(customerA);
wrongAccount.AccountId = customerB.Id;
var at=new DateTime(2026,12,27,10,0,0,DateTimeKind.Utc);
var payloadJson=$$"""{"L":33,"C":5,"P":3.4,"T":23.5,"CSQ":99,"R":0,"D":"{{current.MacAddress}}","M":[1,0,1,5,0,1,0,110,9,10,0.5,"extra"],"TS":[1,43200,110,900,15768000,110]}""";
if(!MqttPayloadParser.TryParse(payloadJson,"IOT/"+current.MacAddress,out var payload,out var error)) throw new Exception(error);
await using(var db=new AppDbContext(options)){
    await db.Database.MigrateAsync();
    Check("Test database migration current",!(await db.Database.GetPendingMigrationsAsync()).Any());
    db.AddRange(da,dbb,ca,cb,ca2,admin,dealerA,dealerB,customerA,customerB,secondCustomer,sameCustomer,
        sellerA,otherSellerA,sellerB,current,old,empty,other,inventory,legacyCustomer,unresolved,inconsistent,
        bareInventory,dealerStock,customerOnly,wrongSeller,wrongAccount);
    db.Measurements.Add(MqttTelemetryMapper.CreateMeasurement(current.Id,payload,at));
    db.Measurements.Add(new Measurement{UnitId=old.Id,Depth=44,Restarts=1,Battery=3.3m,Temperature=20m,MeasuredAt=at.AddHours(-2)});
    var s=new UnitDeviceState{UnitId=current.Id};
    MqttTelemetryMapper.UpdateDeviceState(s,payload,payloadJson,at);
    db.UnitDeviceStates.Add(s);
    await db.SaveChangesAsync();
    // Keep the inverse notification query aligned with REST access, including
    // legacy and inconsistent relationships in the cross-dealer fixture.
    var accounts=await db.Accounts.AsNoTracking().ToListAsync();
    var units=await db.Units.Select(u=>u.Id).ToListAsync();
    var matches=true;
    foreach(var unitId in units)
    {
        var recipientIds=await UnitAccess.MeasurementRecipients(db,unitId).Select(a=>a.Id).ToListAsync();
        foreach(var account in accounts)
            matches &= recipientIds.Contains(account.Id)==await UnitAccess.Scope(db,account).AnyAsync(u=>u.Id==unitId);
    }
    Check("SignalR recipients match REST access across organization and legacy fixtures",matches);
}
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Testing",Args=[]});
builder.Configuration.Sources.Clear();
builder.Configuration.AddInMemoryCollection();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<AppDbContext>(o=>o.UseNpgsql(connection));
builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions,LocalTestAuth>("Test",_=>{});
builder.Services.AddAuthorization();
builder.Services.AddScoped<TokenService>();
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(
    options => options.XmlRepository = new TestXmlRepository());
builder.Services.AddControllers().AddApplicationPart(typeof(UnitsController).Assembly);
await using var app=builder.Build();
app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<AccountSessionMiddleware>();
app.UseAuthorization();
app.MapControllers();
await app.StartAsync();
using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
async Task<HttpResponseMessage> Get(Guid unitId,string path,Account? account=null,string? role=null){
    using var req=new HttpRequestMessage(HttpMethod.Get,$"/api/units/{unitId}/{path}");
    if(account!=null){req.Headers.Add("X-Test-Account",account.Id.ToString());req.Headers.Add("X-Test-Role",role??account.Role.ToString());}
    return await client.SendAsync(req);
}
async Task<T> Read<T>(Guid unit,string path,Account account){
    using var response=await Get(unit,path,account);
    if(!response.IsSuccessStatusCode)throw new Exception($"Unexpected HTTP {(int)response.StatusCode}: {path}");
    return (await response.Content.ReadFromJsonAsync<T>())!;
}
async Task Status(string name,Guid unit,string path,Account? account,HttpStatusCode expected,string? role=null){
    using var response=await Get(unit,path,account,role);
    Check(name,response.StatusCode==expected);
}
async Task<HttpResponseMessage> Send(HttpMethod method, string path, Account? account,
    object? body = null, string? role = null, Guid? dealerClaim = null)
{
    using var req = new HttpRequestMessage(method, path);
    if (account is not null)
    {
        req.Headers.Add("X-Test-Account", account.Id.ToString());
        req.Headers.Add("X-Test-Role", role ?? account.Role.ToString());
    }
    if (dealerClaim.HasValue) req.Headers.Add("X-Test-Dealer", dealerClaim.ToString());
    if (body is not null) req.Content = JsonContent.Create(body);
    return await client.SendAsync(req);
}
async Task Call(string name, HttpMethod method, string path, Account? account, HttpStatusCode expected,
    object? body = null, string? role = null, Guid? dealerClaim = null)
{
    using var response = await Send(method, path, account, body, role, dealerClaim);
    if (response.StatusCode != expected)
        throw new Exception($"FAIL {name}: expected {(int)expected}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    Check(name, true);
}
async Task<JsonElement> GetJson(string path, Account actor)
{
    using var response = await Send(HttpMethod.Get, path, actor);
    response.EnsureSuccessStatusCode();
    return await response.Content.ReadFromJsonAsync<JsonElement>();
}
async Task<Frontend.Models.UnitDto> ReadUnit(Unit unit, Account actor)
{
    using var response = await Send(HttpMethod.Get, $"/api/units/{unit.Id}", actor);
    response.EnsureSuccessStatusCode();
    return (await response.Content.ReadFromJsonAsync<Frontend.Models.UnitDto>())!;
}
async Task<List<Frontend.Models.UnitDto>> ListUnits(Account actor)
{
    using var response = await Send(HttpMethod.Get, "/api/units", actor);
    response.EnsureSuccessStatusCode();
    return (await response.Content.ReadFromJsonAsync<List<Frontend.Models.UnitDto>>())!;
}
Task Assign(string name, Account actor, Unit unit, Account target, HttpStatusCode expected, string? content = "Hydraulic Oil ISO VG 46") =>
    Call(name, HttpMethod.Post, $"/api/{actor.Role.ToString().ToLowerInvariant()}/units/assign", actor, expected,
        new { unit.MacAddress, AccountId = target.Id, TankContent = target.Role == AccountRole.Customer ? content : null });
string TankPath(Unit unit) => $"/api/units/{unit.Id}/tank-content";
Task EditTank(string name, Unit unit, Account? actor, string? value, HttpStatusCode expected) =>
    Call(name, HttpMethod.Patch, TankPath(unit), actor, expected, new { TankContent = value });
async Task<string?> ReadTank(Unit unit, Account actor) =>
    (await GetJson($"/api/units/{unit.Id}", actor)).GetProperty("tankContent").GetString();
try {
    var status=await Read<Frontend.Models.UnitDeviceStatusDto>(current.Id,"device-status",customerA);
    Check("Customer status DTO and estimated wake round-trip",status.UnitId==current.Id && status.LastSeenAt==at && status.RunMode==1 && status.NextSleepSeconds==110 && status.ExpectedNextWakeAt==at.AddSeconds(110));
    var config=await Read<Frontend.Models.UnitDeviceConfigurationDto>(current.Id,"device-configuration",dealerA);
    Check("Dealer configuration exposes documented named fields",config.FirmwareEpoch==9 && config.ModeConfiguration is {RunMode:1,ShortTest:false,AutoShortAfterPower:true,AutoShortRuns:5,EnableDebug:false,EnableSerialLog:true,ForceClearMastNv:false,FastMastTimeoutSeconds:110,FirmwareEpoch:9,DistanceDeltaMm:10,TemperatureDeltaC:0.5m} && config.TimingConfiguration is {MaxReboot:1,NormalSleepSeconds:43200,ShortSleepSeconds:110,BackoffSleepSeconds:900,LongSleepSeconds:15768000,CurrentSleepSeconds:110});
    Check("Configuration receipt timestamps round-trip",config.ModeConfigurationReceivedAt==at && config.TimingConfigurationReceivedAt==at);
    using(var response=await Get(current.Id,"device-configuration",admin)){
        var raw=await response.Content.ReadAsStringAsync();
        Check("Admin config contains neither raw payload nor unknown extra array fields",response.IsSuccessStatusCode&&!raw.Contains("lastPayload",StringComparison.OrdinalIgnoreCase)&&!raw.Contains("extra",StringComparison.OrdinalIgnoreCase));
    }
    var latest=await Read<Frontend.Models.MeasurementDto>(current.Id,"latest",customerA);
    Check("Latest measurement old and new fields round-trip",latest.Depth==33&&latest.Battery==3.4m&&latest.SignalQuality==99&&latest.NetworkRegistrationSeconds==null&&latest.RunMode==1&&latest.NextSleepSeconds==110&&latest.FillPercentage==65.9);
    var history=await Read<List<Frontend.Models.MeasurementDto>>(current.Id,"measurements",dealerA);
    Check("Measurement history includes new fields",history.Count==1&&history[0].SignalQuality==99);
    var legacy=await Read<Frontend.Models.UnitDeviceStatusDto>(old.Id,"device-status",customerA);
    Check("Legacy unit last seen falls back to measurement timestamp",legacy.LastSeenAt==at.AddHours(-2)&&legacy.RunMode==null&&legacy.NextSleepSeconds==null&&legacy.ExpectedNextWakeAt==null);
    var legacyM=await Read<Frontend.Models.MeasurementDto>(old.Id,"latest",customerA);
    Check("Legacy measurement optional fields null",legacyM.SignalQuality==null&&legacyM.NextSleepSeconds==null&&legacyM.Depth==44);
    var noState=await Read<Frontend.Models.UnitDeviceConfigurationDto>(old.Id,"device-configuration",admin);
    Check("Legacy configuration unavailable without fabricated values",noState.FirmwareEpoch==null&&noState.ModeConfiguration==null&&noState.TimingConfiguration==null);
    var never=await Read<Frontend.Models.UnitDeviceStatusDto>(empty.Id,"device-status",customerA);
    Check("Never-seen unit returns null status dates",never.LastSeenAt==null&&never.ExpectedNextWakeAt==null);

    // More than the legacy 100-row limit, including identical timestamps
    // across pages. Distinct restart counts let us verify the exact order.
    await using (var seedHistory = new AppDbContext(options))
    {
        seedHistory.Measurements.AddRange(Enumerable.Range(1, 136).Select(i => new Measurement
        {
            Id = Guid.Parse($"00000000-0000-0000-0000-{i:D12}"),
            UnitId = old.Id, MeasuredAt = at.AddHours(-1), Depth = 33,
            Restarts = 1000 + i, Battery = 3.4m, Temperature = 23.5m,
            SignalQuality = 20, NetworkRegistrationSeconds = 12, RunMode = 1, NextSleepSeconds = 110
        }));
        await seedHistory.SaveChangesAsync();
    }
    var firstPage = await Read<Frontend.Models.MeasurementPageDto>(old.Id,"measurements/page",dealerA);
    Check("History defaults to page 1 of 25 with exact metadata", firstPage is { Page: 1, PageSize: 25, TotalCount: 137, TotalPages: 6 } && firstPage.Items.Count == 25);
    var expectedHistory = Enumerable.Range(1001,136).Reverse().Append(1).ToArray();
    var collected = new List<int>();
    for (var p = 1; p <= firstPage.TotalPages; p++)
    {
        var result = await Read<Backend.DTOs.Measurements.MeasurementPageDto>(old.Id,$"measurements/page?page={p}&pageSize=25",dealerA);
        collected.AddRange(result.Items.Select(m => m.Restarts));
        Check($"History page {p} has the expected metadata and size", result.Page == p && result.TotalCount == 137 && result.TotalPages == 6 && result.Items.Count == (p == 6 ? 12 : 25));
    }
    Check("All 137 historical rows are reachable in deterministic order without duplicates", collected.SequenceEqual(expectedHistory));
    foreach (var size in new[] { 10, 50, 100 })
    {
        var result = await Read<Backend.DTOs.Measurements.MeasurementPageDto>(old.Id,$"measurements/page?pageSize={size}",admin);
        Check($"Page size {size} limits returned rows", result.PageSize == size && result.Items.Count == size && result.TotalPages == (137 + size - 1) / size);
    }
    var pastEnd = await Read<Backend.DTOs.Measurements.MeasurementPageDto>(old.Id,"measurements/page?page=7",dealerA);
    Check("Out-of-range history page returns empty items and real totals", pastEnd is { Page: 7, TotalCount: 137, TotalPages: 6 } && pastEnd.Items.Count == 0);
    var emptyPage = await Read<Backend.DTOs.Measurements.MeasurementPageDto>(empty.Id,"measurements/page",customerA);
    Check("Empty unit has zero totals and no measurement rows", emptyPage is { Page: 1, TotalCount: 0, TotalPages: 0 } && emptyPage.Items.Count == 0);
    var customerPage = await Read<Backend.DTOs.Measurements.MeasurementPageDto>(old.Id,"measurements/page",customerA);
    Check("Customer history redacts registration seconds only", customerPage.Items.All(m => m.NetworkRegistrationSeconds == null && m.SignalQuality == 20) && firstPage.Items.All(m => m.NetworkRegistrationSeconds == 12));
    var sellerPage = await Read<Backend.DTOs.Measurements.MeasurementPageDto>(current.Id,"measurements/page",sellerA);
    Check("Assigned salesperson can read paginated telemetry", sellerPage.TotalCount == 1 && sellerPage.Items.Single().NetworkRegistrationSeconds == 0);
    var oldApi = await Read<List<Frontend.Models.MeasurementDto>>(old.Id,"measurements",dealerA);
    var newest = await Read<Frontend.Models.MeasurementDto>(old.Id,"latest",dealerA);
    Check("Legacy history contract unchanged and latest uses the same tie-breaker", oldApi.Count == 100 && oldApi.Select(m => m.Restarts).SequenceEqual(expectedHistory.Take(100)) && newest.Restarts == firstPage.Items[0].Restarts);
    using (var csvResponse = await Get(old.Id,"measurements/export?timeZone=Europe%2FCopenhagen",dealerA))
    {
        var bytes = await csvResponse.Content.ReadAsByteArrayAsync();
        var lines = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
        var cells = lines[1].Split(';');
        Check("Full export is an uncached UTF-8 BOM CSV attachment",csvResponse.IsSuccessStatusCode && csvResponse.Content.Headers.ContentType?.MediaType == "text/csv" && csvResponse.Content.Headers.ContentDisposition?.DispositionType == "attachment" && csvResponse.Headers.CacheControl?.NoStore == true && bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
        Check("Full export includes all 137 rows in deterministic order",lines.Length == 138 && lines.Skip(1).Select(line => int.Parse(line.Split(';')[2])).SequenceEqual(expectedHistory));
        Check("Dealer CSV preserves decimals, selected timezone and technical fields",lines[0].EndsWith("Network Registration (s)") && cells.SequenceEqual(new[]{"65,9","33","1136","3,40","23,5","27-12-2026 10:00:00","20","1","110","12"}));
    }
    using (var csvResponse = await Get(old.Id,"measurements/export?timeZone=UTC",customerA))
    {
        var lines = (await csvResponse.Content.ReadAsStringAsync()).TrimStart('\uFEFF').Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
        Check("Customer CSV contains all rows with registration column omitted",csvResponse.IsSuccessStatusCode && lines.Length == 138 && !lines[0].Contains("Network Registration") && lines.All(line => line.Split(';').Length == 9) && lines[1].Split(';')[5] == "27-12-2026 09:00:00");
    }
    using (var response = await Get(current.Id,"measurements/export",sellerA))
        Check("Assigned salesperson can export own unit",response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync()).Contains("Network Registration (s)"));
    using (var response = await Get(empty.Id,"measurements/export",admin))
        Check("Empty accessible unit exports header only",response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync()).Split("\r\n",StringSplitOptions.RemoveEmptyEntries).Length == 1);
    await Status("CSV rejects unsupported timezone",old.Id,"measurements/export?timeZone=invalid",admin,HttpStatusCode.BadRequest);
    await Status("CSV requires login",old.Id,"measurements/export",null,HttpStatusCode.Unauthorized);
    await Status("CSV hides foreign customer unit",old.Id,"measurements/export",customerB,HttpStatusCode.NotFound);
    await Status("CSV hides foreign dealer unit",old.Id,"measurements/export",dealerB,HttpStatusCode.NotFound);
    await Status("CSV denies unassigned salesperson",old.Id,"measurements/export",sellerA,HttpStatusCode.NotFound);
    await Status("CSV hides unknown unit",Guid.NewGuid(),"measurements/export",admin,HttpStatusCode.NotFound);
    Check("CSV export does not modify measurement history",(await Read<Frontend.Models.MeasurementPageDto>(old.Id,"measurements/page",admin)).TotalCount == 137);
    foreach (var invalid in new[] { "page=0", "page=-1", "page=abc", "pageSize=0", "pageSize=11", "pageSize=101", "page=2147483647" })
        await Status($"Invalid pagination rejected ({invalid})",old.Id,"measurements/page?"+invalid,admin,HttpStatusCode.BadRequest);
    await Status("Paginated history requires authentication",old.Id,"measurements/page",null,HttpStatusCode.Unauthorized);
    await Status("Paginated history hides foreign dealer data",old.Id,"measurements/page",dealerB,HttpStatusCode.NotFound);
    await Status("Paginated history hides foreign customer data",old.Id,"measurements/page",customerB,HttpStatusCode.NotFound);
    await Status("Paginated history denies unassigned salesperson",old.Id,"measurements/page",sellerA,HttpStatusCode.NotFound);
    await Status("Paginated history hides unknown unit",Guid.NewGuid(),"measurements/page",admin,HttpStatusCode.NotFound);
    await Status("Unauthenticated status rejected",current.Id,"device-status",null,HttpStatusCode.Unauthorized);
    await Status("Customer configuration forbidden",current.Id,"device-configuration",customerA,HttpStatusCode.Forbidden);
    await Status("Other customer's status hidden",current.Id,"device-status",customerB,HttpStatusCode.NotFound);
    await Status("Other dealer's status hidden",current.Id,"device-status",dealerB,HttpStatusCode.NotFound);
    await Status("Other dealer's configuration hidden",current.Id,"device-configuration",dealerB,HttpStatusCode.NotFound);
    await Status("Other customer's measurement history hidden",current.Id,"measurements",customerB,HttpStatusCode.NotFound);
    await Status("Stale admin claim cannot access another customer's status",other.Id,"device-status",customerA,HttpStatusCode.Unauthorized,"Admin");
    await Status("Stale admin claim cannot access configuration",current.Id,"device-configuration",customerA,HttpStatusCode.Unauthorized,"Admin");
    await Status("Deleted or nonexistent account cannot access status",current.Id,"device-status",Make(AccountRole.Admin),HttpStatusCode.Unauthorized);
    await Status("Nonexistent unit returns not found",Guid.NewGuid(),"device-status",admin,HttpStatusCode.NotFound);
    await Status("Admin can see different organization's status",other.Id,"device-status",admin,HttpStatusCode.OK);
    Check("Partial configuration mapper preserves missing values",DeviceConfigurationMapper.MapMode("[1]") is {RunMode:1,ShortTest:null,FirmwareEpoch:null} && DeviceConfigurationMapper.MapTiming("[1]") is {MaxReboot:1,CurrentSleepSeconds:null});
    Check("Unavailable or malformed stored configuration handled",DeviceConfigurationMapper.MapMode(null)==null && DeviceConfigurationMapper.MapTiming("{}")==null);

    await Status("Assigned salesperson can read status",current.Id,"device-status",sellerA,HttpStatusCode.OK);
    await Status("Assigned salesperson can read technical configuration",current.Id,"device-configuration",sellerA,HttpStatusCode.OK);
    var sellerLatest = await Read<Frontend.Models.MeasurementDto>(current.Id,"latest",sellerA);
    Check("Assigned salesperson can read network diagnostics", sellerLatest.NetworkRegistrationSeconds == 0);
    await Status("Other salesperson in same dealer cannot read",current.Id,"device-status",otherSellerA,HttpStatusCode.NotFound);
    await Status("Salesperson cannot read other dealer configuration",other.Id,"device-configuration",sellerA,HttpStatusCode.NotFound);
    await Status("Dealer cannot read unresolved ownership",unresolved.Id,"device-status",dealerA,HttpStatusCode.NotFound);
    await Status("Customer cannot read unresolved ownership",unresolved.Id,"device-status",customerA,HttpStatusCode.NotFound);
    await Status("Dealer cannot read inconsistent customer ownership",inconsistent.Id,"device-status",dealerB,HttpStatusCode.NotFound);
    await Status("Legacy account-only link remains visible",legacyCustomer.Id,"device-status",customerA,HttpStatusCode.OK);
    await Status("Legacy link does not broaden to another account",legacyCustomer.Id,"device-status",sameCustomer,HttpStatusCode.NotFound);
    await Status("Customer organisation can read correctly assigned unit",current.Id,"device-status",sameCustomer,HttpStatusCode.OK);

    var adminUnits = await ListUnits(admin);
    var assignedInfo = adminUnits.Single(u => u.Id == current.Id);
    Check("Admin dashboard receives all three ownership names and IDs", assignedInfo.DealerId == da.Id &&
        assignedInfo.DealerName == da.Name && assignedInfo.CustomerId == ca.Id && assignedInfo.CustomerName == ca.Name &&
        assignedInfo.SalespersonAccountId == sellerA.Id && assignedInfo.SalespersonName == sellerA.Name &&
        assignedInfo.OwnershipStatus == "CustomerAssigned");
    var assignedDetail = await ReadUnit(current, admin);
    Check("Details ownership matches list and retains metadata", assignedDetail.DealerName == assignedInfo.DealerName &&
        assignedDetail.CustomerName == assignedInfo.CustomerName && assignedDetail.SalespersonName == assignedInfo.SalespersonName &&
        assignedDetail.OwnershipStatus == assignedInfo.OwnershipStatus && assignedDetail.AccountId == customerA.Id &&
        assignedDetail.CreatedAt == assignedInfo.CreatedAt);
    var adminInventory = adminUnits.Single(u => u.Id == inventory.Id);
    Check("Admin-only unit correctly reports inventory", adminInventory.OwnershipStatus == "InInventory" &&
        adminInventory.DealerName == null && adminInventory.CustomerName == null && adminInventory.SalespersonName == null);
    Check("Unallocated unit without account is inventory", adminUnits.Single(u => u.Id == bareInventory.Id).OwnershipStatus == "InInventory");
    var stockInfo = adminUnits.Single(u => u.Id == dealerStock.Id);
    Check("Dealer stock is distinct from Nimatic inventory", stockInfo.OwnershipStatus == "DealerStock" && stockInfo.DealerName == da.Name && stockInfo.CustomerName == null);
    var customerOnlyInfo = adminUnits.Single(u => u.Id == customerOnly.Id);
    Check("Customer-only assignment retains confirmed ownership names", customerOnlyInfo.OwnershipStatus == "CustomerAssigned" &&
        customerOnlyInfo.CustomerName == ca.Name && customerOnlyInfo.AccountId == null);
    var legacyInfo = await ReadUnit(legacyCustomer, customerA);
    Check("Verified legacy account-only assignment displays customer without rewriting customer ID", legacyInfo.OwnershipStatus == "CustomerAssigned" &&
        legacyInfo.CustomerName == ca.Name && legacyInfo.CustomerId == null);
    Check("Conflicting unresolved unit is never treated as inventory", adminUnits.Single(u => u.Id == unresolved.Id).OwnershipStatus == "ReviewRequired");
    var badCustomerInfo = adminUnits.Single(u => u.Id == inconsistent.Id);
    Check("Conflicting customer name is not presented as confirmed", badCustomerInfo.OwnershipStatus == "ReviewRequired" && badCustomerInfo.CustomerName == null);
    var badSellerInfo = await ReadUnit(wrongSeller, dealerA);
    Check("Foreign salesperson name and ID suppressed even for visible unit", badSellerInfo.OwnershipStatus == "ReviewRequired" &&
        badSellerInfo.SalespersonName == null && badSellerInfo.SalespersonAccountId == null);
    var badAccountInfo = await ReadUnit(wrongAccount, dealerA);
    Check("Conflicting legacy foreign account suppressed while verified customer retained", badAccountInfo.OwnershipStatus == "ReviewRequired" &&
        badAccountInfo.AccountId == null && badAccountInfo.CustomerName == ca.Name);
    var dealerUnits = await ListUnits(dealerA);
    Check("Dealer dashboard includes only scoped units and names", dealerUnits.Any(u => u.Id == current.Id && u.DealerName == da.Name) &&
        !dealerUnits.Any(u => u.Id == other.Id || u.Id == inventory.Id || u.Id == unresolved.Id || u.DealerName == dbb.Name || u.SalespersonName == sellerB.Name));
    var sellerUnits = await ListUnits(sellerA);
    Check("Seller dashboard includes only their responsible unit", sellerUnits.Count == 1 && sellerUnits[0].Id == current.Id && sellerUnits[0].CustomerName == ca.Name);
    var customerUnits = await ListUnits(customerA);
    Check("Customer dashboard exposes only their authorized units and verified names", customerUnits.Any(u => u.Id == current.Id && u.SalespersonName == sellerA.Name) &&
        customerUnits.All(u => u.DealerName == da.Name && u.CustomerName == ca.Name && u.SalespersonName != sellerB.Name));
    await Call("Other dealer cannot read full unit ownership detail", HttpMethod.Get, $"/api/units/{current.Id}", dealerB, HttpStatusCode.NotFound);
    await Call("Other seller cannot read full unit ownership detail", HttpMethod.Get, $"/api/units/{current.Id}", otherSellerA, HttpStatusCode.NotFound);
    var accountUnitList = await GetJson($"/api/admin/accounts/{customerA.Id}/units", admin);
    Check("Admin account unit list includes shared ownership DTO", accountUnitList.EnumerateArray().Any(u => u.GetProperty("id").GetGuid() == current.Id &&
        u.GetProperty("dealerName").GetString() == da.Name && u.GetProperty("salespersonName").GetString() == sellerA.Name));
    using (var response = await Send(HttpMethod.Get, "/api/units", admin))
    {
        var body = await response.Content.ReadAsStringAsync();
        Check("Ownership response contains no account emails or password hashes", !body.Contains("passwordHash", StringComparison.OrdinalIgnoreCase) &&
            !body.Contains("@invalid.example", StringComparison.OrdinalIgnoreCase));
    }

    await Call("Customer cannot manually register devices",HttpMethod.Post,"/api/units",customerA,HttpStatusCode.Forbidden,new { inventory.MacAddress });
    await Call("Legacy direct claim disabled",HttpMethod.Post,"/api/units/claim",customerA,HttpStatusCode.Gone,new { current.MacAddress });
    await Call("Untrusted self-registration disabled",HttpMethod.Post,"/api/auth/register",null,HttpStatusCode.Gone,
        new { CustomerId=ca.Id, Email="never-created@example.invalid", Password="test-only", Name="Test" });
    await Call("Stale admin token cannot administer units",HttpMethod.Post,"/api/admin/units/assign",customerA,HttpStatusCode.Unauthorized,
        new { inventory.MacAddress, AccountId=dealerA.Id },"Admin");
    await Call("Stale admin token cannot remove account assignment",HttpMethod.Delete,
        $"/api/admin/accounts/{customerA.Id}/units/{current.Id}",customerA,HttpStatusCode.Unauthorized,role:"Admin");
    await Call("Dealer claim cannot override current database organization",HttpMethod.Post,"/api/dealer/units/assign",dealerA,HttpStatusCode.NotFound,
        new { other.MacAddress, AccountId=customerB.Id },dealerClaim:dbb.Id);
    await Assign("Dealer cannot take other dealer unit",dealerA,other,customerA,HttpStatusCode.NotFound);
    await Assign("Dealer cannot take admin inventory",dealerA,inventory,customerA,HttpStatusCode.NotFound);
    await Assign("Salesperson cannot take admin inventory",sellerA,inventory,customerA,HttpStatusCode.NotFound);
    await Assign("Dealer cannot assign outside its organization",dealerA,current,customerB,HttpStatusCode.Forbidden);
    await Assign("Dealer cannot make salesperson the owner",dealerA,current,sellerA,HttpStatusCode.Forbidden);
    await Assign("Salesperson cannot assign colleague's device",otherSellerA,current,secondCustomer,HttpStatusCode.NotFound);
    await Assign("Salesperson cannot assign other dealer's device",sellerA,other,customerA,HttpStatusCode.NotFound);
    await Assign("Salesperson cannot assign to another dealer's customer",sellerA,current,customerB,HttpStatusCode.Forbidden);
    await Assign("Admin must allocate dealer before customer",admin,inventory,customerA,HttpStatusCode.Conflict);
    await Assign("Admin allocates inventory to dealer",admin,inventory,dealerA,HttpStatusCode.OK);
    Check("Dashboard ownership changes from inventory to dealer stock", (await ReadUnit(inventory, dealerA)).OwnershipStatus == "DealerStock");
    await Status("Dealer can now see allocated inventory",inventory.Id,"device-status",dealerA,HttpStatusCode.OK);
    await Status("Customer cannot see dealer-only stock",inventory.Id,"device-status",customerA,HttpStatusCode.NotFound);
    await EditTank("Dealer cannot edit content on stock",inventory,dealerA,"Unused",HttpStatusCode.Conflict);
    await EditTank("Admin cannot set content on inventory",bareInventory,admin,"Unused",HttpStatusCode.Conflict);
    await Assign("Customer assignment requires a tank description",dealerA,inventory,customerA,HttpStatusCode.BadRequest,null);
    await Assign("Customer assignment rejects whitespace",dealerA,inventory,customerA,HttpStatusCode.BadRequest,"  ");
    await Assign("Customer assignment rejects overlong content",dealerA,inventory,customerA,HttpStatusCode.BadRequest,new string('X',121));
    await Assign("Customer assignment rejects embedded control characters",dealerA,inventory,customerA,HttpStatusCode.BadRequest,"Oil\nType");
    Check("Invalid descriptions leave ownership and content unchanged",(await ReadUnit(inventory,dealerA)).OwnershipStatus == "DealerStock" && await ReadTank(inventory,dealerA) == null);
    await Assign("Dealer allocates own stock to customer",dealerA,inventory,customerA,HttpStatusCode.OK,"  Hydraulic Oil ISO VG 46  ");
    Check("Dashboard ownership changes from dealer stock to customer", (await ReadUnit(inventory, customerA)).CustomerName == ca.Name);
    Check("Customer receives normalized content", await ReadTank(inventory,customerA) == "Hydraulic Oil ISO VG 46");
    await Status("Customer sees newly assigned device",inventory.Id,"device-status",customerA,HttpStatusCode.OK);

    Check("Legacy customer-assigned unit initially has no content",await ReadTank(current,admin) == null);
    await EditTank("Unauthenticated content edit rejected",current,null,"Oil",HttpStatusCode.Unauthorized);
    await EditTank("Customer cannot edit content",current,customerA,"Oil",HttpStatusCode.Forbidden);
    await EditTank("Other dealer cannot edit content",current,dealerB,"Oil",HttpStatusCode.NotFound);
    await EditTank("Unassigned seller cannot edit content",current,otherSellerA,"Oil",HttpStatusCode.NotFound);
    await EditTank("Admin must resolve inconsistent ownership before editing",wrongAccount,admin,"Oil",HttpStatusCode.Conflict);
    await EditTank("Dealer can add content to a verified legacy account-only assignment",legacyCustomer,dealerA,"Legacy oil",HttpStatusCode.NoContent);
    Check("Legacy customer receives saved content",await ReadTank(legacyCustomer,customerA) == "Legacy oil");
    await EditTank("Admin can edit assigned unit content",current,admin,"Admin oil",HttpStatusCode.NoContent);
    await EditTank("Dealer can edit assigned unit content",current,dealerA,"Dealer oil",HttpStatusCode.NoContent);
    await EditTank("Responsible seller can edit content",current,sellerA,"  Seller oil  ",HttpStatusCode.NoContent);
    await EditTank("Content edit rejects blank",current,sellerA," ",HttpStatusCode.BadRequest);
    await EditTank("Content edit rejects null",current,sellerA,null,HttpStatusCode.BadRequest);
    await EditTank("Content edit rejects overlong input",current,sellerA,new string('X',121),HttpStatusCode.BadRequest);
    await EditTank("Content edit rejects embedded NUL",current,sellerA,"Oil\0Type",HttpStatusCode.BadRequest);
    Check("All permitted roles see the most recent content",await ReadTank(current,admin) == "Seller oil" && await ReadTank(current,dealerA) == "Seller oil" && await ReadTank(current,sellerA) == "Seller oil" && await ReadTank(current,customerA) == "Seller oil");
    var contentList = await GetJson("/api/units",customerA);
    Check("Dashboard unit list exposes saved tank content",contentList.EnumerateArray().Single(u => u.GetProperty("id").GetGuid() == current.Id).GetProperty("tankContent").GetString() == "Seller oil");
    await EditTank("Maximum content length is accepted",current,sellerA,new string('X',120),HttpStatusCode.NoContent);
    Check("Maximum content length round-trips",(await ReadTank(current,customerA))?.Length == 120);

    await Call("Salesperson can edit own unit metadata",HttpMethod.Patch,$"/api/units/{current.Id}/details",sellerA,HttpStatusCode.NoContent,
        new { UnitName="Updated by seller", Location="Test location" });
    await Call("Salesperson cannot edit colleague's unit",HttpMethod.Patch,$"/api/units/{current.Id}/details",otherSellerA,HttpStatusCode.NotFound,
        new { UnitName="Must not change" });
    await Call("Salesperson cannot delete history",HttpMethod.Delete,$"/api/units/{current.Id}/measurements",sellerA,HttpStatusCode.Forbidden);
    Check("Unrelated metadata edit preserves content",(await ReadTank(current,sellerA))?.Length == 120);
    await Assign("Customer reassignment requires fresh content",sellerA,current,secondCustomer,HttpStatusCode.BadRequest,null);
    Check("Rejected reassignment leaves existing content and customer intact",(await ReadTank(current,customerA))?.Length == 120);
    await Assign("Salesperson assigns responsible unit to customer of own dealer",sellerA,current,secondCustomer,HttpStatusCode.OK,"New customer oil");
    Check("New customer sees only newly specified tank content",await ReadTank(current,secondCustomer) == "New customer oil");
    var movedInfo = await ReadUnit(current, sellerA);
    Check("Customer reassignment updates customer name while retaining salesperson", movedInfo.CustomerName == ca2.Name && movedInfo.SalespersonName == sellerA.Name);
    await Status("Previous customer no longer sees moved unit",current.Id,"device-status",customerA,HttpStatusCode.NotFound);
    await Status("New customer sees moved unit",current.Id,"device-status",secondCustomer,HttpStatusCode.OK);
    await Status("Salesperson retains responsibility after customer move",current.Id,"device-status",sellerA,HttpStatusCode.OK);
    using (var verify = new AppDbContext(options))
    {
        var moved = await verify.Units.SingleAsync(u => u.Id == current.Id);
        Check("Customer assignment does not change responsible seller or dealer",
            moved.CustomerId == ca2.Id && moved.AccountId == secondCustomer.Id &&
            moved.DealerId == da.Id && moved.SalespersonAccountId == sellerA.Id && moved.UnitName == "Updated by seller");
        Check("Assignment preserves historical measurements", await verify.Measurements.AnyAsync(m => m.UnitId == current.Id));
    }
    await Assign("Admin transfers stock between dealers",admin,current,dealerB,HttpStatusCode.OK);
    var transferredInfo = await ReadUnit(current, dealerB);
    Check("Dealer transfer exposes only new owner and clears old names", transferredInfo.DealerName == dbb.Name && transferredInfo.OwnershipStatus == "DealerStock" &&
        transferredInfo.CustomerName == null && transferredInfo.SalespersonName == null);
    await Status("Former dealer loses access",current.Id,"device-status",dealerA,HttpStatusCode.NotFound);
    await Status("Former salesperson loses access",current.Id,"device-status",sellerA,HttpStatusCode.NotFound);
    await Status("Former customer loses access",current.Id,"device-status",secondCustomer,HttpStatusCode.NotFound);
    await Status("New dealer gains access",current.Id,"device-status",dealerB,HttpStatusCode.OK);
    using (var verify = new AppDbContext(options))
    {
        var transferred = await verify.Units.SingleAsync(u => u.Id == current.Id);
        Check("Dealer transfer clears former customer and seller", transferred.DealerId == dbb.Id &&
            transferred.CustomerId is null && transferred.SalespersonAccountId is null && transferred.TankContent is null);
    }
    await Call("Admin returns unit to Nimatic inventory",HttpMethod.Delete,
        $"/api/admin/accounts/{dealerB.Id}/units/{current.Id}",admin,HttpStatusCode.NoContent);
    using (var verify = new AppDbContext(options))
    {
        var returned = await verify.Units.SingleAsync(u => u.Id == current.Id);
        Check("Inventory return clears all ownership and responsibility",
            returned.DealerId is null && returned.CustomerId is null && returned.AccountId is null && returned.SalespersonAccountId is null);
        Check("Inventory return preserves history", await verify.Measurements.AnyAsync(m => m.UnitId == current.Id));
    }
    await Status("Former dealer cannot see returned inventory",current.Id,"device-status",dealerB,HttpStatusCode.NotFound);
    Check("Returned inventory dashboard shows inventory without previous names", (await ReadUnit(current, admin)) is
        { OwnershipStatus: "InInventory", DealerName: null, CustomerName: null, SalespersonName: null });
    await Assign("Admin can assign an already allocated unit to a customer",admin,customerOnly,customerA,HttpStatusCode.OK,"Admin customer oil");
    Check("Admin assignment persists content",await ReadTank(customerOnly,customerA) == "Admin customer oil");
    await Call("Admin returns customer-assigned unit directly to inventory",HttpMethod.Delete,
        $"/api/admin/accounts/{customerA.Id}/units/{customerOnly.Id}",admin,HttpStatusCode.NoContent);
    Check("Direct inventory return clears content",await ReadTank(customerOnly,admin) == null);

    const string salespersons = "/api/dealer/salespersons";
    string Responsibility(Unit unit) => $"/api/dealer/units/{unit.Id}/salesperson";
    object Seller(Guid? id) => new { SalespersonAccountId = id };
    var newEmail = $"seller-{Guid.NewGuid():N}@example.invalid";
    const string tempPassword = "Test!Temporary2026";
    var create = new { Name = "  New Salesperson  ", Email = newEmail.ToUpperInvariant(), TempPassword = tempPassword,
        Role = "Admin", DealerId = dbb.Id, CustomerId = cb.Id };
    await Call("Unauthenticated seller creation rejected", HttpMethod.Post, salespersons, null, HttpStatusCode.Unauthorized, create);
    await Call("Customer cannot create sellers", HttpMethod.Post, salespersons, customerA, HttpStatusCode.Forbidden, create);
    await Call("Salesperson cannot create sellers", HttpMethod.Post, salespersons, sellerA, HttpStatusCode.Forbidden, create);
    await Call("Stale dealer role cannot create sellers", HttpMethod.Post, salespersons, customerA, HttpStatusCode.Unauthorized, create, "Dealer");
    await Call("Dealer rejects short temporary password", HttpMethod.Post, salespersons, dealerA, HttpStatusCode.BadRequest,
        new { Name = "Seller", Email = newEmail, TempPassword = "short" });
    await Call("Dealer rejects oversized UTF-8 bcrypt password", HttpMethod.Post, salespersons, dealerA, HttpStatusCode.BadRequest,
        new { Name = "Seller", Email = newEmail, TempPassword = new string('æ', 40) });
    await Call("Dealer rejects invalid seller email", HttpMethod.Post, salespersons, dealerA, HttpStatusCode.BadRequest,
        new { Name = "Seller", Email = "not-email", TempPassword = tempPassword });
    await Call("Dealer rejects blank seller name", HttpMethod.Post, salespersons, dealerA, HttpStatusCode.BadRequest,
        new { Name = "   ", Email = newEmail, TempPassword = tempPassword });
    await Call("Dealer creates salesperson with server-derived role and dealer", HttpMethod.Post, salespersons, dealerA,
        HttpStatusCode.Created, create, dealerClaim: dbb.Id);
    Account newSeller;
    using (var verify = new AppDbContext(options))
    {
        newSeller = await verify.Accounts.SingleAsync(a => a.Email == newEmail);
        Check("Created seller has only authenticated dealer and fixed salesperson role", newSeller.Role == AccountRole.Salesperson &&
            newSeller.DealerId == da.Id && newSeller.CustomerId == null && newSeller.Name == "New Salesperson");
        Check("Created seller password hashed and reset required", newSeller.PasswordHash != tempPassword &&
            BCrypt.Net.BCrypt.Verify(tempPassword, newSeller.PasswordHash) && newSeller.PasswordResetRequired);
    }
    await Call("Duplicate seller email rejected across dealers and casing", HttpMethod.Post, salespersons, dealerB, HttpStatusCode.Conflict, create);
    await Call("Existing customer email cannot be used for seller", HttpMethod.Post, salespersons, dealerA, HttpStatusCode.Conflict,
        new { Name = "Seller", Email = customerB.Email, TempPassword = tempPassword });
    var concurrentEmail = $"concurrent-{Guid.NewGuid():N}@example.invalid";
    var concurrentBody = new { Name = "Concurrent seller", Email = concurrentEmail, TempPassword = tempPassword };
    var responses = await Task.WhenAll(Send(HttpMethod.Post, salespersons, dealerA, concurrentBody),
        Send(HttpMethod.Post, salespersons, dealerB, concurrentBody));
    try
    {
        Check("Concurrent seller creation permits only one account", responses.Count(r => r.StatusCode == HttpStatusCode.Created) == 1 &&
            responses.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1);
    }
    finally { foreach (var response in responses) response.Dispose(); }
    var mixedEmail = $"mixed-{Guid.NewGuid():N}@example.invalid";
    var mixed = await Task.WhenAll(
        Send(HttpMethod.Post, salespersons, dealerA, new { Name = "Mixed seller", Email = mixedEmail, TempPassword = tempPassword }),
        Send(HttpMethod.Post, "/api/dealer/accounts", dealerB, new { Name = "Mixed customer", Email = mixedEmail, TempPassword = tempPassword,
            Role = AccountRole.Customer, CustomerId = cb.Id }));
    try
    {
        Check("Concurrent seller/customer creation cannot duplicate email", mixed.Count(r => r.IsSuccessStatusCode) == 1 &&
            mixed.Count(r => r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest) == 1);
        using var verify = new AppDbContext(options);
        Check("Exactly one mixed-workflow email is persisted", await verify.Accounts.CountAsync(a => a.Email == mixedEmail) == 1);
    }
    finally { foreach (var response in mixed) response.Dispose(); }
    var sellerList = await GetJson(salespersons, dealerA);
    Check("Dealer lists only own sellers", sellerList.EnumerateArray().Any(a => a.GetProperty("id").GetGuid() == newSeller.Id) &&
        !sellerList.EnumerateArray().Any(a => a.GetProperty("id").GetGuid() == sellerB.Id || a.GetProperty("id").GetGuid() == customerA.Id) &&
        !sellerList.GetRawText().Contains("passwordHash", StringComparison.OrdinalIgnoreCase));
    var otherDealerList = await GetJson(salespersons, dealerB);
    Check("Other dealer cannot list newly created seller", !otherDealerList.EnumerateArray().Any(a => a.GetProperty("id").GetGuid() == newSeller.Id));
    await Call("Seller cannot list dealer's sellers", HttpMethod.Get, salespersons, sellerA, HttpStatusCode.Forbidden);
    await Call("Foreign seller unit list hidden", HttpMethod.Get, $"{salespersons}/{sellerB.Id}/units", dealerA, HttpStatusCode.NotFound);
    await Call("Seller cannot appoint self", HttpMethod.Put, Responsibility(old), sellerA, HttpStatusCode.Forbidden, Seller(sellerA.Id));
    await Call("Admin inventory cannot receive seller via dealer", HttpMethod.Put, Responsibility(current), dealerA, HttpStatusCode.NotFound, Seller(sellerA.Id));
    await Call("Foreign dealer unit cannot receive seller", HttpMethod.Put, Responsibility(other), dealerA, HttpStatusCode.NotFound, Seller(sellerA.Id));
    await Call("Unresolved unit cannot receive salesperson", HttpMethod.Put, Responsibility(unresolved), dealerA, HttpStatusCode.NotFound, Seller(sellerA.Id));
    await Call("Foreign seller cannot be assigned", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NotFound, Seller(sellerB.Id));
    await Call("Customer account cannot be responsible seller", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NotFound, Seller(customerA.Id));
    await Call("Missing seller property cannot clear responsibility", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.BadRequest, new { });
    await Call("Dealer assigns first seller", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NoContent, Seller(newSeller.Id));
    await Status("Temporary-password seller cannot access assigned unit", old.Id, "device-status", newSeller, HttpStatusCode.Unauthorized);
    await Call("Temporary-password seller cannot list customer destinations", HttpMethod.Get, "/api/salesperson/customer-accounts", newSeller, HttpStatusCode.Unauthorized);
    await Call("Dealer can assign same seller to another unit", HttpMethod.Put, Responsibility(inventory), dealerA, HttpStatusCode.NoContent, Seller(newSeller.Id));
    sellerList = await GetJson(salespersons, dealerA);
    Check("Seller list counts assigned units", sellerList.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == newSeller.Id)
        .GetProperty("assignedUnitCount").GetInt32() == 2);
    var assignedUnits = await GetJson($"{salespersons}/{newSeller.Id}/units", dealerA);
    Check("Seller-specific list includes exactly responsible units", assignedUnits.EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToHashSet()
        .SetEquals(new[] { old.Id, inventory.Id }));
    await Call("Dealer transfers responsibility to colleague", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NoContent, Seller(sellerA.Id));
    Check("Dealer dashboard shows newly responsible salesperson", (await ReadUnit(old, dealerA)).SalespersonName == sellerA.Name);
    await Status("New responsible seller gains access", old.Id, "device-status", sellerA, HttpStatusCode.OK);
    await Call("Repeating same responsibility is safe", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NoContent, Seller(sellerA.Id));
    var destinations = await GetJson("/api/salesperson/customer-accounts", sellerA);
    Check("Salesperson destinations only own dealer customers", destinations.EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToHashSet()
        .SetEquals(new[] { customerA.Id, sameCustomer.Id, secondCustomer.Id }) && !destinations.GetRawText().Contains("email", StringComparison.OrdinalIgnoreCase));
    await Call("Customer cannot list seller destinations", HttpMethod.Get, "/api/salesperson/customer-accounts", customerA, HttpStatusCode.Forbidden);
    await Call("Dealer clears salesperson explicitly", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NoContent, Seller(null));
    Check("Removing salesperson clears display name without removing customer", (await ReadUnit(old, customerA)) is
        { SalespersonName: null, SalespersonAccountId: null, OwnershipStatus: "CustomerAssigned" });
    await Status("Previous seller immediately loses unit access", old.Id, "device-status", sellerA, HttpStatusCode.NotFound);
    await Status("Customer still sees unit after salesperson cleared", old.Id, "device-status", customerA, HttpStatusCode.OK);
    // The administration UI uses organization IDs and typed account-creation responses.
    using (var orgResponse = await Send(HttpMethod.Post, "/api/admin/dealers", admin, new { Name = "UI fixture dealer" }))
    {
        orgResponse.EnsureSuccessStatusCode();
        var org = await orgResponse.Content.ReadFromJsonAsync<JsonElement>();
        var orgId = org.GetProperty("id").GetGuid();
        using var dealerResponse = await Send(HttpMethod.Post, "/api/admin/accounts", admin, new {
            Name="UI fixture dealer account", Email=$"{Guid.NewGuid():N}@example.invalid", TempPassword=tempPassword, Role=AccountRole.Dealer, DealerId=orgId });
        dealerResponse.EnsureSuccessStatusCode();
        var dealerResult=await dealerResponse.Content.ReadFromJsonAsync<JsonElement>();
        Check("Admin creates dealer account from organization ID without prior dealer account", dealerResult.GetProperty("role").GetString()=="Dealer");
        using var customerResponse = await Send(HttpMethod.Post, "/api/admin/customers", admin, new { Name="UI fixture customer", DealerId=orgId });
        customerResponse.EnsureSuccessStatusCode();
        var customerResult=await customerResponse.Content.ReadFromJsonAsync<JsonElement>();
        using var accountResponse=await Send(HttpMethod.Post,"/api/admin/accounts",admin,new {
            Name="UI fixture customer account",Email=$"{Guid.NewGuid():N}@example.invalid",TempPassword=tempPassword,Role=AccountRole.Customer,
            DealerId=orgId,CustomerId=customerResult.GetProperty("id").GetGuid() });
        accountResponse.EnsureSuccessStatusCode();
        var accountResult=await accountResponse.Content.ReadFromJsonAsync<JsonElement>();
        Check("Admin creates customer account with matching organization IDs", accountResult.GetProperty("role").GetString()=="Customer");
    }
    using (var orgResponse=await Send(HttpMethod.Post,"/api/dealer/customers",dealerA,new { Name="UI fixture local customer", DealerId=dbb.Id }))
    {
        orgResponse.EnsureSuccessStatusCode();
        var org=await orgResponse.Content.ReadFromJsonAsync<JsonElement>();
        Check("Dealer customer creation returns own organization and minimal DTO", org.GetProperty("dealerId").GetGuid()==da.Id && !org.TryGetProperty("accounts",out _));
        using var accountResponse=await Send(HttpMethod.Post,"/api/dealer/accounts",dealerA,new {
            Name="UI fixture local account",Email=$"{Guid.NewGuid():N}@example.invalid",TempPassword=tempPassword,Role=AccountRole.Customer,CustomerId=org.GetProperty("id").GetGuid() });
        accountResponse.EnsureSuccessStatusCode();
        var result=await accountResponse.Content.ReadFromJsonAsync<JsonElement>();
        Check("Dealer customer account response uses frontend-compatible role string", result.GetProperty("role").GetString()=="Customer" && result.GetProperty("passwordResetRequired").GetBoolean());
    }
    using (var verify = new AppDbContext(options))
    {
        var untouched = await verify.Units.SingleAsync(u => u.Id == old.Id);
        Check("Responsibility changes preserve ownership, account and customer", untouched.SalespersonAccountId is null &&
            untouched.AccountId == customerA.Id && untouched.CustomerId == ca.Id && untouched.DealerId == da.Id);
        Check("Responsibility changes preserve measurement history", await verify.Measurements.AnyAsync(m => m.UnitId == old.Id && m.Depth == 44));
    }
    string Manage(Account target, bool asDealer=true) => $"/api/{(asDealer?"dealer":"admin")}/accounts/{target.Id}";
    object Active(bool isActive,long version=1) => new { IsActive=isActive, ExpectedVersion=version };
    object Edit(string name,string email,long version=1) => new { Name=name, Email=email, ExpectedVersion=version };
    object Reset(string password,long version=1) => new { TempPassword=password, ExpectedVersion=version };
    var dealerAccounts=await GetJson("/api/dealer/accounts",dealerA);
    var adminAccounts=await GetJson("/api/admin/accounts",admin);
    Check("Account lists expose status, concurrency version and management permission without hash",
        dealerAccounts.EnumerateArray().Single(a=>a.GetProperty("id").GetGuid()==newSeller.Id).GetProperty("canManage").GetBoolean() &&
        !dealerAccounts.EnumerateArray().Single(a=>a.GetProperty("id").GetGuid()==dealerA.Id).GetProperty("canManage").GetBoolean() &&
        adminAccounts.EnumerateArray().Single(a=>a.GetProperty("id").GetGuid()==admin.Id).GetProperty("isActive").GetBoolean() &&
        !adminAccounts.EnumerateArray().Single(a=>a.GetProperty("id").GetGuid()==admin.Id).GetProperty("canDeactivate").GetBoolean() &&
        !adminAccounts.GetRawText().Contains("passwordHash",StringComparison.OrdinalIgnoreCase));
    Check("Dealer account list returns verified organization display names",
        dealerAccounts.EnumerateArray().Single(a=>a.GetProperty("id").GetGuid()==newSeller.Id).GetProperty("dealerName").GetString()==da.Name&&
        dealerAccounts.EnumerateArray().Single(a=>a.GetProperty("id").GetGuid()==customerA.Id).GetProperty("customerName").GetString()==ca.Name);
    await Call("Unauthenticated account management denied",HttpMethod.Put,Manage(newSeller),null,HttpStatusCode.Unauthorized,Edit("Other",newSeller.Email));
    await Call("Customer cannot administer seller",HttpMethod.Put,Manage(newSeller),customerA,HttpStatusCode.Forbidden,Edit("Other",newSeller.Email));
    await Call("Salesperson cannot administer customer",HttpMethod.Put,Manage(customerA),sellerA,HttpStatusCode.Forbidden,Edit("Other",customerA.Email));
    await Call("Dealer cannot edit other dealer seller",HttpMethod.Put,Manage(sellerB),dealerA,HttpStatusCode.NotFound,Edit("Other",sellerB.Email));
    await Call("Dealer cannot reset other dealer customer's password",HttpMethod.Put,Manage(customerB)+"/password-reset",dealerA,HttpStatusCode.NotFound,Reset(tempPassword));
    await Call("Dealer cannot deactivate peer dealer account",HttpMethod.Put,Manage(dealerA)+"/status",dealerA,HttpStatusCode.NotFound,Active(false));
    await Call("Dealer cannot reset admin",HttpMethod.Put,Manage(admin)+"/password-reset",dealerA,HttpStatusCode.NotFound,Reset(tempPassword));
    await Call("Dealer cannot inspect foreign account assignments",HttpMethod.Get,Manage(sellerB)+"/assigned-units",dealerA,HttpStatusCode.NotFound);
    await Call("Admin cannot deactivate own account",HttpMethod.Put,Manage(admin,false)+"/status",admin,HttpStatusCode.Conflict,Active(false));
    await Call("Missing status cannot disable account",HttpMethod.Put,Manage(newSeller)+"/status",dealerA,HttpStatusCode.BadRequest,new{ExpectedVersion=1});
    await Call("Missing expected version rejected",HttpMethod.Put,Manage(newSeller)+"/status",dealerA,HttpStatusCode.BadRequest,new{IsActive=false});
    await Call("Overposted role rejected by update DTO",HttpMethod.Put,Manage(newSeller),dealerA,HttpStatusCode.BadRequest,new{Name="Other",Email=newSeller.Email,ExpectedVersion=1,Role="Admin"});
    await Call("Invalid email rejected",HttpMethod.Put,Manage(newSeller),dealerA,HttpStatusCode.BadRequest,Edit("Other","invalid"));
    await Call("Duplicate case-insensitive email rejected across organizations",HttpMethod.Put,Manage(newSeller),dealerA,HttpStatusCode.Conflict,Edit("Other",customerB.Email.ToUpperInvariant()));
    await Call("Invalid temporary password rejected",HttpMethod.Put,Manage(newSeller)+"/password-reset",dealerA,HttpStatusCode.BadRequest,Reset(new string('æ',40)));
    var renamedEmail=$"updated-{Guid.NewGuid():N}@example.invalid";
    await Call("Dealer edits own salesperson identity",HttpMethod.Put,Manage(newSeller),dealerA,HttpStatusCode.NoContent,Edit("  Renamed seller  ",renamedEmail.ToUpperInvariant()));
    Check("Seller dashboard ownership name updates",(await ReadUnit(inventory,dealerA)).SalespersonName=="Renamed seller");
    await Call("Stale version cannot overwrite identity",HttpMethod.Put,Manage(newSeller),dealerA,HttpStatusCode.Conflict,Edit("Stale",newSeller.Email));
    await Call("Unchanged identity is idempotent",HttpMethod.Put,Manage(newSeller),dealerA,HttpStatusCode.NoContent,Edit("Renamed seller",renamedEmail,2));
    await Call("Dealer deactivates own salesperson",HttpMethod.Put,Manage(newSeller)+"/status",dealerA,HttpStatusCode.NoContent,Active(false,2));
    await Call("Dealer deactivates own customer",HttpMethod.Put,Manage(secondCustomer)+"/status",dealerA,HttpStatusCode.NoContent,Active(false));
    await Call("Admin deactivates dealer",HttpMethod.Put,Manage(dealerB,false)+"/status",admin,HttpStatusCode.NoContent,Active(false));
    await Call("Inactive salesperson cannot receive new responsibility", HttpMethod.Put, Responsibility(old), dealerA, HttpStatusCode.NotFound, Seller(newSeller.Id));
    await Call("Inactive customer account cannot receive a unit", HttpMethod.Post, "/api/dealer/units/assign", dealerA, HttpStatusCode.NotFound, new { old.MacAddress, AccountId=secondCustomer.Id });
    await Call("Inactive dealer account cannot receive a unit", HttpMethod.Post, "/api/admin/units/assign", admin, HttpStatusCode.NotFound, new { old.MacAddress, AccountId=dealerB.Id });
    var activeDestinations=await GetJson("/api/salesperson/customer-accounts",sellerA);
    Check("Inactive account excluded from salesperson destinations",!activeDestinations.EnumerateArray().Any(a=>a.GetProperty("id").GetGuid()==secondCustomer.Id));
    var inactiveAssignments=await GetJson($"{salespersons}/{newSeller.Id}/units",dealerA);
    Check("Inactive salesperson remains visible with existing responsibility",inactiveAssignments.EnumerateArray().Any(a=>a.GetProperty("id").GetGuid()==inventory.Id));
    var managedUnits=await GetJson(Manage(newSeller)+"/assigned-units",dealerA);
    Check("Management assigned units include inactive salesperson responsibility",managedUnits.EnumerateArray().Any(a=>a.GetProperty("id").GetGuid()==inventory.Id));
    var adminManagedUnits=await GetJson(Manage(newSeller,false)+"/assigned-units",admin);
    Check("Admin may inspect same inactive seller assignments",adminManagedUnits.EnumerateArray().Any(a=>a.GetProperty("id").GetGuid()==inventory.Id));
    await Status("Inactive dealer cannot use existing token",other.Id,"device-status",dealerB,HttpStatusCode.Unauthorized);
    using(var verify=new AppDbContext(options))
    {
        var recipientIds=await UnitAccess.MeasurementRecipients(verify,inventory.Id).Select(a=>a.Id).ToListAsync();
        Check("Inactive seller excluded from live recipients without losing responsibility",!recipientIds.Contains(newSeller.Id));
    }
    var beforeInactiveTransfer=await ReadUnit(inventory,dealerA);
    await Call("Dealer transfers inactive seller responsibility to active colleague",HttpMethod.Put,Responsibility(inventory),dealerA,HttpStatusCode.NoContent,Seller(sellerA.Id));
    var afterInactiveTransfer=await ReadUnit(inventory,dealerA);
    Check("Transferring inactive seller preserves the customer and dealer",afterInactiveTransfer.SalespersonAccountId==sellerA.Id&&
        afterInactiveTransfer.CustomerId==beforeInactiveTransfer.CustomerId&&afterInactiveTransfer.DealerId==beforeInactiveTransfer.DealerId&&afterInactiveTransfer.AccountId==beforeInactiveTransfer.AccountId);
    await Call("Dealer resets inactive salesperson password without activating",HttpMethod.Put,Manage(newSeller)+"/password-reset",dealerA,HttpStatusCode.NoContent,Reset("Changed!Fixture2026",3));
    using(var verify=new AppDbContext(options))
    {
        var a=await verify.Accounts.SingleAsync(a=>a.Id==newSeller.Id);
        Check("Identity normalized, hashed reset persisted, role and organization unchanged",a.Email==renamedEmail&&a.Name=="Renamed seller"&&a.Role==AccountRole.Salesperson&&a.DealerId==da.Id&&a.CustomerId==null&&!a.IsActive&&a.PasswordResetRequired&&a.TokenVersion==4&&BCrypt.Net.BCrypt.Verify("Changed!Fixture2026",a.PasswordHash));
    }
    await Call("Admin reactivates salesperson",HttpMethod.Put,Manage(newSeller,false)+"/status",admin,HttpStatusCode.NoContent,Active(true,4));
    var concurrentEditEmail=$"edit-create-{Guid.NewGuid():N}@example.invalid";
    var edits=await Task.WhenAll(Send(HttpMethod.Put,Manage(otherSellerA),dealerA,Edit("Edited seller",concurrentEditEmail)),
        Send(HttpMethod.Post,"/api/admin/accounts",admin,new{Name="Competing admin",Email=concurrentEditEmail,TempPassword=tempPassword,Role=AccountRole.Admin}));
    try { Check("Concurrent creation and email edit cannot both succeed",edits.Count(r=>r.IsSuccessStatusCode)==1&&edits.Count(r=>r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)==1); }
    finally { foreach(var r in edits) r.Dispose(); }
    var otherAdmin=Make(AccountRole.Admin);
    using(var verify=new AppDbContext(options))
    {
        // Remove the possible extra pending admin from the contention fixture only.
        await verify.Accounts.Where(a=>a.Email==concurrentEditEmail&&a.Role==AccountRole.Admin).ExecuteDeleteAsync();
        verify.Accounts.Add(otherAdmin); await verify.SaveChangesAsync();
    }
    var competing=await Task.WhenAll(Send(HttpMethod.Put,Manage(otherAdmin,false)+"/status",admin,Active(false)),
        Send(HttpMethod.Put,Manage(admin,false)+"/status",otherAdmin,Active(false)));
    try
    {
        using var verify=new AppDbContext(options);
        Check("Concurrent reciprocal admin deactivation leaves one active admin",competing.Count(r=>r.StatusCode==HttpStatusCode.NoContent)==1&&
            await verify.Accounts.CountAsync(a=>a.Role==AccountRole.Admin&&a.IsActive)==1);
    }
    finally { foreach(var r in competing) r.Dispose(); }
    Console.WriteLine($"API checks passed: {passed}");
} finally{
    await app.StopAsync();
}
sealed class LocalTestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder){
    protected override Task<AuthenticateResult> HandleAuthenticateAsync(){
        if(!Request.Headers.TryGetValue("X-Test-Account",out var a)||!Request.Headers.TryGetValue("X-Test-Role",out var r))return Task.FromResult(AuthenticateResult.NoResult());
        var claims = new List<Claim>{new(ClaimTypes.NameIdentifier,a.ToString()),new(ClaimTypes.Role,r.ToString()),new(TokenService.TokenVersionClaim,"1")};
        if (Request.Headers.TryGetValue("X-Test-Dealer", out var dealer))
            claims.Add(new Claim("dealerId", dealer.ToString()));
        var user=new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user,Scheme.Name)));
    }
}
