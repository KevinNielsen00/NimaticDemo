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
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Frontend.Services;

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
app.UseRouting();app.UseAuthentication();app.UseMiddleware<AccountSessionMiddleware>();app.UseAuthorization();app.MapControllers();app.MapHub<MeasurementHub>("/measurementHub",o=>o.CloseOnAuthenticationExpiration=true);
var idSuffix=Guid.NewGuid().ToString("N")[..8];
Account NewAccount(string prefix,AccountRole role,Guid? dealer=null,Guid? customer=null)=>new(){Id=Guid.NewGuid(),Name="E2E "+prefix,Email=$"e2e-{prefix}-{idSuffix}@example.invalid",PasswordHash=BCrypt.Net.BCrypt.HashPassword(pass),Role=role,DealerId=dealer,CustomerId=customer};
var dealer=new Dealer{Name="E2E dealer "+idSuffix};var customer=new Customer{Name="E2E customer "+idSuffix,DealerId=dealer.Id};
var admin=NewAccount("admin",AccountRole.Admin);admin.Id=adminId;
var dealerAccount=NewAccount("dealer",AccountRole.Dealer,dealer.Id);
var customerAccount=NewAccount("customer",AccountRole.Customer,customer:customer.Id);
var outsider=NewAccount("outsider",AccountRole.Customer);
var secondCustomer=new Customer{Name="E2E second customer "+idSuffix,DealerId=dealer.Id};
var secondCustomerAccount=NewAccount("second-customer",AccountRole.Customer,customer:secondCustomer.Id);
using(var scope=app.Services.CreateScope())
{
    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    db.Dealers.Add(dealer); db.Customers.AddRange(customer,secondCustomer);db.Accounts.AddRange(admin,dealerAccount,customerAccount,outsider,secondCustomerAccount);
    await db.SaveChangesAsync();
}
await publisher.ConnectAsync(mqttOptions);
await app.StartAsync();
var apiUrl=app.Urls.Single();
// Interactive acceptance uses the same isolated database and loopback broker.
// The control directory contains only synthetic fixture information and a stop signal.
if (args.Contains("--browser-preview"))
{
    var control = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nimatic-browser-" + Guid.NewGuid().ToString("N")));
    var otherMac = "02" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
    await Send("IOT/"+mac, Full(mac,42,25));
    await Send("IOT/"+otherMac, Full(otherMac,30,17));
    Guid[] fixtureUnits = [];
    for (var attempt=0;attempt<80;attempt++)
    {
        using var scope=app.Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
        fixtureUnits=await db.Units.Where(u=>u.MacAddress==mac || u.MacAddress==otherMac).Select(u=>u.Id).ToArrayAsync();
        if(fixtureUnits.Length==2) break;
        await Task.Delay(250);
    }
    if(fixtureUnits.Length!=2) throw new Exception("Preview MQTT fixture did not arrive");
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var primary = await db.Units.Where(u => u.MacAddress == mac).Select(u => u.Id).SingleAsync();
        await HistoryAcceptance.SeedAsync(db, primary, 136);
    }
    Console.WriteLine("BROWSER_PREVIEW "+JsonSerializer.Serialize(new{ Api=apiUrl, Control=control.FullName, Password=pass,
        Admin=admin.Email, Dealer=dealerAccount.Email, Customer=customerAccount.Email, SecondCustomer=secondCustomerAccount.Email, Outsider=outsider.Email,
        DealerName=dealer.Name, CustomerName=customer.Name, SecondCustomerName=secondCustomer.Name, Mac=mac, OtherMac=otherMac, HistoryCount=137 }));
    try
    {
        var end=DateTime.UtcNow.AddMinutes(25);
        while(DateTime.UtcNow<end && !File.Exists(Path.Combine(control.FullName,"stop")))
        {
            var trigger=Path.Combine(control.FullName,"publish");
            if(File.Exists(trigger))
            {
                File.Delete(trigger); await Send("IOT/"+mac,Full(mac,77,5));
                Console.WriteLine("Published browser fixture measurement");
            }
            await Task.Delay(250);
        }
    }
    finally { await app.StopAsync(); }
    return;
}
using var http=new HttpClient{BaseAddress=new Uri(apiUrl)};
async Task<HttpClient> Login(Account a, string? password=null, bool? mustChange=null)
{
    var r=await http.PostAsJsonAsync("/api/auth/login",new { email=a.Email,password=password??pass});r.EnsureSuccessStatusCode();
    var data=await r.Content.ReadFromJsonAsync<JsonElement>();
    if(mustChange.HasValue && data.GetProperty("mustChangePassword").GetBoolean()!=mustChange.Value)
        throw new Exception("Unexpected password reset flag for "+a.Email);
    var token=data.GetProperty("token").GetString()!;
    return new HttpClient{BaseAddress=new Uri(apiUrl),DefaultRequestHeaders={Authorization=new AuthenticationHeaderValue("Bearer",token)}};
}
using var adminHttp=await Login(admin);using var dealerHttp=await Login(dealerAccount);using var customerHttp=await Login(customerAccount);using var outsiderHttp=await Login(outsider);
if (args.Contains("--history-benchmark"))
{
    try { await HistoryAcceptance.RunBenchmarkAsync(app, apiUrl, customerHttp, dealer.Id, customer.Id, customerAccount.Id, connectionString); }
    finally { await app.StopAsync(); }
    return;
}
int passed=0;
void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);passed++;}
Check(true,"real login for all four roles/fixtures");
// Old seed passwords must be rejected even when a renamed account still has
// a matching hash. This synthetic account has no organization or device scope.
foreach (var retiredPassword in new[] { "Admin123!", "Dealer123!", "Customer123!" })
{
    var retired = NewAccount("retired-" + Guid.NewGuid().ToString("N")[..8], AccountRole.Customer);
    retired.PasswordHash = BCrypt.Net.BCrypt.HashPassword(retiredPassword);
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Accounts.Add(retired);
        await db.SaveChangesAsync();
    }
    using var denied = await http.PostAsJsonAsync("/api/auth/login", new { email=retired.Email, password=retiredPassword });
    Check(denied.StatusCode == HttpStatusCode.Unauthorized, "retired default password rejected despite matching stored hash");
    using var rejectedChange = await adminHttp.PutAsJsonAsync("/api/auth/change-password", new { CurrentPassword=pass, NewPassword=retiredPassword });
    Check(rejectedChange.StatusCode == HttpStatusCode.BadRequest, "retired default password cannot be selected as new password");
    using var rejectedCreate = await adminHttp.PostAsJsonAsync("/api/admin/accounts", new { Name="Retired password fixture", Email="reject-"+Guid.NewGuid().ToString("N")+"@example.invalid", Role=AccountRole.Admin, TempPassword=retiredPassword });
    Check(rejectedCreate.StatusCode == HttpStatusCode.BadRequest, "retired default password cannot be used to create account");
    using var rejectedReset = await adminHttp.PutAsJsonAsync($"/api/admin/accounts/{retired.Id}/password-reset", new { TempPassword=retiredPassword, ExpectedVersion=1L });
    Check(rejectedReset.StatusCode == HttpStatusCode.BadRequest, "retired default password cannot be used for admin password reset");
}
// Re-create a correctly signed pre-upgrade token without the version claim.
var originalJwt = new JwtSecurityTokenHandler().ReadJwtToken(adminHttp.DefaultRequestHeaders.Authorization!.Parameter);
var oldFormat = new JwtSecurityToken(fixtureIssuer, fixtureIssuer,
    originalJwt.Claims.Where(c => c.Type != TokenService.TokenVersionClaim && c.Type != "exp" && c.Type != "iss" && c.Type != "aud"),
    expires:DateTime.UtcNow.AddMinutes(10), signingCredentials:new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),SecurityAlgorithms.HmacSha256));
