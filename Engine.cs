using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using YamlDotNet.RepresentationModel;
using Map=System.Collections.Generic.Dictionary<string,object>;

class Preferences {
    public bool startup=false,silent=false,tun=false,ipv6=false;
    public bool updates=true,refresh=true;
    public int mode=0,node,port=17890;
    public string[] rules=new string[0],perfect=new string[0];
    public void Validate(){
        if(port<1||port>65535||node<0||mode<0||mode>1||rules==null||rules.Length>200||perfect==null||perfect.Length>10)throw new InvalidDataException();
        foreach(var r in rules)if(!Regex.IsMatch(r,@"\A(DOMAIN|DOMAIN-SUFFIX|DOMAIN-KEYWORD),[a-zA-Z0-9_-][a-zA-Z0-9._-]{0,252},(DIRECT|REJECT|PROXY)\z"))throw new InvalidDataException();
        foreach(var r in perfect)if(!Regex.IsMatch(r,@"\A(github|google|youtube|ai|netflix|telegram|ads),(DIRECT|REJECT|PROXY)\z"))throw new InvalidDataException();
    }
}

static class Engine {
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RooneyProxy","Data");
    public const string Releases="https://github.com/lele64257-creator/rooney-proxy/releases";
    static string FileAt(string name){return Path.Combine(Root,name);}
    public static string Json(object o){return new JavaScriptSerializer{MaxJsonLength=8388608}.Serialize(o);}
    public static void Save(string name,string data){
        Directory.CreateDirectory(Root);
        var file=FileAt(name);var tmp=file+".new";
        File.WriteAllBytes(tmp,ProtectedData.Protect(Encoding.UTF8.GetBytes(data),null,DataProtectionScope.CurrentUser));
        if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
    }
    public static string Load(string name){
        var path=FileAt(name);
        return File.Exists(path)?Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser)):null;
    }
    public static byte[] Get(string url,int limit,bool github=false,string cookie=null,bool logout=false){
        Uri uri;
        if(!Uri.TryCreate(url,UriKind.Absolute,out uri)||uri.Scheme!="https"||uri.UserInfo!=""||uri.IsLoopback)throw new InvalidDataException();
        var q=(HttpWebRequest)WebRequest.Create(uri);
        q.UserAgent="RooneyProxy/0.3.4";q.AllowAutoRedirect=false;q.Timeout=url==LatestApi?9000:30000;q.ReadWriteTimeout=30000;
        if(cookie!=null){
            q.Headers[HttpRequestHeader.Cookie]=cookie;
            if(logout){
                q.Method="POST";q.Headers["Origin"]=uri.GetLeftPart(UriPartial.Authority);
                q.ContentType="application/json";q.ContentLength=2;
                using(var body=q.GetRequestStream())body.Write(new byte[]{123,125},0,2);
            }
        }
        using(var res=(HttpWebResponse)q.GetResponse()){
            if(github&&res.StatusCode==HttpStatusCode.Found){
                var dest=new Uri(res.Headers["Location"]);
                if(dest.Host=="release-assets.githubusercontent.com"&&dest.Port==443)return Get(dest.AbsoluteUri,limit);
            }
            if(res.StatusCode!=HttpStatusCode.OK||res.ContentLength>limit)throw new InvalidDataException();
            using(var input=res.GetResponseStream())using(var data=new MemoryStream()){
                byte[] buffer=new byte[32768];int n;
                while((n=input.Read(buffer,0,buffer.Length))>0){
                    if(data.Length+n>limit)throw new InvalidDataException();
                    data.Write(buffer,0,n);
                }
                return data.ToArray();
            }
        }
    }
    public class StartFailure:Exception {public StartFailure(string message):base(message){}}
    const string LatestApi="https://api.github.com/repos/lele64257-creator/rooney-proxy/releases/latest";
    const string CoreUrl="https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-compatible-v1.19.36.zip";
    static byte[] Github(bool core){
        string url=core?CoreUrl:LatestApi;
        int limit=core?40000000:524288;
        try{return Get(url,limit,core);}
        catch(WebException){
            var curl=Path.Combine(Environment.SystemDirectory,"curl.exe");
            if(!File.Exists(curl))throw;
            var file=Path.GetTempFileName();
            try{
                var args="-q --fail --silent --location --proto =https --proto-redir =https --max-redirs 3 --connect-timeout 8 --max-time "+(core?"100":"15")+" --max-filesize "+limit+" --output \""+file+"\" "+url;
                using(var proc=Process.Start(new ProcessStartInfo(curl,args){UseShellExecute=false,CreateNoWindow=true})){
                    if(!proc.WaitForExit(core?105000:20000)){proc.Kill();throw new WebException("timeout",WebExceptionStatus.Timeout);}
                    if(proc.ExitCode!=0)throw new WebException("curl "+proc.ExitCode,proc.ExitCode==60?WebExceptionStatus.TrustFailure:proc.ExitCode==35?WebExceptionStatus.SecureChannelFailure:WebExceptionStatus.ConnectFailure);
                }
                if(new FileInfo(file).Length>limit)throw new InvalidDataException();
                return File.ReadAllBytes(file);
            }finally{File.Delete(file);}
        }
    }
    public static string Latest(){
        Version v;
        string tag;
        try{
            var item=new JavaScriptSerializer().Deserialize<Map>(Encoding.UTF8.GetString(Github(false)));
            tag=(string)item["tag_name"];
            if(!tag.StartsWith("v")||!Version.TryParse(tag.Substring(1),out v))throw new InvalidDataException();
        }catch{
            var req=(HttpWebRequest)WebRequest.Create(Releases+"/latest");
            req.UserAgent="RooneyProxy/0.3.4";req.AllowAutoRedirect=false;req.Timeout=12000;
            try{
                using(var response=(HttpWebResponse)req.GetResponse()){
                    var uri=new Uri(req.RequestUri,response.Headers["Location"]??"");
                    if(!uri.AbsoluteUri.StartsWith(Releases+"/tag/v",StringComparison.Ordinal))throw new InvalidDataException();
                    tag=uri.Segments.Last();
                    if(!Version.TryParse(tag.Substring(1),out v))throw new InvalidDataException();
                }
            }catch(WebException ex){
                using(var res=ex.Response as HttpWebResponse){
                    throw new IOException("GitHub 无法访问 · "+(res==null?ex.Status.ToString():"HTTP "+(int)res.StatusCode));
                }
            }catch{throw new IOException("GitHub 未返回有效版本号。");}
        }
        return v>new Version("0.3.4")?tag:"";
    }
    static string Hash(byte[] bytes){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
    static string Core(){
        string exe=FileAt("mihomo-1.19.36.exe");
        const string hash="b52a72e207ada0074425e75e7bdf8c0cfdf30d5db507a6d9bc52acd7efa1a74b";
        if(!File.Exists(exe)||Hash(File.ReadAllBytes(exe))!=hash){
            var offline=FileAt("mihomo-windows-amd64-compatible-v1.19.36.zip");
            var data=File.Exists(offline)&&new FileInfo(offline).Length<=40000000?File.ReadAllBytes(offline):Github(true);
            if(Hash(data)!="db4f54de11ebc2e8dcfeb1fe5bee722a4cdcafe66c5f79fc652a55ad98911609")throw new InvalidDataException();
            using(var z=new ZipArchive(new MemoryStream(data)))
            using(var input=z.GetEntry("mihomo-windows-amd64-compatible.exe").Open())
            using(var output=File.Create(exe+".tmp"))input.CopyTo(output);
            if(Hash(File.ReadAllBytes(exe+".tmp"))!=hash)throw new InvalidDataException();
            if(File.Exists(exe))File.Replace(exe+".tmp",exe,null);
            else File.Move(exe+".tmp",exe);
        }
        if(Hash(File.ReadAllBytes(exe))!=hash)throw new InvalidDataException();
        return exe;
    }
    static string Field(YamlMappingNode obj,string key){
        YamlNode node;
        return obj!=null&&obj.Children.TryGetValue(new YamlScalarNode(key),out node)&&node is YamlScalarNode?((YamlScalarNode)node).Value:null;
    }
    public static List<Map> Parse(string raw){
        var list=new List<Map>();
        if(String.IsNullOrEmpty(raw))return list;
        var yaml=new YamlStream();
        yaml.Load(new StringReader(raw));
        foreach(var entry in (YamlSequenceNode)yaml.Documents[0].RootNode["proxies"]){
            var m=entry as YamlMappingNode;var type=Field(m,"type");
            if(type!="vless"&&type!="hysteria2")continue;
            var server=Field(m,"server"); int port;
            if(String.IsNullOrEmpty(server)||!Int32.TryParse(Field(m,"port"),out port)||port<1||port>65535)continue;
            var p=new Map{{"type",type},{"server",server},{"port",port},{"name",Field(m,"name")??server}};
            foreach(var key in "uuid password flow encryption network servername sni client-fingerprint obfs obfs-password up down ports".Split(' ')){
                string v=Field(m,key);if(!String.IsNullOrEmpty(v))p[key]=v;
            }
            if(!p.ContainsKey(type=="vless"?"uuid":"password"))continue;
            p["udp"]=true;
            if(type=="vless"){
                if((Field(m,"network")??"tcp")!="tcp")continue;
                YamlNode reality;
                if(m.Children.TryGetValue(new YamlScalarNode("reality-opts"),out reality)){
                    var opts=reality as YamlMappingNode;
                    p["reality-opts"]=new Dictionary<string,string>{{"public-key",Field(opts,"public-key")},{"short-id",Field(opts,"short-id")??""}};
                    p["tls"]=true;
                }else p["tls"]=Field(m,"tls")=="true";
            }
            list.Add(p);if(list.Count>256)throw new InvalidDataException();
        }
        if(list.Count==0)throw new InvalidDataException();
        return list;
    }
    public static string[] Cache(){
        var value=Load("nodes");
        return value==null?null:new JavaScriptSerializer{MaxJsonLength=8388608}.Deserialize<string[]>(value);
    }
    static Map Configuration(Preferences prefs,Map picked){
        var proxy=new Map(picked);proxy["name"]="PROXY";
        var rules=new List<string>();var providers=new Map();
        if(prefs.mode==0){
            rules.AddRange(prefs.rules);
            rules.AddRange(new[]{"IP-CIDR,127.0.0.0/8,DIRECT,no-resolve","IP-CIDR,10.0.0.0/8,DIRECT,no-resolve","IP-CIDR,192.168.0.0/16,DIRECT,no-resolve","IP-CIDR,172.16.0.0/12,DIRECT,no-resolve"});
            if(prefs.ipv6)rules.AddRange(new[]{"IP-CIDR6,::1/128,DIRECT,no-resolve","IP-CIDR6,fc00::/7,DIRECT,no-resolve","IP-CIDR6,fe80::/10,DIRECT,no-resolve"});
            foreach(string option in prefs.perfect){
                var pair=option.Split(',');
                providers[pair[0]]=new {type="http",behavior="classical",format="yaml",interval=86400,path="./rules/"+pair[0]+".yaml",url="https://raw.githubusercontent.com/n0de-sudo/Perfect-Rules/main/Clash/rules/"+pair[0]+".yaml"};
                rules.Add("RULE-SET,"+option);
            }
            rules.Add("DOMAIN-SUFFIX,cn,DIRECT");
        }
        rules.Add("MATCH,PROXY");
        return new Map{{"mixed-port",prefs.port},{"bind-address","127.0.0.1"},{"allow-lan",false},{"mode","rule"},{"ipv6",prefs.ipv6},
            {"proxies",new[]{proxy}},{"rule-providers",providers},{"rules",rules},
            {"dns",new Map{{"enable",prefs.tun},{"ipv6",prefs.ipv6},{"enhanced-mode","fake-ip"},{"nameserver",new[]{"https://dns.alidns.com/dns-query","https://doh.pub/dns-query"}}}},
            {"tun",new Map{{"enable",prefs.tun},{"inet6-address",prefs.ipv6?new[]{"fdfe:dcba:9876::1/126"}:new string[0]},{"device","RooneyProxy"},{"stack","mixed"},{"auto-route",true},{"strict-route",true},{"auto-detect-interface",true},{"dns-hijack",new[]{"any:53"}}}}};
    }
    static bool AdapterUp(){
        return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(
            n=>n.Name=="RooneyProxy" && n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up);
    }
    static Process child;
    static volatile bool closing;
    public static bool Active {get{return child!=null&&!child.HasExited;}}
    public static void Stop(bool quit=false){
        if(quit)closing=true;
        var p=child;
        if(p!=null&&!p.HasExited){p.Kill();p.WaitForExit(4000);}
        if(p!=null&&p.HasExited){child=null;p.Dispose();}
        File.Delete(FileAt("active.json"));
    }
    public static void Start(Preferences prefs,Map proxy){
        prefs.Validate();
        Directory.CreateDirectory(Root);
        var probe=new TcpListener(IPAddress.Loopback,prefs.port);
        try{probe.ExclusiveAddressUse=true;probe.Start();}catch(SocketException ex){
            throw new StartFailure("端口 "+prefs.port+(ex.SocketErrorCode==SocketError.AddressAlreadyInUse?" 已被占用":" 不可用 · "+ex.SocketErrorCode)+"，请在设置中修改混合端口。");
        }finally{probe.Stop();}
        if(prefs.tun && AdapterUp())throw new StartFailure("RooneyProxy 虚拟网卡仍在运行，请先退出其他代理。");
        string exe;
        try{exe=Core();}
        catch(WebException ex){throw new StartFailure("Mihomo 下载失败 · "+ex.Status+"，请检查 GitHub 连通性和系统时间。");}
        catch(InvalidDataException){throw new StartFailure("Mihomo 文件校验失败，已阻止启动。");}
        catch(Exception ex){throw new StartFailure("准备 Mihomo 失败 · "+ex.GetType().Name);}
        string reason=null;
        DataReceivedEventHandler inspect=(sender,e)=>{
            if(e.Data==null)return;
            var line=e.Data.ToLowerInvariant();
            if(!line.Contains("error")&&!line.Contains("fatal")&&!line.Contains("fail")&&!line.Contains("denied")&&!line.Contains("in use"))return;
            if(line.Contains("address already in use")||line.Contains("only one usage"))reason="端口 "+prefs.port+" 被占用，请修改混合端口。";
            else if(line.Contains("wintun")||line.Contains("start tun")||line.Contains("create tun"))reason="TUN 网卡创建失败，请检查驱动和管理员权限。";
            else if(line.Contains("rule-provider")||line.Contains("rule set")||line.Contains("rule-set"))reason="规则集加载失败，请检查规则下载或停用对应规则组。";
            else if(line.Contains("parse config")&&reason==null)reason="内核配置解析失败，请刷新节点并检查规则。";
        };
        if(closing)return;
        var config=FileAt("active.json");
        File.WriteAllText(config,Json(Configuration(prefs,proxy)),new UTF8Encoding(false));
        try{
            if(closing)return;
            child=Process.Start(new ProcessStartInfo(exe,"-d \""+Root+"\" -f \""+config+"\""){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Root,RedirectStandardOutput=true,RedirectStandardError=true});
            child.OutputDataReceived+=inspect;child.ErrorDataReceived+=inspect;
            child.BeginOutputReadLine();child.BeginErrorReadLine();
            for(int i=0;i<300&&!closing&&Active;i++){
                if(i>6&&(!prefs.tun||AdapterUp()))using(var client=new TcpClient()){
                    try{client.Connect(IPAddress.Loopback,prefs.port);return;}catch(SocketException){}
                }
                Thread.Sleep(150);
            }
            if(child!=null&&child.HasExited)child.WaitForExit();
            throw new StartFailure(reason??(!Active?"Mihomo 提前退出 · "+(child==null?"已停止":child.ExitCode.ToString()):prefs.tun&&!AdapterUp()?"TUN 网卡启动超时。":"等待端口 "+prefs.port+" 监听超时。"));
        }catch(System.ComponentModel.Win32Exception ex){Stop();throw new StartFailure("Windows 无法启动 Mihomo · 错误码 "+ex.NativeErrorCode);}
        catch{Stop();throw;}
        finally{File.Delete(config);}
    }
}
