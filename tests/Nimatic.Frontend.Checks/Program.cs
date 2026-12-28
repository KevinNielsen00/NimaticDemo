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
using Microsoft.JSInterop;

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
var historyHandler = new HistoryMock();
var historyApi = new ApiService(new HttpClient(historyHandler){BaseAddress = new Uri("http://127.0.0.1:55155/")});
historyApi.SetToken("fixture-token");
var historyPage = await historyApi.GetMeasurementPageAsync(id, 3, 25);
Check(historyPage is { Page: 3, PageSize: 25, TotalCount: 137, TotalPages: 6 } && historyPage.Items.Count == 25 &&
    historyHandler.Paths.Single() == $"/api/units/{id}/measurements/page?page=3&pageSize=25" && historyHandler.LastAuth == "Bearer fixture-token", "paginated API contract and authentication");
var latestHistory = await historyApi.GetLatestMeasurementAsync(id);
Check(latestHistory.Depth == 7 && historyPage.Items[0].Depth == 51 && historyHandler.Paths.Last().EndsWith("/latest"), "latest measurement API independent from selected page");
Check(MeasurementHistoryUi.VisiblePages(historyPage).SequenceEqual(new[] { 1, 2, 3, 4, 6 }), "numbered navigation shows current neighbors and boundary pages");
Check(MeasurementHistoryUi.IsPageSizeAllowed(10) && MeasurementHistoryUi.IsPageSizeAllowed(25) && MeasurementHistoryUi.IsPageSizeAllowed(50) && MeasurementHistoryUi.IsPageSizeAllowed(100) && !MeasurementHistoryUi.IsPageSizeAllowed(101), "page sizes match API limits");
Task<string> RenderPager(MeasurementPageDto model, bool busy = false) => renderer.Dispatcher.InvokeAsync(async () =>
    (await renderer.RenderComponentAsync<MeasurementHistoryPager>(ParameterView.FromDictionary(new Dictionary<string,object?> { ["History"] = model, ["Busy"] = busy }))).ToHtmlString());
