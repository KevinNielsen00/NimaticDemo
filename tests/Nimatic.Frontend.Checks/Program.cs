using Frontend.Components;
using Frontend.Models;
using Frontend.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;

var services = new ServiceCollection().AddLogging().BuildServiceProvider();
await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
int passed = 0;
void Check(bool actual,string name){if(!actual)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);passed++;}
Task<string> Render(Dictionary<string,object?> p) => renderer.Dispatcher.InvokeAsync(async () => 
  (await renderer.RenderComponentAsync<UnitTelemetryPanel>(ParameterView.FromDictionary(p))).ToHtmlString());
var config = new UnitDeviceConfigurationDto { FirmwareEpoch=12345, ModeConfiguration=new(){RunMode=1, ShortTest=false, AutoShortAfterPower=true, AutoShortRuns=7, EnableDebug=true, EnableSerialLog=false, ForceClearMastNv=false, FastMastTimeoutSeconds=15, FirmwareEpoch=12345, DistanceDeltaMm=15, TemperatureDeltaC=2.5m}, TimingConfiguration=new(){MaxReboot=4, NormalSleepSeconds=86400, ShortSleepSeconds=120, BackoffSleepSeconds=3600, LongSleepSeconds=172800, CurrentSleepSeconds=120}};
var status = new UnitDeviceStatusDto { RunMode=1, NextSleepSeconds=120 };
var parameters = new Dictionary<string,object?>{
 ["LatestMeasurement"]=new MeasurementDto{SignalQuality=25, NetworkRegistrationSeconds=17},
 ["Status"]=status,["Configuration"]=config,["CanViewConfiguration"]=true,
 ["LastSeenTime"]="27 Dec 20:00",["ExpectedWakeTime"]="27 Dec 20:02",
 ["ModeConfigurationTime"]="27 Dec 19:00",["TimingConfigurationTime"]="27 Dec 19:01"
};
var html=await Render(parameters);
Check(html.Contains("Device Status") && html.Contains("CSQ: 25") && html.Contains("Good"),"current mobile signal");
Check(Regex.Matches(html, "signal-bar active").Count==4,"four signal bars");
Check(html.Contains("Auto-short")&&html.Contains("2 min"),"mode and sleep duration");
Check(html.Contains("27 Dec 20:00")&&html.Contains("27 Dec 20:02")&&html.Contains("A wake may not send a measurement"),"time and wake caveat");
Check(html.Contains("<details")&&html.Contains("Technical device information"),"collapsible technical information");
Check(html.Contains("12345")&&html.Contains("17 s")&&html.Contains("15 mm"),"technical values");
Check(html.Contains("27 Dec 19:00")&&html.Contains("27 Dec 19:01")&&html.Contains("Wakes before forced upload")&&html.Contains("2 d"),"both M and TS reports");
parameters["CanViewConfiguration"]=false;
html=await Render(parameters);
Check(!html.Contains("Technical device information")&&!html.Contains("12345")&&!html.Contains("Network registration time"),"customer hides technical fields");
html=await Render(new(){["LatestMeasurement"]=new MeasurementDto(),["CanViewConfiguration"]=true});
Check(html.Contains("Not reported")&&html.Contains("No mode configuration reported")&&html.Contains("No sleep configuration reported"),"legacy data missing configuration");
Check(Regex.Matches(html, "signal-bar active").Count==0,"legacy no signal bars");
html=await Render(new(){["LatestMeasurement"]=new MeasurementDto{SignalQuality=99}});
Check(html.Contains("99 (unknown)")&&!html.Contains("Very weak")&&Regex.Matches(html,"signal-bar active").Count==0,"CSQ 99 unknown");
html=await Render(new(){["StatusError"]="Fixture status failure",["ConfigurationError"]="Fixture configuration failure",["CanViewConfiguration"]=true});
Check(html.Contains("Fixture status failure")&&html.Contains("Fixture configuration failure")&&!html.Contains("Last reported mode configuration"),"separate status/config errors");
foreach(var (csq,label,bars) in new (int?,string,int)[]{(null,"Not reported",0),(0,"Very weak",1),(4,"Very weak",1),(5,"Weak",2),(9,"Weak",2),(10,"Moderate",3),(19,"Moderate",3),(20,"Good",4),(29,"Good",4),(30,"Excellent",5),(31,"Excellent",5),(99,"Unknown",0),(32,"Unknown",0)}){
 Check(TelemetryDisplay.SignalLabel(csq)==label&&TelemetryDisplay.SignalBars(csq)==bars,$"signal boundary {csq?.ToString()??"null"}");
}
Check(TelemetryDisplay.Duration(90061)=="1 d 1 h 1 min 1 s"&&TelemetryDisplay.Duration(0)=="0 s"&&TelemetryDisplay.Duration(null)=="Not reported","duration formatting");
Check(TelemetryDisplay.ModeLabel(0)=="Normal"&&TelemetryDisplay.ModeLabel(2)=="Shorttest"&&TelemetryDisplay.ModeLabel(32)=="Unknown","mode mapping");
var handler = new Mock();
var api = new ApiService(new HttpClient(handler){BaseAddress=new Uri("http://127.0.0.1:55155/")});
var id=Guid.NewGuid();
api.SetToken("fake-token");
var result=await api.GetDeviceStatusAsync(id);
Check(result?.RunMode==2&&handler.LastUri?.AbsolutePath==$"/api/units/{id}/device-status"&&handler.LastAuth=="Bearer fake-token","status API typed deserialization and configured URI");
var deviceConfig=await api.GetDeviceConfigurationAsync(id);
Check(deviceConfig?.ModeConfiguration?.DistanceDeltaMm==25&&handler.LastUri?.AbsolutePath==$"/api/units/{id}/device-configuration","configuration API typed deserialization and URI");
Check(api.MeasurementHubUri.AbsoluteUri=="http://127.0.0.1:55155/measurementHub","configured SignalR URI");
var owner = await api.GetUnitAsync(id);
Check(owner?.DealerName=="Dealer A"&&owner.CustomerName=="Customer A"&&owner.SalespersonName=="Seller A"&&owner.OwnershipStatus=="CustomerAssigned"&&
    handler.LastUri?.AbsolutePath==$"/api/units/{id}"&&handler.LastAuth=="Bearer fake-token","unit details API ownership DTO and authenticated URI");
