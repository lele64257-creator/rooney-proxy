using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed partial class ProxyApp {
    // Only fixed member API paths are used. Never replay checkout on transport errors.
    static Map ShopRequest(string origin,string session,string path,object payload){
        if(!Sites.Contains(origin)||String.IsNullOrEmpty(session))throw new SignedOut();
        // Use Windows' bundled TLS transport when present. Credentials travel only
        // over stdin, never in process arguments or temporary files. No retries.
        var curl=Path.Combine(Environment.SystemDirectory,"curl.exe");
        if(File.Exists(curl))return ShopCurl(curl,origin,session,path,payload);
        var q=(HttpWebRequest)WebRequest.Create(origin+"/api/"+path);
        q.AllowAutoRedirect=false;q.KeepAlive=false;q.Proxy=null;q.Timeout=30000;q.ReadWriteTimeout=30000;
        q.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        q.UserAgent="RooneyProxy/4.0.4";q.Accept="application/json";
        q.CookieContainer=new CookieContainer();
        q.CookieContainer.SetCookies(new Uri(origin),CookieName+"="+session+"; Path=/; Secure; HttpOnly");
        if(payload!=null){
            var bytes=Encoding.UTF8.GetBytes(Engine.Json(payload));
            q.Method="POST";q.ContentType="application/json";q.Headers["Origin"]=origin;q.ContentLength=bytes.Length;
            using(var output=q.GetRequestStream())output.Write(bytes,0,bytes.Length);
        }
        HttpWebResponse response;
        try{response=(HttpWebResponse)q.GetResponse();}
        catch(WebException ex){response=ex.Response as HttpWebResponse;if(response==null)throw;}
        using(response){
            int status=(int)response.StatusCode;
            if(status==401)throw new SignedOut();
            if(!response.ContentType.StartsWith("application/json",StringComparison.OrdinalIgnoreCase))throw new PortalStatus(status);
            using(var input=response.GetResponseStream())
            using(var buf=new MemoryStream()){
                var chunk=new byte[8192];int n;
                while((n=input.Read(chunk,0,chunk.Length))>0){
                    if(buf.Length+n>4194304)throw new InvalidDataException();
                    buf.Write(chunk,0,n);
                }
                var data=new JavaScriptSerializer{MaxJsonLength=4194304}.Deserialize<Map>(Encoding.UTF8.GetString(buf.ToArray()));
                if(status<200||status>=300)throw new ShopError(data.ContainsKey("error")?(string)data["error"]:"请求失败");
                return data;
            }
        }
    }
    static string CurlValue(string value){
        return "\""+value.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\r","\\r").Replace("\n","\\n")+"\"";
    }
    static async Task<string> ShopOutput(StreamReader reader,int limit){
        var text=new StringBuilder();var buffer=new char[8192];int count;
        while((count=await reader.ReadAsync(buffer,0,buffer.Length))>0){
            if(text.Length+count>limit)throw new InvalidDataException();
            text.Append(buffer,0,count);
        }
        return text.ToString();
    }
    static Map ShopCurl(string executable,string origin,string session,string path,object payload){
        // All callers use these fixed member routes. Reject redirects and injected paths.
        if(!new[]{"catalog","orders","purchase","traffic/purchase","orders/report","orders/cancel"}.Contains(path.Split('?')[0])||path.Contains("#")||path.Contains("\r")||path.Contains("\n"))throw new InvalidOperationException();
        var config="silent\nshow-error\nhttp1.1\nproto = \"=https\"\nproxy = \"\"\nnoproxy = \"*\"\nconnect-timeout = 8\nmax-time = 30\nmax-filesize = 4194304\n"+
            "url = "+CurlValue(origin+"/api/"+path)+"\nuser-agent = \"RooneyProxy/4.0.4\"\n"+
            "header = \"Accept: application/json\"\nheader = "+CurlValue("Cookie: "+CookieName+"="+session)+"\n"+
            "write-out = \"\\n%{http_code}\\n%{content_type}\"\n";
        if(payload!=null)config+="request = \"POST\"\nheader = \"Content-Type: application/json\"\nheader = "+CurlValue("Origin: "+origin)+"\ndata-binary = "+CurlValue(Engine.Json(payload))+"\n";
        var start=new ProcessStartInfo(executable,"-q --config -"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        using(var process=Process.Start(start)){
            if(process==null)throw new IOException();
            var output=ShopOutput(process.StandardOutput,4195328);
            var error=ShopOutput(process.StandardError,16384);
            try{
                var bytes=Encoding.UTF8.GetBytes(config);
                process.StandardInput.BaseStream.Write(bytes,0,bytes.Length);process.StandardInput.Close();
                var deadline=Stopwatch.StartNew();
                while(!process.WaitForExit(100)){
                    if(output.IsFaulted||error.IsFaulted)throw new InvalidDataException();
                    if(deadline.ElapsedMilliseconds>33000)throw new TimeoutException();
                }
                var drain=Stopwatch.StartNew();
                while(!output.IsCompleted||!error.IsCompleted){
                    if(drain.ElapsedMilliseconds>1500)throw new TimeoutException();
                    System.Threading.Thread.Sleep(10);
                }
                var raw=output.GetAwaiter().GetResult();error.GetAwaiter().GetResult();
                if(process.ExitCode!=0)throw new WebException("Shop transport "+process.ExitCode,WebExceptionStatus.ReceiveFailure);
                int last=raw.LastIndexOf('\n'),previous=last<1?-1:raw.LastIndexOf('\n',last-1);int status;
                if(previous<0||!Int32.TryParse(raw.Substring(previous+1,last-previous-1),out status))throw new InvalidDataException();
                if(status==401)throw new SignedOut();
                if(!raw.Substring(last+1).StartsWith("application/json",StringComparison.OrdinalIgnoreCase))throw new PortalStatus(status);
                var data=new JavaScriptSerializer{MaxJsonLength=4194304}.Deserialize<Map>(raw.Substring(0,previous));
                if(data==null)throw new InvalidDataException();
                if(status<200||status>=300)throw new ShopError(data.ContainsKey("error")?Convert.ToString(data["error"]):"请求失败");
                return data;
            }finally{
                if(!process.HasExited){process.Kill();process.WaitForExit(1500);}
            }
        }
    }
    sealed class ShopError:Exception{public ShopError(string text):base(text){}}
    ShopPanel nativeShop;
    bool shopChanged;
    void DropShop(){if(nativeShop!=null){nativeShop.Dispose();nativeShop=null;}}
    async Task OpenShop(bool orders){
        var origin=site;
        bool left=false;
        leavePortal=()=>left=true;
        string session;
        try{session=await Cookie(origin);}finally{leavePortal=null;}
        if(left||IsDisposed)return;
        if(nativeShop==null||nativeShop.IsDisposed||!nativeShop.Matches(origin,session)){
            DropShop();nativeShop=new ShopPanel(this,origin,session);Controls.Add(nativeShop);
        }
        shopChanged=false;
        var panel=nativeShop;
        {
            EventHandler layout=(s,e)=>{
                double scale=DeviceDpi/96.0*web.ZoomFactor;
                int x=(int)Math.Round((ClientSize.Width<=900*scale?163:192)*scale);
                panel.SetBounds(x,0,Math.Max(1,ClientSize.Width-x),ClientSize.Height);
            };
            EventHandler<EventArgs> zoom=(s,e)=>layout(s,e);
            ClientSizeChanged+=layout;web.ZoomFactorChanged+=zoom;
            leavePortal=panel.CloseShop;
            try{
                layout(null,EventArgs.Empty);panel.Show();panel.BringToFront();
                await panel.Run(orders);
            }finally{panel.Hide();ClientSizeChanged-=layout;web.ZoomFactorChanged-=zoom;leavePortal=null;}
        }
    }
    sealed class ShopPanel:Panel {
        sealed class PlanCard:Panel {
            public PlanCard(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);BackColor=Color.White;}
            protected override void OnPaint(PaintEventArgs e){
                base.OnPaint(e);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                int r=Math.Max(12,DeviceDpi/8),w=Width-1,h=Height-1;
                using(var path=new GraphicsPath())using(var pen=new Pen(Color.FromArgb(222,222,219))){
                    path.AddArc(0,0,r,r,180,90);path.AddArc(w-r,0,r,r,270,90);
                    path.AddArc(w-r,h-r,r,r,0,90);path.AddArc(0,h-r,r,r,90,90);path.CloseFigure();
                    e.Graphics.DrawPath(pen,path);
                }
            }
        }
        readonly ProxyApp app;
        readonly string origin,session;
        TaskCompletionSource<bool> done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly FlowLayoutPanel list=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.LeftToRight,WrapContents=true,Padding=new Padding(22)};
        readonly Label status=new Label{Dock=DockStyle.Top,AutoSize=false,Height=48,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(20,0,0,0),ForeColor=Color.Firebrick,UseMnemonic=false};
        readonly FlowLayoutPanel nav=new FlowLayoutPanel{Height=68,Dock=DockStyle.Top,Padding=new Padding(20,10,0,0)};
        readonly Dictionary<string,string> names=new Dictionary<string,string>();
        readonly Button catalogNav,ordersNav;
        bool loading,closing,mutationPending,resizing;
        Map catalogCache,scheduledCache;
        DateTime catalogAt=DateTime.MinValue;
        public bool Matches(string host,string key){return origin==host&&session==key;}
        const string Ack="我已了解情况，代理只提供稳定干净的IP";
        public ShopPanel(ProxyApp parent,string host,string key){
            app=parent;origin=host;session=key;
            BackColor=Color.FromArgb(250,250,249);ForeColor=Color.FromArgb(24,24,24);
            Font=new Font("Microsoft YaHei UI",10);
            Controls.Add(list);Controls.Add(status);Controls.Add(nav);
            catalogNav=ActionButton(nav,"套餐与流量",Catalog);
            ordersNav=ActionButton(nav,"我的订单",()=>Orders(0));
            var refresh=ActionButton(nav,"刷新",async()=>{catalogAt=DateTime.MinValue;await Catalog();});
            refresh.BackColor=Color.White;refresh.ForeColor=Color.Black;
            list.ClientSizeChanged+=(s,e)=>ResizeRows();
            Disposed+=(s,e)=>done.TrySetResult(true);
        }
        public void CloseShop(){closing=true;Hide();if(!loading)done.TrySetResult(true);}
        public async Task Run(bool orders){
            closing=false;done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if(!orders&&catalogCache!=null)RenderCatalog(catalogCache,scheduledCache);
            await Guard(orders?(Func<Task>)(()=>Orders(0)):Catalog);
            await done.Task;
        }
        async Task Guard(Func<Task> action){
            if(loading||closing)return;
            loading=true;mutationPending=false;nav.Enabled=list.Enabled=false;status.Text="正在处理…";
            try{await action();if(!IsDisposed&&status.Text=="正在处理…")status.Text="";}
            catch(SignedOut){done.TrySetException(new SignedOut());}
            catch(Exception ex){
                if(!IsDisposed)status.Text=ex is ShopError?ex.Message:mutationPending?
                    "操作未确认 · "+Issue(ex)+"。请先查看我的订单，避免重复提交。":
                    "商店读取失败 · "+Issue(ex)+"。请检查网络后点击刷新。";
            }finally{
                loading=false;
                if(!IsDisposed)nav.Enabled=list.Enabled=true;
                if(closing)done.TrySetResult(true);
            }
        }
        async Task<Map> Api(string path,object body=null){
            if(closing)throw new OperationCanceledException();
            if(app.site!=origin||await app.Cookie(origin)!=session)throw new SignedOut();
            if(closing||IsDisposed)throw new OperationCanceledException();
            if(body!=null)mutationPending=true;
            var data=await Task.Run(()=>ShopRequest(origin,session,path,body));
            if(body!=null)mutationPending=false;
            if(body!=null){app.shopChanged=true;catalogAt=DateTime.MinValue;}
            if(closing||IsDisposed)throw new OperationCanceledException();
            if(app.site!=origin||await app.Cookie(origin)!=session)throw new SignedOut();
            return data;
        }
        static string S(Map m,string k){return m.ContainsKey(k)?Convert.ToString(m[k],System.Globalization.CultureInfo.InvariantCulture):"";}
        static bool Yes(Map m,string k){return m.ContainsKey(k)&&Object.Equals(m[k],true);}
        static IEnumerable<Map> Items(Map m,string k){return ((IEnumerable)m[k]).Cast<Map>();}
        int U(int value){return (int)Math.Round(value*DeviceDpi/96.0);}
        void ResizeRows(){
            if(resizing)return;
            resizing=true;
            try{
                int space=Math.Max(U(250),list.ClientSize.Width-list.Padding.Horizontal-SystemInformation.VerticalScrollBarWidth-U(4));
                int columns=space>=U(780)?3:space>=U(500)?2:1;
                foreach(Control row in list.Controls){
                    bool offer=Object.Equals(row.Tag,"offer");
                    row.Width=offer?(space-U(14)*columns)/columns:space-U(14);
                    if(!offer)foreach(var label in row.Controls.OfType<Label>())label.MaximumSize=new Size(Math.Max(U(180),row.Width-U(48)),0);
                }
            }finally{resizing=false;}
        }
        void SectionTitle(string text){
            if(list.Controls.Count>0)list.SetFlowBreak(list.Controls[list.Controls.Count-1],true);
            var label=new Label{Text=text,AutoSize=false,Height=U(54),Width=Math.Max(U(250),list.ClientSize.Width-U(70)),
                Font=new Font(Font.FontFamily,15,FontStyle.Bold),TextAlign=ContentAlignment.MiddleLeft,
                Margin=new Padding(0,U(12),0,U(8)),UseMnemonic=false};
            list.Controls.Add(label);list.SetFlowBreak(label,true);
        }
        void SelectNav(bool orders){
            catalogNav.BackColor=orders?Color.White:Color.Black;catalogNav.ForeColor=orders?Color.Black:Color.White;
            ordersNav.BackColor=orders?Color.Black:Color.White;ordersNav.ForeColor=orders?Color.White:Color.Black;
        }
        FlowLayoutPanel Row(){
            var row=new FlowLayoutPanel{Height=1,Width=Math.Max(U(250),list.ClientSize.Width-U(70)),AutoSize=true,AutoSizeMode=AutoSizeMode.GrowOnly,BackColor=Color.Transparent,Padding=new Padding(U(14)),Margin=new Padding(0,0,0,U(12))};
            list.Controls.Add(row);return row;
        }
        void ClearRows(){
            list.AutoScrollPosition=Point.Empty;
            while(list.Controls.Count>0)list.Controls[0].Dispose();
        }
        Label TextRow(Control row,string text,bool title=false){
            var label=new Label{AutoSize=true,UseMnemonic=false,Text=text,MaximumSize=new Size(Math.Max(245,row.Width-50),0),Margin=new Padding(6,8,12,8)};
            if(title)label.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
            row.Controls.Add(label);return label;
        }
        Button ActionButton(Control row,string text,Func<Task> action){
            var b=new Button{Text=text,AutoSize=true,MinimumSize=new Size(94,38),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(24,24,24),ForeColor=Color.White,Padding=new Padding(8,2,8,2)};
            b.Click+=async(s,e)=>await Guard(action);row.Controls.Add(b);return b;
        }
        async Task Catalog(){
            SelectNav(false);
            if(catalogCache!=null&&DateTime.UtcNow-catalogAt<TimeSpan.FromSeconds(60)){
                RenderCatalog(catalogCache,scheduledCache);return;
            }
            var catalogTask=Api("catalog");var ordersTask=Api("orders");
            await Task.WhenAll(catalogTask,ordersTask);
            catalogCache=await catalogTask;
            scheduledCache=(await ordersTask)["scheduled_by_pool"] as Map;
            catalogAt=DateTime.UtcNow;
            RenderCatalog(catalogCache,scheduledCache);
        }
        void RenderCatalog(Map c,Map wait){
            ClearRows();
            SelectNav(false);
            foreach(string pool in new[]{"ordinary","residential"}){
                bool home=pool=="residential",available=false;
                SectionTitle(home?"家宽 IP":"普通节点");
                foreach(var item in Items(c,"plans").Where(p=>S(p,"pool")==pool)){
                    var plan=item;
                    names[S(plan,"id")]=S(plan,"name");
                    bool week=S(plan,"days")!=""&&S(plan,"days")!="0";
                    string title=S(plan,"name");
                    bool enabled=Yes(plan,"available");available|=enabled;
                    Offer(title,plan,pool,week?"天":"月",enabled&&(wait==null||!wait.ContainsKey(pool)),enabled?"已有待生效套餐":"暂未开放");
                }
                var extra=(Map)c["untimed"];
                bool untimed=extra.ContainsKey(pool)&&Yes((Map)extra[pool],"enabled");
                if(available||untimed)SectionTitle(home?"家宽 · 流量加购":"普通 · 流量加购");
                if(available)Offer("当期流量加购",new Map{{"price",((Map)c["traffic_prices"])[pool]}},pool,"加购",true,"");
                if(untimed)
                    Offer("不计时流量 · "+S((Map)extra[pool],"ips")+" IP",(Map)extra[pool],pool,"不计时",true,"");
            }
            ResizeRows();
        }
        void Offer(string title,Map item,string pool,string kind,bool enabled,string reason){
            string unit=kind=="月"?"月":kind=="天"?S(item,"days")+" 天":"GB";
            var card=new PlanCard{Tag="offer",Height=U(336),Width=U(250),Margin=new Padding(0,0,U(14),U(18))};
            list.Controls.Add(card);
            var heading=new Label{Text=title,UseMnemonic=false,Font=new Font(Font.FontFamily,11,FontStyle.Bold),ForeColor=Color.FromArgb(92,96,94),AutoSize=false};
            var price=new Label{Text="¥"+S(item,"price"),UseMnemonic=false,Font=new Font("Segoe UI",27,FontStyle.Bold),AutoSize=false};
            var period=new Label{Text="CNY / "+unit,ForeColor=Color.FromArgb(104,104,104),AutoSize=false};
            string specs=item.ContainsKey("gb")?S(item,"gb")+" GB 流量\n"+S(item,"ips")+" 个 IP":kind=="不计时"?"独立计量 · 用完即停\n"+S(item,"ips")+" 个 IP":"本期有效\n不改变套餐到期时间";
            if(S(item,"gift_gb")!=""&&S(item,"gift_gb")!="0")specs+="\n+ "+S(item,"gift_gb")+" GB 家宽 IP 流量";
            var details=new Label{Text=specs,UseMnemonic=false,ForeColor=Color.FromArgb(92,96,94),AutoSize=false};
            card.Controls.AddRange(new Control[]{heading,price,period,details});
            var button=ActionButton(card,enabled?"立即购买":reason,()=>Checkout(title,item,pool,kind));
            button.AutoSize=false;
            button.Enabled=enabled;
            EventHandler layout=(s,e)=>{
                int width=card.Width-U(44);
                heading.SetBounds(U(22),U(24),width,U(42));price.SetBounds(U(22),U(72),width,U(58));
                period.SetBounds(U(22),U(132),width,U(24));details.SetBounds(U(22),U(178),width,U(76));
                button.SetBounds(U(22),card.Height-U(64),width,U(42));
            };
            card.SizeChanged+=layout;layout(null,EventArgs.Empty);
        }
        Task Checkout(string title,Map item,string pool,string kind){
            ClearRows();bool plan=item.ContainsKey("id"),weekly=kind=="天",extra=kind=="不计时",ack=pool=="residential"&&(plan||extra);
            TextRow(Row(),(pool=="residential"?"家宽 IP · ":"普通 · ")+title,true);
            var row=Row();TextRow(row,weekly?"有效期 "+S(item,"days")+" 天":plan?"购买月数":"购买 GB 数");
            var qty=new NumericUpDown{Minimum=1,Maximum=plan?24:10000,Value=1,Width=96,Visible=!weekly};
            row.Controls.Add(qty);
            decimal price=decimal.Parse(S(item,"price"),System.Globalization.CultureInfo.InvariantCulture);
            var total=TextRow(row,"",true);
            Action quote=()=>total.Text="合计 ¥"+(price*qty.Value).ToString("0.00")+"（优惠前）";
            quote();qty.ValueChanged+=(s,e)=>quote();
            var coupon=new TextBox{Width=220,MaxLength=32};
            if(plan){var r=Row();TextRow(r,"优惠码（选填）");r.Controls.Add(coupon);}
            TextRow(Row(),plan?"同档续费会重置流量，换档到期生效。请按订单最终金额付款。":extra?"独立计量，用完即停。":"加购不改变到期时间，套餐重置时清零。");
            var confirm=new TextBox{Width=360};
            if(ack){
                TextRow(Row(),"家宽代理只提供干净的家庭 IP，不保证账号不会被封禁。请完整输入下方文字。",true);
                TextRow(Row(),Ack);Row().Controls.Add(confirm);
            }
            var actions=Row();string request=Guid.NewGuid().ToString();
            var buy=ActionButton(actions,"确认下单",async()=>{
                if(ack&&confirm.Text!=Ack)throw new ShopError("请完整输入家宽购买确认文字。");
                var data=new Map{{"quoted_price",S(item,"price")},{"request_id",request},{"residential_ack",confirm.Text}};
                if(plan){data["plan"]=item["id"];data["months"]=(int)qty.Value;data["coupon"]=coupon.Text.Trim().ToUpperInvariant();}
                else{data["pool"]=pool;data["gb"]=(int)qty.Value;if(extra){data["untimed"]=true;data["quoted_ips"]=item["ips"];}}
                var order=await Api(plan?"purchase":"traffic/purchase",data);
                ClearRows();TextRow(Row(),"订单已创建，请到我的订单核对金额。");
                await Detail(S(order,"id"));
            });
            buy.Enabled=!ack;confirm.TextChanged+=(s,e)=>buy.Enabled=confirm.Text==Ack;
            ActionButton(actions,"返回商店",Catalog);
            return Task.CompletedTask;
        }
        static string Status(Map order){
            switch(S(order,"payment_state")){
                case "rejected":return "付款未到账 · 待补款";
                case "overdue":return "核实超时 · 账号暂停";
                case "repayment_review":return "补款待核实 · 账号暂停";
            }
            switch(S(order,"status")){
                case "unpaid":return "待付款";
                case "cancelled":return "已取消";
                case "complete":return S(order,"payment_state")=="pending"?"已开通 · 付款待核实":"已开通";
                case "manual":return "人工处理";
                case "expired":return "已过期";
                case "review":return "待核实";
                case "scheduled":return "待生效";
                case "retry":return "等待处理";
                default:return "处理中";
            }
        }
        string Summary(Map order){
            string key=S(order,"plan");
            string label=Yes(order,"untimed")?"不计时":S(order,"kind")=="traffic"?"流量加购":names.ContainsKey(key)?names[key]:key=="week10"?"7 天套餐":"月套餐";
            string gb=S(order,S(order,"kind")=="traffic"?"gb":"plan_gb");
            return (S(order,"pool")=="residential"?"家宽 IP":"普通")+" · "+label+(gb==""?"":" · "+gb+" GB")+"    ¥"+S(order,"amount")+"    "+Status(order);
        }
        async Task Orders(int page){
            SelectNav(true);
            var data=await Api("orders?page="+page);
            ClearRows();TextRow(Row(),"我的订单",true);
            foreach(var o in Items(data,"orders")){
                string id=S(o,"id");var row=Row();
                TextRow(row,Summary(o)+"\n"+id);
                ActionButton(row,"查看详情",()=>Detail(id));
            }
            if(!Items(data,"orders").Any())TextRow(Row(),"暂无订单");
            if(page>0)ActionButton(Row(),"上一页",()=>Orders(page-1));
            if(Yes(data,"has_more"))ActionButton(Row(),"下一页",()=>Orders(page+1));
        }
        async Task Detail(string id){
            if(String.IsNullOrWhiteSpace(id))throw new ShopError("缺少订单编号，请刷新订单。");
            var data=await Api("orders?id="+Uri.EscapeDataString(id));
            var o=Items(data,"orders").Single();
            if(S(o,"id")!=id)throw new InvalidDataException();
            ClearRows();TextRow(Row(),Summary(o),true);
            var info=Row();TextRow(info,"订单编号  "+id);
            ActionButton(info,"复制订单号",()=>{Clipboard.SetText(id);return Task.CompletedTask;});
            ActionButton(info,"刷新",()=>Detail(id));
            bool unpaid=S(o,"status")=="unpaid",rejected=S(o,"payment_state")=="rejected";
            if(unpaid||rejected){
                var buttons=Row();
                var qr=new PictureBox{Width=305,Height=358,BackColor=Color.White,SizeMode=PictureBoxSizeMode.Zoom};
                qr.Disposed+=(s,e)=>{if(qr.Image!=null)qr.Image.Dispose();};
                var qrRow=Row();qrRow.Controls.Add(qr);
                TextRow(qrRow,"应付 ¥"+S(o,"amount")+"\n请核对收款方和金额，付款后再申报。");
                var wx=ActionButton(buttons,"微信支付",()=>Task.CompletedTask);
                var ali=ActionButton(buttons,"支付宝支付",()=>Task.CompletedTask);
                Action<bool> select=alipay=>{
                    if(qr.Image!=null){var img=qr.Image;qr.Image=null;img.Dispose();}
                    wx.BackColor=ali.ForeColor=alipay?Color.White:Color.Black;
                    wx.ForeColor=ali.BackColor=alipay?Color.Black:Color.White;
                    status.Text="";
                    string code=S(o,alipay?"alipay_qr":"payment_qr");
                    try{
                        using(var stream=new MemoryStream(Convert.FromBase64String(code)))
                        using(var image=Image.FromStream(stream))qr.Image=new Bitmap(image);
                    }catch{status.Text="收款码加载失败，请刷新订单。";}
                };
                wx.Click+=(s,e)=>select(false);ali.Click+=(s,e)=>select(true);
                select(false);
                var fields=Row();TextRow(fields,"付款时间（香港时间）");
                var paid=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd HH:mm",Value=DateTime.UtcNow.AddHours(8),Width=200};
                fields.Controls.Add(paid);
                ActionButton(fields,rejected?"我已补款":"我已付款",async()=>{
                    if(MessageBox.Show(this,"确认已支付 ¥"+S(o,"amount")+"？请勿重复付款。","确认付款",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    await Api("orders/report",new {id=id,amount=S(o,"amount"),payment_time=paid.Value.ToString("yyyy-MM-ddTHH:mm",System.Globalization.CultureInfo.InvariantCulture)});
                    ClearRows();TextRow(Row(),"付款申报已提交，请等待核实。");
                    await Detail(id);
                });
                if(unpaid)ActionButton(fields,"取消订单",async()=>{
                    if(MessageBox.Show(this,"确认取消这笔未付款订单？","取消订单",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    await Api("orders/cancel",new {id=id});
                    ClearRows();TextRow(Row(),"已取消订单。");await Detail(id);
                });
            }else if(S(o,"payment_state")=="verified")TextRow(Row(),"管理员已核实到账。");
            else if(S(o,"payment_state")=="pending")TextRow(Row(),"付款申报已提交，等待管理员核实到账。");
            ActionButton(Row(),"返回订单列表",()=>Orders(0));
        }
    }
}
