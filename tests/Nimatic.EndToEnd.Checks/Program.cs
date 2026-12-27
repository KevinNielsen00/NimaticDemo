using Backend.Controllers;
using Backend.Data;
using Backend.DTOs.Measurements;
using Backend.DTOs.Units;
using Backend.Hubs;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MQTTnet;
using Npgsql;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

await using var testDatabase = await LocalTestDatabase.CreateAsync();
var connectionString = testDatabase.ConnectionString;

var pass = "Test!" + Guid.NewGuid().ToString("N");
var signingKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
const string fixtureIssuer = "NimaticE2ELocal";

var mac = "02" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
var mqttOptions = new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1",51883).Build();
var mqttFactory = new MqttClientFactory();
using var publisher = mqttFactory.CreateMqttClient();

async Task Send(string topic, string raw)
{
    await publisher.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(raw).WithQualityOfServiceLevel(MQTTnet.Protocol.MqttQualityOfServiceLevel.AtLeastOnce).Build());
}
string Full(string macAddress, int depth, int csq) => JsonSerializer.Serialize(new { D=macAddress,L=depth,C=5,P=3.8m,T=19.5m,CSQ=csq,R=17,M=new decimal[]{1,0,1,7,0,1,0,15,819,25,2.5m},TS=new[]{4,86400,120,3600,172800,120}});

await using(var checkConnection = new NpgsqlConnection(connectionString))
{
    await checkConnection.OpenAsync();
    await using var verify = new NpgsqlCommand("select current_database() || ':' || current_user",checkConnection);
    if ((string?)await verify.ExecuteScalarAsync() != testDatabase.Name + ":nimatic_test") throw new Exception("Test DB guard failed");
    Console.WriteLine("Verified isolated test database");
}

var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development",Args=Array.Empty<string>()});
builder.Configuration.Sources.Clear();
var adminId=Guid.NewGuid();
builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{
    ["ConnectionStrings:DefaultConnection"]=connectionString,["Mqtt:Broker"]="127.0.0.1",["Mqtt:Port"]="51883",
    ["AdminAccountId"]=adminId.ToString(),["Jwt:Key"]=signingKey,["Jwt:Issuer"]=fixtureIssuer,["Jwt:Audience"]=fixtureIssuer
});
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();builder.Logging.AddSimpleConsole();builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("Backend.Services.MqttBackgroundService",LogLevel.Information);
builder.Services.AddDbContext<AppDbContext>(o=>o.UseNpgsql(connectionString));
builder.Services.AddControllers().AddApplicationPart(typeof(UnitsController).Assembly);
builder.Services.AddScoped<TokenService>();builder.Services.AddScoped<EmailService>();
builder.Services.AddDataProtection();
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(
    options => options.XmlRepository = new TestXmlRepository());
builder.Services.AddSignalR();builder.Services.AddHostedService<MqttBackgroundService>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>{
    o.RequireHttpsMetadata=false;
    o.TokenValidationParameters=new TokenValidationParameters{
        ValidateIssuer=true,ValidateAudience=true,ValidateIssuerSigningKey=true,ValidateLifetime=true,
        ValidIssuer=fixtureIssuer,ValidAudience=fixtureIssuer,IssuerSigningKey=new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ClockSkew=TimeSpan.Zero,RoleClaimType=System.Security.Claims.ClaimTypes.Role
    };
});
builder.Services.AddAuthorization();
await using var app=builder.Build();
app.UseAuthentication();app.UseAuthorization();app.MapControllers();app.MapHub<MeasurementHub>("/measurementHub");
var idSuffix=Guid.NewGuid().ToString("N")[..8];
Account NewAccount(string prefix,AccountRole role,Guid? dealer=null,Guid? customer=null)=>new(){Id=Guid.NewGuid(),Name="E2E "+prefix,Email=$"e2e-{prefix}-{idSuffix}@example.invalid",PasswordHash=BCrypt.Net.BCrypt.HashPassword(pass),Role=role,DealerId=dealer,CustomerId=customer};
var dealer=new Dealer{Name="E2E dealer "+idSuffix};var customer=new Customer{Name="E2E customer "+idSuffix,DealerId=dealer.Id};
var admin=NewAccount("admin",AccountRole.Admin);admin.Id=adminId;
var dealerAccount=NewAccount("dealer",AccountRole.Dealer,dealer.Id);
var customerAccount=NewAccount("customer",AccountRole.Customer,customer:customer.Id);
var outsider=NewAccount("outsider",AccountRole.Customer);
using(var scope=app.Services.CreateScope())
{
    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    db.Dealers.Add(dealer); db.Customers.Add(customer);db.Accounts.AddRange(admin,dealerAccount,customerAccount,outsider);
    await db.SaveChangesAsync();
}
await publisher.ConnectAsync(mqttOptions);
await app.StartAsync();
var apiUrl=app.Urls.Single();
using var http=new HttpClient{BaseAddress=new Uri(apiUrl)};
async Task<HttpClient> Login(Account a)
{
    var r=await http.PostAsJsonAsync("/api/auth/login",new { email=a.Email,password=pass});r.EnsureSuccessStatusCode();
    var data=await r.Content.ReadFromJsonAsync<JsonElement>();
    var token=data.GetProperty("token").GetString()!;
    return new HttpClient{BaseAddress=new Uri(apiUrl),DefaultRequestHeaders={Authorization=new AuthenticationHeaderValue("Bearer",token)}};
}
using var adminHttp=await Login(admin);using var dealerHttp=await Login(dealerAccount);using var customerHttp=await Login(customerAccount);using var outsiderHttp=await Login(outsider);
int passed=0;
void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);passed++;}
Check(true,"real login for all four roles/fixtures");
await using var hub=new HubConnectionBuilder().WithUrl(apiUrl+"/measurementHub",o=>o.AccessTokenProvider=()=>Task.FromResult(adminHttp.DefaultRequestHeaders.Authorization?.Parameter)).Build();
var events=Channel.CreateUnbounded<Guid>();
hub.On<Guid>("MeasurementUpdated",id=>events.Writer.TryWrite(id));
await hub.StartAsync();
await Task.Delay(1500);
async Task<Guid> Event()
{
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    return await events.Reader.ReadAsync(timeout.Token);
}
async Task<T> Get<T>(HttpClient client,string path)=>await client.GetFromJsonAsync<T>(path)??throw new Exception("Empty response "+path);