var dashboardUnits=await api.GetUnitsAsync();
Check(dashboardUnits.Count==1&&dashboardUnits[0].DealerName=="Dealer A"&&dashboardUnits[0].SalespersonName=="Seller A"&&
    handler.LastUri?.AbsolutePath=="/api/units","dashboard API ownership names round-trip");
Task<string> RenderCard(UnitDto unit, MeasurementDto? latest=null) => renderer.Dispatcher.InvokeAsync(async () =>
    (await renderer.RenderComponentAsync<DashboardUnitCard>(ParameterView.FromDictionary(new Dictionary<string,object?>
    { ["Unit"]=unit, ["Latest"]=latest }))).ToHtmlString());
html=await RenderCard(new UnitDto{UnitName="Assigned tank",DealerName="Dealer A",CustomerName="Customer A",SalespersonName="Seller A",OwnershipStatus="CustomerAssigned"},
    new MeasurementDto{FillPercentage=62,MeasuredAt=DateTime.UtcNow.AddMinutes(-5)});
Check(html.Contains("Assigned tank")&&html.Contains("Dealer A")&&html.Contains("Customer A")&&html.Contains("Seller A")&&
    html.Contains("62% Full")&&html.Contains("View Data"),"dashboard card displays owner names beside live fill level without opening unit");