html = await RenderPager(historyPage);
Check(System.Net.WebUtility.HtmlDecode(html).Contains("Showing 51–75 of 137 measurements") && html.Contains("aria-current=\"page\"") && html.Contains("aria-label=\"Next page\"") && html.Contains("value=\"100\""), "pager renders range, active page, navigation and size choices");
html = await RenderPager(historyPage, true);
Check(Regex.Matches(html, "<button[^>]*disabled").Count == 9 && Regex.IsMatch(html,"<select[^>]*disabled"), "pager disables all controls during requests");
historyHandler.Paths.Clear();
historyHandler.Total = 137;
var lastHistory = await MeasurementHistoryUi.ReadPageAsync(historyApi,id,6,25);
Check(lastHistory.Items.Count == 12 && MeasurementHistoryUi.RangeLabel(lastHistory).EndsWith("126–137 of 137 measurements") && historyHandler.Paths.Count == 1, "last page range matches actual rows");
historyHandler.Total = 11;
historyHandler.Paths.Clear();
var clampedHistory = await MeasurementHistoryUi.ReadPageAsync(historyApi,id,6,25);
Check(clampedHistory.Page == 1 && clampedHistory.Items.Count == 11 && historyHandler.Paths.Count == 2 && historyHandler.Paths.Last().EndsWith("page=1&pageSize=25"), "invalidated page after deletion returns to last available page");
historyHandler.Total = 0;
var clearedHistory = await MeasurementHistoryUi.ReadPageAsync(historyApi,id,3,25);
html = await RenderPager(clearedHistory);
Check(clearedHistory.TotalPages == 0 && clearedHistory.Page == 1 && clearedHistory.Items.Count == 0 && html.Contains("Showing 0 of 0 measurements") && !html.Contains("Next page"), "empty history has no navigation and zero total");
historyHandler.Total = 137;
historyHandler.Paths.Clear();
var resizedHistory = await MeasurementHistoryUi.ReadPageAsync(historyApi,id,1,50);
Check(resizedHistory.Page == 1 && resizedHistory.PageSize == 50 && resizedHistory.Items.Count == 50 && historyHandler.Paths.Single().EndsWith("page=1&pageSize=50"), "page size change fetches only requested first page");
historyHandler.Paths.Clear();
var firstLive = await MeasurementHistoryUi.ReadLiveAsync(historyApi,id,resizedHistory);
Check(firstLive.Replacement is { Page: 1, PageSize: 50 } && firstLive.Latest?.Depth == 1 && !firstLive.HistoryPaused && historyHandler.Paths.Single().EndsWith("page=1&pageSize=50"), "live first page replaces only requested rows and reuses newest row");
historyHandler.Total = 138;
historyHandler.Paths.Clear();
var olderLive = await MeasurementHistoryUi.ReadLiveAsync(historyApi,id,historyPage);
Check(olderLive.Replacement is null && olderLive.Latest?.Depth == 7 && olderLive.HistoryPaused && historyPage.Page == 3 && historyPage.TotalCount == 137 && historyPage.Items[0].Depth == 51 && historyHandler.Paths.Single().EndsWith("/latest"), "live older page remains unchanged and fetches only latest measurement");
historyHandler.LatestStatus = HttpStatusCode.NotFound;
historyHandler.Total = 0;
historyHandler.Paths.Clear();
var deletedLive = await MeasurementHistoryUi.ReadLiveAsync(historyApi,id,historyPage);
Check(deletedLive.Replacement is { Page: 1, TotalCount: 0 } && deletedLive.Latest is null && !deletedLive.HistoryPaused && historyHandler.Paths.Count == 2, "latest 404 checks scoped page before clearing deleted history");
historyHandler.PageStatus = HttpStatusCode.NotFound;
bool accessDenied = false;
try { await MeasurementHistoryUi.ReadLiveAsync(historyApi,id,historyPage); }
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { accessDenied = true; }
Check(accessDenied, "inaccessible unit remains an access failure instead of empty history");
historyHandler.LatestStatus = HttpStatusCode.Unauthorized;
historyHandler.Paths.Clear();
accessDenied = false;
try { await MeasurementHistoryUi.ReadLiveAsync(historyApi,id,historyPage); }
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized) { accessDenied = true; }
Check(accessDenied && historyHandler.Paths.Count == 1, "revoked session is rejected without fallback request");
var timeJs = new TimeFormatMock();
var start = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);
var dates = Enumerable.Range(0,100).Select(i => (DateTime?)start.AddMinutes(i)).Append(start).Append(null).ToArray();
var formattedDates = await MeasurementTimeFormatter.FormatAsync(timeJs, dates);
Check(timeJs.Calls == 1 && timeJs.LastDates.Length == 100 && formattedDates.Count == 100 && timeJs.LastDates[0].EndsWith("Z") && formattedDates[start] == "Formatted 0", "100 rows and duplicate/null timestamps use a single UTC batch interop call");
var emptyDates = await MeasurementTimeFormatter.FormatAsync(timeJs, new DateTime?[] { null });
Check(emptyDates.Count == 0 && timeJs.Calls == 1 && MeasurementTimeFormatter.Get(emptyDates,null) is null, "empty timestamps avoid unnecessary interop");
Check(Nimatic.Shared.MeasurementCsv.TryTimeZone("Europe/Copenhagen",out var csvZone) && !Nimatic.Shared.MeasurementCsv.TryTimeZone("invalid",out _), "CSV time zone allowlist matches settings");
var csvRow = Nimatic.Shared.MeasurementCsv.Row(65.9,33,1136,3.4m,23.5m,start.AddHours(-1),20,1,110,12,csvZone,true);
Check(csvRow == "65,9;33;1136;3,40;23,5;27-12-2026 10:00:00;20;1;110;12", "current-page CSV format matches backend fixture and selected zone");
Check(Nimatic.Shared.MeasurementCsv.Row(65.9,33,1,3.4m,23.5m,start,null,null,null,12,csvZone,false).Split(';').Length == 9 && !Nimatic.Shared.MeasurementCsv.Header(false).Contains("Network Registration"), "current-page customer export hides registration and supports null fields");
var csvFactory = new CsvDownloadFactory();
var downloads = new MeasurementDownloadService(csvFactory);
var downloadBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
downloadBuilder.Configuration.Sources.Clear();
downloadBuilder.Configuration.AddInMemoryCollection();
downloadBuilder.Logging.ClearProviders();
downloadBuilder.WebHost.UseUrls("http://127.0.0.1:0");
await using (var downloadApp = downloadBuilder.Build())
{
    downloadApp.MapPost("/downloads/measurements", (HttpContext context) => downloads.ServeAsync(context));
    await downloadApp.StartAsync();
    using var browser = new HttpClient { BaseAddress = new Uri(downloadApp.Urls.Single()) };
    async Task<HttpResponseMessage> PostTicket(string key, bool crossSite = false, bool chunked = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,"/downloads/measurements") { Content = new FormUrlEncodedContent(new Dictionary<string,string> { ["ticket"] = key }) };
        if (crossSite) request.Headers.Add("Sec-Fetch-Site","cross-site");
        if (chunked) request.Headers.TransferEncodingChunked = true;
        return await browser.SendAsync(request);
    }
    using var ticket = downloads.Create(id,"Europe/Copenhagen","fixture-download-token");
    using (var response = await PostTicket(ticket.Key))
        Check(response.IsSuccessStatusCode && await ticket.Completion && response.Content.Headers.ContentDisposition?.DispositionType == "attachment" && response.Headers.CacheControl?.NoStore == true && (await response.Content.ReadAsByteArrayAsync()).SequenceEqual(csvFactory.Bytes), "native download POST streams exact attachment bytes and signals completion");
    Check(csvFactory.LastAuth == "Bearer fixture-download-token" && csvFactory.LastPath == $"/api/units/{id}/measurements/export?timeZone=Europe%2FCopenhagen" && !ticket.Key.Contains("fixture-download-token"), "download forwards JWT only in backend header with unit and timezone fixed by ticket");
    using (var response = await PostTicket(ticket.Key)) Check(response.StatusCode == HttpStatusCode.NotFound && csvFactory.Calls == 1, "download ticket cannot be replayed");
    using (var response = await PostTicket(new string('F',64))) Check(response.StatusCode == HttpStatusCode.NotFound, "unknown download tickets rejected");
    using var chunkedTicket = downloads.Create(id,"UTC","fixture-token");
    using (var response = await PostTicket(chunkedTicket.Key,chunked:true)) Check(response.IsSuccessStatusCode && await chunkedTicket.Completion, "download ticket works through chunked request forwarding");
    using (var response = await PostTicket(new string('A',200))) Check(response.StatusCode == HttpStatusCode.BadRequest, "oversized download body rejected");
    using var crossTicket = downloads.Create(id,"UTC","fixture-token");
    using (var response = await PostTicket(crossTicket.Key,true)) Check(response.StatusCode == HttpStatusCode.BadRequest, "cross-site download request rejected");
    using var revoked = downloads.Create(id,"UTC","fixture-revoked-token");
    csvFactory.Status = HttpStatusCode.Unauthorized;
    using (var response = await PostTicket(revoked.Key)) Check(response.StatusCode == HttpStatusCode.Unauthorized && !await revoked.Completion, "backend access denial reports failed download and no success");
    csvFactory.Status = HttpStatusCode.OK;
    csvFactory.MediaType = "text/html";
    using var malformed = downloads.Create(id,"UTC","fixture-token");
    using (var response = await PostTicket(malformed.Key)) Check(response.StatusCode == HttpStatusCode.BadGateway && !await malformed.Completion, "unexpected backend response is not downloaded as CSV");
    csvFactory.MediaType = "text/csv";
    csvFactory.BreakStream = true;
    using var interrupted = downloads.Create(id,"UTC","fixture-token");
    var failedTransfer = false;
    try { using var response = await PostTicket(interrupted.Key); failedTransfer = !response.IsSuccessStatusCode; }
    catch (HttpRequestException) { failedTransfer = true; }
    catch (IOException) { failedTransfer = true; }
    Check(failedTransfer && !await interrupted.Completion.WaitAsync(TimeSpan.FromSeconds(5)), "interrupted upstream CSV cannot report successful export before deletion");
    csvFactory.BreakStream = false;
    using var canceled = downloads.Create(id,"UTC","fixture-token");
    canceled.Dispose();
    using (var response = await PostTicket(canceled.Key)) Check(response.StatusCode == HttpStatusCode.NotFound && !await canceled.Completion, "disposed ticket cannot be used and signals failed download");
    await downloadApp.StopAsync();
}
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
html = await RenderCard(new UnitDto { UnitName="Oil tank", OwnershipStatus="CustomerAssigned", TankContent="Hydraulic Oil ISO VG 46" },
    new MeasurementDto{FillPercentage=62, MeasuredAt=DateTime.UtcNow.AddMinutes(-5)});
