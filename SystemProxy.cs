using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Microsoft.Win32;

static class SystemProxy {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    const string Saved="system-proxy";
    static readonly object gate=new object();
    static Process guard;
    static readonly string[] Names={"ProxyEnable","ProxyServer","ProxyOverride","AutoConfigURL","AutoDetect"};
    const string LegacyBypass="<local>;localhost;127.*;[::1]";
    const string Bypass=LegacyBypass+";10.*;192.168.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;*.local";
    public sealed class Value {public bool present;public int kind;public object data;}
    public sealed class Snapshot {public string bypass;public int owner;public long started;public int port;public Dictionary<string,Value> values;}
    [DllImport("wininet.dll",SetLastError=true)]static extern bool InternetSetOption(IntPtr h,int option,IntPtr buffer,int length);
    static string Endpoint(int port){return "http=127.0.0.1:"+port+";https=127.0.0.1:"+port;}
    static void Notify(){InternetSetOption(IntPtr.Zero,39,IntPtr.Zero,0);InternetSetOption(IntPtr.Zero,37,IntPtr.Zero,0);}
    static Snapshot Load(){var raw=Engine.Load(Saved);return String.IsNullOrEmpty(raw)?null:new JavaScriptSerializer().Deserialize<Snapshot>(raw);}
    static bool Owns(RegistryKey key,Snapshot saved){
        return saved!=null && Convert.ToInt32(key.GetValue("ProxyEnable",0))==1
            && Object.Equals(key.GetValue("ProxyServer"),Endpoint(saved.port))
            && Object.Equals(key.GetValue("ProxyOverride"),saved.bypass??LegacyBypass)
            && key.GetValue("AutoConfigURL")==null && Convert.ToInt32(key.GetValue("AutoDetect",0))==0;
    }
    public static bool Enabled {
        get{lock(gate){try{using(var k=Registry.CurrentUser.OpenSubKey(Key))return k!=null&&Owns(k,Load());}catch{return false;}}}
    }
    public static void Enable(int port){
        lock(gate){
            if(port<1||port>65535)throw new Engine.StartFailure("系统代理端口无效。");
            using(var key=Registry.CurrentUser.CreateSubKey(Key)){
                var old=Load();
                if(old!=null){
                    if(!Owns(key,old))throw new Engine.StartFailure("系统代理已被其他程序修改，请先关闭系统代理开关再重新开启。");
                    if(old.port==port)return;
                    Restore();
                }
                var snapshot=new Snapshot{bypass=Bypass,owner=Process.GetCurrentProcess().Id,started=Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,port=port,values=new Dictionary<string,Value>()};
                foreach(var name in Names){
                    var value=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var kind=value==null?RegistryValueKind.String:key.GetValueKind(name);
                    if(value!=null&&kind!=RegistryValueKind.String&&kind!=RegistryValueKind.ExpandString&&kind!=RegistryValueKind.DWord)
                        throw new Engine.StartFailure("现有系统代理设置格式不兼容，未覆盖。");
                    snapshot.values[name]=new Value{present=value!=null,kind=(int)kind,data=value};
                }
                Engine.Save(Saved,Engine.Json(snapshot));
                try{
                    key.SetValue("ProxyServer",Endpoint(port),RegistryValueKind.String);
                    key.SetValue("ProxyOverride",Bypass,RegistryValueKind.String);
                    key.DeleteValue("AutoConfigURL",false);key.SetValue("AutoDetect",0,RegistryValueKind.DWord);
                    key.SetValue("ProxyEnable",1,RegistryValueKind.DWord);Notify();StartGuard(snapshot);
                }catch{RestoreValues(key,snapshot);Engine.Save(Saved,"");Notify();throw;}
            }
        }
    }
    static void StartGuard(Snapshot saved){
        if(guard!=null&&!guard.HasExited)return;
        guard=Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,
            "--proxy-guard "+saved.owner+" "+saved.started){UseShellExecute=false,CreateNoWindow=true});
        if(guard==null)throw new IOException("Unable to start proxy recovery guard");
    }
    public static bool GuardMode(string[] args){
        if(args.Length==0||args[0]!="--proxy-guard")return false;
        int pid;long started;
        if(args.Length!=3||!Int32.TryParse(args[1],out pid)||!Int64.TryParse(args[2],out started)||pid<=0)return true;
        try{
            using(var parent=Process.GetProcessById(pid)){
                if(parent.StartTime.ToUniversalTime().Ticks!=started||!String.Equals(parent.MainModule.FileName,
                    System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase))return true;
                parent.WaitForExit();
            }
        }catch(ArgumentException){}catch{return true;}
        try{
            lock(gate){var saved=Load();if(saved!=null&&saved.owner==pid&&saved.started==started)Restore();}
        }catch{}
        return true;
    }
    static void RestoreValues(RegistryKey key,Snapshot saved){
        foreach(var name in Names){
            var value=saved.values[name];
            if(value.present)key.SetValue(name,(RegistryValueKind)value.kind==RegistryValueKind.DWord?(object)Convert.ToInt32(value.data):value.data,(RegistryValueKind)value.kind);
            else key.DeleteValue(name,false);
        }
    }
    public static void Restore(){
        lock(gate){
            var saved=Load();if(saved==null)return;
            using(var key=Registry.CurrentUser.CreateSubKey(Key)){
                // Another application may have taken ownership. Its settings must survive.
                if(Owns(key,saved)){RestoreValues(key,saved);Notify();}
            }
            Engine.Save(Saved,"");
        }
    }
}