Check(!html.Contains("In Inventory")&&!html.Contains("Ownership needs review"),"assigned dashboard card does not show misleading inventory status");
html=await RenderCard(new UnitDto{UnitName="Stock tank",OwnershipStatus="InInventory"});
Check(html.Contains("In Inventory")&&html.Contains("No measurements yet")&&!html.Contains("Unassigned"),"inventory status visible even before first measurement");
html=await RenderCard(new UnitDto{MacAddress="001122334455",OwnershipStatus="InInventory"});
Check(html.Contains("001122334455")&&!html.Contains("Unnamed Unit"),"unnamed inventory tank is identifiable by MAC on dashboard");
html=await RenderCard(new UnitDto{DealerName="Dealer A",OwnershipStatus="DealerStock",SalespersonName="Seller A"});
Check(html.Contains("Dealer Stock")&&html.Contains("Seller A")&&html.Contains("Unassigned")&&!html.Contains("In Inventory"),"dealer stock shows dealer and seller with unassigned customer");
html=await RenderCard(new UnitDto{OwnershipStatus="ReviewRequired",DealerName="Dealer A"});
Check(html.Contains("Ownership needs review")&&html.Contains("Not verified")&&!html.Contains("In Inventory"),"unresolved ownership is clearly distinguished from stock");
html=await RenderCard(new UnitDto{UnitName="Previous backend"});
Check(html.Contains("Ownership information unavailable")&&!html.Contains("In Inventory"),"missing ownership DTO is not assumed to be inventory");
html=await RenderCard(new UnitDto{OwnershipStatus="CustomerAssigned",DealerName="<script>test</script>",CustomerName="A&B"});
Check(!html.Contains("<script>")&&html.Contains("&lt;script&gt;")&&html.Contains("A&amp;B"),"ownership names are HTML encoded");
var managementHandler = new ManagementMock();
var managementApi = new ApiService(new HttpClient(managementHandler) { BaseAddress = new Uri("http://127.0.0.1:55155/") });
managementApi.SetToken("fixture-token");
var sellers = await managementApi.GetSalespersonsAsync();
Check(sellers.Count == 1 && sellers[0].AssignedUnitCount == 1 && managementHandler.LastPath == "/api/dealer/salespersons", "dealer roster API and count DTO");
var createdSeller = await managementApi.CreateSalespersonAsync(new() { Name="New seller", Email="fixture@example.invalid", TempPassword="TestOnly!123" });
using (var request = JsonDocument.Parse(managementHandler.LastBody!))
{
    Check(createdSeller?.Role == "Salesperson" && managementHandler.LastMethod == HttpMethod.Post &&
        request.RootElement.GetProperty("name").GetString() == "New seller" && !request.RootElement.TryGetProperty("role",out _) &&
        !request.RootElement.TryGetProperty("dealerId",out _), "seller creation sends only allowed fields");
}
await managementApi.SetUnitSalespersonAsync(managementHandler.UnitId, managementHandler.SellerId);
Check(managementHandler.LastMethod == HttpMethod.Put && managementHandler.LastPath == $"/api/dealer/units/{managementHandler.UnitId}/salesperson" &&
    JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("salespersonAccountId").GetGuid() == managementHandler.SellerId, "dealer responsibility assignment uses scoped PUT");
await managementApi.SetUnitSalespersonAsync(managementHandler.UnitId, null);
Check(JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("salespersonAccountId").ValueKind == JsonValueKind.Null, "responsibility removal sends explicit JSON null");
var destinations = await managementApi.GetSalespersonCustomerAccountsAsync();
Check(destinations.Count == 1 && destinations[0].CustomerName == "Fixture customer" && managementHandler.LastPath == "/api/salesperson/customer-accounts", "salesperson receives only customer destination DTO");
await managementApi.AssignUnitAsSalespersonAsync(new() { MacAddress="001122334455", AccountId=managementHandler.CustomerAccountId });
Check(managementHandler.LastPath == "/api/salesperson/units/assign" && managementHandler.LastMethod == HttpMethod.Post &&
    JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("accountId").GetGuid() == managementHandler.CustomerAccountId, "salesperson assignment uses separate role endpoint");
await managementApi.UpdateUnitDetailsAsync(managementHandler.UnitId, new() { UnitName="Renamed", Location="" });
Check(managementHandler.LastPath == $"/api/units/{managementHandler.UnitId}/details" && managementHandler.LastMethod == HttpMethod.Patch &&
    JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("location").GetString() == "", "metadata update supports explicit clearing");
var customerCreated = await managementApi.CreateAccountAsync(new() { Role=AccountRole.Customer, Name="Customer name", Email="fixture@example.invalid", TempPassword="TestOnly!123", CustomerId=managementHandler.CustomerId }, asDealer:true);
Check(customerCreated?.Role == "Customer" && managementHandler.LastPath == "/api/dealer/accounts", "customer account creation response string matches frontend DTO");
var managementServices = new ServiceCollection().AddLogging().AddSingleton(managementApi)
    .AddSingleton<NavigationManager, TestNavigationManager>().BuildServiceProvider();
await using var managementRenderer = new HtmlRenderer(managementServices, managementServices.GetRequiredService<ILoggerFactory>());
Task<string> RenderManagement(AccountRole role, Guid? selected) => managementRenderer.Dispatcher.InvokeAsync(async () =>
    (await managementRenderer.RenderComponentAsync<UnitManagementPanel>(ParameterView.FromDictionary(new Dictionary<string,object?>
    { ["Role"]=role, ["InitialUnitId"]=selected }))).ToHtmlString());