using var oldFormatClient = new HttpClient { BaseAddress = new Uri(apiUrl), DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer",new JwtSecurityTokenHandler().WriteToken(oldFormat)) } };
Check((await oldFormatClient.GetAsync("/api/settings")).StatusCode==HttpStatusCode.Unauthorized,"signed pre-version JWT rejected on settings endpoint");
async Task<(HubConnection Connection, Channel<Guid> Events)> Listen(HttpClient client)
{
    var connection=new HubConnectionBuilder().WithUrl(apiUrl+"/measurementHub",o=>o.AccessTokenProvider=()=>Task.FromResult(client.DefaultRequestHeaders.Authorization?.Parameter)).Build();
    var received=Channel.CreateUnbounded<Guid>();
    connection.On<Guid>("MeasurementUpdated",id=>received.Writer.TryWrite(id));
    await connection.StartAsync();
    return (connection,received);
}
async Task<Guid> ReadEvent(Channel<Guid> received)
{
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    return await received.Reader.ReadAsync(timeout.Token);
}
await using(var anonymousHub=new HubConnectionBuilder().WithUrl(apiUrl+"/measurementHub").Build())
{
    var denied=false;
    try { await anonymousHub.StartAsync(); }
    catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.Unauthorized) { denied=true; }
    Check(denied,"anonymous SignalR negotiation denied");
}
var dealerLive=await Listen(dealerHttp); await using var dealerConnection=dealerLive.Connection;
var customerLive=await Listen(customerHttp); await using var customerConnection=customerLive.Connection;
var outsiderLive=await Listen(outsiderHttp); await using var outsiderConnection=outsiderLive.Connection;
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
await Task.Delay(350);
Check(!dealerLive.Events.Reader.TryRead(out _)&&!customerLive.Events.Reader.TryRead(out _)&&!outsiderLive.Events.Reader.TryRead(out _),"inventory SignalR event withheld from non-admin accounts");
using(var scope=app.Services.CreateScope())
{
    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();var unit=await db.Units.SingleAsync(u=>u.Id==unitId);
    Check(unit.MacAddress==mac&&unit.AccountId==adminId,"legacy MQTT auto-created unit for configured admin");
    var m=await db.Measurements.SingleAsync(m=>m.UnitId==unitId);
    Check(m.Depth==42&&m.SignalQuality==null&&m.RunMode==null,"legacy measurement stored with nullable telemetry");
}
var ownerPath=$"/api/units/{unitId}";
Check((await Get<UnitDto>(adminHttp,ownerPath)) is { OwnershipStatus:"InInventory", DealerName:null, CustomerName:null, SalespersonName:null },
    "MQTT auto-created device appears as Nimatic inventory");
