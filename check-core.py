"""Run extracted production parser/configuration bodies with real YamlDotNet.
This checks configurations and does not exercise Windows proxy APIs or live accounts.
The output directory must be dedicated to these synthetic fixtures.
"""
from pathlib import Path
import argparse
import subprocess,os,json,shutil
options=argparse.ArgumentParser()
for name in ('dotnet','csc','runtime','out'): options.add_argument('--'+name,required=True)
options.add_argument('--mihomo')
args=options.parse_args()
root=Path(__file__).resolve().parent
dest=Path(args.out).resolve();dest.mkdir(parents=True,exist_ok=True)
s=(root/'Engine.cs').read_text()
prefs=s[s.index('class Preferences {'):s.index('\nstatic class Engine')]
parser=s[s.index('    static string Field('):s.index('    public static string[] Cache()')]
config=s[s.index('    static readonly Dictionary<string,string> BuiltIn'):s.index('    static bool AdapterUp()')]
account=(root/'Account.cs').read_text()
normalize=account[account.index('    static List<Map> NormalizeNodes'):account.index('    // DPAPI-encrypted')]
probe=s[s.index('            var proxies=nodes.Select'):s.index('            var file=Path.Combine(dir,"config.json")')]
probe_method='static Map ProbeConfiguration(List<Map> nodes,int port,string secret){'+probe+'return config;}'
main=r'''
    static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    static void Main(string[] args){
        var yaml="global-client-fingerprint: firefox\nproxies:\n  - name: fixture-vless\n    type: vless\n    server: 127.0.0.1\n    port: 443\n    uuid: 11111111-1111-4111-8111-111111111111\n    network: raw\n    sni: example.invalid\n    encryption: none\n    flow: xtls-rprx-vision\n    packet-encoding: xudp\n    skip-cert-verify: False\n    reality-opts:\n      public-key: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n      short-id: abcd\n      support-x25519mlkem768: true\n  - name: fixture-hy2\n    type: hysteria2\n    server: 127.0.0.1\n    port: 443\n    password: fixture-secret-not-a-real-account\n    servername: example.invalid\n    obfs: salamander\n    obfs-password: fixture-obfs-not-a-real-account\n    hop-interval: 30s\n    skip-cert-verify: True\n    fingerprint: '0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef'\n    alpn: [h3]\n";
        var nodes=Parse(yaml);
        Assert(nodes.Count==2,"node count");
        Assert((string)nodes[0]["client-fingerprint"]=="firefox","inherited fingerprint");
        Assert((bool)((Map)nodes[0]["reality-opts"])["support-x25519mlkem768"],"Reality hybrid flag");
        var defaults=Parse(yaml.Replace("global-client-fingerprint: firefox\n", ""));
        Assert((string)defaults[0]["client-fingerprint"]=="chrome","default Reality fingerprint");
        var explicitFingerprint=Parse(yaml.Replace("network: raw", "client-fingerprint: safari\n    network: raw"));
        Assert((string)explicitFingerprint[0]["client-fingerprint"]=="safari","explicit fingerprint retained");
        Assert((string)nodes[0]["servername"]=="example.invalid"&&(string)nodes[0]["network"]=="tcp","VLESS name/network aliases");
        Assert((bool)nodes[0]["skip-cert-verify"]==false,"TLS verification retained");
        Assert((string)nodes[0]["packet-encoding"]=="xudp"&&(string)nodes[0]["encryption"]=="none","VLESS packet/encryption");
        Assert((string)nodes[1]["sni"]=="example.invalid"&&(bool)nodes[1]["skip-cert-verify"],"HY2 SNI/certificate flag");
        Assert((string)nodes[1]["obfs-password"]=="fixture-obfs-not-a-real-account"&&((string[])nodes[1]["alpn"])[0]=="h3","HY2 obfs/alpn");
        foreach(var node in nodes)foreach(var mode in new[]{0,1})foreach(var tun in new[]{false,true}){
            var p=new Preferences{mode=mode,tun=tun,ipv6=tun};p.Validate();
            var built=Configuration(p,node);
            Assert(((List<string>)built["rules"]).Last()=="MATCH,PROXY","proxy terminal rule");
            Assert((int)built["mixed-port"]==7897,"port");
            var name=(string)node["type"]+"-"+mode+"-"+tun+".json";
            File.WriteAllText(Path.Combine(args[0],name),System.Text.Json.JsonSerializer.Serialize(built));
        }
        var monthly=new Map(nodes[0]);monthly["_pool"]="ordinary";monthly["name"]="普通 · USA1-家宽节点+fixture@example.invalid";
        var home=new Map(nodes[0]);home["_pool"]="home";home["name"]="家宽 IP · USA1 fixture";
        var untimed=new Map(nodes[0]);untimed["_pool"]="不计时 · 家宽 · ";untimed["name"]="不计时 fixture";
        var normalized=NormalizeNodes(new List<Map>{monthly,home,untimed});
        Assert(normalized.Count==2&&Pool(normalized[0])=="home","deduplicate monthly home nodes");
        Assert(Pool(normalized[1])=="不计时 · 家宽 · ","untimed pool remains separate");
        var variant=new Map(home);variant["client-fingerprint"]="safari";
        Assert(NormalizeNodes(new List<Map>{home,variant}).Count==2,"different authentication parameters remain separate");
        Console.WriteLine("PASS monthly home de-duplication and strict untimed/parameter separation");
        var live=LiveConfiguration(new Preferences(),nodes[1],nodes,56788,"fixture-control-secret");
        var group=((Map[])live["proxy-groups"])[0];
        Assert(((string[])group["proxies"])[0]=="route-1","selected node is group default");
        Assert(((Map[])live["proxies"]).All(n=>!n.ContainsKey("_pool")),"no private pool metadata sent to core");
        File.WriteAllText(Path.Combine(args[0],"live-selection.json"),System.Text.Json.JsonSerializer.Serialize(live));
        var testConfig=ProbeConfiguration(nodes,56789,"fixture-control-secret");
        Assert((bool)testConfig["unified-delay"],"unified delay enabled in actual probe configuration");
        Assert((bool)((Map)testConfig["tun"])["enable"]==false,"probe must not enable TUN");
        File.WriteAllText(Path.Combine(args[0],"probe-unified.json"),System.Text.Json.JsonSerializer.Serialize(testConfig));
        bool rejected=false;
        try{Parse(yaml.Replace("public-key: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","public-key: ''"));}catch(InvalidDataException){rejected=true;}
        Assert(rejected,"reject missing Reality key");
        Console.WriteLine("PASS real YamlDotNet parser, protocol fields, SNI aliases, TLS flags and 8 generated configurations");
    }
'''
code='using System;\nusing System.IO;\nusing System.Collections.Generic;\nusing System.Linq;\nusing System.Text.RegularExpressions;\nusing YamlDotNet.RepresentationModel;\nusing Map=System.Collections.Generic.Dictionary<string,object>;\n'+prefs+'\nstatic class Engine {public static string Json(object value){return System.Text.Json.JsonSerializer.Serialize(value);}}\nstatic class Fixture {\nstatic string Pool(Map node){return node.ContainsKey("_pool")?(string)node["_pool"]:"";}\n'+normalize+parser+config+probe_method+main+'\n}\n'
(dest/'Fixture.cs').write_text(code)
dotnet=Path(args.dotnet)
runtime=Path(args.runtime)
shutil.copy2(root/'dist/RooneyProxy/YamlDotNet.dll',dest/'YamlDotNet.dll')
cmd=[str(dotnet),args.csc,'-nologo','-nostdlib','-langversion:5','-target:exe','-out:'+str(dest/'Fixture.dll'),'-r:'+','.join(str(p) for p in runtime.glob('*.dll'))+','+str(dest/'YamlDotNet.dll'),str(dest/'Fixture.cs')]
env=dict(os.environ,DOTNET_ROLL_FORWARD='Major')
subprocess.run(cmd,check=True,env=env)
(dest/'Fixture.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net'+runtime.name.split('.')[0]+'.0','framework':{'name':'Microsoft.NETCore.App','version':runtime.name}}}))
subprocess.run([str(dotnet),str(dest/'Fixture.dll'),str(dest)],check=True,env=env)

if args.mihomo:
 state=dest/'runtime';state.mkdir(exist_ok=True)
 for path in sorted(dest.glob('*.json')):
  if path.name.endswith('.runtimeconfig.json'):continue
  result=subprocess.run([args.mihomo,'-t','-d',str(state),'-f',str(path)],capture_output=True,text=True,timeout=20)
  if result.returncode:raise RuntimeError(path.name+': '+result.stdout+result.stderr)
  print('PASS actual Mihomo config test',path.name)