html = await RenderManagement(AccountRole.Dealer, managementHandler.UnitId);
Check(html.Contains("Create salesperson") && html.Contains("Your salespersons") && html.Contains("Fixture seller") && html.Contains("Save responsibility"), "dealer panel renders seller creation, roster and responsibility editor");
Check(html.Contains("Fixture tank") && html.Contains("Assign customer") && html.Contains("Save details") && html.Contains("Fixture customer"), "dealer can manage selected unit and customer in rendered panel");
managementHandler.Requests.Clear();
html = await RenderManagement(AccountRole.Salesperson, managementHandler.UnitId);
Check(html.Contains("My assigned units") && html.Contains("Fixture tank") && html.Contains("Assign customer") && html.Contains("Save details"), "salesperson panel renders own unit editing and customer assignment");
Check(!html.Contains("Create salesperson") && !html.Contains("Save responsibility") && !html.Contains("Filter by salesperson") &&
    managementHandler.Requests.All(path => !path.StartsWith("/api/dealer/")), "salesperson UI has no dealer management controls or requests");
html = await RenderManagement(AccountRole.Salesperson, Guid.NewGuid());
Check(!html.Contains("Save details") && !html.Contains("Assign customer"), "foreign deep-link unit cannot select a management editor");
managementHandler.Requests.Clear();
html = await RenderManagement(AccountRole.Customer, managementHandler.UnitId);
Check(html.Contains("Not authorized") && managementHandler.Requests.Count == 0, "customer cannot render management form or request admin data");
var dealerId = managementHandler.DealerId;
var foreignDealer = Guid.NewGuid();
var dealerAccount = new AccountDto{Id=Guid.NewGuid(),Role=AccountRole.Dealer,DealerId=dealerId};
var salesAccount = new AccountDto{Id=Guid.NewGuid(),Role=AccountRole.Salesperson,DealerId=dealerId};
var localCustomer = new AccountDto{Id=Guid.NewGuid(),Role=AccountRole.Customer,CustomerId=managementHandler.CustomerId};
var foreignCustomer = new AccountDto{Id=Guid.NewGuid(),Role=AccountRole.Customer,CustomerId=Guid.NewGuid()};
var accounts = new[]{dealerAccount,salesAccount,localCustomer,foreignCustomer};
var customerOrgs = new[]{new CustomerDto{Id=managementHandler.CustomerId,DealerId=dealerId},new CustomerDto{Id=foreignCustomer.CustomerId!.Value,DealerId=foreignDealer}};
Check(OwnershipUi.AdminAssignmentTargets(new UnitDto{OwnershipStatus="InInventory"},accounts,customerOrgs).Select(a=>a.Id).SequenceEqual(new[]{dealerAccount.Id}), "inventory can only be allocated to dealer account in admin UI");
Check(OwnershipUi.AdminAssignmentTargets(new UnitDto{DealerId=dealerId},accounts,customerOrgs).Select(a=>a.Id).ToHashSet().SetEquals(new[]{dealerAccount.Id,localCustomer.Id}), "admin target filtering excludes seller and cross-dealer customer");
dealerAccount.IsActive=false;
Check(!OwnershipUi.AdminAssignmentTargets(new UnitDto{DealerId=dealerId},accounts,customerOrgs).Any(a=>a.Id==dealerAccount.Id),"inactive dealer hidden from admin assignment destinations");
dealerAccount.IsActive=true;
var managedAccounts=await managementApi.GetAccountsAsync();
Check(managedAccounts.Count==3 && managedAccounts.Single(a=>a.Id==managementHandler.CustomerAccountId) is { IsActive:false, Version:4, CanManage:true, PasswordResetRequired:true },"admin account lifecycle DTO round-trips");
var managedUnits=await managementApi.GetManagedAccountUnitsAsync(managementHandler.SellerId);
Check(managedUnits.Count==1 && managedUnits[0].Id==managementHandler.UnitId&&managementHandler.LastPath==$"/api/admin/accounts/{managementHandler.SellerId}/assigned-units","admin assignment preview uses dedicated GET endpoint");
await managementApi.UpdateAccountAsync(managementHandler.SellerId,new(){Name="Renamed",Email="new@example.invalid",ExpectedVersion=3});
var managedBody=JsonDocument.Parse(managementHandler.LastBody!).RootElement;
Check(managementHandler.LastMethod==HttpMethod.Put&&managementHandler.LastPath==$"/api/admin/accounts/{managementHandler.SellerId}"&&managedBody.GetProperty("expectedVersion").GetInt64()==3&&!managedBody.TryGetProperty("role",out _),"admin identity update sends only version and editable identity");
await managementApi.SetAccountStatusAsync(managementHandler.CustomerAccountId,new(){IsActive=true,ExpectedVersion=4});
managedBody=JsonDocument.Parse(managementHandler.LastBody!).RootElement;
Check(managementHandler.LastPath==$"/api/admin/accounts/{managementHandler.CustomerAccountId}/status"&&managedBody.GetProperty("isActive").GetBoolean()&&managedBody.GetProperty("expectedVersion").GetInt64()==4,"explicit status mutation carries expected version");
await managementApi.ResetAccountPasswordAsync(managementHandler.SellerId,new(){TempPassword="Temporary!123",ExpectedVersion=3});
managedBody=JsonDocument.Parse(managementHandler.LastBody!).RootElement;
Check(managementHandler.LastPath==$"/api/admin/accounts/{managementHandler.SellerId}/password-reset"&&managedBody.GetProperty("tempPassword").GetString()=="Temporary!123"&&managedBody.GetProperty("expectedVersion").GetInt64()==3,"admin temporary password uses dedicated versioned API");
var managerId=managementHandler.AdminId;
var managementDealers=new List<DealerDto>{new(){Id=managementHandler.DealerId,Name="Fixture dealer"}};
var managementCustomers=new List<CustomerDto>{new(){Id=managementHandler.CustomerId,Name="Fixture customer",DealerId=managementHandler.DealerId}};
Task<string> RenderAccountManagement(AccountRole role, Guid? selected) => managementRenderer.Dispatcher.InvokeAsync(async () =>
    (await managementRenderer.RenderComponentAsync<AccountManagementPanel>(ParameterView.FromDictionary(new Dictionary<string,object?>
    { ["Role"]=role,["Accounts"]=managedAccounts,["Dealers"]=managementDealers,["Customers"]=managementCustomers,["CurrentAccountId"]=managerId,["InitialAccountId"]=selected }))).ToHtmlString());