Check((await adminHttp.PostAsJsonAsync("/api/admin/units/assign",new{MacAddress=mac,AccountId=dealerAccount.Id})).IsSuccessStatusCode,"Admin allocates MQTT-created inventory to dealer via JWT/API");
var dealerOwned=await Get<UnitDto>(dealerHttp,ownerPath);
Check(dealerOwned.DealerName==dealer.Name&&dealerOwned.OwnershipStatus=="DealerStock"&&dealerOwned.CustomerName==null,"MQTT-created unit returns dealer ownership via real JWT");
Check((await dealerHttp.PostAsJsonAsync("/api/dealer/units/assign",new{MacAddress=mac,AccountId=customerAccount.Id,UnitName="E2E test "+idSuffix,TankContent="Hydraulic Oil ISO VG 46"})).IsSuccessStatusCode,"Dealer assigns MQTT-created unit to customer via JWT/API");
var path=$"/api/units/{unitId}";
var sellerEmail=$"e2e-seller-{idSuffix}@example.invalid";
using var sellerCreated=await dealerHttp.PostAsJsonAsync("/api/dealer/salespersons",new{Name="E2E seller",Email=sellerEmail,TempPassword=pass});
Check(sellerCreated.StatusCode==HttpStatusCode.Created,"Dealer creates salesperson using actual JWT");
var sellerJson=await sellerCreated.Content.ReadFromJsonAsync<JsonElement>();
var seller=new Account{Id=sellerJson.GetProperty("id").GetGuid(),Email=sellerEmail};
using var sellerTempHttp=await Login(seller,mustChange:true);
Check((await dealerHttp.PutAsJsonAsync($"/api/dealer/units/{unitId}/salesperson",new{SalespersonAccountId=seller.Id})).StatusCode==HttpStatusCode.NoContent,"Dealer assigns salesperson responsibility using actual JWT");
Check((await sellerTempHttp.GetAsync(path+"/device-status")).StatusCode==HttpStatusCode.Unauthorized,"New seller must change temporary password before unit access");
var changedPassword="Changed!"+Guid.NewGuid().ToString("N");
Check((await sellerTempHttp.PutAsJsonAsync("/api/auth/change-password",new{NewPassword=changedPassword})).StatusCode==HttpStatusCode.NoContent,"Seller changes temporary password through auth API");
Check((await sellerTempHttp.GetAsync(path+"/device-status")).StatusCode==HttpStatusCode.Unauthorized,"Temporary-login token remains restricted after password change");
using var sellerHttp=await Login(seller,changedPassword,mustChange:false);
var sellerLive=await Listen(sellerHttp); await using var sellerConnection=sellerLive.Connection;
Check((await sellerHttp.GetAsync(path+"/device-status")).IsSuccessStatusCode,"Seller accesses assigned MQTT device with real JWT after password change");
var sellerDashboard=await Get<List<UnitDto>>(sellerHttp,"/api/units");
Check(sellerDashboard.Count==1&&sellerDashboard[0].Id==unitId&&sellerDashboard[0].DealerName==dealer.Name&&
    sellerDashboard[0].CustomerName==customer.Name&&sellerDashboard[0].SalespersonName=="E2E seller","Seller dashboard includes all verified ownership names via real JWT");
