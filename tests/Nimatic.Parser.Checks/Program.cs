using Backend.Services;
using Backend.Models;

const string mac = "82C93FE80300";
const string topic = "IOT/" + mac;
const string old = """{"L":33,"C":5,"P":3.4,"T":23.5,"D":"82C93FE80300"}""";
const string full = """{"L":33,"C":5,"P":3.4,"T":23.5,"CSQ":20,"R":0,"D":"82C93FE80300","M":[1,0,1,5,0,1,0,110,9,10,0.5],"TS":[1,43200,110,900,15768000,110]}""";
int passed = 0;
int failed = 0;
void Check(string name, bool condition) {
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {name}");
    if (condition) passed++; else failed++;
}
bool Parse(string json, string t, out MqttPayload? p) => MqttPayloadParser.TryParse(json,t,out p,out _);
Check("Documented R8.1.9 payload", Parse(full,topic,out var current) && current is {CSQ:20, R:0, RunMode:1, FirmwareEpoch:9, DistanceDeltaMm:10, TemperatureDeltaC:0.5m, MaxReboot:1, NextSleepSeconds:110} && current.L == 33);
Check("Legacy payload / optional values absent", Parse(old,"IOT",out var legacy) && legacy is {CSQ:null,R:null,M:null,TS:null,NextSleepSeconds:null});
Check("Legacy payload with unquoted hexadecimal MAC", Parse(old.Replace("\""+mac+"\"",mac),"IOT",out var unquoted) && unquoted?.GetMacAddress()==mac);
Check("Legacy all-digit numeric MAC", Parse(old.Replace("\""+mac+"\"","123456789012"),"IOT",out var numeric) && numeric?.GetMacAddress()=="123456789012");
Check("Lowercase MAC normalized", Parse(old.Replace(mac,mac.ToLowerInvariant()),topic,out var lower) && lower?.GetMacAddress()==mac);
Check("CSQ 99 accepted as unknown", Parse(full.Replace("\"CSQ\":20","\"CSQ\":99"),topic,out var unknown) && unknown?.CSQ==99);
Check("Extra array elements ignored for validation", Parse(full.Replace("0.5]","0.5,\"future\"]").Replace("15768000,110]","15768000,110,{\"future\":true}]"),topic,out var extra) && extra?.RunMode==1 && extra.NextSleepSeconds==110);
Check("Partial arrays safely handled", Parse(full.Replace("[1,0,1,5,0,1,0,110,9,10,0.5]","[1]").Replace("[1,43200,110,900,15768000,110]","[]"),topic,out var partial) && partial?.RunMode==1 && partial.FirmwareEpoch==null && partial.NextSleepSeconds==null);
Check("Topic device mismatch rejected", !Parse(full,"IOT/AAAAAAAAAAAA",out _));
Check("Invalid MAC rejected", !Parse(old.Replace(mac,"invalid"),"IOT",out _));
Check("Missing distance rejected", !Parse(old.Replace("\"L\":33,",""),topic,out _));
Check("Missing boot count rejected", !Parse(old.Replace("\"C\":5,",""),topic,out _));
Check("Negative distance rejected", !Parse(old.Replace("\"L\":33","\"L\":-1"),topic,out _));
Check("Invalid CSQ rejected", !Parse(full.Replace("\"CSQ\":20","\"CSQ\":32"),topic,out _));
Check("Negative registration time rejected", !Parse(full.Replace("\"R\":0","\"R\":-1"),topic,out _));
Check("Invalid mode rejected", !Parse(full.Replace("[1,0,1,5","[3,0,1,5"),topic,out _));
Check("Invalid flag rejected", !Parse(full.Replace("[1,0,1,5","[1,2,1,5"),topic,out _));
Check("Invalid known timing rejected", !Parse(full.Replace("15768000,110]","15768000,-110]"),topic,out _));
Check("Invalid JSON rejected", !Parse("{not-json",topic,out _));
Check("Wrong JSON root rejected", !Parse("[]",topic,out _));
Check("Zero reading accepted", Parse(old.Replace("\"L\":33","\"L\":0"),topic,out _));
Check("Negative temperature accepted", Parse(old.Replace("\"T\":23.5","\"T\":-5.0"),topic,out _));
Console.WriteLine($"Passed {passed}; failed {failed}");
return failed == 0 ? 0 : 1;
