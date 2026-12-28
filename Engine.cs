using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
    public bool updates=true,refresh=true,systemProxy=true;
    public bool closeConnections=false;
    public int mode=0,node,port=7897;
    public string selected="";
    public string[] rules=new string[0],perfect=new string[0];
    public void Validate(){
        if(port<1||port>65535||node<0||mode<0||mode>1||rules==null||rules.Length>200||perfect==null||perfect.Length>10)throw new InvalidDataException();
        foreach(var r in rules)if(!Regex.IsMatch(r,@"\A(DOMAIN|DOMAIN-SUFFIX|DOMAIN-KEYWORD),[a-zA-Z0-9_-][a-zA-Z0-9._-]{0,252},(DIRECT|REJECT|PROXY)\z"))throw new InvalidDataException();
        foreach(var r in perfect)if(!Regex.IsMatch(r,@"\A(github|google|youtube|ai|netflix|telegram|ads),(DIRECT|REJECT|PROXY)\z"))throw new InvalidDataException();
    }
}

static class Engine {
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RooneyProxy","Data");
    static readonly object logGate=new object();
    static volatile string lastCoreIssue="";
    static int startupId;
    public static void Note(string stage,string message){
        try{
            lock(logGate){
                Directory.CreateDirectory(Root);
                var file=FileAt("diagnostics.log");
                if(File.Exists(file)&&new FileInfo(file).Length>65536)File.WriteAllText(file,"");
                File.AppendAllText(file,DateTime.UtcNow.ToString("O")+" "+stage+" "+message+Environment.NewLine);
            }
        }catch{}
    }
    public static string[] Logs(){
        try{lock(logGate){var file=FileAt("diagnostics.log");return File.Exists(file)?File.ReadAllLines(file).Reverse().Take(200).Reverse().ToArray():new string[0];}}
        catch{return new[]{"日志暂不可读取。"};}
    }
    static string CoreIssue(string line){
        if(line.Contains("address already in use")||line.Contains("only one usage"))return "本地端口被占用";
        if(line.Contains("wintun")||line.Contains("start tun")||line.Contains("create tun"))return "TUN 网卡或权限错误";
        if(line.Contains("x509")||line.Contains("certificate")||line.Contains("handshake"))return "握手或证书错误";
        if(line.Contains("authentication")||line.Contains("invalid user"))return "节点认证错误";
        if(line.Contains("timeout")||line.Contains("deadline exceeded"))return "节点连接或 DNS 超时";
        if(line.Contains("resolve")||line.Contains("dns"))return "DNS 解析异常";
        if(line.Contains("parse config")||line.Contains("configuration"))return "配置解析异常";
        return "内核报告连接错误";
    }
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
        q.KeepAlive=false;q.Proxy=null;
        q.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        q.UserAgent="RooneyProxy/4.0.4";q.AllowAutoRedirect=false;q.Timeout=uri.AbsolutePath=="/api/downloads"?10000:30000;q.ReadWriteTimeout=30000;
        if(cookie!=null){
            q.CookieContainer=new CookieContainer();
            q.CookieContainer.SetCookies(uri,cookie+"; Path=/; Secure; HttpOnly");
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
    static string Hash(byte[] bytes){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
    static string Core(){
        string exe=FileAt("mihomo-1.19.36.exe");
        const string hash="b52a72e207ada0074425e75e7bdf8c0cfdf30d5db507a6d9bc52acd7efa1a74b";
        if(!File.Exists(exe)||Hash(File.ReadAllBytes(exe))!=hash){
            var offline=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Mihomo.zip");
            if(!File.Exists(offline)||new FileInfo(offline).Length>40000000)throw new InvalidDataException();
            var data=File.ReadAllBytes(offline);
            if(Hash(data)!="db4f54de11ebc2e8dcfeb1fe5bee722a4cdcafe66c5f79fc652a55ad98911609")throw new InvalidDataException();
            using(var z=new ZipArchive(new MemoryStream(data))){
                var entry=z.GetEntry("mihomo-windows-amd64-compatible.exe");
                if(entry==null)throw new InvalidDataException();
                using(var input=entry.Open())using(var output=File.Create(exe+".tmp"))input.CopyTo(output);
            }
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
        var globalFingerprint=Field(yaml.Documents[0].RootNode as YamlMappingNode,"global-client-fingerprint");
        foreach(var entry in (YamlSequenceNode)yaml.Documents[0].RootNode["proxies"]){
            var m=entry as YamlMappingNode;var type=Field(m,"type");
            if(type=="hy2")type="hysteria2";
            if(type!="vless"&&type!="hysteria2")continue;
            var server=Field(m,"server"); int port;
            if(String.IsNullOrEmpty(server)||!Int32.TryParse(Field(m,"port"),out port)||port<1||port>65535)continue;
            var p=new Map{{"type",type},{"server",server},{"port",port},{"name",Field(m,"name")??server}};
            foreach(var key in "uuid password flow encryption network servername sni client-fingerprint obfs obfs-password up down ports fingerprint packet-encoding hop-interval name-cert-verify".Split(' ')){
                string v=Field(m,key);if(!String.IsNullOrEmpty(v))p[key]=v;
            }
            if(!p.ContainsKey(type=="vless"?"uuid":"password"))continue;
            p["udp"]=true;
            bool skip;
            if(Boolean.TryParse(Field(m,"skip-cert-verify"),out skip))p["skip-cert-verify"]=skip;
            YamlNode alpn;
            if(m.Children.TryGetValue(new YamlScalarNode("alpn"),out alpn)&&alpn is YamlSequenceNode){
                var values=((YamlSequenceNode)alpn).Children.OfType<YamlScalarNode>().Select(x=>x.Value).ToArray();
                if(values.Length>0)p["alpn"]=values;
            }
            if(type=="vless"){
                var network=Field(m,"network")??"tcp";
                if(network=="raw")network="tcp";
                if(network!="tcp")continue;
                p["network"]=network;
                if(!p.ContainsKey("servername")&&p.ContainsKey("sni"))p["servername"]=p["sni"];
                YamlNode reality;
                if(m.Children.TryGetValue(new YamlScalarNode("reality-opts"),out reality)){
                    var opts=reality as YamlMappingNode;
                    var publicKey=Field(opts,"public-key");
                    if(String.IsNullOrWhiteSpace(publicKey))throw new InvalidDataException("Reality public key missing");
                    var options=new Map{{"public-key",publicKey},{"short-id",Field(opts,"short-id")??""}};
                    bool hybrid;
                    if(Boolean.TryParse(Field(opts,"support-x25519mlkem768"),out hybrid))options["support-x25519mlkem768"]=hybrid;
                    p["reality-opts"]=options;
                    if(!p.ContainsKey("client-fingerprint"))p["client-fingerprint"]=String.IsNullOrEmpty(globalFingerprint)?"chrome":globalFingerprint;
                    p["tls"]=true;
                }else p["tls"]=String.Equals(Field(m,"tls"),"true",StringComparison.OrdinalIgnoreCase);
            }
            if(type=="hysteria2"&&!p.ContainsKey("sni")&&p.ContainsKey("servername"))p["sni"]=p["servername"];
            list.Add(p);if(list.Count>256)throw new InvalidDataException();
        }
        if(list.Count==0)throw new InvalidDataException();
        return list;
    }
    public static string[] Cache(){
        var value=Load("nodes");
        return value==null?null:new JavaScriptSerializer{MaxJsonLength=8388608}.Deserialize<string[]>(value);
    }
    static readonly Dictionary<string,string> BuiltIn=new Dictionary<string,string>{
        {"github","github.com github.io githubusercontent.com githubassets.com github.dev"},
        {"google","google.com googleapis.com gstatic.com googleusercontent.com gmail.com google.co.jp google.com.hk"},
        {"youtube","youtube.com youtu.be googlevideo.com ytimg.com youtube-nocookie.com"},
        {"ai","openai.com chatgpt.com oaistatic.com oaiusercontent.com anthropic.com claude.ai gemini.google.com perplexity.ai"},
        {"netflix","netflix.com nflxvideo.net nflximg.net nflxso.net nflxext.com"},
        {"telegram","telegram.org t.me telegram.me telegra.ph telegram-cdn.org"},
        {"ads","doubleclick.net googlesyndication.com googleadservices.com adservice.google.com adsrvr.org"}
    };
    static Map Configuration(Preferences prefs,Map picked){
        var proxy=new Map(picked);proxy.Remove("_pool");proxy["name"]="PROXY";
        var rules=new List<string>();var providers=new Map();
        if(prefs.mode==0){
            rules.AddRange(prefs.rules);
            rules.AddRange(new[]{"IP-CIDR,127.0.0.0/8,DIRECT,no-resolve","IP-CIDR,10.0.0.0/8,DIRECT,no-resolve","IP-CIDR,192.168.0.0/16,DIRECT,no-resolve","IP-CIDR,172.16.0.0/12,DIRECT,no-resolve"});
            if(prefs.ipv6)rules.AddRange(new[]{"IP-CIDR6,::1/128,DIRECT,no-resolve","IP-CIDR6,fc00::/7,DIRECT,no-resolve","IP-CIDR6,fe80::/10,DIRECT,no-resolve"});
            foreach(string option in prefs.perfect){
                var pair=option.Split(',');
                foreach(string domain in BuiltIn[pair[0]].Split(' '))
                    rules.Add("DOMAIN-SUFFIX,"+domain+","+pair[1]);
            }
            rules.Add("DOMAIN-SUFFIX,cn,DIRECT");
        }
        rules.Add("MATCH,PROXY");
        return new Map{{"mixed-port",prefs.port},{"bind-address","127.0.0.1"},{"allow-lan",false},{"mode","rule"},{"ipv6",prefs.ipv6},
            {"proxies",new[]{proxy}},{"rule-providers",providers},{"rules",rules},
            {"dns",new Map{{"enable",prefs.tun},{"ipv6",prefs.ipv6},{"enhanced-mode","fake-ip"},{"proxy-server-nameserver",new[]{"https://dns.alidns.com/dns-query","https://doh.pub/dns-query"}},{"nameserver",new[]{"https://dns.alidns.com/dns-query","https://doh.pub/dns-query"}}}},
            {"tun",new Map{{"enable",prefs.tun},{"inet6-address",prefs.ipv6?new[]{"fdfe:dcba:9876::1/126"}:new string[0]},{"device","RooneyProxy"},{"stack","mixed"},{"auto-route",true},{"strict-route",true},{"auto-detect-interface",true},{"dns-hijack",new[]{"any:53"}}}}};
    }
    static Map LiveConfiguration(Preferences prefs,Map picked,List<Map> candidates,int controlPort,string secret){
        var config=Configuration(prefs,picked);
        int selected=candidates.FindIndex(n=>Object.ReferenceEquals(n,picked));
        if(selected<0)throw new InvalidDataException();
        config["proxies"]=candidates.Select((node,i)=>{var copy=new Map(node);copy.Remove("_pool");copy["name"]="route-"+i;return copy;}).ToArray();
        var choices=new[]{"route-"+selected}.Concat(Enumerable.Range(0,candidates.Count).Where(i=>i!=selected).Select(i=>"route-"+i)).ToArray();
        config["proxy-groups"]=new[]{new Map{{"name","PROXY"},{"type","select"},{"proxies",choices}}};
        config["external-controller"]="127.0.0.1:"+controlPort;config["secret"]=secret;
        return config;
    }
    static bool AdapterUp(){
        return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Any(
            n=>n.Name=="RooneyProxy" && n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up);
    }
    static Process child;
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetInformationJobObject(IntPtr job,int infoClass,byte[] info,int length);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    static IntPtr job;
    // Windows closes the job handle when the client dies, which also ends the core.
    static void BindToClient(Process process){
        if(job==IntPtr.Zero){
            var handle=CreateJobObject(IntPtr.Zero,null);
            if(handle==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
            var info=new byte[144]; // x64 JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            BitConverter.GetBytes(0x2000).CopyTo(info,16); // KILL_ON_JOB_CLOSE
            if(!SetInformationJobObject(handle,9,info,info.Length)){var error=new System.ComponentModel.Win32Exception();CloseHandle(handle);throw error;}
            job=handle;
        }
        if(!AssignProcessToJobObject(job,process.Handle))throw new System.ComponentModel.Win32Exception();
    }
    static volatile bool closing;
    static int livePort;
    static string liveSecret;
    static string[] liveNodes=new string[0];
    static string Signature(Map node){var copy=new Map(node);copy.Remove("name");return Hash(Encoding.UTF8.GetBytes(Json(copy)));}
    public static bool CanSwitch(Map node){return node!=null&&Active&&livePort>0&&Array.IndexOf(liveNodes,Signature(node))>=0;}
    public static void Switch(Map node,bool closeConnections=false){
        if(!CanSwitch(node))throw new StartFailure("节点配置已更新，需要重新连接后切换。");
        int port=livePort;string secret=liveSecret;
        string selected="route-"+Array.IndexOf(liveNodes,Signature(node));
        Func<string> current=()=>Convert.ToString(new JavaScriptSerializer().Deserialize<Map>(Controller(port,secret,"/proxies/PROXY",3000))["now"]);
        string before=current();
        if(before==selected)return;
        try{
            Controller(port,secret,"/proxies/PROXY",3000,null,"PUT",Json(new {name=selected}));
            if(current()!=selected)throw new InvalidOperationException();
        }catch{
            // A lost PUT reply can still mean success. Confirm before rolling back.
            bool confirmed=false;
            try{confirmed=current()==selected;}catch{}
            if(!confirmed){
                try{
                    Controller(port,secret,"/proxies/PROXY",3000,null,"PUT",Json(new {name=before}));
                    if(current()!=before)throw new InvalidOperationException();
                }catch{Stop();throw new StartFailure("节点切换状态无法确认，已断开，请重新连接。");}
                throw new StartFailure("节点切换失败，已恢复原节点。");
            }
        }
        if(closeConnections){
            try{Controller(port,secret,"/connections",3000,null,"DELETE");}
            catch{Note("switch","new node selected; closing old connections failed");}
        }
        Note("switch","strategy group changed; core and TUN retained");
    }
    public static bool Active {get{return child!=null&&!child.HasExited;}}
    public static void Stop(bool quit=false){
        if(quit)closing=true;
        Interlocked.Increment(ref startupId);
        livePort=0;liveSecret=null;liveNodes=new string[0];
        Exception proxyError=null;
        try{SystemProxy.Restore();}catch(Exception e){proxyError=e;}
        var p=child;
        if(p!=null&&!p.HasExited){p.Kill();p.WaitForExit(4000);}
        if(p!=null&&p.HasExited){child=null;p.Dispose();}
        File.Delete(FileAt("active.json"));
        if(proxyError!=null)throw new StartFailure("系统代理恢复失败，请在 Windows 代理设置中检查本地代理开关。");
    }
    public static string Probe(int port){
        var result=Connectivity.Probe(port);
        var issue=lastCoreIssue;
        return result==null?null:result+(String.IsNullOrEmpty(issue)?"":"；内核："+issue);
    }
    // A separate loopback-only controller tests complete proxy handshakes without
    // changing the running connection, Windows proxy, DNS or TUN routes.
    public static void TestDelays(List<Map> nodes,Action<int,int,string> result,Func<bool> cancelled){
        Directory.CreateDirectory(Root);
        var dir=Path.Combine(Root,"probe-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Process probe=null;
        try{
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
            var secret=Guid.NewGuid().ToString("N");
            var proxies=nodes.Select((node,i)=>{var copy=new Map(node);copy.Remove("_pool");copy["name"]="probe-"+i;return copy;}).ToArray();
            var config=new Map{{"mixed-port",0},{"allow-lan",false},{"ipv6",false},{"mode","rule"},{"unified-delay",true},
                {"external-controller","127.0.0.1:"+port},{"secret",secret},{"proxies",proxies},
                {"rules",new[]{"MATCH,DIRECT"}},{"tun",new Map{{"enable",false}}},{"dns",new Map{{"enable",false}}}};
            var file=Path.Combine(dir,"config.json");
            File.WriteAllText(file,Json(config),new UTF8Encoding(false));
            var exe=Core();
            if(closing)return;
            probe=Process.Start(new ProcessStartInfo(exe,"-d \""+dir+"\" -f \""+file+"\""){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir});
            BindToClient(probe);
            bool ready=false;
            for(int i=0;i<100&&!closing&&!probe.HasExited;i++){
                try{Controller(port,secret,"/version",1000);ready=true;break;}catch(WebException){}
                Thread.Sleep(100);
            }
            if(!ready)throw new StartFailure("测速内核启动失败，请检查内置 Mihomo 或重试。");
            File.Delete(file);
            // Limit concurrency so a large subscription cannot flood the network.
            for(int offset=0;offset<nodes.Count&&!closing&&!cancelled();offset+=4){
                var tasks=new List<System.Threading.Tasks.Task>();
                for(int j=offset;j<Math.Min(offset+4,nodes.Count);j++){
                    int index=j;
                    tasks.Add(System.Threading.Tasks.Task.Run(()=>{
                        int delay=-1;string issue="";
                        try{
                            var body=Controller(port,secret,"/proxies/probe-"+index+"/delay?timeout=5000&expected=204&url="+Uri.EscapeDataString("https://www.gstatic.com/generate_204"),6500,()=>closing||cancelled());
                            var data=new JavaScriptSerializer().Deserialize<Map>(body);
                            if(data==null||!data.ContainsKey("delay")||data["delay"]==null)throw new InvalidOperationException();
                            delay=Convert.ToInt32(data["delay"]);
                            if(delay<0)delay=-1;
                        }catch(OperationCanceledException){return;}
                        catch(WebException error){
                            issue="节点连接失败或超时";
                            try{
                                using(var response=error.Response){
                                    if(response!=null)using(var reader=new StreamReader(response.GetResponseStream())){
                                        var text=new char[4096];int count=reader.Read(text,0,text.Length);
                                        issue=CoreIssue(new string(text,0,count).ToLowerInvariant());
                                    }
                                }
                            }catch(IOException){}catch(WebException){}
                        }catch(InvalidOperationException){issue="测速响应异常";}catch(ArgumentException){issue="测速响应异常";}
                        catch(FormatException){issue="测速响应异常";}catch(OverflowException){issue="测速响应异常";}
                        if(delay<0&&issue=="")issue="节点连接失败或超时";
                        Note("test","node="+(index+1)+" type="+nodes[index]["type"]+" "+(delay<0?issue:delay+" ms"));
                        if(!closing&&!cancelled())result(index,delay,issue);
                    }));
                }
                System.Threading.Tasks.Task.WaitAll(tasks.ToArray());
            }
        }finally{
            if(probe!=null){try{if(!probe.HasExited){probe.Kill();probe.WaitForExit(4000);}}finally{probe.Dispose();}}
            try{Directory.Delete(dir,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    static string Controller(int port,string secret,string path,int timeout,Func<bool> cancelled=null,string method="GET",string body=null){
        var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+port+path);
        request.Proxy=null;request.Headers["Authorization"]="Bearer "+secret;
        request.Timeout=timeout;request.ReadWriteTimeout=timeout;request.AllowAutoRedirect=false;request.KeepAlive=false;
        request.Method=method;
        if(body!=null){
            var bytes=Encoding.UTF8.GetBytes(body);request.ContentType="application/json";request.ContentLength=bytes.Length;
            using(var output=request.GetRequestStream())output.Write(bytes,0,bytes.Length);
        }
        var pending=request.BeginGetResponse(null,null);
        using(var wait=pending.AsyncWaitHandle){
            var watch=Stopwatch.StartNew();
            while(!wait.WaitOne(100)){
                if(cancelled!=null&&cancelled()){request.Abort();throw new OperationCanceledException();}
                if(watch.ElapsedMilliseconds>=timeout){request.Abort();throw new WebException("Controller timeout",WebExceptionStatus.Timeout);}
            }
            if(cancelled!=null&&cancelled()){request.Abort();throw new OperationCanceledException();}
            using(var response=request.EndGetResponse(pending))using(var reader=new StreamReader(response.GetResponseStream()))return reader.ReadToEnd();
        }
    }
    public static void CheckPort(int port){
        if(port<1||port>65535)throw new StartFailure("端口不可用，请输入 1 到 65535 之间的整数。");
        var probe=new TcpListener(IPAddress.Loopback,port);
        try{probe.ExclusiveAddressUse=true;probe.Start();}catch(SocketException ex){
            throw new StartFailure("端口 "+port+(ex.SocketErrorCode==SocketError.AddressAlreadyInUse?" 已被占用":" 不可用 · "+ex.SocketErrorCode)+"，请在设置中修改混合端口。");
        }finally{probe.Stop();}
    }
    static void ValidateCore(string exe,string config){
        using(var process=Process.Start(new ProcessStartInfo(exe,"-t -d \""+Root+"\" -f \""+config+"\""){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Root,RedirectStandardOutput=true,RedirectStandardError=true})){
            if(process==null)throw new StartFailure("内核配置检查未启动。");
            try{
                BindToClient(process);
                var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(12000))throw new StartFailure("内核配置检查超时，请检查数据目录和安全软件。");
                if(!System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[]{output,error},1500))
                    throw new StartFailure("内核配置检查输出超时。");
                if(process.ExitCode!=0){
                    var issue=CoreIssue((output.Result+error.Result).ToLowerInvariant());
                    Note("configuration",issue);
                    throw new StartFailure("Mihomo 拒绝了当前配置 · "+issue+"。请重新同步节点，并查看诊断日志。");
                }
                Note("configuration","Mihomo config test passed");
            }finally{if(!process.HasExited){process.Kill();process.WaitForExit(1500);}}
        }
    }
    public static void Start(Preferences prefs,Map proxy,List<Map> candidates=null){
        prefs.Validate();
        Directory.CreateDirectory(Root);
        CheckPort(prefs.port);
        Note("connection","starting protocol="+proxy["type"]+" reality="+proxy.ContainsKey("reality-opts")+" encryption="+proxy.ContainsKey("encryption")+" fingerprint="+proxy.ContainsKey("client-fingerprint"));
        if(prefs.tun && AdapterUp())throw new StartFailure("RooneyProxy 虚拟网卡仍在运行，请先退出其他代理。");
        string exe;
        try{exe=Core();}
        catch(InvalidDataException){throw new StartFailure("内置 Mihomo 缺失或校验失败，请重新安装客户端。");}
        catch(Exception ex){throw new StartFailure("准备 Mihomo 失败 · "+ex.GetType().Name);}
        string reason=null;
        lastCoreIssue="";
        int serial=Interlocked.Increment(ref startupId);
        DataReceivedEventHandler inspect=(sender,e)=>{
            if(e.Data==null||serial!=startupId)return;
            var line=e.Data.ToLowerInvariant();
            if(!line.Contains("error")&&!line.Contains("fatal")&&!line.Contains("fail")&&!line.Contains("denied")&&!line.Contains("in use"))return;
            lastCoreIssue=CoreIssue(line);Note("core",lastCoreIssue);
            if(line.Contains("address already in use")||line.Contains("only one usage"))reason="端口 "+prefs.port+" 被占用，请修改混合端口。";
            else if(line.Contains("wintun")||line.Contains("start tun")||line.Contains("create tun"))reason="TUN 网卡创建失败，请检查驱动和管理员权限。";
            else if(line.Contains("rule-provider")||line.Contains("rule set")||line.Contains("rule-set"))reason="规则集加载失败，请检查规则下载或停用对应规则组。";
            else if(line.Contains("parse config")&&reason==null)reason="内核配置解析失败，请刷新节点并检查规则。";
        };
        if(closing)return;
        var config=FileAt("active.json");
        candidates=candidates??new List<Map>{proxy};
        var controlListener=new TcpListener(IPAddress.Loopback,0);controlListener.Start();
        int controlPort=((IPEndPoint)controlListener.LocalEndpoint).Port;controlListener.Stop();
        string secret=Guid.NewGuid().ToString("N");
        File.WriteAllText(config,Json(LiveConfiguration(prefs,proxy,candidates,controlPort,secret)),new UTF8Encoding(false));
        try{
            if(closing)return;
            ValidateCore(exe,config);
            if(closing||serial!=startupId)throw new OperationCanceledException();
            child=Process.Start(new ProcessStartInfo(exe,"-d \""+Root+"\" -f \""+config+"\""){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Root,RedirectStandardOutput=true,RedirectStandardError=true});
            BindToClient(child);
            child.OutputDataReceived+=inspect;child.ErrorDataReceived+=inspect;
            child.BeginOutputReadLine();child.BeginErrorReadLine();
            var startupWatch=Stopwatch.StartNew();
            for(int i=0;i<300&&!closing&&serial==startupId&&Active&&startupWatch.ElapsedMilliseconds<45000;i++){
                if((!prefs.tun||AdapterUp())&&Connectivity.Ready(prefs.port)){
                    try{Controller(controlPort,secret,"/version",500);}catch(WebException){Thread.Sleep(100);continue;}
                    if(closing||serial!=startupId||!Active)throw new OperationCanceledException();
                    liveSecret=secret;liveNodes=candidates.Select(Signature).ToArray();livePort=controlPort;
                    if(prefs.systemProxy)SystemProxy.Enable(prefs.port);
                    Note("startup",prefs.tun?"proxy handshake and TUN ready":"proxy handshake ready");return;
                }
                Thread.Sleep(150);
            }
            if(closing||serial!=startupId)throw new OperationCanceledException();
            if(child!=null&&child.HasExited)child.WaitForExit();
            throw new StartFailure(reason??(!Active?"Mihomo 提前退出 · "+(child==null?"已停止":child.ExitCode.ToString()):prefs.tun&&!AdapterUp()?"TUN 网卡启动超时。":"等待端口 "+prefs.port+" 监听超时。"));
        }catch(System.ComponentModel.Win32Exception ex){Stop();throw new StartFailure("Windows 无法启动 Mihomo · 错误码 "+ex.NativeErrorCode);}
        catch{Stop();throw;}
        finally{File.Delete(config);}
    }
}