Check((await sellerHttp.PostAsJsonAsync("/api/salesperson/units/assign",new{MacAddress=mac,AccountId=secondCustomerAccount.Id,TankContent="Second customer oil"})).IsSuccessStatusCode,"Responsible seller assigns unit to another customer in own dealer");
Check((await Get<UnitDto>(sellerHttp,ownerPath)).CustomerName==secondCustomer.Name,"Seller receives updated customer name after assignment");
Check((await customerHttp.GetAsync(path+"/device-status")).StatusCode==HttpStatusCode.NotFound,"Original customer loses access after seller assignment");
Check((await sellerHttp.PostAsJsonAsync("/api/salesperson/units/assign",new{MacAddress=mac,AccountId=customerAccount.Id,TankContent="Original customer oil"})).IsSuccessStatusCode,"Seller reassigns unit to original customer without losing responsibility");
Check((await sellerHttp.PatchAsJsonAsync(path+"/tank-content",new{TankContent="Updated oil"})).StatusCode==HttpStatusCode.NoContent,"Responsible seller edits tank content with real JWT");
Check((await customerHttp.PatchAsJsonAsync(path+"/tank-content",new{TankContent="Forbidden edit"})).StatusCode==HttpStatusCode.Forbidden,"Customer cannot edit tank content with real JWT");
var raw=Full(mac,65,25);
await Task.Delay(350);
await Send("IOT/"+mac,raw);
Check(await Event()==unitId,"SignalR actual update after full R8.1.9 MQTT message");
Check(await ReadEvent(dealerLive.Events)==unitId&&await ReadEvent(customerLive.Events)==unitId&&await ReadEvent(sellerLive.Events)==unitId,"assigned dealer, customer and seller receive actual SignalR update");
await Task.Delay(350);
Check(!outsiderLive.Events.Reader.TryRead(out _),"unassigned account receives no SignalR unit ID");
var latest=await Get<MeasurementDto>(adminHttp,path+"/latest");
Check((await Get<UnitDto>(customerHttp,ownerPath)).TankContent=="Updated oil","MQTT updates preserve manually entered tank content");
Check(latest.Depth==65&&latest.SignalQuality==25&&latest.NetworkRegistrationSeconds==17&&latest.RunMode==1&&latest.NextSleepSeconds==120,"latest endpoint new telemetry");
var state=await Get<UnitDeviceStatusDto>(customerHttp,path+"/device-status");
Check(state.RunMode==1&&state.NextSleepSeconds==120&&state.LastSeenAt.HasValue&&state.ExpectedNextWakeAt==state.LastSeenAt.Value.AddSeconds(120),"customer status and estimated wake");
var cfg=await Get<UnitDeviceConfigurationDto>(adminHttp,path+"/device-configuration");
Check(cfg.FirmwareEpoch==819&&cfg.ModeConfiguration?.DistanceDeltaMm==25&&cfg.ModeConfiguration?.TemperatureDeltaC==2.5m&&cfg.TimingConfiguration?.NormalSleepSeconds==86400&&cfg.TimingConfiguration?.CurrentSleepSeconds==120,"admin receives mapped M/TS fields");
var dealerCfg=await Get<UnitDeviceConfigurationDto>(dealerHttp,path+"/device-configuration");
Check(dealerCfg.FirmwareEpoch==819,"assigned dealer gets configuration");
var sellerCfg=await Get<UnitDeviceConfigurationDto>(sellerHttp,path+"/device-configuration");
Check(sellerCfg.FirmwareEpoch==819,"assigned salesperson gets updated device configuration");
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
Check(await ReadEvent(dealerLive.Events)==unitId&&await ReadEvent(customerLive.Events)==unitId&&await ReadEvent(sellerLive.Events)==unitId,"scoped live notifications continue for legacy messages");
var history=await Get<List<MeasurementDto>>(customerHttp,path+"/measurements");
Check(history.Count==3&&history[0].Depth==50&&history[0].SignalQuality==null,"invalid payloads rejected and prior history preserved");
var previous=await Get<UnitDeviceConfigurationDto>(adminHttp,path+"/device-configuration");
Check(previous.FirmwareEpoch==819&&previous.ModeConfigurationReceivedAt==cfg.ModeConfigurationReceivedAt&&previous.TimingConfigurationReceivedAt==cfg.TimingConfigurationReceivedAt,"legacy message preserves last reported configuration");
var noWake=await Get<UnitDeviceStatusDto>(customerHttp,path+"/device-status");
Check(noWake.NextSleepSeconds==null&&noWake.ExpectedNextWakeAt==null,"legacy message does not claim a future wake");
await Send("IOT/"+mac,Full(mac,65,25));
Check(await Event()==unitId,"new telemetry resumes after legacy");
Check(await ReadEvent(dealerLive.Events)==unitId&&await ReadEvent(customerLive.Events)==unitId&&await ReadEvent(sellerLive.Events)==unitId,"assigned connections remain live");
var finalHistory=await Get<List<MeasurementDto>>(adminHttp,path+"/measurements");
Check(finalHistory.Count==4&&finalHistory[0].SignalQuality==25,"history contains all valid MQTT messages");
var pageHistory = await Get<MeasurementPageDto>(customerHttp,path+"/measurements/page");
Check(pageHistory.TotalCount == 4 && pageHistory.Items[0].Depth == 65 && pageHistory.Items.All(m => m.NetworkRegistrationSeconds == null),"real JWT paginated history includes latest MQTT row and customer redaction");
await using var csvProxy = await HistoryAcceptance.StartProxyAsync(apiUrl);
using var csvBrowser = new HttpClient { BaseAddress = new Uri(csvProxy.Urls.Single()) };
var downloads = csvProxy.Services.GetRequiredService<MeasurementDownloadService>();
using (var lease = downloads.Create(unitId,"UTC",customerHttp.DefaultRequestHeaders.Authorization!.Parameter!))
using (var request = HistoryAcceptance.DownloadRequest(lease.Key))
using (var response = await csvBrowser.SendAsync(request,HttpCompletionOption.ResponseHeadersRead))
{
    var lines = (await response.Content.ReadAsStringAsync()).TrimStart('\uFEFF').Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
    Check(response.IsSuccessStatusCode && await lease.Completion && lines.Length == 5 && lines.All(line => line.Split(';').Length == 9),"native proxy with real customer JWT transmits all MQTT history without technical registration");
}
using (var response = await sellerHttp.GetAsync(path+"/measurements/export"))
    Check(response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync()).Contains("Network Registration (s)"),"assigned salesperson real JWT exports own unit");
