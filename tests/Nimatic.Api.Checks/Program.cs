using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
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
Account Make(AccountRole role, Guid? dealer=null,Guid? customer=null)=>new(){Id=Guid.NewGuid(),Name="TEST API "+role,Role=role,Email=Guid.NewGuid()+"@invalid.example",PasswordHash="test-only",DealerId=dealer,CustomerId=customer};
var admin=Make(AccountRole.Admin);
var dealerA=Make(AccountRole.Dealer,da.Id);
var dealerB=Make(AccountRole.Dealer,dbb.Id);
var customerA=Make(AccountRole.Customer,null,ca.Id);
var customerB=Make(AccountRole.Customer,null,cb.Id);
Unit MakeUnit(Account account)=>new(){Id=Guid.NewGuid(),MacAddress=Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),AccountId=account.Id,CustomerId=account.CustomerId,UnitName="TEST API unit"};
var current=MakeUnit(customerA);
var old=MakeUnit(customerA);
var empty=MakeUnit(customerA);
var other=MakeUnit(customerB);
var at=new DateTime(2026,12,27,10,0,0,DateTimeKind.Utc);
var payloadJson=$$"""{"L":33,"C":5,"P":3.4,"T":23.5,"CSQ":99,"R":0,"D":"{{current.MacAddress}}","M":[1,0,1,5,0,1,0,110,9,10,0.5,"extra"],"TS":[1,43200,110,900,15768000,110]}""";
if(!MqttPayloadParser.TryParse(payloadJson,"IOT/"+current.MacAddress,out var payload,out var error)) throw new Exception(error);
await using(var db=new AppDbContext(options)){
    await db.Database.MigrateAsync();
    Check("Test database migration current",!(await db.Database.GetPendingMigrationsAsync()).Any());
    db.AddRange(da,dbb,ca,cb,admin,dealerA,dealerB,customerA,customerB,current,old,empty,other);
    db.Measurements.Add(MqttTelemetryMapper.CreateMeasurement(current.Id,payload,at));
    db.Measurements.Add(new Measurement{UnitId=old.Id,Depth=44,Restarts=1,Battery=3.3m,Temperature=20m,MeasuredAt=at.AddHours(-2)});
    var s=new UnitDeviceState{UnitId=current.Id};
    MqttTelemetryMapper.UpdateDeviceState(s,payload,payloadJson,at);
    db.UnitDeviceStates.Add(s);
    await db.SaveChangesAsync();
}
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Testing",Args=[]});
builder.Configuration.Sources.Clear();
builder.Configuration.AddInMemoryCollection();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddDbContext<AppDbContext>(o=>o.UseNpgsql(connection));
builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions,LocalTestAuth>("Test",_=>{});
builder.Services.AddAuthorization();
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(
    options => options.XmlRepository = new TestXmlRepository());
builder.Services.AddControllers().AddApplicationPart(typeof(UnitsController).Assembly);
await using var app=builder.Build();
app.UseAuthentication();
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
    Check("Latest measurement old and new fields round-trip",latest.Depth==33&&latest.Battery==3.4m&&latest.SignalQuality==99&&latest.NetworkRegistrationSeconds==0&&latest.RunMode==1&&latest.NextSleepSeconds==110&&latest.FillPercentage==65.9);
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
    await Status("Unauthenticated status rejected",current.Id,"device-status",null,HttpStatusCode.Unauthorized);
    await Status("Customer configuration forbidden",current.Id,"device-configuration",customerA,HttpStatusCode.Forbidden);
    await Status("Other customer's status hidden",current.Id,"device-status",customerB,HttpStatusCode.NotFound);
    await Status("Other dealer's status hidden",current.Id,"device-status",dealerB,HttpStatusCode.NotFound);
    await Status("Other dealer's configuration hidden",current.Id,"device-configuration",dealerB,HttpStatusCode.NotFound);
    await Status("Other customer's measurement history hidden",current.Id,"measurements",customerB,HttpStatusCode.NotFound);
    await Status("Stale admin claim cannot access another customer's status",other.Id,"device-status",customerA,HttpStatusCode.NotFound,"Admin");
    await Status("Stale admin claim cannot access configuration",current.Id,"device-configuration",customerA,HttpStatusCode.Forbidden,"Admin");
    await Status("Deleted or nonexistent account cannot access status",current.Id,"device-status",Make(AccountRole.Admin),HttpStatusCode.Unauthorized);
    await Status("Nonexistent unit returns not found",Guid.NewGuid(),"device-status",admin,HttpStatusCode.NotFound);
    await Status("Admin can see different organization's status",other.Id,"device-status",admin,HttpStatusCode.OK);
    Check("Partial configuration mapper preserves missing values",DeviceConfigurationMapper.MapMode("[1]") is {RunMode:1,ShortTest:null,FirmwareEpoch:null} && DeviceConfigurationMapper.MapTiming("[1]") is {MaxReboot:1,CurrentSleepSeconds:null});
    Check("Unavailable or malformed stored configuration handled",DeviceConfigurationMapper.MapMode(null)==null && DeviceConfigurationMapper.MapTiming("{}")==null);
    Console.WriteLine($"API checks passed: {passed}");
} finally{
    await app.StopAsync();
}
sealed class LocalTestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder){
    protected override Task<AuthenticateResult> HandleAuthenticateAsync(){
        if(!Request.Headers.TryGetValue("X-Test-Account",out var a)||!Request.Headers.TryGetValue("X-Test-Role",out var r))return Task.FromResult(AuthenticateResult.NoResult());
        var user=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,a.ToString()),new Claim(ClaimTypes.Role,r.ToString())},Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user,Scheme.Name)));
    }
}

