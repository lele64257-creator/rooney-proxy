using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Reflection;
using Microsoft.Win32;
[assembly: AssemblyVersion("0.2.0.0")]
class Setup {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxy";
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","RooneyProxy");
    static readonly string App=Path.Combine(Root,"RooneyProxy.exe");
    static readonly string Link=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"Rooney's Proxy.lnk");
    static readonly string[] Files={"RooneyProxy.exe","Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll","LICENSE.txt","NOTICE.txt","YamlDotNet.dll","YamlDotNet-LICENSE.txt"};
    [STAThread]static void Main(string[] args){
        bool remove=args.Length==1&&args[0]=="/remove";
        string title="Rooney's Proxy 0.2.0";
        if(MessageBox.Show(remove?"卸载应用？保留用户设置、订阅和内核。":"安装到当前 Windows 用户并添加开始菜单快捷方式？\n"+Root+"\n需要 .NET Framework 4.8 和 Edge WebView2 Runtime。",title,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        try{
            if(Process.GetProcessesByName("RooneyProxy").Length>0){MessageBox.Show("请先从托盘退出 Rooney’s Proxy。");return;}
            string setup=Path.Combine(Root,"Setup.exe");
            if(remove){
                foreach(string file in Files)File.Delete(Path.Combine(Root,file));
                File.Delete(Link);
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true)){
                    if(key!=null)key.DeleteValue("RooneyProxy",false);
                }
                Registry.CurrentUser.DeleteSubKeyTree(Key,false);
                string old=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".tmp");
                try{File.Move(setup,old);File.Delete(old);}catch(IOException){}
                MessageBox.Show("卸载完成。");return;
            }
            Directory.CreateDirectory(Root);
            var asm=Assembly.GetExecutingAssembly();
            foreach(string file in Files){
                using(var input=asm.GetManifestResourceStream(file))
                using(var output=File.Create(Path.Combine(Root,file)))input.CopyTo(output);
            }
            if(!String.Equals(Application.ExecutablePath,setup,StringComparison.OrdinalIgnoreCase))File.Copy(Application.ExecutablePath,setup,true);
            using(var key=Registry.CurrentUser.CreateSubKey(Key)){
                key.SetValue("DisplayName","Rooney's Proxy");
                key.SetValue("DisplayVersion","0.2.0");
                key.SetValue("DisplayIcon",App);
                key.SetValue("UninstallString","\""+setup+"\" /remove");
            }
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut=shell.CreateShortcut(Link);
            shortcut.TargetPath=App;shortcut.WorkingDirectory=Root;shortcut.Save();
            Process.Start(new ProcessStartInfo(App){WorkingDirectory=Root,UseShellExecute=false});
        }catch(Exception e){MessageBox.Show(e.Message,title);}
    }
}