using (var response = await outsiderHttp.GetAsync(path+"/measurements/export"))
    Check(response.StatusCode == HttpStatusCode.NotFound,"outsider JWT cannot export another unit");
Check((await dealerHttp.PutAsJsonAsync($"/api/dealer/units/{unitId}/salesperson",new{SalespersonAccountId=(Guid?)null})).StatusCode==HttpStatusCode.NoContent,"Dealer removes seller responsibility via real JWT");
Check((await sellerHttp.GetAsync(path+"/measurements")).StatusCode==HttpStatusCode.NotFound,"Existing seller JWT no longer permits unit access");
Check((await sellerHttp.GetAsync(path+"/measurements/export")).StatusCode==HttpStatusCode.NotFound,"removed seller JWT cannot export previous responsibility");
Check((await customerHttp.GetAsync(path+"/measurements")).IsSuccessStatusCode,"Customer retains access and history after seller responsibility removal");
var finalOwner=await Get<UnitDto>(customerHttp,ownerPath);
Check(finalOwner.CustomerName==customer.Name&&finalOwner.DealerName==dealer.Name&&finalOwner.SalespersonName==null&&
    finalOwner.OwnershipStatus=="CustomerAssigned","Customer sees ownership without removed salesperson");
await Send("IOT/"+mac,Full(mac,77,5));
Check(await Event()==unitId&&await ReadEvent(dealerLive.Events)==unitId&&await ReadEvent(customerLive.Events)==unitId,"remaining authorized accounts still receive measurements after revocation");
await Task.Delay(350);
Check(!sellerLive.Events.Reader.TryRead(out _)&&!outsiderLive.Events.Reader.TryRead(out _),"already-connected removed seller and outsider receive no new unit ID");

