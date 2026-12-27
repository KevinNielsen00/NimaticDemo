using Backend.Services;
using Backend.Models;
using System.Text.Json;

const string mac = "82C93FE80300";
const string topic = "IOT/" + mac;
const string old = """{"L":27,"C":6,"P":3.3,"T":19.2,"D":"82C93FE80300"}""";
const string full = """{"L":33,"C":5,"P":3.4,"T":23.5,"CSQ":20,"R":0,"D":"82C93FE80300","M":[1,0,1,5,0,1,0,110,9,10,0.5],"TS":[1,43200,110,900,15768000,110]}""";
int passed = 0, failed = 0;
void Check(string name, bool condition) {
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {name}");
    if (condition) passed++; else failed++;
}
MqttPayload Parse(string json, string t) {
    if (!MqttPayloadParser.TryParse(json,t,out var p,out var e)) throw new Exception(e);
    return p;
}
var id=Guid.NewGuid();
var at=new DateTime(2026,12,27,10,0,0,DateTimeKind.Utc);
var payload=Parse(full,topic);
var m=MqttTelemetryMapper.CreateMeasurement(id,payload,at);
Check("Existing fields and timestamp unchanged",m.UnitId==id && m.Depth==33 && m.Restarts==5 && m.Battery==3.4m && m.Temperature==23.5m && m.MeasuredAt==at);
Check("New measurement values mapped",m.SignalQuality==20 && m.NetworkRegistrationSeconds==0 && m.RunMode==1 && m.NextSleepSeconds==110);
var state=new UnitDeviceState {UnitId=id};
MqttTelemetryMapper.UpdateDeviceState(state,payload,full,at);
Check("Latest state mapped",state.LastSeenAt==at && state.FirmwareEpoch==9 && state.RunMode==1 && state.NextSleepSeconds==110 && state.LastPayload==full);
using var mode=JsonDocument.Parse(state.ModeConfiguration!);
using var timing=JsonDocument.Parse(state.TimingConfiguration!);
Check("Arrays stored as accurate JSON",mode.RootElement.GetArrayLength()==11 && mode.RootElement[10].GetDecimal()==0.5m && timing.RootElement.GetArrayLength()==6 && timing.RootElement[5].GetInt32()==110);
Check("Configuration timestamps set",state.ModeConfigurationReceivedAt==at && state.TimingConfigurationReceivedAt==at);
var legacy=Parse(old,"IOT");
var oldM=MqttTelemetryMapper.CreateMeasurement(id,legacy,at.AddMinutes(2));
Check("Legacy readings have null optional fields",oldM.SignalQuality==null && oldM.NetworkRegistrationSeconds==null && oldM.RunMode==null && oldM.NextSleepSeconds==null);
var lastMode=state.ModeConfiguration;
var lastTiming=state.TimingConfiguration;
MqttTelemetryMapper.UpdateDeviceState(state,legacy,old,at.AddMinutes(2));
Check("Legacy event updates current state",state.LastSeenAt==at.AddMinutes(2) && state.LastPayload==old && state.RunMode==null && state.NextSleepSeconds==null);
Check("Legacy event preserves last known configuration",state.ModeConfiguration==lastMode && state.TimingConfiguration==lastTiming && state.FirmwareEpoch==9 && state.ModeConfigurationReceivedAt==at && state.TimingConfigurationReceivedAt==at);
MqttTelemetryMapper.UpdateDeviceState(state,payload,full,at.AddMinutes(1));
Check("Older event does not overwrite latest state",state.LastSeenAt==at.AddMinutes(2) && state.LastPayload==old);
var next=full.Replace("\"CSQ\":20","\"CSQ\":99").Replace("15768000,110]","15768000,43200]");
var nextPayload=Parse(next,topic);
MqttTelemetryMapper.UpdateDeviceState(state,nextPayload,next,at.AddMinutes(3));
Check("New reported config replaces old configuration",state.NextSleepSeconds==43200 && state.TimingConfigurationReceivedAt==at.AddMinutes(3) && state.LastPayload==next);
Check("Unknown signal remains 99, not zero",MqttTelemetryMapper.CreateMeasurement(id,nextPayload,at).SignalQuality==99);
var malformed=old.Replace("\""+mac+"\"",mac);
MqttTelemetryMapper.UpdateDeviceState(state,Parse(malformed,"IOT"),malformed,at.AddMinutes(4));
Check("Original legacy raw message preserved",state.LastPayload==malformed);
Console.WriteLine($"Passed {passed}; failed {failed}");
return failed == 0 ? 0 : 1;