html=await RenderAccountManagement(AccountRole.Admin,null);
Check(html.Contains("User management")&&html.Contains("Search users")&&html.Contains("All roles")&&html.Contains("All statuses")&&html.Contains("Inactive")&&html.Contains("Password change pending"),"admin account list renders search, role, status and pending indicators");
Check(html.Contains("Fixture dealer")&&html.Contains("Fixture customer")&&html.Contains("(you)"),"organizations and current administrator identified");
html=await RenderAccountManagement(AccountRole.Admin,managementHandler.SellerId);
Check(html.Contains("Manage Fixture seller")&&html.Contains("Save changes")&&html.Contains("Reset password")&&html.Contains("Deactivate account")&&html.Contains("Fixture tank"),"active account editor includes identity, reset, deactivate and assigned units");
Check(html.Contains("autocomplete=\"new-password\"")&& !html.Contains("Temporary!123"),"password input never renders previously entered secret");
html=await RenderAccountManagement(AccountRole.Admin,managementHandler.CustomerAccountId);
Check(html.Contains("Reactivate account")&&!html.Contains("Deactivate account")&&html.Contains("Fixture tank"),"inactive user retains unit preview with reactivation action");
html=await RenderAccountManagement(AccountRole.Admin,managerId);
Check(!html.Contains("Deactivate account")&&html.Contains("This account cannot be deactivated here"),"self-deactivation not offered in admin editor");
managementHandler.Requests.Clear();
html=await RenderAccountManagement(AccountRole.Admin,Guid.NewGuid());
Check(!html.Contains("Manage selected user")&&managementHandler.Requests.Count==0,"unknown account cannot trigger assigned unit request");
html=await RenderAccountManagement(AccountRole.Customer,managementHandler.SellerId);
Check(html.Contains("Not authorized")&&managementHandler.Requests.Count==0,"customer account management component makes no API requests");
Check(AccountManagementUi.Filter(managedAccounts,"fixture dealer","Salesperson","active",managementDealers,managementCustomers).Single().Id==managementHandler.SellerId&&
    AccountManagementUi.Filter(managedAccounts,"","","inactive",managementDealers,managementCustomers).Single().Id==managementHandler.CustomerAccountId,"search combines organization, role and activity filters");