Check(html.Contains("Tank Content") && html.Contains("Hydraulic Oil ISO VG 46") && html.Contains("62% Full") && html.Contains("View Data"), "tank content displayed directly on dashboard alongside fill level");
html = await RenderCard(new UnitDto { OwnershipStatus="CustomerAssigned", TankContent="Hydraulic Oil ISO VG 46" });
Check(html.Contains("Tank Content") && html.Contains("Hydraulic Oil ISO VG 46") && html.Contains("No measurements yet"), "tank content remains visible before first measurement");
foreach (var ownership in new[] { "CustomerAssigned", "InInventory", "DealerStock", "ReviewRequired" })
{
    html = await RenderCard(new UnitDto { OwnershipStatus=ownership });
    Check(html.Contains("Tank Content") && html.Contains("Not specified"), $"{ownership} dashboard uses placeholder when content is absent");
}
Task<string> RenderContent(UnitDto unit) => renderer.Dispatcher.InvokeAsync(async () =>
    (await renderer.RenderComponentAsync<UnitTankContentSummary>(ParameterView.FromDictionary(new Dictionary<string,object?>
    { ["Unit"]=unit }))).ToHtmlString());
html = await RenderContent(new UnitDto { TankContent="Shell Tellus S2 MX 46" });
Check(html.Contains("Tank Content") && html.Contains("Shell Tellus S2 MX 46"), "shared detail/dashboard content summary renders product name");
html = await RenderContent(new UnitDto { TankContent="  " });
Check(html.Contains("Not specified"), "shared content summary treats whitespace as unspecified");
html = await RenderContent(new UnitDto { TankContent="<script>test</script> & Oil" });
Check(!html.Contains("<script>") && html.Contains("&lt;script&gt;") && html.Contains("&amp; Oil"), "tank content is safely HTML encoded");
var longContent = new string('A',120);
html = await RenderContent(new UnitDto { TankContent=longContent });
Check(html.Contains(longContent) && html.Contains("text-break"), "maximum length content is displayed in full with wrapping");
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
var assignmentResult = await managementApi.AssignUnitAsSalespersonAsync(new() { MacAddress="001122334455", AccountId=managementHandler.CustomerAccountId, TankContent="Fixture oil" });
Check(managementHandler.LastPath == "/api/salesperson/units/assign" && managementHandler.LastMethod == HttpMethod.Post &&
    JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("accountId").GetGuid() == managementHandler.CustomerAccountId, "salesperson assignment uses separate role endpoint");
