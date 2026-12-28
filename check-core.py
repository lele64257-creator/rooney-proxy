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
main=r'''
    static void Assert(bool value,string message){if(!value)throw new Exception(message);}
    static void Main(string[] args){
        var yaml="proxies:\n  - name: fixture-vless\n    type: vless\n    server: 127.0.0.1\n    port: 443\n    uuid: 11111111-1111-4111-8111-111111111111\n    network: raw\n    sni: example.invalid\n    encryption: none\n    flow: xtls-rprx-vision\n    packet-encoding: xudp\n    skip-cert-verify: False\n    reality-opts:\n      public-key: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n      short-id: abcd\n  - name: fixture-hy2\n    type: hysteria2\n    server: 127.0.0.1\n    port: 443\n    password: fixture-secret-not-a-real-account\n    servername: example.invalid\n    obfs: salamander\n    obfs-password: fixture-obfs-not-a-real-account\n    hop-interval: 30s\n    skip-cert-verify: True\n    fingerprint: '0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef'\n    alpn: [h3]\n";
        var nodes=Parse(yaml);
        Assert(nodes.Count==2,"node count");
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
        bool rejected=false;
        try{Parse(yaml.Replace("public-key: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","public-key: ''"));}catch(InvalidDataException){rejected=true;}
        Assert(rejected,"reject missing Reality key");
        Console.WriteLine("PASS real YamlDotNet parser, protocol fields, SNI aliases, TLS flags and 8 generated configurations");
    }
'''
code='using System;\nusing System.IO;\nusing System.Collections.Generic;\nusing System.Linq;\nusing System.Text.RegularExpressions;\nusing YamlDotNet.RepresentationModel;\nusing Map=System.Collections.Generic.Dictionary<string,object>;\n'+prefs+'\nstatic class Fixture {\n'+parser+config+main+'\n}\n'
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
