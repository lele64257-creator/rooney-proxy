using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Reflection;
using Microsoft.Win32;
[assembly: AssemblyVersion("3.13.0.0")]
class Setup {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\RooneyProxy";
    static string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","RooneyProxy");
    static string App {get{return Path.Combine(Root,"RooneyProxy.exe");}}
    static bool desktop,launch;
    static void UpdateDesktop(string previous,bool create){
        try{
            string folder=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if(!Directory.Exists(folder)){
                if(create)throw new DirectoryNotFoundException();
                return;
            }
            string path=Path.Combine(folder,"Rooney's Proxy.lnk");
            if(!create&&!File.Exists(path))return;
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut=shell.CreateShortcut(path);
            if(File.Exists(path)){
                string target=shortcut.TargetPath;
                if(!String.Equals(target,App,StringComparison.OrdinalIgnoreCase)&&
                    (previous==null||!String.Equals(target,Path.Combine(previous,"RooneyProxy.exe"),StringComparison.OrdinalIgnoreCase))){
                    if(create)MessageBox.Show("桌面已有同名快捷方式，已保留原文件。");
                    return;
                }
            }
            if(create){
                shortcut.IconLocation=App+",0";shortcut.TargetPath=App;shortcut.WorkingDirectory=Root;shortcut.Arguments="--show";shortcut.Save();
            }else File.Delete(path);
        }catch{MessageBox.Show("桌面快捷方式更新失败，请检查桌面文件夹权限。");}
    }
    static bool PickPath(string previous){
        using(var box=new Form{Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath),Text="安装 Rooney’s Proxy 3.13.0",ClientSize=new System.Drawing.Size(520,256),StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false})
        using(var browse=new FolderBrowserDialog{Description="选择安装位置，将创建 RooneyProxy 子目录"}){
            var field=new TextBox{Left=18,Top=52,Width=389,Text=Root};
            var button=new Button{Left=416,Top=50,Width=85,Text="浏览…"};
            button.Click+=(o,e)=>{
                if(Directory.Exists(field.Text))browse.SelectedPath=field.Text;
                if(browse.ShowDialog(box)==DialogResult.OK){
                    var path=browse.SelectedPath;
                    field.Text=String.Equals(Path.GetFileName(path),"RooneyProxy",StringComparison.OrdinalIgnoreCase)?path:Path.Combine(path,"RooneyProxy");
                }
            };
            var addLink=new CheckBox{Left=18,Top=137,AutoSize=true,Text="创建桌面快捷方式",Checked=desktop};
            var openApp=new CheckBox{Left=18,Top=168,AutoSize=true,Text="安装完成后启动 Rooney’s Proxy",Checked=true};
            var install=new Button{Left=308,Top=208,Width=94,Height=30,Text="安装"};
            var cancel=new Button{Left=410,Top=208,Width=90,Height=30,Text="取消",DialogResult=DialogResult.Cancel};
            install.Click+=(o,e)=>{
                try{
                    var value=field.Text.Trim();
                    var path=Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar);
                    if(!System.Text.RegularExpressions.Regex.IsMatch(value,@"^[a-zA-Z]:[\\/]")||path.Length>205||path.Length<=3||new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)throw new IOException();
                    if(Directory.Exists(path)&&Directory.GetFileSystemEntries(path).Length!=0&&!String.Equals(path,previous,StringComparison.OrdinalIgnoreCase)){
                        MessageBox.Show("请选择空文件夹，避免覆盖其他文件。");return;
                    }
                    Directory.CreateDirectory(path);
                    var probe=Path.Combine(path,Guid.NewGuid()+".tmp");
                    using(File.Create(probe)){}
                    File.Delete(probe);
                    desktop=addLink.Checked;launch=openApp.Checked;
                    Root=path;box.DialogResult=DialogResult.OK;
                }catch{MessageBox.Show("请选一个可写的本地安装目录，路径不要过长。");}
            };
            box.Controls.AddRange(new Control[]{new Label{Left=18,Top=19,Width=460,Text="选择安装目录"},field,button,
                new Label{Left=18,Top=89,Width=480,Height=45,Text="安装到当前用户并创建开始菜单快捷方式。需要 .NET Framework 4.8 和 Edge WebView2 Runtime。"},addLink,openApp,install,cancel});
            box.AcceptButton=install;box.CancelButton=cancel;
            return box.ShowDialog()==DialogResult.OK;
        }
    }
    static readonly string Link=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"Rooney's Proxy.lnk");
    static readonly string[] Files={"RooneyProxy.exe","Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll","LICENSE.txt","NOTICE.txt","YamlDotNet.dll","YamlDotNet-LICENSE.txt","Mihomo.zip","Mihomo-source.zip","Mihomo-LICENSE.txt"};
    static bool WaitForClientExit(){
        var deadline=DateTime.UtcNow.AddSeconds(5);
        do{
            var processes=Process.GetProcessesByName("RooneyProxy");
            bool alive=false;
            foreach(var process in processes){
                using(process){try{if(!process.HasExited)alive=true;}catch{alive=true;}}
            }
            if(!alive)return true;
            System.Threading.Thread.Sleep(150);
        }while(DateTime.UtcNow<deadline);
        return false;
    }
    [STAThread]static void Main(string[] args){
        bool remove=args.Length==1&&args[0]=="/remove";
        string title="Rooney's Proxy 3.13.0";
        Application.EnableVisualStyles();
        try{
            string previous=null;
            using(var key=Registry.CurrentUser.OpenSubKey(Key)){
                desktop=key==null||Convert.ToInt32(key.GetValue("DesktopShortcut",1))==1;
                if(key!=null)previous=key.GetValue("InstallLocation") as string??Root;
            }
            if(previous!=null)Root=previous;
            if(remove){
                if(previous==null||!String.Equals(Application.ExecutablePath,Path.Combine(Root,"Setup.exe"),StringComparison.OrdinalIgnoreCase))return;
                if(MessageBox.Show("卸载应用？保留用户数据。",title,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            }else if(!PickPath(previous))return;
            if(!WaitForClientExit()){MessageBox.Show("请先从托盘退出 Rooney’s Proxy，等待代理恢复进程结束后再安装或卸载。");return;}
            string setup=Path.Combine(Root,"Setup.exe");
            if(remove){
                foreach(string file in Files)File.Delete(Path.Combine(Root,file));
                File.Delete(Link);
                UpdateDesktop(previous,false);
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
                key.SetValue("InstallLocation",Root);
                key.SetValue("DesktopShortcut",desktop?1:0);
                key.SetValue("DisplayName","Rooney's Proxy");
                key.SetValue("DisplayVersion","3.13.0");
                key.SetValue("DisplayIcon",App);
                key.SetValue("UninstallString","\""+setup+"\" /remove");
            }
            using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true)){
                if(key!=null&&key.GetValue("RooneyProxy")!=null)key.SetValue("RooneyProxy","\""+App+"\"");
            }
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut=shell.CreateShortcut(Link);
            shortcut.IconLocation=App+",0";shortcut.TargetPath=App;shortcut.WorkingDirectory=Root;shortcut.Save();
            UpdateDesktop(previous,desktop);
            if(launch)Process.Start(new ProcessStartInfo(App,"--show"){WorkingDirectory=Root,UseShellExecute=false});
            else MessageBox.Show("安装完成。可从开始菜单打开 Rooney’s Proxy。",title);
        }catch(Exception e){MessageBox.Show(e.Message,title);}
    }
}