Check(AccountManagementUi.ValidIdentity("  Valid user  ","valid@example.invalid")&&!AccountManagementUi.ValidIdentity(" ","bad")&&
    AccountManagementUi.ValidPassword("Temporary!123")&&!AccountManagementUi.ValidPassword(new string('æ',40)),"account editor validates identity and bcrypt byte limit");
Check(!AccountManagementUi.CanManage(new AccountDto{CanManage=true,Version=0}),"missing account version disables account mutations");
managementHandler.IncludeInactive = true;
var dealerLifecycleAccounts=await managementApi.GetAccountsAsync(asDealer:true);
var inactiveSeller=dealerLifecycleAccounts.Single(a=>a.Id==managementHandler.InactiveSellerId);
var peer=dealerLifecycleAccounts.Single(a=>a.Id==managementHandler.DealerAccountId);
Check(!inactiveSeller.IsActive&&inactiveSeller.CanManage&&inactiveSeller.Version==2&&inactiveSeller.DealerName=="Fixture dealer"&&!peer.CanManage,"dealer account lifecycle response includes organization, inactive seller and read-only peer");
Task<string> RenderDealerAccounts(Guid? selected) => managementRenderer.Dispatcher.InvokeAsync(async () =>
    (await managementRenderer.RenderComponentAsync<AccountManagementPanel>(ParameterView.FromDictionary(new Dictionary<string,object?>
    { ["Role"]=AccountRole.Dealer,["Accounts"]=dealerLifecycleAccounts,["Customers"]=managementCustomers,["CurrentAccountId"]=peer.Id,["InitialAccountId"]=selected }))).ToHtmlString());
html=await RenderDealerAccounts(inactiveSeller.Id);
Check(html.Contains("Manage Inactive seller")&&html.Contains("Reactivate account")&&html.Contains("Read only")&&html.Contains("Fixture dealer")&&html.Contains("Fixture tank")&&
    managementHandler.LastPath==$"/api/dealer/accounts/{inactiveSeller.Id}/assigned-units","dealer manages inactive seller with own scoped preview and organization name");
managementHandler.Requests.Clear();
html=await RenderDealerAccounts(peer.Id);
Check(!html.Contains("Manage selected user")&&managementHandler.Requests.Count==0,"dealer peer cannot open management editor");
await managementApi.UpdateAccountAsync(inactiveSeller.Id,new(){Name="Updated",Email="new@example.invalid",ExpectedVersion=2},asDealer:true);
Check(managementHandler.LastPath==$"/api/dealer/accounts/{inactiveSeller.Id}"&&managementHandler.LastMethod==HttpMethod.Put,"dealer identity edit uses dealer endpoint");
await managementApi.SetAccountStatusAsync(inactiveSeller.Id,new(){IsActive=true,ExpectedVersion=2},asDealer:true);
Check(managementHandler.LastPath==$"/api/dealer/accounts/{inactiveSeller.Id}/status"&&JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("expectedVersion").GetInt64()==2,"dealer status update uses scoped versioned endpoint");
await managementApi.ResetAccountPasswordAsync(inactiveSeller.Id,new(){TempPassword="Temporary!123",ExpectedVersion=2},asDealer:true);
Check(managementHandler.LastPath==$"/api/dealer/accounts/{inactiveSeller.Id}/password-reset","dealer password reset uses dealer endpoint");
var busyEvents=new List<bool>(); DealerRosterSnapshot? sharedRoster=null;
html=await managementRenderer.Dispatcher.InvokeAsync(async()=>
    (await managementRenderer.RenderComponentAsync<UnitManagementPanel>(ParameterView.FromDictionary(new Dictionary<string,object?>{
        ["Role"]=AccountRole.Dealer,["InitialUnitId"]=managementHandler.UnitId,
        ["BusyChanged"]=EventCallback.Factory.Create<bool>(new object(),(bool value)=>busyEvents.Add(value)),
        ["RosterChanged"]=EventCallback.Factory.Create<DealerRosterSnapshot>(new object(),(DealerRosterSnapshot roster)=>sharedRoster=roster)
    }))).ToHtmlString());
