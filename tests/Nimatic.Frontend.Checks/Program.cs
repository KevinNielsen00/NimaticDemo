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
Console.WriteLine($"Passed {passed}/{passed} checks");
class Mock : HttpMessageHandler {
 public Uri? LastUri; public string? LastAuth;
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
 LastUri=req.RequestUri;LastAuth=req.Headers.Authorization?.ToString();
 var json=LastUri!.AbsolutePath.EndsWith("device-status")?"{\"runMode\":2}":"{\"modeConfiguration\":{\"distanceDeltaMm\":25}}";
 return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});
 }
}