// Test-only state transitions for role-matrix fixtures (including the protected
// last administrator). Normal customer lifecycle changes use the real API below.
async Task ChangeState(Guid accountId,bool active,bool? pending=null)
{
    using var scope=app.Services.CreateScope();
    var db=scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var a=await db.Accounts.SingleAsync(a=>a.Id==accountId);
    a.IsActive=active;
    if(pending.HasValue) a.PasswordResetRequired=pending.Value;
    a.TokenVersion++;
    await db.SaveChangesAsync();
}
async Task<bool> NoLogin(Account a,string? password=null)
{
    using var response=await http.PostAsJsonAsync("/api/auth/login",new{email=a.Email,password=password??pass});
    return response.StatusCode==HttpStatusCode.Unauthorized;
}
async Task<bool> HubDenied(HttpClient client)
{
    await using var revoked=new HubConnectionBuilder().WithUrl(apiUrl+"/measurementHub",o=>o.AccessTokenProvider=()=>Task.FromResult(client.DefaultRequestHeaders.Authorization?.Parameter)).Build();
    try { await revoked.StartAsync(); }
    catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.Unauthorized) { return true; }
    return false;
}
using var revokedDownload = downloads.Create(unitId,"UTC",customerHttp.DefaultRequestHeaders.Authorization!.Parameter!);
Check((await dealerHttp.PutAsJsonAsync($"/api/dealer/accounts/{customerAccount.Id}/status",new{IsActive=false,ExpectedVersion=1})).StatusCode==HttpStatusCode.NoContent,"dealer deactivates customer through actual JWT management API");
using (var request = HistoryAcceptance.DownloadRequest(revokedDownload.Key))
using (var response = await csvBrowser.SendAsync(request))
    Check(response.StatusCode == HttpStatusCode.Unauthorized && !await revokedDownload.Completion,"pre-issued native download ticket cannot bypass actual JWT revocation");