string SelectMarkup(string markup,string id)=>Regex.Match(markup,$"<select[^>]*id=\"{id}\"[^>]*>.*?</select>",RegexOptions.Singleline).Value;
var sellerSelect=SelectMarkup(html,"manage-seller"); var customerSelect=SelectMarkup(html,"manage-customer");
Check(html.Contains("Inactive seller")&&html.Contains("Inactive")&&!sellerSelect.Contains(managementHandler.InactiveSellerId.ToString())&&sellerSelect.Contains(managementHandler.SellerId.ToString()),"inactive seller visible in roster/filter but excluded from fresh responsibility choices");
Check(!customerSelect.Contains(managementHandler.InactiveCustomerId.ToString())&&customerSelect.Contains(managementHandler.CustomerAccountId.ToString()),"inactive customer not shown in assignment choices");
Check(sharedRoster?.Accounts.Any(a=>a.Id==inactiveSeller.Id)==true&&busyEvents.SequenceEqual(new[]{true,false}),"unit panel shares refreshed roster and reports busy state to parent");
managementHandler.CurrentSellerInactive=true;
html=await RenderManagement(AccountRole.Dealer,managementHandler.UnitId);
sellerSelect=SelectMarkup(html,"manage-seller");
Check(Regex.IsMatch(sellerSelect,$"<option[^>]*value=\"{managementHandler.InactiveSellerId}\"[^>]*disabled[^>]*>")&&sellerSelect.Contains("inactive")&&sellerSelect.Contains(managementHandler.SellerId.ToString()),"existing inactive responsible salesperson remains visible as disabled current option with active replacement");
Check(OwnershipUi.OwnershipLabel("InInventory")=="In Inventory" && OwnershipUi.OwnershipLabel("ReviewRequired")=="Needs review", "admin unit selector shows readable and distinct ownership status");
string Token(string role, bool pending) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(claims:new[]{new Claim(ClaimTypes.Role,role),new Claim("passwordResetRequired",pending?"true":"false")}));
Check(OwnershipUi.Role(Token("Salesperson",true)) == "Salesperson" && OwnershipUi.StartPage(Token("Salesperson",true)) == "/change-password", "pending salesperson login always routes to password change");
Check(OwnershipUi.StartPage(Token("Salesperson",false)) == "/dashboard" && !OwnershipUi.CanDeleteMeasurements("Salesperson") && OwnershipUi.CanDeleteMeasurements("Admin"), "normal seller login permits dashboard but not history deletion control");
Console.WriteLine($"Passed {passed}/{passed} checks");
class Mock : HttpMessageHandler {
 public Uri? LastUri; public string? LastAuth;
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
 LastUri=req.RequestUri;LastAuth=req.Headers.Authorization?.ToString();
 const string ownership="{\"dealerName\":\"Dealer A\",\"customerName\":\"Customer A\",\"salespersonName\":\"Seller A\",\"ownershipStatus\":\"CustomerAssigned\"}";
 var json=LastUri!.AbsolutePath.EndsWith("device-status")?"{\"runMode\":2}":
    LastUri.AbsolutePath.EndsWith("device-configuration")?"{\"modeConfiguration\":{\"distanceDeltaMm\":25}}":
    LastUri.AbsolutePath=="/api/units"?"["+ownership+"]":ownership;
 return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});
 }
}
class TestNavigationManager : NavigationManager
{
    public TestNavigationManager() => Initialize("http://localhost/", "http://localhost/dealer");
    protected override void NavigateToCore(string uri, bool forceLoad) { }
}
class ManagementMock : HttpMessageHandler
{
    public Guid UnitId=Guid.NewGuid(), SellerId=Guid.NewGuid(), DealerId=Guid.NewGuid(), CustomerId=Guid.NewGuid(), CustomerAccountId=Guid.NewGuid(), AdminId=Guid.NewGuid();
    public Guid InactiveSellerId=Guid.NewGuid(), InactiveCustomerId=Guid.NewGuid(), DealerAccountId=Guid.NewGuid();
    public bool IncludeInactive, CurrentSellerInactive;
    public string? LastPath, LastBody;
    public HttpMethod? LastMethod;
    public List<string> Requests = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        LastPath=req.RequestUri!.AbsolutePath; LastMethod=req.Method; LastBody=req.Content is null?null:await req.Content.ReadAsStringAsync(ct); Requests.Add(LastPath);
        var unit = new UnitDto { Id=UnitId, MacAddress="001122334455", UnitName="Fixture tank", DealerId=DealerId, DealerName="Fixture dealer", CustomerId=CustomerId, CustomerName="Fixture customer", SalespersonAccountId=CurrentSellerInactive?InactiveSellerId:SellerId, SalespersonName=CurrentSellerInactive?"Inactive seller":"Fixture seller", OwnershipStatus="CustomerAssigned" };
        var sellerRoster=new List<SalespersonDto>{new(){Id=SellerId,Name="Fixture seller",Email="seller@example.invalid",AssignedUnitCount=1,PasswordResetRequired=true,IsActive=true,Version=1}};
        var dealerAccounts=new List<AccountDto>{new(){Id=CustomerAccountId,Role=AccountRole.Customer,CustomerId=CustomerId,Name="Customer account",Version=1,CanManage=true,CanDeactivate=true},new(){Id=SellerId,Role=AccountRole.Salesperson,Name="Fixture seller",DealerName="Fixture dealer",Version=1,CanManage=true,CanDeactivate=true}};
        if(IncludeInactive)
        {
            sellerRoster.Add(new(){Id=InactiveSellerId,Name="Inactive seller",Email="inactive@example.invalid",IsActive=false,Version=2});
            dealerAccounts.AddRange(new[]{new AccountDto{Id=InactiveSellerId,Name="Inactive seller",Email="inactive@example.invalid",Role=AccountRole.Salesperson,IsActive=false,Version=2,CanManage=true,CanDeactivate=true,DealerName="Fixture dealer"},new AccountDto{Id=InactiveCustomerId,Name="Inactive customer",Role=AccountRole.Customer,CustomerId=CustomerId,IsActive=false,Version=2,CanManage=true,CanDeactivate=true},new AccountDto{Id=DealerAccountId,Name="Dealer account",Role=AccountRole.Dealer,DealerName="Fixture dealer",Version=1,CanManage=false}});
        }
        object? body = null;
        var status = HttpStatusCode.OK;
        if (req.Method == HttpMethod.Get)
            body = LastPath switch
            {
                "/api/units" => new[]{unit},
                "/api/dealer/salespersons" => sellerRoster,
                "/api/dealer/customers" => new[]{new CustomerDto{Id=CustomerId,Name="Fixture customer",DealerId=DealerId}},
                "/api/dealer/accounts" => dealerAccounts,
                "/api/admin/accounts" => new[]{new AccountDto{Id=AdminId,Role=AccountRole.Admin,Name="Fixture admin",Email="admin@example.invalid",Version=1,CanManage=true,CanDeactivate=false},new AccountDto{Id=SellerId,Role=AccountRole.Salesperson,DealerId=DealerId,Name="Fixture seller",Email="seller@example.invalid",Version=3,CanManage=true,CanDeactivate=true},new AccountDto{Id=CustomerAccountId,Role=AccountRole.Customer,CustomerId=CustomerId,Name="Customer account",Email="customer@example.invalid",IsActive=false,PasswordResetRequired=true,Version=4,CanManage=true,CanDeactivate=true}},
                _ when LastPath.StartsWith("/api/admin/accounts/")&&LastPath.EndsWith("/assigned-units") => new[]{unit},
                _ when LastPath.StartsWith("/api/dealer/accounts/")&&LastPath.EndsWith("/assigned-units") => new[]{unit},
                "/api/salesperson/customer-accounts" => new[]{new CustomerAccountOption{Id=CustomerAccountId,CustomerId=CustomerId,CustomerName="Fixture customer",Name="Customer account"}},
                _ => throw new Exception("Unexpected GET "+LastPath)
            };
        else if (LastPath == "/api/dealer/salespersons") { status=HttpStatusCode.Created; body=new AccountCreatedResponse{Id=SellerId,Role="Salesperson",PasswordResetRequired=true}; }
        else if (LastPath == "/api/dealer/accounts") body=new AccountCreatedResponse{Id=CustomerAccountId,Role="Customer"};
        else if (LastPath == "/api/salesperson/units/assign") body=unit;
        else status=HttpStatusCode.NoContent;
        return new HttpResponseMessage(status) { Content=body is null?null:new StringContent(JsonSerializer.Serialize(body,new JsonSerializerOptions(JsonSerializerDefaults.Web)),Encoding.UTF8,"application/json") };
    }
}
