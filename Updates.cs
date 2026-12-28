using System;
using System.IO;
using System.Net;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed partial class ProxyApp {

    sealed class Package {
        public readonly string VersionText,Name;
        public readonly int Size;
        public readonly Version Number;
        public Package(Map catalog){
            object row,v,n;
            if(!catalog.TryGetValue("rooney",out row)||!(row is Map)||
               !((Map)row).TryGetValue("version",out v)||!(v is string)||
               !Regex.IsMatch((string)v,@"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")||
               !((Map)row).TryGetValue("size",out n)||!(n is int)||(int)n<1024||(int)n>128*1024*1024)
                throw new InvalidDataException();
            VersionText=(string)v;
            Number=new Version(VersionText+".0");
            Name="RooneyProxy-Setup-"+VersionText;
            Size=(int)n;
        }
        public void Verify(string file){
            if(new FileInfo(file).Length!=Size)throw new InvalidDataException();
            var assembly=AssemblyName.GetAssemblyName(file);
            if(assembly.Name!=Name||assembly.Version!=Number)throw new InvalidDataException();
        }
    }

    async Task<Package> QueryUpdate(string origin){
        Package pkg=null;
        try{pkg=new Package(await PortalRead(origin,null,"client-version"));}
        catch(PortalStatus ex){
            if(ex.Code!=404||site!=origin||account==null)throw;
        }
        if(pkg==null){
            // Compatibility with a portal still running the previous release.
            var session=await Cookie(origin);
            pkg=new Package(await PortalRead(origin,session,"downloads"));
        }
        return pkg.Number>Assembly.GetExecutingAssembly().GetName().Version?pkg:null;
    }

    async void CheckOnce(string origin){
        try{
            var pkg=await QueryUpdate(origin);
            if(pkg!=null&&!IsDisposed&&!busy&&(site??Sites[0])==origin)
                Report("发现新版本 "+pkg.VersionText+"，请到设置中点击「检查更新」下载。");
        }catch{} // Background failures must not interrupt a session.
    }

    // Preserve Windows Internet-zone handling when saving an executable from HTTPS.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,
                                            uint creation,uint flags,IntPtr template);
    sealed class ZoneMarkException:IOException {
        public ZoneMarkException():base("所选磁盘无法保存 Windows 下载来源标记，请选择本地 NTFS 目录后重试。"){}
    }
    static void SaveInstaller(Package pkg,byte[] data,string path){
        if(data.Length!=pkg.Size)throw new InvalidDataException();
        var tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid()+".part");
        try{
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))f.Write(data,0,data.Length);
            pkg.Verify(tmp);
            using(var h=CreateFile(tmp+":Zone.Identifier",0x40000000,0,IntPtr.Zero,2,0,IntPtr.Zero)){
                if(h.IsInvalid){
                    int error=Marshal.GetLastWin32Error();
                    string format="";
                    try{format=new DriveInfo(Path.GetPathRoot(path)).DriveFormat;}catch(IOException){}catch(ArgumentException){}
                    if(error==1||error==50||format=="FAT"||format=="FAT32"||format=="exFAT")throw new ZoneMarkException();
                    throw new IOException("Windows 下载来源标记写入失败，错误码 "+error);
                }
                using(var f=new FileStream(h,FileAccess.Write)){
                    var zone=System.Text.Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                    f.Write(zone,0,zone.Length);
                }
            }
            File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }

    async Task<string> DownloadUpdate(){
        var origin=site??Sites[0];
        try{
            Report("正在检查网站上的客户端版本…");
            var pkg=await QueryUpdate(origin);
            if(pkg==null)return "网站暂无更新版本。";
            if(site!=origin||account==null)return "发现新版本 "+pkg.VersionText+"，请登录后下载。";
            string path;
            using(var dialog=new SaveFileDialog{Title="下载新版本 "+pkg.VersionText,FileName=pkg.Name+".exe",
                Filter="Windows 安装程序 (*.exe)|*.exe",DefaultExt="exe",RestoreDirectory=true,OverwritePrompt=false}){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return "已取消下载。";
                path=dialog.FileName;
            }
            if(File.Exists(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                return "请选择未使用的 .exe 文件名，避免覆盖已有文件。";
            var session=await Cookie(origin);
            Report("正在从网站下载 "+pkg.VersionText+"…");
            await Task.Run(()=>{
                var data=Engine.Get(origin+"/api/downloads/rooney",pkg.Size,false,CookieName+"="+session);
                SaveInstaller(pkg,data,path);
            });
            if(IsDisposed)return "";
            if(Engine.Active||new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                return "已下载到 "+path+"。请从托盘退出后，以普通用户运行安装包。";
            if(MessageBox.Show(this,"已下载 "+pkg.VersionText+"，现在退出并打开安装程序？","软件更新",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes){
                pkg.Verify(path);
                Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
                quitting=true;Close();
            }
            return "安装包已保存到 "+path;
        }catch(ZoneMarkException ex){return ex.Message;}
        catch(SignedOut){return "登录已过期，请重新登录后更新。";}
        catch(PortalStatus ex){return "网站更新请求失败 · "+Issue(ex);}
        catch(AggregateException ex){return "版本查询失败 · "+Issue(ex);}
        catch(WebException ex){
            using(var r=ex.Response as HttpWebResponse){
                if(r!=null&&r.StatusCode==HttpStatusCode.Unauthorized)return "登录已过期，请重新登录后更新。";
                return "网站更新请求失败 · "+(r==null?ex.Status.ToString():"HTTP "+(int)r.StatusCode);
            }
        }catch(BadImageFormatException){return "下载内容不是有效的客户端安装包。";}
        catch(InvalidDataException){return "网站安装包信息不一致，请稍后重新检查。";}
        catch(IOException){return "保存失败，请选择可写的本地 NTFS 目录和新文件名。";}
    }
}