Check(JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("tankContent").GetString() == "Fixture oil" && assignmentResult?.TankContent == "Fixture oil", "salesperson assignment sends and receives tank content");
foreach (var asDealer in new[] { true, false })
{
    await managementApi.AssignUnitAsync(new() { MacAddress="001122334455", AccountId=managementHandler.CustomerAccountId, TankContent="New oil" }, asDealer);
    Check(managementHandler.LastPath == $"/api/{(asDealer ? "dealer" : "admin")}/units/assign" &&
        JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("tankContent").GetString() == "New oil", $"{(asDealer ? "Dealer" : "Admin")} customer assignment sends content");
}
await managementApi.AssignUnitAsync(new() { MacAddress="001122334455", AccountId=managementHandler.DealerAccountId });
Check(JsonDocument.Parse(managementHandler.LastBody!).RootElement.GetProperty("tankContent").ValueKind == JsonValueKind.Null, "admin stock assignment sends no content");
await managementApi.UpdateTankContentAsync(managementHandler.UnitId, "Changed oil");
using (var request = JsonDocument.Parse(managementHandler.LastBody!))
    Check(managementHandler.LastPath == $"/api/units/{managementHandler.UnitId}/tank-content" && managementHandler.LastMethod == HttpMethod.Patch &&
        request.RootElement.GetProperty("tankContent").GetString() == "Changed oil" && request.RootElement.EnumerateObject().Count() == 1, "tank content edit uses dedicated endpoint without changing other metadata");