Check(await NoLogin(customerAccount),"inactive customer cannot log in with correct password");
Check((await customerHttp.GetAsync(path+"/measurements")).StatusCode==HttpStatusCode.Unauthorized &&
    (await customerHttp.GetAsync("/api/settings")).StatusCode==HttpStatusCode.Unauthorized &&
    (await customerHttp.GetAsync("/api/notification-settings")).StatusCode==HttpStatusCode.Unauthorized,
    "inactive existing JWT denied units, settings and notification settings");
Check((await customerHttp.PutAsJsonAsync("/api/auth/change-password",new{CurrentPassword=pass,NewPassword="Rejected!123"})).StatusCode==HttpStatusCode.Unauthorized,"inactive token cannot change password");
Check(await HubDenied(customerHttp),"revoked JWT cannot negotiate new SignalR connection");
await Send("IOT/"+mac,Full(mac,76,6));
Check(await Event()==unitId&&await ReadEvent(dealerLive.Events)==unitId,"ingestion and other authorized recipients continue after deactivation");
await Task.Delay(350);
Check(!customerLive.Events.Reader.TryRead(out _),"already connected inactive customer receives no measurement event");
Check((await adminHttp.PutAsJsonAsync($"/api/admin/accounts/{customerAccount.Id}/status",new{IsActive=true,ExpectedVersion=2})).StatusCode==HttpStatusCode.NoContent,"admin reactivates customer through actual JWT management API");
Check((await customerHttp.GetAsync(path+"/measurements")).StatusCode==HttpStatusCode.Unauthorized,"old JWT remains revoked after account reactivation");
using var freshCustomer=await Login(customerAccount);
Check((await freshCustomer.GetAsync(path+"/measurements")).IsSuccessStatusCode,"reactivated account can access preserved assigned unit after fresh login");
var freshCustomerLive=await Listen(freshCustomer); await using var freshCustomerConnection=freshCustomerLive.Connection;
await Task.Delay(350);
await Send("IOT/"+mac,Full(mac,75,7));
Check(await Event()==unitId&&await ReadEvent(dealerLive.Events)==unitId&&await ReadEvent(freshCustomerLive.Events)==unitId,"fresh version SignalR receives measurement after reactivation");
await Task.Delay(350);
Check(!customerLive.Events.Reader.TryRead(out _),"reactivation does not restore stale SignalR group access");
var newCustomerPassword="Changed!"+Guid.NewGuid().ToString("N");
Check((await freshCustomer.PutAsJsonAsync("/api/auth/change-password",new{CurrentPassword=pass,NewPassword=newCustomerPassword})).StatusCode==HttpStatusCode.NoContent,"ordinary password change succeeds");
Check((await freshCustomer.GetAsync("/api/settings")).StatusCode==HttpStatusCode.Unauthorized&&await NoLogin(customerAccount),"password change revokes old JWT and old password");
using var changedCustomer=await Login(customerAccount,newCustomerPassword);
Check((await changedCustomer.GetAsync(path+"/measurements")).IsSuccessStatusCode,"new password and JWT retain device access");
await Send("IOT/"+mac,Full(mac,74,8));
Check(await Event()==unitId&&await ReadEvent(dealerLive.Events)==unitId,"other accounts keep live access after password change");
await Task.Delay(350);
Check(!freshCustomerLive.Events.Reader.TryRead(out _)&&!customerLive.Events.Reader.TryRead(out _),"password change revokes both old connected versions");

