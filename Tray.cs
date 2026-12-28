using System;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class ProxyApp {
    ToolStripMenuItem connectItem,proxyItem,tunItem;
    int connectionSerial;
    string trayNotice="";
    void NotifyHidden(string message){
        if(Visible||String.IsNullOrEmpty(message)||message==trayNotice)return;
        if(message.Contains("失败")||message.Contains("管理员权限")||message.Contains("已退出")||message.Contains("过期")){
            trayNotice=message;tray.ShowBalloonTip(5000,"Rooney's Proxy",message,ToolTipIcon.Warning);
        }
    }
    bool quitting;
    void SetupTray(){
        var menu=new ContextMenuStrip();
        menu.Items.Add("打开 Rooney's Proxy",null,(s,e)=>Restore());
        menu.Items.Add(new ToolStripSeparator());
        connectItem=new ToolStripMenuItem("连接代理");
        proxyItem=new ToolStripMenuItem("系统代理");
        tunItem=new ToolStripMenuItem("TUN 虚拟网卡模式");
        connectItem.Click+=async(s,e)=>await Dispatch("connect","");
        proxyItem.Click+=async(s,e)=>await Dispatch("systemProxy",(!prefs.systemProxy).ToString().ToLowerInvariant());
        tunItem.Click+=async(s,e)=>await Dispatch("tun",(!prefs.tun).ToString().ToLowerInvariant());
        menu.Items.Add(connectItem);menu.Items.Add(proxyItem);menu.Items.Add(tunItem);
        menu.Items.Add("检测节点连接",null,async(s,e)=>await Dispatch("testConnection",""));
        menu.Items.Add("查看连接诊断",null,(s,e)=>ShowDiagnostics());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出并断开",null,(s,e)=>{quitting=true;Close();});
        menu.Opening+=(s,e)=>UpdateTray();
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(s,e)=>Restore();tray.Visible=true;
        Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized){Hide();ShowInTaskbar=false;}};
    }
    void ShowDiagnostics(){
        try{
            Engine.Note("client","Diagnostics opened; node credentials and subscription URLs are excluded");
            var path=System.IO.Path.Combine(Engine.Root,"diagnostics.log");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
        }catch{Report("无法打开诊断日志，请检查当前用户数据目录。");}
    }
    void UpdateTray(){
        if(connectItem==null)return;
        bool active=Engine.Active;
        connectItem.Text=active?"断开代理":"连接代理";connectItem.Checked=active;
        connectItem.Enabled=!busy&&(active||nodes.Count>0);
        proxyItem.Checked=prefs.systemProxy;proxyItem.Enabled=!busy;
        proxyItem.Text=active&&prefs.systemProxy&&!SystemProxy.Enabled?"系统代理（未接管）":"系统代理";
        tunItem.Checked=prefs.tun;tunItem.Enabled=!busy;
        tray.Text="Rooney's Proxy · "+(active?(prefs.tun?"TUN 运行中":SystemProxy.Enabled?"系统代理运行中":"内核运行中"):"未连接");
    }
    async Task<string> SetAccess(string action,bool enabled){
        var next=json.Deserialize<Preferences>(Engine.Json(prefs));
        if(action=="systemProxy"){
            if(Engine.Active){if(enabled)SystemProxy.Enable(prefs.port);else SystemProxy.Restore();}
            next.systemProxy=enabled;
            try{Engine.Save("settings",Engine.Json(next));}
            catch{if(Engine.Active){if(prefs.systemProxy)SystemProxy.Enable(prefs.port);else SystemProxy.Restore();}throw;}
            prefs=next;
            return enabled?(Engine.Active?"系统代理已开启。":"已设置连接时开启系统代理。"):"系统代理已关闭。";
        }
        if(enabled&&!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new Engine.StartFailure("TUN 需要管理员权限，请从托盘退出后以管理员身份运行。");
        next.tun=enabled;
        var previousPrefs=prefs;
        bool wasActive=Engine.Active;
        if(wasActive&&prefs.node>=nodes.Count)throw new Engine.StartFailure("当前节点不可用，请重新同步后再切换 TUN。");
        Engine.Save("settings",Engine.Json(next));prefs=next;
        if(wasActive){
            connectionSerial++;
            Exception failure=null;
            try{
                Engine.Stop();var picked=nodes[prefs.node];
                Report("正在切换 TUN 模式…");
                await Task.Run(()=>Engine.Start(prefs,picked));
                ProbeConnection(++connectionSerial);
            }catch(Exception error){failure=error;}
            if(failure!=null){
                prefs=previousPrefs;Engine.Save("settings",Engine.Json(prefs));
                try{if(!Engine.Active){var picked=nodes[prefs.node];await Task.Run(()=>Engine.Start(prefs,picked));}}catch{}
                throw failure;
            }
        }
        return enabled?"TUN 模式已开启。":"TUN 模式已关闭。";
    }
    async void ProbeConnection(int serial){
        try{
            var port=prefs.port;
            var error=await Task.Run(()=>Engine.Probe(port));
            if(IsDisposed||serial!=connectionSerial||!Engine.Active)return;
            Report(error==null?"节点连接验证通过 · "+(prefs.tun?"TUN 已开启":SystemProxy.Enabled?"系统代理已开启":"系统代理未开启"):
                "内核正在运行，但节点连接验证失败 · "+error+"。可尝试其他节点，或检查线路配置。");
        }catch{if(!IsDisposed&&serial==connectionSerial)Report("节点连接检测未完成，请从托盘重试。");}
    }
}