Check(TankContentUi.IsValid("  Hydraulic Oil ISO VG 46  ") && TankContentUi.IsValid(new string('A',120)) &&
    !TankContentUi.IsValid(null) && !TankContentUi.IsValid("  ") && !TankContentUi.IsValid(new string('A',121)) && !TankContentUi.IsValid("Oil\nType"), "tank content frontend validation matches backend boundaries");
Check(TankContentUi.RequiresContent(AccountRole.Customer) && !TankContentUi.RequiresContent(AccountRole.Dealer), "only customer assignments require tank content");
var assignedTank = new UnitDto { OwnershipStatus="CustomerAssigned", TankContent="Fixture oil" };
Check(TankContentUi.CanSave(assignedTank,AccountRole.Admin,"Different oil") && TankContentUi.CanSave(assignedTank,AccountRole.Dealer,"Different oil") && TankContentUi.CanSave(assignedTank,AccountRole.Salesperson,"Different oil") &&
    !TankContentUi.CanSave(assignedTank,AccountRole.Customer,"Different oil"), "only permitted roles can save content on customer units");
Check(!TankContentUi.CanSave(assignedTank,AccountRole.Dealer,"  Fixture oil  ") && !TankContentUi.CanSave(assignedTank,AccountRole.Dealer," ") &&
    TankContentUi.CanSave(new UnitDto{OwnershipStatus="CustomerAssigned"},AccountRole.Dealer,"Legacy oil"), "unchanged/invalid edits disabled and legacy assigned units editable");
Check(!TankContentUi.CanEdit(new UnitDto{OwnershipStatus="InInventory"},AccountRole.Admin) && !TankContentUi.CanEdit(new UnitDto{OwnershipStatus="DealerStock"},AccountRole.Dealer) &&
    !TankContentUi.CanEdit(new UnitDto{OwnershipStatus="ReviewRequired"},AccountRole.Admin), "stock and unresolved units have no content editor");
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
Check(html.Contains("Tank content (required)") && html.Contains("id=\"manage-assignment-content\"") && html.Contains("maxlength=\"120\"") && html.Contains("Save tank content") && html.Contains("value=\"Fixture oil\""), "dealer renders separate assignment and saved-content editors with correct field length");
managementHandler.Requests.Clear();
html = await RenderManagement(AccountRole.Salesperson, managementHandler.UnitId);
Check(html.Contains("My assigned units") && html.Contains("Fixture tank") && html.Contains("Assign customer") && html.Contains("Save details"), "salesperson panel renders own unit editing and customer assignment");
Check(html.Contains("Tank content (required)") && html.Contains("Save tank content") && html.Contains("value=\"Fixture oil\""), "salesperson renders same tank content assignment and edit fields");
Check(!html.Contains("Create salesperson") && !html.Contains("Save responsibility") && !html.Contains("Filter by salesperson") &&
    managementHandler.Requests.All(path => !path.StartsWith("/api/dealer/")), "salesperson UI has no dealer management controls or requests");
