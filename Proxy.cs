using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using Map=System.Collections.Generic.Dictionary<string,object>;
[assembly: AssemblyVersion("4.0.4.0")]
[assembly: AssemblyInformationalVersion("4.0.4")]
sealed partial class ProxyApp:Form{
    [STAThread] static void Main(string[] args){
        if(SystemProxy.GuardMode(args))return;
        System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.SystemDefault;
        bool first;
        using(var mutex=new System.Threading.Mutex(true,"Local\\RooneyProxyUI",out first)){
            if(!first){MessageBox.Show("客户端已运行，请从系统托盘打开。");return;}
            Application.EnableVisualStyles();Application.Run(new ProxyApp());
        }
    }
    readonly bool showOnce=Environment.GetCommandLineArgs().Skip(1).Contains("--show");
    Preferences prefs=new Preferences();
    List<Map> nodes=new List<Map>();
    readonly Dictionary<Map,int> delays=new Dictionary<Map,int>();
    readonly Dictionary<Map,string> delayErrors=new Dictionary<Map,string>();
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    readonly WebView2 web=new WebView2{Dock=DockStyle.Fill};
    readonly NotifyIcon tray=new NotifyIcon{Text="Rooney's Proxy"};
    readonly Timer timer=new Timer{Interval=1000};
    int seconds,logSeconds;bool busy,ready,previous,testing;
    volatile bool cancelTesting;
    string last="";
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    public ProxyApp(){
        Directory.CreateDirectory(Engine.Root);
        try{
            prefs=json.Deserialize<Preferences>(Engine.Load("settings")??"{}");prefs.Validate();
        }catch{prefs=new Preferences();}
        try{
            var saved=Engine.Load("account");
            if(Sites.Contains(saved)){site=saved;LoadNodeCache();}
        }catch{}
        try{SystemProxy.Restore();}catch{last="上次系统代理恢复失败，请检查 Windows 代理设置。";}
        Text="Rooney's Proxy · 4.0.4";
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath)??System.Drawing.SystemIcons.Application;
        tray.Icon=Icon;
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new System.Drawing.Size(1080,760);
        MinimumSize=new System.Drawing.Size(820,640);
        Controls.Add(web);
        SetupTray();
        if(prefs.silent&&!showOnce){WindowState=FormWindowState.Minimized;ShowInTaskbar=false;}
        Shown+=LoadUI;
        SystemEvents.SessionEnding+=OnSessionEnding;
        FormClosed+=(s,e)=>SystemEvents.SessionEnding-=OnSessionEnding;
        FormClosing+=(s,e)=>{
            if(e.CloseReason==CloseReason.UserClosing&&!quitting){e.Cancel=true;Hide();ShowInTaskbar=false;return;}
            timer.Stop();connectionSerial++;
            try{Engine.Stop(true);}catch(Exception ex){Engine.Note("exit",ex.GetType().Name);}
            tray.Visible=false;tray.Dispose();
        };
        timer.Tick+=async(s,e)=>{
            if(ready&&++logSeconds>=2){logSeconds=0;PostLogs();}
            var now=DateTime.UtcNow;
            if(verifiedTicks!=0&&!Fresh(verifiedTicks,now.Ticks)){
                if(Engine.Active&&prefs.node<nodes.Count){
                    resumeNode=nodes[prefs.node];Engine.Stop();
                }
                verifiedTicks=0;nodes.Clear();retryAt=now;
                Report("离线缓存已过期，等待重新验证。");
            }
            if(previous&&!Engine.Active){
                connectionSerial++;
                try{Engine.Stop();Report("内核已退出，系统代理已释放。");}
                catch(Exception error){Report(error.Message);}
            }
            if(busy||site==null)return;
            if(now>=retryAt||(prefs.refresh&&++seconds>=86100)||(Engine.Active&&verifiedTicks>0&&now.Ticks-verifiedTicks>=TimeSpan.FromMinutes(1430).Ticks&&retryAt==DateTime.MaxValue)){
                seconds=0;retryAt=now.AddMinutes(5);
                await Dispatch("sync","");
            }
        };
    }
    void OnSessionEnding(object sender,SessionEndingEventArgs args){
        quitting=true;
        try{SystemProxy.Restore();}catch(Exception error){Engine.Note("session-ending",error.GetType().Name);}
    }
    void Restore(){ShowInTaskbar=true;Show();WindowState=FormWindowState.Normal;Activate();}
    async void LoadUI(object sender,EventArgs args){
        if(prefs.silent&&!showOnce)Hide();
        try{
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Engine.Root,"Web"));
            environment=env;await web.EnsureCoreWebView2Async(env);
            var core=web.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;core.Settings.IsPasswordAutosaveEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.NavigationStarting+=(s,e)=>{if(ready||e.Uri!="about:blank"&&!e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase))e.Cancel=true;};
            core.WebMessageReceived+=async(s,e)=>{
                if(!ready||e.Source!="about:blank")return;
                try{
                    var msg=json.Deserialize<string[]>(e.WebMessageAsJson);
                    if(msg[0]=="logs"){PostLogs();return;}
                    if(msg[0]=="leavePortal"){var leave=leavePortal;if(leave!=null)leave();return;}
                    if(msg[0]=="cancelTest"){cancelTesting=true;return;}
                    if(busy)return;
                    await Dispatch(msg[0],msg[1]);
                }catch{Report("操作未完成。");}
            };
            core.NavigationCompleted+=async(s,e)=>{
                if(!e.IsSuccess||ready)return;
                ready=true;timer.Start();Report(last);
                if(site!=null)await Dispatch("sync","");
                if(prefs.updates&&!IsDisposed)CheckOnce(site??Sites[0]);
            };
            using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html"))
            using(var reader=new StreamReader(input))core.NavigateToString(reader.ReadToEnd());
        }catch{MessageBox.Show("请检查 Microsoft Edge WebView2 Runtime 安装。");quitting=true;Close();}
    }
    void Report(string message){
        foreach(var stale in delays.Keys.Where(p=>!nodes.Contains(p)).ToArray())delays.Remove(stale);
        foreach(var stale in delayErrors.Keys.Where(p=>!nodes.Contains(p)).ToArray())delayErrors.Remove(stale);
        UpdateTray();NotifyHidden(message);previous=Engine.Active;last=message;if(IsDisposed||Disposing||!ready)return;
        web.CoreWebView2.PostWebMessageAsJson(Engine.Json(new {prefs,busy,testing,message,account,delays=nodes.Select(p=>delays.ContainsKey(p)?(int?)delays[p]:null).ToArray(),resuming=resumeNode!=null,on=Engine.Active,
            errors=nodes.Select(p=>delayErrors.ContainsKey(p)?delayErrors[p]:"").ToArray(),nodes=nodes.Select(p=>new[]{System.Text.RegularExpressions.Regex.Replace((string)p["name"],"(?i)dmit","USA2"),(string)p["type"]}).ToArray()}));
    }
    void PostLogs(){
        if(!IsDisposed&&!Disposing&&ready)web.CoreWebView2.PostWebMessageAsJson(Engine.Json(new {kind="logs",lines=Engine.Logs()}));
    }
    async Task Dispatch(string action,string value){
        if(busy)return;
        busy=true;var status=last;bool expired=false;
        try{
        try{
            if(action=="diagnostics"){ShowDiagnostics();return;}
            if(action=="systemProxy"||action=="tun"){
                status=await SetAccess(action,Boolean.Parse(value));return;
            }
            if(action=="testNodes"){
                if(!Fresh(verifiedTicks,DateTime.UtcNow.Ticks)||nodes.Count==0){status="请登录并刷新节点。";return;}
                int index;
                var snapshot=nodes.ToList();
                if(value!="all"){
                    if(!Int32.TryParse(value,out index)||index<0||index>=nodes.Count)throw new Engine.StartFailure("节点不可用，请刷新节点。");
                    snapshot=new List<Map>{nodes[index]};
                }
                foreach(var item in snapshot){delays.Remove(item);delayErrors.Remove(item);}
                cancelTesting=false;testing=true;
                Report("正在测试 HTTPS 连接延迟…");
                int completed=0;
                try{await Task.Run(()=>Engine.TestDelays(snapshot,(i,ms,error)=>{
                    if(IsDisposed||Disposing)return;
                    try{BeginInvoke(new Action(()=>{
                        if(IsDisposed)return;
                        if(nodes.Contains(snapshot[i])){delays[snapshot[i]]=ms;delayErrors[snapshot[i]]=error;}
                        completed++;Report("正在测速 · "+completed+" / "+snapshot.Count);
                    }));}catch(InvalidOperationException){}
                },()=>cancelTesting));}finally{testing=false;}
                status="";return;
            }
            if(action=="selectNode"||action=="setMode"){
                int choice;
                if(!Int32.TryParse(value,out choice)||(action=="selectNode"?(choice<0||choice>=nodes.Count):(choice<0||choice>1)))
                    throw new Engine.StartFailure("选择无效，请刷新节点后重试。");
                if((action=="selectNode"||Engine.Active)&&!Fresh(verifiedTicks,DateTime.UtcNow.Ticks))throw new Engine.StartFailure("订阅未完成验证，请刷新节点。");
                var next=json.Deserialize<Preferences>(Engine.Json(prefs));
                if(action=="selectNode"){next.node=choice;next.selected=NodeKey(nodes[choice]);}else next.mode=choice;
                var old=prefs;var oldNode=old.node<nodes.Count?nodes[old.node]:null;bool active=Engine.Active;
                Exception switchError=null;bool hot=false;
                if(active){
                    connectionSerial++;Report("正在切换代理配置…");
                    var picked=nodes[next.node];
                    try{
                        hot=action=="selectNode"&&Engine.CanSwitch(picked);
                        if(hot)await Task.Run(()=>Engine.Switch(picked,next.closeConnections));
                        else{Engine.Stop();await Task.Run(()=>Engine.Start(next,picked,nodes));}
                    }
                    catch(Exception error){switchError=error;}
                }
                if(active&&!Fresh(verifiedTicks,DateTime.UtcNow.Ticks)){Engine.Stop();throw new Engine.StartFailure("订阅已过期，请刷新节点。");}
                if(switchError==null){
                    try{Engine.Save("settings",Engine.Json(next));prefs=next;}
                    catch(Exception error){switchError=error;}
                }
                if(switchError!=null){
                    if(active){
                        try{
                            if(hot&&Engine.CanSwitch(oldNode))await Task.Run(()=>Engine.Switch(oldNode));
                            else{Engine.Stop();await Task.Run(()=>Engine.Start(old,oldNode,nodes));}
                            ProbeConnection(++connectionSerial);
                        }
                        catch{throw new Engine.StartFailure("切换失败，原节点恢复失败，请重新连接。");}
                    }
                    throw new Engine.StartFailure(active?"切换失败，已恢复原节点。":"选择保存失败，请重试。");
                }
                if(active)ProbeConnection(++connectionSerial);
                status=active?"代理已切换，正在验证连接…":"选择已保存。";return;
            }
            if(action=="testConnection"){
                if(!Engine.Active){status="请先连接一个节点。";return;}
                ProbeConnection(++connectionSerial);status="正在检测节点连接…";return;
            }
            if(action=="cancelResume"){
                resumeNode=null;reconnect=false;status="已取消自动重连。";return;
            }
            if((action=="probePort"||action=="setPort")&&!Engine.Active){
                int port;
                if(!Int32.TryParse(value,out port))throw new Engine.StartFailure("端口不可用。");
                Engine.CheckPort(port);
                status="端口 "+port+" 可用";
                if(action=="setPort"){
                    var next=json.Deserialize<Preferences>(Engine.Json(prefs));
                    next.port=port;next.Validate();
                    Engine.Save("settings",Engine.Json(next));prefs=next;status="混合端口已保存";
                }
            }else if(action=="save"&&!Engine.Active){
                var next=json.Deserialize<Preferences>(value);next.Validate();
                if(next.tun!=prefs.tun||next.mode!=prefs.mode||next.node!=prefs.node)resumeNode=null;
                if(next.node<nodes.Count&&(next.node!=prefs.node||String.IsNullOrEmpty(next.selected)))next.selected=NodeKey(nodes[next.node]);
                if(next.startup!=prefs.startup){
                    using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
                        if(next.startup)key.SetValue("RooneyProxy","\""+Application.ExecutablePath+"\"");
                        else key.DeleteValue("RooneyProxy",false);
                    }
                }
                Engine.Save("settings",Engine.Json(next));prefs=next;status="设置已保存";
            }else if(action=="logout"){
                var origin=site;var loggedOut=false;
                try{
                    var cookie=await Cookie(origin);
                    await Task.Run(()=>Read(origin,cookie,"logout"));loggedOut=true;
                }catch{}
                await ClearAccount();
                status=loggedOut?"已退出登录。":"已在本机退出，请检查网络。";
            }else if(action=="login"||action=="shop"||action=="orders"||action=="sync"){
                LoginSnapshot verified=null;
                if(action!="sync"){
                    phase=action=="login"?"打开登录页面":"加载商店";
                    if(site==null&&Engine.Active){status="请先断开当前连接再登录。";return;}
                    bool login=site==null;
                    if(action=="login")verified=await OpenPortal();
                    else if(site!=null){
                        await OpenShop(action=="orders");
                        if(!shopChanged){status="";return;}
                    }
                    else throw new SignedOut();
                    if(IsDisposed)return;
                    if(login){nodes.Clear();prefs.node=0;}
                }
                Report("正在同步账号和订阅…");
                retryAt=DateTime.UtcNow.AddMinutes(5);
                status=await RefreshAccount(verified);seconds=0;
                if(!reconnect)return;
                reconnect=false;
                action="connect";
            }
            if(action=="connect"){
                resumeNode=null;
                if(!Fresh(verifiedTicks,DateTime.UtcNow.Ticks)&&nodes.Count>0){
                    status="订阅未完成验证，请刷新节点。";return;
                }
                if(Engine.Active){connectionSerial++;Engine.Stop();status="已断开，系统代理已恢复。";return;}
                if(prefs.node>=nodes.Count){status="请登录并刷新节点。";return;}
                if(prefs.tun&&!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)){
                    status="TUN 需要管理员权限。请退出后以管理员身份运行。";return;
                }
                Report("正在检查本地端口和 Mihomo 内核…");
                var picked=nodes[prefs.node];
                await Task.Run(()=>Engine.Start(prefs,picked,nodes));
                if(nodes.Count==0){Engine.Stop();status="订阅已过期。";return;}
                status="代理中 · "+(prefs.tun?"TUN 已开启":SystemProxy.Enabled?"系统代理已开启":"系统代理未开启")+"，正在检测节点…";
                ProbeConnection(++connectionSerial);
            }else if(action=="check"){
                status=await DownloadUpdate();
            }
        }catch(Engine.StartFailure ex){
            status=ex.Message;
        }catch(SignedOut){
            expired=true;
            status="登录会话未生效或已过期，请重新登录。";
        }catch(OperationCanceledException){
            status="已返回客户端。";
        }catch(Exception error){
            if(action=="login"||action=="sync"||action=="shop"||action=="orders"){
                status=phase+"失败 · "+Issue(error);
                return;
            }
            status=action=="save"?"未能保存设置，请检查用户数据目录或开机启动权限。":action=="check"?"更新未完成，请检查网络和保存目录权限。":action=="connect"?"启动失败，请检查客户端数据目录的写入权限。":action=="sync"?"订阅暂时无法刷新，请检查网络。":"操作失败，请检查网络或文件权限。";
        }
        if(expired&&site!=null){try{await ClearAccount();}catch{status="会话已过期，本机清理未完成。";}}
        }finally{busy=false;Report(status);}
    }
}
