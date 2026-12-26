using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyInformationalVersion("0.1.0-preview")]

sealed class Preview : Form {
    [STAThread] static void Main(){
        Application.EnableVisualStyles();
        Application.Run(new Preview());
    }
    Preview(){
        Text="Rooney's Proxy  ·  0.1.0  ·  离线预览";
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new System.Drawing.Size(1080,760);
        MinimumSize=new System.Drawing.Size(820,640);
        Shown+=LoadPreview;
    }
    async void LoadPreview(object sender, EventArgs args){
        try{
            var web=new WebView2{Dock=DockStyle.Fill};
            Controls.Add(web);
            string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RooneyProxy","Preview");
            var env=await CoreWebView2Environment.CreateAsync(null,profile);
            await web.EnsureCoreWebView2Async(env);
            var core=web.CoreWebView2;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsPasswordAutosaveEnabled=false;
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.NavigationStarting+=(s,e)=>{if(e.Uri!="about:blank"&&!e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase))e.Cancel=true;};
            using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("index.html"))
            using(var reader=new StreamReader(input))core.NavigateToString(reader.ReadToEnd());
        }catch(Exception e){
            MessageBox.Show("预览启动失败，请检查 Microsoft Edge WebView2 Runtime。\n"+e.Message);
            Close();
        }
    }
}