html = await RenderManagement(AccountRole.Salesperson, Guid.NewGuid());
Check(!html.Contains("Save details") && !html.Contains("Assign customer"), "foreign deep-link unit cannot select a management editor");
Check(!html.Contains("Save tank content") && !html.Contains("manage-assignment-content"), "foreign deep-link cannot render content forms");
managementHandler.StockUnit = true;
html = await RenderManagement(AccountRole.Dealer, managementHandler.UnitId);
Check(html.Contains("Tank content (required)") && !html.Contains("Save tank content") && !html.Contains("value=\"Fixture oil\""), "dealer stock shows only fresh assignment content field");
managementHandler.StockUnit = false;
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
class HistoryMock : HttpMessageHandler
{
    public int Total = 137;
    public HttpStatusCode LatestStatus = HttpStatusCode.OK, PageStatus = HttpStatusCode.OK;
    public List<string> Paths = [];
    public string? LastAuth;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var uri = req.RequestUri!;
        Paths.Add(uri.PathAndQuery);
        LastAuth = req.Headers.Authorization?.ToString();
        object body;
        if (uri.AbsolutePath.EndsWith("/latest"))
        {
            if (LatestStatus != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(LatestStatus));
            body = new MeasurementDto { Depth = 7 };
        }
        else if (uri.AbsolutePath.EndsWith("/measurements/page"))
        {
            if (PageStatus != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(PageStatus));
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            var page = int.Parse(query["page"].ToString());
            var size = int.Parse(query["pageSize"].ToString());
            var offset = (page - 1) * size;
            body = new MeasurementPageDto { Page = page, PageSize = size, TotalCount = Total,
                TotalPages = (Total + size - 1) / size, Items = Enumerable.Range(offset + 1, Math.Clamp(Total - offset, 0, size)).Select(n => new MeasurementDto { Depth = n }).ToList() };
        }
        else throw new Exception("Unexpected history call: " + uri);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json") });
    }
}
class TimeFormatMock : IJSRuntime
{
    public int Calls;
    public string[] LastDates = [];
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);
    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken ct, object?[]? args)
    {
        if (identifier != "timeZoneManager.formatDateTimes" || args is not { Length: 1 } || args[0] is not string[] values)
            throw new InvalidOperationException("Expected exactly one timestamp array per call.");
        Calls++;
        LastDates = values;
        return ValueTask.FromResult((TValue)(object)values.Select((_, i) => $"Formatted {i}").ToArray());
    }
}
class CsvDownloadFactory : IHttpClientFactory
{
    public byte[] Bytes = Encoding.UTF8.GetBytes("\uFEFFheader\r\n" + new string('x', 160000));
    public HttpStatusCode Status = HttpStatusCode.OK;
    public string MediaType = "text/csv";
    public bool BreakStream;
    public int Calls;
    public string? LastAuth, LastPath;
    public HttpClient CreateClient(string name) => new(new Handler(this)) { BaseAddress = new Uri("http://127.0.0.1:1/") };
    private sealed class Handler(CsvDownloadFactory fixture) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            fixture.Calls++;
            fixture.LastAuth = req.Headers.Authorization?.ToString();
            fixture.LastPath = req.RequestUri?.PathAndQuery;
            var response = new HttpResponseMessage(fixture.Status) { Content = new StreamContent(fixture.BreakStream ? new InterruptedCsvStream() : new MemoryStream(fixture.Bytes)) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(fixture.MediaType);
            response.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "fixture.csv" };
            return Task.FromResult(response);
        }
    }
    private sealed class InterruptedCsvStream : Stream
    {
        private bool sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (sent) throw new IOException("Synthetic interrupted attachment stream");
            sent = true;
            var size = Math.Min(32768,buffer.Length);
            buffer.Span[..size].Fill((byte)'x');
            return ValueTask.FromResult(size);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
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
    public bool IncludeInactive, CurrentSellerInactive, StockUnit;
    public string? LastPath, LastBody;
    public HttpMethod? LastMethod;
    public List<string> Requests = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        LastPath=req.RequestUri!.AbsolutePath; LastMethod=req.Method; LastBody=req.Content is null?null:await req.Content.ReadAsStringAsync(ct); Requests.Add(LastPath);
        var unit = new UnitDto { Id=UnitId, MacAddress="001122334455", UnitName="Fixture tank", DealerId=DealerId, DealerName="Fixture dealer", CustomerId=StockUnit?null:CustomerId, CustomerName=StockUnit?null:"Fixture customer", TankContent=StockUnit?null:"Fixture oil", SalespersonAccountId=CurrentSellerInactive?InactiveSellerId:SellerId, SalespersonName=CurrentSellerInactive?"Inactive seller":"Fixture seller", OwnershipStatus=StockUnit?"DealerStock":"CustomerAssigned" };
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
        else if (LastPath is "/api/salesperson/units/assign" or "/api/dealer/units/assign" or "/api/admin/units/assign") body=unit;
        else status=HttpStatusCode.NoContent;
        return new HttpResponseMessage(status) { Content=body is null?null:new StringContent(JsonSerializer.Serialize(body,new JsonSerializerOptions(JsonSerializerDefaults.Web)),Encoding.UTF8,"application/json") };
    }
}
