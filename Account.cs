using System;
using System.Linq;
using System.Collections.Generic;
using System.Net;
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
            var bytes=Engine.Get(origin+"/api/"+path,1048576,false,CookieName+"="+session,path=="logout");
            return new JavaScriptSerializer().Deserialize<Map>(System.Text.Encoding.UTF8.GetString(bytes));
        }catch(WebException ex){
            using(var response=ex.Response as HttpWebResponse){
                if(response!=null&&response.StatusCode==HttpStatusCode.Unauthorized)throw new SignedOut();
            }
            throw;
        }
    }
    async Task ClearAccount(){
        Engine.Stop();
        nodes.Clear();account=null;site=null;prefs.node=0;
        Engine.Save("account","");
        foreach(var origin in Sites){
            var manager=web.CoreWebView2.CookieManager;
            foreach(var cookie in await manager.GetCookiesAsync(origin+"/"))
                if(cookie.Name==CookieName||cookie.Name=="__Host-sub_admin")manager.DeleteCookie(cookie);
        }
    }
    async Task OpenPortal(string page){
        string origin=site??Sites[0];
        bool login=site==null||page=="login";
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
            Controls.Add(frame);frame.BringToFront();back.Focus();
            using(var timeout=new Timer{Interval=20000}){
                timeout.Tick+=(s,e)=>{timeout.Stop();info.Text="加载超时，请检查网络后重试。";retry.Enabled=true;banner.Show();};
                timeout.Start();
                var init=view.EnsureCoreWebView2Async(environment);
                if(await Task.WhenAny(init,done.Task,Task.Delay(18000))!=init){
                    if(done.Task.IsCompleted)return;
                    timeout.Stop();
                    info.Text="浏览器初始化超时，请返回后重试。";
                    await done.Task;
                    return;
                }
                await init;
                if(frame.IsDisposed)throw new SignedOut();
                var core=view.CoreWebView2;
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
                    if(path.StartsWith("/dashboard"))origin=active;
                    if(path.StartsWith("/admin")||(login&&path.StartsWith("/dashboard"))){
                        done.TrySetResult(true);
                    }
                };
                core.Navigate(start);
                await done.Task;
            }
        }
        if(IsDisposed)return;
        await Cookie(origin);
        site=origin;
    }
    static string DisplayName(string value){
        return System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(value,"(?i)dmit","USA2"),
            @"(?i)\b(best|primary|store)\b|商店[+]","").Trim();
    }
    static void AddNodes(List<Map> result,string link,string label){
        if(String.IsNullOrEmpty(link))return;
        Uri u=new Uri(link);
        if(SiteOf(link)==null&&!(u.Host=="3x.rooney1225.win"&&u.Port==2096))throw new ArgumentException();
        byte[] bytes;
        if(label!=""){
            var info=new JavaScriptSerializer().Deserialize<Map>(System.Text.Encoding.UTF8.GetString(Engine.Get(link+"?format=info",524288)));
            var clash=new Uri((string)info["subClashUrl"]);
            if(clash.GetLeftPart(UriPartial.Authority)!=u.GetLeftPart(UriPartial.Authority)||clash.Segments.Last()!=u.Segments.Last())throw new ArgumentException();
            bytes=Engine.Get(clash.AbsoluteUri,2097152);
        }
        else bytes=Engine.Get(link,2097152);
        foreach(var n in Engine.Parse(System.Text.Encoding.UTF8.GetString(bytes))){
            n["name"]=label+DisplayName((string)n["name"]);result.Add(n);
        }
    }
    async Task<string> RefreshAccount(){
        if(site==null)return "登录后自动同步订阅。";
        var origin=site;
        var session=await Cookie(origin);
        var me=await Task.Run(()=>Read(origin,session,"me"));
        var email=(string)me["email"];
        if(account!=null&&(string)account["email"]!=email){Engine.Stop();nodes.Clear();}
        account=new Map{{"email",email},{"expiry",me["expires_at"]}};
        Engine.Save("account",origin);
        try{
            var usage=await Task.Run(()=>Read(origin,session,"usage"));
            account["usage"]=usage;
        }catch(SignedOut){throw;}catch(WebException){}
        var result=new List<Map>();
        var labels=new List<object>();
        var partial=false;
        await Task.Run(()=>{
            try{
                var links=Read(origin,session,"nodes");
                if(links.ContainsKey("clash_url"))AddNodes(result,links["clash_url"] as string,"");
                else if(links.ContainsKey("subscription_url"))partial=true;
            }catch(SignedOut){throw;}catch{partial=true;}
            foreach(Map row in (System.Collections.IEnumerable)me["untimed"]){
                var kind=(string)row["pool"]=="ordinary"?"普通":"家宽";
                labels.Add(new {kind,remaining=row["remaining"]});
                try{AddNodes(result,row["url"] as string,"不计时 · "+kind+" · ");}catch{partial=true;}
            }
        });
        if(await Cookie(origin)!=session)throw new SignedOut();
        account["balances"]=labels;
        var old=prefs.node<nodes.Count?nodes[prefs.node]:null;
        if(partial&&result.Count==0)return "订阅暂不可用，请稍后刷新。";
        int match=old==null?-1:result.FindIndex(p=>p["name"].Equals(old["name"])&&p["type"].Equals(old["type"]));
        if(Engine.Active&&match<0)Engine.Stop();
        nodes=result;prefs.node=Math.Max(0,match);
        return partial?"部分订阅暂不可用，请稍后刷新。":nodes.Count==0?"暂无可用节点，购买并开通后将自动同步。":Engine.Active?"已同步，下次连接生效。":"订阅已同步";
    }
}