using var secondCustomerOld=await Login(secondCustomerAccount);
var customerEditEmail=$"updated-{idSuffix}@example.invalid";
Check((await dealerHttp.PutAsJsonAsync($"/api/dealer/accounts/{secondCustomerAccount.Id}",new{Name="Updated second customer",Email=customerEditEmail,ExpectedVersion=1})).StatusCode==HttpStatusCode.NoContent,"dealer updates customer's name and email with actual JWT");
Check(await NoLogin(secondCustomerAccount)&& (await secondCustomerOld.GetAsync("/api/settings")).StatusCode==HttpStatusCode.Unauthorized,"email update invalidates old login address and session");
secondCustomerAccount.Email=customerEditEmail;
using var updatedSecondCustomer=await Login(secondCustomerAccount);
var resetPassword="Reset!"+Guid.NewGuid().ToString("N");
Check((await dealerHttp.PutAsJsonAsync($"/api/dealer/accounts/{secondCustomerAccount.Id}/password-reset",new{TempPassword=resetPassword,ExpectedVersion=2})).StatusCode==HttpStatusCode.NoContent,"dealer resets customer password through actual JWT API");
Check(await NoLogin(secondCustomerAccount)&& (await updatedSecondCustomer.GetAsync("/api/settings")).StatusCode==HttpStatusCode.Unauthorized,"administrator password reset revokes old password and JWT");
using var resetPending=await Login(secondCustomerAccount,resetPassword,mustChange:true);
Check((await resetPending.GetAsync("/api/units")).StatusCode==HttpStatusCode.Unauthorized&&await HubDenied(resetPending),"reset login remains restricted to password change");
var completedReset="Changed!"+Guid.NewGuid().ToString("N");
Check((await resetPending.PutAsJsonAsync("/api/auth/change-password",new{NewPassword=completedReset})).StatusCode==HttpStatusCode.NoContent,"customer completes administrator-initiated password reset");
using var resetComplete=await Login(secondCustomerAccount,completedReset,mustChange:false);
Check((await resetComplete.GetAsync("/api/settings")).IsSuccessStatusCode,"new session after reset restores customer access");

foreach(var (a,session,password,protectedPath) in new[] {
    (admin,adminHttp,pass,"/api/admin/accounts"), (dealerAccount,dealerHttp,pass,"/api/dealer/salespersons"),
    (seller,sellerHttp,changedPassword,"/api/salesperson/customer-accounts"),
    (customerAccount,changedCustomer,newCustomerPassword,"/api/units") })
{
    await ChangeState(a.Id,false);
    Check(await NoLogin(a,password) && (await session.GetAsync(protectedPath)).StatusCode==HttpStatusCode.Unauthorized,$"inactive {a.Email.Split('-')[1]} cannot log in or access role API");
    await ChangeState(a.Id,true,true);
    using var pending=await Login(a,password,mustChange:true);
    Check((await pending.GetAsync(protectedPath)).StatusCode==HttpStatusCode.Unauthorized &&
        (await pending.GetAsync("/api/settings")).StatusCode==HttpStatusCode.Unauthorized && await HubDenied(pending),"temporary-password account restricted on role API, settings and SignalR");
    var nextPassword="Changed!"+Guid.NewGuid().ToString("N");
    Check((await pending.PutAsJsonAsync("/api/auth/change-password",new{NewPassword=nextPassword})).StatusCode==HttpStatusCode.NoContent,"temporary-password account can complete reset");
    using var refreshed=await Login(a,nextPassword,mustChange:false);
    Check((await refreshed.GetAsync(protectedPath)).IsSuccessStatusCode && (await pending.GetAsync(protectedPath)).StatusCode==HttpStatusCode.Unauthorized,"first login reset requires a new JWT");
}
Console.WriteLine($"End-to-end checks passed: {passed}");
await csvProxy.StopAsync();
await hub.StopAsync();
await app.StopAsync();