await Send("IOT", "{\"D\":"+mac+",\"L\":42,\"C\":1,\"P\":3.7,\"T\":20}");
var unitId=await Event();
using(var scope=app.Services.CreateScope())
{
    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();var unit=await db.Units.SingleAsync(u=>u.Id==unitId);
    Check(unit.MacAddress==mac&&unit.AccountId==adminId,"legacy MQTT auto-created unit for configured admin");
    var m=await db.Measurements.SingleAsync(m=>m.UnitId==unitId);
    Check(m.Depth==42&&m.SignalQuality==null&&m.RunMode==null,"legacy measurement stored with nullable telemetry");
    unit.AccountId=customerAccount.Id;unit.CustomerId=customer.Id;unit.UnitName="E2E test "+idSuffix;await db.SaveChangesAsync();
}
var path=$"/api/units/{unitId}";
var raw=Full(mac,65,25);
await Send("IOT/"+mac,raw);
Check(await Event()==unitId,"SignalR actual update after full R8.1.9 MQTT message");
var latest=await Get<MeasurementDto>(adminHttp,path+"/latest");
Check(latest.Depth==65&&latest.SignalQuality==25&&latest.NetworkRegistrationSeconds==17&&latest.RunMode==1&&latest.NextSleepSeconds==120,"latest endpoint new telemetry");
var state=await Get<UnitDeviceStatusDto>(customerHttp,path+"/device-status");
Check(state.RunMode==1&&state.NextSleepSeconds==120&&state.LastSeenAt.HasValue&&state.ExpectedNextWakeAt==state.LastSeenAt.Value.AddSeconds(120),"customer status and estimated wake");
var cfg=await Get<UnitDeviceConfigurationDto>(adminHttp,path+"/device-configuration");
Check(cfg.FirmwareEpoch==819&&cfg.ModeConfiguration?.DistanceDeltaMm==25&&cfg.ModeConfiguration?.TemperatureDeltaC==2.5m&&cfg.TimingConfiguration?.NormalSleepSeconds==86400&&cfg.TimingConfiguration?.CurrentSleepSeconds==120,"admin receives mapped M/TS fields");
var dealerCfg=await Get<UnitDeviceConfigurationDto>(dealerHttp,path+"/device-configuration");
Check(dealerCfg.FirmwareEpoch==819,"assigned dealer gets configuration");
Check((await customerHttp.GetAsync(path+"/device-configuration")).StatusCode==HttpStatusCode.Forbidden,"customer denied technical configuration");
Check((await outsiderHttp.GetAsync(path+"/device-status")).StatusCode==HttpStatusCode.NotFound,"unassigned customer denied device status");
Check((await http.GetAsync(path+"/device-status")).StatusCode==HttpStatusCode.Unauthorized,"anonymous denied status");
using(var scope=app.Services.CreateScope())
{
    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var saved=await db.UnitDeviceStates.SingleAsync(s=>s.UnitId==unitId);
    Check(saved.LastPayload==raw&&saved.ModeConfiguration!=null&&saved.TimingConfiguration!=null,"PostgreSQL raw payload and both JSONB configs saved");
}
await Send("IOT/"+mac,Full(mac,66,100));
await Send("IOT/"+mac,"{not-json}");
await Send("IOT/FFFFFFFFFFFF",Full(mac,66,25));
await Send("IOT/"+mac,JsonSerializer.Serialize(new{D=mac,L=50,C=3,P=3.6m,T=18}));
Check(await Event()==unitId,"valid legacy-after-new received");
var history=await Get<List<MeasurementDto>>(customerHttp,path+"/measurements");
Check(history.Count==3&&history[0].Depth==50&&history[0].SignalQuality==null,"invalid payloads rejected and prior history preserved");
var previous=await Get<UnitDeviceConfigurationDto>(adminHttp,path+"/device-configuration");
Check(previous.FirmwareEpoch==819&&previous.ModeConfigurationReceivedAt==cfg.ModeConfigurationReceivedAt&&previous.TimingConfigurationReceivedAt==cfg.TimingConfigurationReceivedAt,"legacy message preserves last reported configuration");
var noWake=await Get<UnitDeviceStatusDto>(customerHttp,path+"/device-status");
Check(noWake.NextSleepSeconds==null&&noWake.ExpectedNextWakeAt==null,"legacy message does not claim a future wake");
await Send("IOT/"+mac,Full(mac,65,25));
Check(await Event()==unitId,"new telemetry resumes after legacy");
var finalHistory=await Get<List<MeasurementDto>>(adminHttp,path+"/measurements");
Check(finalHistory.Count==4&&finalHistory[0].SignalQuality==25,"history contains all valid MQTT messages");
Console.WriteLine($"End-to-end checks passed: {passed}");
await hub.StopAsync();
await app.StopAsync();

