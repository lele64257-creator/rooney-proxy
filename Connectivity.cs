using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

static class Connectivity {
    // Public fixed test URLs only. Never pass node credentials or subscription URLs to a child process.
    static readonly string[] Endpoints={"https://www.gstatic.com/generate_204","https://cp.cloudflare.com/generate_204"};
    public static bool Ready(int port){
        try{
            using(var tcp=new TcpClient()){
                var pending=tcp.BeginConnect(IPAddress.Loopback,port,null,null);
                using(var wait=pending.AsyncWaitHandle){if(!wait.WaitOne(400))return false;}
                tcp.EndConnect(pending);
                using(var stream=tcp.GetStream()){
                    stream.ReadTimeout=400;stream.WriteTimeout=400;
                    stream.Write(new byte[]{5,1,0},0,3);
                    var reply=new byte[2];int read=0,count;
                    while(read<2&&(count=stream.Read(reply,read,2-read))>0)read+=count;
                    return read==2&&reply[0]==5&&reply[1]==0;
                }
            }
        }catch(SocketException){return false;}catch(IOException){return false;}
    }
    static string Curl(string executable,int port,string endpoint){
        var start=new ProcessStartInfo(executable,
            "-q --silent --show-error --http1.1 --noproxy \"\" --proxy http://127.0.0.1:"+port+
            " --proto =https --connect-timeout 5 --max-time 10 --max-filesize 16384 --output NUL --write-out %{http_code} "+endpoint){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        using(var process=Process.Start(start)){
            if(process==null)return "探测程序未启动";
            var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
            try{
                if(!process.WaitForExit(12000)){process.Kill();process.WaitForExit(1500);return "探测超时";}
                if(!Task.WaitAll(new Task[]{output,error},1500))return "探测输出超时";
                if(process.ExitCode==0&&output.Result.Trim()=="204")return null;
                // Curl's stderr can contain addresses. Keep only the numeric result in diagnostics.
                return "curl="+process.ExitCode+", HTTP="+(output.Result.Trim().Length==3?output.Result.Trim():"未知");
            }finally{if(!process.HasExited){process.Kill();process.WaitForExit(1500);}}
        }
    }
    static string Native(int port,string endpoint){
        try{
            var q=(HttpWebRequest)WebRequest.Create(endpoint);
            q.Proxy=new WebProxy("http://127.0.0.1:"+port){BypassProxyOnLocal=false};
            q.Timeout=6000;q.ReadWriteTimeout=6000;q.AllowAutoRedirect=false;q.KeepAlive=false;
            using(var response=(HttpWebResponse)q.GetResponse())return (int)response.StatusCode==204?null:"HTTP "+(int)response.StatusCode;
        }catch(WebException error){return error.Status.ToString();}
    }
    public static string Probe(int port){
        if(port<1||port>65535)return "本地端口无效";
        using(var tcp=new TcpClient()){
            try{
                var pending=tcp.BeginConnect(IPAddress.Loopback,port,null,null);
                using(var wait=pending.AsyncWaitHandle){if(!wait.WaitOne(2000))return "本地代理端口连接超时";}
                tcp.EndConnect(pending);
            }catch(SocketException){return "本地代理端口没有正常监听";}
        }
        string last="";
        var curl=Path.Combine(Environment.SystemDirectory,"curl.exe");
        bool available=File.Exists(curl);
        foreach(var endpoint in Endpoints){
            string curlError="curl 不可用";
            if(available){
                try{curlError=Curl(curl,port,endpoint);}
                catch(Exception ex){curlError="curl "+ex.GetType().Name;}
                if(curlError==null){Engine.Note("probe","curl HTTPS proxy passed");return null;}
            }
            var nativeError=Native(port,endpoint);
            if(nativeError==null){Engine.Note("probe","native HTTPS proxy passed");return null;}
            last=curlError+"；.NET="+nativeError;
        }
        Engine.Note("probe",last);
        return last;
    }
}
