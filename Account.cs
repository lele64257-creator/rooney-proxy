using System;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed partial class ProxyApp {
    static readonly string[] Sites={"https://best.rooney1225.win","https://store.rooney1225.win"};
    const string CookieName="__Host-best_user";
    string site;
    Map account;
    CoreWebView2Environment environment;
    class SignedOut:Exception{}
    static string SiteOf(string value){
        Uri u;
        if(!Uri.TryCreate(value,UriKind.Absolute,out u)||u.Scheme!="https"||u.Port!=443||u.UserInfo!="")return null;
        return Sites.FirstOrDefault(s=>new Uri(s).Host==u.Host);
    }
    async Task<string> Cookie(string origin){
        var all=await web.CoreWebView2.CookieManager.GetCookiesAsync(origin+"/");
        var c=all.FirstOrDefault(x=>x.Name==CookieName&&x.IsSecure&&x.IsHttpOnly&&x.Domain==new Uri(origin).Host);
        if(c==null)throw new SignedOut();
        return c.Value;
    }
    static Map Read(string origin,string session,string path){
        if(!Sites.Contains(origin))throw new InvalidOperationException();
        try{
            var bytes=Engine.Get(origin+"/api/"+path,1048576,false,path=="client-version"?null:CookieName+"="+session,path=="logout");
            return new JavaScriptSerializer().Deserialize<Map>(System.Text.Encoding.UTF8.GetString(bytes));
        }catch(WebException ex){
            using(var response=ex.Response as HttpWebResponse){
                if(response!=null&&(response.StatusCode==HttpStatusCode.Unauthorized||response.StatusCode==HttpStatusCode.Forbidden))throw new SignedOut();
            }
            throw;
        }
    }
    // Use the login profile for read-only portal calls. The web app never sees a native bridge.
    WebView2 apiView;
    readonly System.Threading.SemaphoreSlim apiGate=new System.Threading.SemaphoreSlim(1,1);
    sealed class PortalStatus:Exception {
        public readonly int Code;
        public PortalStatus(int code){Code=code;}
    }
    void DropApiView(){
        var view=apiView;apiView=null;
        if(view!=null)view.Dispose();
    }
    async Task<CoreWebView2> ApiView(string origin){
        var landing=origin+"/login";
        if(apiView!=null&&!apiView.IsDisposed&&apiView.CoreWebView2!=null&&apiView.CoreWebView2.Source==landing)
            return apiView.CoreWebView2;
        DropApiView();
        var view=apiView=new WebView2{Visible=false,Width=1,Height=1};
        Controls.Add(view);
        var handle=view.Handle;
        var init=view.EnsureCoreWebView2Async(environment);
        if(await Task.WhenAny(init,Task.Delay(8000))!=init)throw new TimeoutException();
        await init;
        var core=view.CoreWebView2;
        core.Settings.IsScriptEnabled=false;
        core.Settings.IsWebMessageEnabled=false;
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.AreDevToolsEnabled=false;
        core.NewWindowRequested+=(s,e)=>e.Handled=true;
        core.NavigationStarting+=(s,e)=>{if(e.Uri!=landing)e.Cancel=true;};
        var readyPage=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted+=(s,e)=>readyPage.TrySetResult(e.IsSuccess&&e.HttpStatusCode==200&&core.Source==landing);
        core.Navigate(landing);
        if(await Task.WhenAny(readyPage.Task,Task.Delay(10000))!=readyPage.Task||!await readyPage.Task)
            throw new IOException("Portal unavailable");
        return core;
    }
    const string SessionFetch=@"(function(){
        if(location.origin!==ORIGIN || location.pathname!=='/login')return false;
        window.__rpResult=null;
        fetch('/api/'+ENDPOINT,{credentials:ENDPOINT==='client-version'?'omit':'same-origin',mode:'same-origin',cache:'no-store',redirect:'error'})
        .then(async response=>{
            if(!response.ok){window.__rpResult={status:response.status};return;}
            const text=await response.text();
            if(text.length>1048576)throw Error();
            window.__rpResult={status:200,body:JSON.parse(text)};
        }).catch(()=>{window.__rpResult={status:0};});
        return true;
    })()";
    async Task<Map> PortalRead(string origin,string session,string path){
        bool anonymous=path=="client-version"&&session==null;
        if(!Sites.Contains(origin)||(!anonymous&&(session==null||!new[]{"me","usage","nodes","downloads"}.Contains(path))))
            throw new InvalidOperationException();
        await apiGate.WaitAsync();
        try{
            if(!anonymous&&(site!=origin||await Cookie(origin)!=session))throw new SignedOut();
            Map data=null;Exception browserError=null;
            try{
                var core=await ApiView(origin);
                var script=SessionFetch.Replace("ORIGIN",Engine.Json(origin)).Replace("ENDPOINT",Engine.Json(path));
                if(await core.ExecuteScriptAsync(script)!="true")throw new InvalidDataException();
                var deadline=System.Diagnostics.Stopwatch.StartNew();
                while(deadline.ElapsedMilliseconds<12000){
                    await Task.Delay(100);
                    var raw=await core.ExecuteScriptAsync("window.__rpResult");
                    if(raw=="null")continue;
                    var reply=new JavaScriptSerializer{MaxJsonLength=4194304}.Deserialize<Map>(raw);
                    var code=(int)reply["status"];
                    if((code==401||code==403)&&!anonymous)throw new SignedOut();
                    if(code==0)throw new WebException("Receive",WebExceptionStatus.ReceiveFailure);
                    if(code!=200)throw new PortalStatus(code);
                    data=reply["body"] as Map;
                    if(data==null||path=="me"&&!ValidMember(data))throw new InvalidDataException();
                    break;
                }
                if(data==null)throw new TimeoutException();
            }catch(SignedOut){throw;}
            catch(PortalStatus){throw;}
            catch(Exception error){browserError=error;}
            if(browserError!=null){
                DropApiView();
                if(IsDisposed||!anonymous&&(site!=origin||await Cookie(origin)!=session))throw new SignedOut();
                try{data=await Task.Run(()=>Read(origin,session,path));}
                catch(SignedOut){throw;}
                catch(Exception nativeError){throw new AggregateException(browserError,nativeError);}
            }
            if(!anonymous&&(site!=origin||await Cookie(origin)!=session))throw new SignedOut();
            return data;
        }finally{apiGate.Release();}
    }
    async Task ClearAccount(){
        Engine.Stop();
        ResetLease();nodes.Clear();account=null;site=null;prefs.node=0;
        try{Engine.Save("account","");}
        finally{Engine.Save("nodecache","");}
        foreach(var origin in Sites){
            var manager=web.CoreWebView2.CookieManager;
            foreach(var cookie in await manager.GetCookiesAsync(origin+"/"))
                if(cookie.Name==CookieName||cookie.Name=="__Host-sub_admin")manager.DeleteCookie(cookie);
        }
    }
    string phase="同步账号";
    static string Issue(Exception ex){
        var both=ex as AggregateException;
        if(both!=null&&both.InnerExceptions.Count==2)
            return "浏览器 "+Issue(both.InnerExceptions[0])+"，备用请求 "+Issue(both.InnerExceptions[1]);
        if(ex is PortalStatus)return "HTTP "+((PortalStatus)ex).Code;
        var network=ex as WebException;
        if(network!=null){
            using(var r=network.Response as HttpWebResponse){
                return r!=null?"HTTP "+(int)r.StatusCode:network.Status.ToString();
            }
        }
        if(ex is UnauthorizedAccessException)return "无法写入本机用户目录";
        if(ex is System.Runtime.InteropServices.COMException)return "WebView2 0x"+ex.HResult.ToString("X8");
        if(ex is InvalidDataException||ex is ArgumentException||ex is KeyNotFoundException)return "网站返回数据格式异常";
        return ex.GetType().Name+" 0x"+ex.HResult.ToString("X8");
    }
    static bool ValidMember(Map data){
        object email;
        return data!=null&&data.TryGetValue("email",out email)&&email is string&&!String.IsNullOrWhiteSpace((string)email);
    }
    sealed class LoginSnapshot {public Map Member; public string Session;}
    sealed class NodeCache {public long Verified; public string Site,Email; public object Expiry; public List<Map> Nodes;}
    long verifiedTicks;
    Map resumeNode;
    bool reconnect;
    DateTime retryAt=DateTime.MaxValue;
    static bool Fresh(long stamp,long now){
        return stamp>0&&stamp<=now&&now-stamp<TimeSpan.TicksPerDay;
    }
    void ResetLease(){
        verifiedTicks=0;resumeNode=null;reconnect=false;prefs.selected="";retryAt=DateTime.MaxValue;
    }
    static string Pool(Map n){return n.ContainsKey("_pool")?(string)n["_pool"]:"";}
    static int Replacement(List<Map> candidates,Map old){
        string pool=Pool(old);
        if(String.IsNullOrEmpty(pool))return -1;
        int exact=candidates.FindIndex(n=>Pool(n)==pool&&SameEndpoint(n,old));
        return exact>=0?exact:candidates.FindIndex(n=>Pool(n)==pool);
    }
    static string NodeKey(Map node){return Pool(node)+"|"+ (string)node["type"]+"|"+(string)node["name"];}
    static bool SameEndpoint(Map a,Map b){
        foreach(var key in new[]{"type","server","port","uuid","password"}){
            object x,y;a.TryGetValue(key,out x);b.TryGetValue(key,out y);
            if(!Object.Equals(x,y))return false;
        }
        return true;
    }
    // DPAPI-encrypted, so the last good nodes stay usable while the portal is unreachable.
    void SaveNodeCache(){
        object expiry;account.TryGetValue("expiry",out expiry);
        Engine.Save("nodecache",Engine.Json(new NodeCache{Verified=verifiedTicks,Site=site,Email=(string)account["email"],Expiry=expiry,Nodes=nodes}));
    }
    void LoadNodeCache(){
        try{
            var raw=Engine.Load("nodecache");
            if(String.IsNullOrEmpty(raw))return;
            var cache=new JavaScriptSerializer{MaxJsonLength=8388608}.Deserialize<NodeCache>(raw);
            if(cache==null||cache.Site!=site||cache.Nodes==null||String.IsNullOrEmpty(cache.Email))return;
            if(!Fresh(cache.Verified,DateTime.UtcNow.Ticks)){retryAt=DateTime.UtcNow;return;}
            if(cache.Nodes.Any(n=>n==null||!n.ContainsKey("name")||!n.ContainsKey("type")||!n.ContainsKey("_pool")))return;
            verifiedTicks=cache.Verified;
            nodes=cache.Nodes;account=new Map{{"email",cache.Email},{"expiry",cache.Expiry}};
            int match=nodes.FindIndex(p=>NodeKey(p)==prefs.selected);
            prefs.node=Math.Max(0,match);
        }catch{} // A damaged cache is replaced by the next sync.
    }
    Action leavePortal;
    async Task<LoginSnapshot> OpenPortal(string page){
        string origin=site??Sites[0];
        bool login=site==null||page=="login";
        Map confirmed=null;
        string confirmedOrigin=null,confirmedCookie=null;
        bool arrived=false;
        using(var frame=new Panel{Dock=DockStyle.Fill,BackColor=System.Drawing.Color.White})
        using(var view=new WebView2{Dock=DockStyle.Fill}){
            frame.Controls.Add(view);
            var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var banner=new Panel{Dock=DockStyle.Top,Height=44};
            var info=new Label{Dock=DockStyle.Fill,Text="正在加载，请稍候…",TextAlign=System.Drawing.ContentAlignment.MiddleLeft};
            var retry=new Button{Dock=DockStyle.Right,Width=90,Text="重新加载",Enabled=false};
            banner.Controls.Add(info);banner.Controls.Add(retry);frame.Controls.Add(banner);
            var bar=new Panel{Dock=DockStyle.Top,Height=48,Padding=new Padding(8)};
            var back=new Button{Dock=DockStyle.Left,Width=105,Text="‹ 返回客户端"};
            var title=new Label{Dock=DockStyle.Fill,Text=login?"登录":page=="orders"?"我的订单":"购买套餐",TextAlign=System.Drawing.ContentAlignment.MiddleCenter};
            bar.Controls.Add(title);bar.Controls.Add(back);frame.Controls.Add(bar);
            back.Click+=(s,e)=>done.TrySetResult(true);
            frame.Disposed+=(s,e)=>done.TrySetResult(true);
            if(!login){
                bar.Visible=false;
                frame.Dock=DockStyle.None;
                leavePortal=()=>done.TrySetResult(true);
                EventHandler layout=(s,e)=>{
                    if(frame.IsDisposed)return;
                    double scale=DeviceDpi/96.0*web.ZoomFactor;
                    int x=(int)Math.Round((ClientSize.Width<=900*scale?163:192)*scale);
                    frame.SetBounds(x,0,Math.Max(1,ClientSize.Width-x),ClientSize.Height);
                };
                EventHandler<EventArgs> zoom=(s,e)=>layout(s,e);
                ClientSizeChanged+=layout;web.ZoomFactorChanged+=zoom;
                frame.Disposed+=(s,e)=>{
                    ClientSizeChanged-=layout;web.ZoomFactorChanged-=zoom;leavePortal=null;
                };
                layout(null,EventArgs.Empty);
            }
            Controls.Add(frame);frame.BringToFront();
            if(login)back.Focus();
            using(var timeout=new Timer{Interval=20000}){
                timeout.Tick+=(s,e)=>{timeout.Stop();info.Text="加载超时，请检查网络后重试。";retry.Enabled=true;banner.Show();};
                timeout.Start();
                var init=view.EnsureCoreWebView2Async(environment);
                if(await Task.WhenAny(init,done.Task,Task.Delay(18000))!=init){
                    if(done.Task.IsCompleted)throw new OperationCanceledException();
                    timeout.Stop();
                    info.Text="浏览器初始化超时，请返回后重试。";
                    await done.Task;
                    throw new OperationCanceledException();
                }
                await init;
                if(frame.IsDisposed)throw new SignedOut();
                var core=view.CoreWebView2;
                core.Settings.UserAgent=core.Settings.UserAgent+" RooneyProxyDesktop/1";
                phase="读取登录会话";
                var memberReady=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if(login)core.WebResourceResponseReceived+=async(s,e)=>{
                    // Only consume the account endpoint, never the password request.
                    try{
                        var active=SiteOf(e.Request.Uri);
                        if(active==null||e.Request.Uri!=active+"/api/me"||e.Request.Method!="GET"||
                           e.Response.StatusCode!=200||frame.IsDisposed)return;
                        var cookie=await Cookie(active);
                        using(var stream=await e.Response.GetContentAsync()){
                            if(stream==null||frame.IsDisposed)return;
                            using(var reader=new StreamReader(stream)){
                                var body=await reader.ReadToEndAsync();
                                if(body.Length>1048576||frame.IsDisposed)return;
                                var member=new JavaScriptSerializer().Deserialize<Map>(body);
                                if(!ValidMember(member))return;
                                confirmed=member;confirmedOrigin=active;confirmedCookie=cookie;
                                memberReady.TrySetResult(true);
                            }
                        }
                    }catch{} // A fresh authenticated /me is the fallback.
                };
                string start=origin+(login?"/login":page=="orders"?"/dashboard/orders":"/dashboard/plans");
                retry.Click+=(s,e)=>core.Navigate(start);
                core.NavigationCompleted+=async(s,e)=>{
                    if(frame.IsDisposed)return;
                    timeout.Stop();
                    if(!e.IsSuccess||e.HttpStatusCode>=400){
                        info.Text="加载失败 · "+(e.HttpStatusCode>=400?"HTTP "+e.HttpStatusCode:e.WebErrorStatus.ToString());
                        retry.Enabled=true;banner.Show();return;
                    }
                    try{
                        var visible=await core.ExecuteScriptAsync("document.body && document.body.innerText.trim().length > 0");
                        if(frame.IsDisposed)return;
                        if(visible=="true")banner.Hide();
                        else {info.Text="页面没有显示内容，请重新加载。";retry.Enabled=true;banner.Show();}
                    }catch{if(!frame.IsDisposed){banner.Show();retry.Enabled=true;info.Text="页面加载中断，请重试。";}}
                };
                core.Settings.IsWebMessageEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.IsStatusBarEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.NewWindowRequested+=(s,e)=>e.Handled=true;
                core.NavigationStarting+=(s,e)=>{
                    timeout.Stop();timeout.Start();info.Text="正在加载，请稍候…";banner.Show();retry.Enabled=false;
                    if(SiteOf(e.Uri)==null||new Uri(e.Uri).AbsolutePath.StartsWith("/admin"))e.Cancel=true;
                };
                core.SourceChanged+=(s,e)=>{
                    var active=SiteOf(core.Source);
                    if(active==null)return;
                    var path=new Uri(core.Source).AbsolutePath;
                    if(path.StartsWith("/dashboard")){origin=active;arrived=true;}
                    if(path.StartsWith("/admin")||(login&&path.StartsWith("/dashboard"))){
                        done.TrySetResult(true);
                    }
                };
                if(!login){
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(
                        "document.addEventListener('DOMContentLoaded',()=>{const style=document.createElement('style');"+
                        "style.textContent='body[data-screen=dashboard] main{grid-template-columns:minmax(0,1fr)!important} #dashboard-nav,#display-controls{display:none!important}';"+
                        "document.head.appendChild(style)},{once:true})");
                    if(done.Task.IsCompleted)throw new OperationCanceledException();
                }
                core.Navigate(start);
                await done.Task;
                if(IsDisposed||frame.IsDisposed||login&&!arrived)throw new OperationCanceledException();
                if(login)await Task.WhenAny(memberReady.Task,Task.Delay(1800));
                for(int i=0;;i++){
                    try{
                        var session=await Cookie(origin);
                        if(confirmedOrigin!=origin||session!=confirmedCookie)confirmed=null;
                        break;
                    }catch(SignedOut){
                        if(!login||i>=5)throw;
                    }
                    await Task.Delay(200);
                }
            }
        }
        site=origin;
        return confirmed==null?null:new LoginSnapshot{Member=confirmed,Session=confirmedCookie};
    }
    static string DisplayName(string value){
        return System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(value,"(?i)dmit","USA2"),
            @"(?i)\b(best|primary|store)\b|商店[+]","").Trim();
    }
    // Keep subscription credentials out of command lines, logs and temporary files.
    static byte[] SubscriptionBytes(string link,int limit){
        var uri=new Uri(link);
        if(uri.Scheme!="https"||uri.UserInfo!=""||uri.Fragment!=""||
           (SiteOf(link)==null&&!(uri.Host=="3x.rooney1225.win"&&uri.Port==2096)))throw new ArgumentException();
        try{return Engine.Get(uri.AbsoluteUri,limit);}
        catch(WebException ex){
            if(ex.Response!=null||ex.Status==WebExceptionStatus.TrustFailure)throw;
            try{
                var exe=Path.Combine(Environment.SystemDirectory,"curl.exe");
                if(!File.Exists(exe))throw new IOException();
                var start=new System.Diagnostics.ProcessStartInfo(exe,
                    "-q --silent --globoff --proto =https --connect-timeout 8 --max-time 20 --max-filesize "+limit+" --write-out %{http_code} --config -"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
                };
                using(var proc=System.Diagnostics.Process.Start(start))
                using(var output=new MemoryStream()){
                    try{
                        proc.StandardInput.WriteLine("url = \""+uri.AbsoluteUri.Replace("\\","%5C").Replace("\"","%22")+"\"");
                        proc.StandardInput.Close();
                        var buf=new byte[8192];int n;
                        while((n=proc.StandardOutput.BaseStream.Read(buf,0,buf.Length))>0){
                            if(output.Length+n>limit+3)throw new InvalidDataException();
                            output.Write(buf,0,n);
                        }
                        proc.WaitForExit();
                        if(proc.ExitCode!=0||output.Length<3)throw new IOException();
                        var b=output.ToArray();
                        if(System.Text.Encoding.ASCII.GetString(b,b.Length-3,3)!="200")throw new IOException();
                        Array.Resize(ref b,b.Length-3);return b;
                    }finally{if(!proc.HasExited)proc.Kill();}
                }
            }catch{throw new WebException("Subscription",ex,ex.Status,null);}
        }
    }
    static void AddNodes(List<Map> result,string link,string label,bool ordinary=false){
        if(String.IsNullOrWhiteSpace(link))throw new InvalidDataException();
        Uri u=new Uri(link);
        if(label!=""){
            var info=new JavaScriptSerializer().Deserialize<Map>(System.Text.Encoding.UTF8.GetString(SubscriptionBytes(link+"?format=info",524288)));
            var clash=new Uri((string)info["subClashUrl"]);
            if(clash.GetLeftPart(UriPartial.Authority)!=u.GetLeftPart(UriPartial.Authority)||clash.Segments.Last()!=u.Segments.Last())throw new ArgumentException();
            link=clash.AbsoluteUri;
        }
        var raw=System.Text.Encoding.UTF8.GetString(SubscriptionBytes(link,2097152)).TrimStart('\uFEFF',' ','\n','\r','\t');
        if(raw.Length==0||raw.StartsWith("<"))throw new InvalidDataException();
        List<Map> parsed;
        try{parsed=Engine.Parse(raw);}
        catch(Exception e){throw new FormatException("YAML",e);}
        foreach(var n in parsed){
            var name=(string)n["name"];
            bool merged=SiteOf(link)!=null;
            n["_pool"]=label!=""?label:merged?
                (name.StartsWith("家宽 IP · ",StringComparison.Ordinal)?"home":name.StartsWith("普通 · ",StringComparison.Ordinal)?"ordinary":""):ordinary?"ordinary":"";
            n["name"]=label+DisplayName((string)n["name"]);result.Add(n);
        }
    }
    async Task<string> RefreshAccount(LoginSnapshot verified){
        if(site==null)return "登录后自动同步订阅。";
        var origin=site;
        phase="读取登录会话";
        var session=await Cookie(origin);
        phase="读取账号资料";
        var me=verified!=null&&verified.Session==session?verified.Member:await PortalRead(origin,session,"me");
        if(!ValidMember(me))throw new InvalidDataException();
        var email=(string)me["email"];
        if(account!=null&&(string)account["email"]!=email){Engine.Stop();ResetLease();nodes.Clear();try{Engine.Save("nodecache","");}catch(IOException){throw new SignedOut();}}
        object expiry,rows;
        me.TryGetValue("expires_at",out expiry);
        me.TryGetValue("untimed",out rows);
        account=new Map{{"email",email},{"expiry",expiry}};
        string warning="";
        try{Engine.Save("account",origin);}
        catch(Exception ex){warning="本机未能记住账号 · "+Issue(ex)+"。";}
        phase="同步流量";
        Report("已登录，正在同步流量和节点…");
        try{
            var usage=await PortalRead(origin,session,"usage");
            account["usage"]=usage;
        }catch(SignedOut){throw;}catch(Exception ex){warning+="流量暂不可用 · "+Issue(ex)+"。";}
        phase="同步节点";
        var result=new List<Map>();
        var labels=new List<object>();
        var partial=false;string step="节点列表";
        try{
            var links=await PortalRead(origin,session,"nodes");
            step="订阅下载";
            object value;
            if(links.TryGetValue("clash_url",out value)&&!String.IsNullOrWhiteSpace(value as string))
                await Task.Run(()=>AddNodes(result,(string)value,"",links.ContainsKey("shared_usage")&&Object.Equals(links["shared_usage"],true)));
            else if(!links.ContainsKey("state")||!Object.Equals(links["state"],"inactive")){warning+="缺少 Clash 订阅地址。";partial=true;}
        }catch(SignedOut){throw;}catch(Exception ex){warning+=(ex is FormatException?"订阅解析失败 · 请检查 Clash 配置或节点类型":step+"失败 · "+Issue(ex))+"。";partial=true;}
        await Task.Run(()=>{
            foreach(var item in rows as System.Collections.IEnumerable??new object[0]){
                var row=item as Map;
                if(row==null||!row.ContainsKey("pool")||!row.ContainsKey("remaining")){warning+="不计时流量数据异常。";partial=true;continue;}
                if(!Object.Equals(row["pool"],"ordinary")&&!Object.Equals(row["pool"],"residential")){partial=true;continue;}
                var kind=(string)row["pool"]=="ordinary"?"普通":"家宽";
                labels.Add(new {kind,remaining=row["remaining"]});
                if(!row.ContainsKey("url")||String.IsNullOrWhiteSpace(row["url"] as string)){
                    warning+="不计时"+kind+"订阅地址暂不可用。";partial=true;continue;
                }
                try{AddNodes(result,row["url"] as string,"不计时 · "+kind+" · ");}catch(Exception ex){warning+="不计时"+kind+(ex is FormatException?"订阅解析失败":"订阅下载失败 · "+Issue(ex))+"。";partial=true;}
            }
        });
        if(await Cookie(origin)!=session)throw new SignedOut();
        account["balances"]=labels;
        if(partial){
            retryAt=DateTime.UtcNow.AddMinutes(5);
            if(nodes.Count==0&&resumeNode==null&&result.Count>0){nodes=result;prefs.node=0;verifiedTicks=DateTime.UtcNow.Ticks;}
            return warning+"订阅暂不可用，稍后自动重试。";
        }
        var old=resumeNode??(prefs.node<nodes.Count?nodes[prefs.node]:null);
        int match=old==null?-1:result.FindIndex(n=>Pool(n)==Pool(old)&&(!String.IsNullOrEmpty(Pool(old))||!Engine.Active&&resumeNode==null)&&SameEndpoint(n,old));
        if(old==null)match=result.FindIndex(n=>NodeKey(n)==prefs.selected);
        bool restoring=resumeNode!=null;
        bool lost=match<0&&old!=null;
        if(lost)match=Replacement(result,old);
        if(Engine.Active&&lost){Engine.Stop();restoring=true;}
        resumeNode=null;
        reconnect=restoring&&match>=0;
        nodes=result;
        prefs.node=Math.Max(0,match);
        verifiedTicks=DateTime.UtcNow.Ticks;
        retryAt=DateTime.MaxValue;
        try{
            SaveNodeCache();
            if(match>=0){prefs.selected=NodeKey(nodes[match]);Engine.Save("settings",Engine.Json(prefs));}
        }catch(Exception ex){warning+="节点缓存未保存 · "+Issue(ex)+"。";}
        if(lost&&match<0)return warning+"原流量池无可用节点，已断开，请重新选择。";
        return warning+(nodes.Count==0?"暂无可用节点，购买并开通后将自动同步。":Engine.Active?"已同步，下次连接生效。":"订阅已同步");
    }
}
