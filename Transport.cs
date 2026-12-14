using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using Microsoft.Win32;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace SessionDesk {
    // One authenticated, local, non-listening process. The CLI handles its own sign-in.
    internal sealed class RpcFailure:IOException {
        public readonly int Code;
        public RpcFailure(int code,string msg):base(msg){Code=code;}
    }
    internal sealed class Transport : IDisposable {
        readonly Process child;
        readonly object writing=new object();
        readonly ConcurrentDictionary<int,TaskCompletionSource<Map>> pending=new ConcurrentDictionary<int,TaskCompletionSource<Map>>();
        readonly Action<Map> events;
        StreamWriter writer;
        int id;
        volatile bool closed;
        public bool Alive {get{try{return !closed&&!child.HasExited;} catch{return false;}}}
        public static string FindBinary() {
            string programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string apps=programs+@"\WindowsApps\OpenAI.Codex_";
            foreach(var p in Process.GetProcessesByName("codex")){
                using(p)try{
                    string f=p.MainModule.FileName;
                    if(f.StartsWith(apps,StringComparison.OrdinalIgnoreCase)
                        && f.EndsWith(@"\app\resources\codex.exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(f))return f;
                }catch{}
            }
            // Discover the installed package without elevating or changing machine settings.
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")){
                    if(key!=null)foreach(string sub in key.GetSubKeyNames().Where(k=>k.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)).OrderByDescending(k=>k)){
                        var f=Path.Combine(programs,"WindowsApps",sub,@"app\resources\codex.exe");
                        if(File.Exists(f))return f;
                    }
                }
            }catch{}
            throw new IOException("未找到 Codex 桌面端的引擎。请先打开 Codex，再点刷新。");
        }
        // When launched by another Codex task, start as a standalone client, just as
        // when double-clicked in Explorer. Do not inherit that task's runtime, tool
        // pipe or identity. Preserve user/machine settings and CODEX_HOME.
        internal static void Standalone(ProcessStartInfo info) {
            if(string.IsNullOrEmpty(info.EnvironmentVariables["CODEX_THREAD_ID"])&&
               string.IsNullOrEmpty(info.EnvironmentVariables["CODEX_APP_TOOLS_PIPE_PATH"]))return;
            foreach(var key in new[]{"CODEX_APP_RUNTIME_CLI_PATH","CODEX_APP_TOOLS_PIPE_PATH","CODEX_APPLY_PATCH_PRESERVE_LINE_ENDINGS",
                "CODEX_CI","CODEX_INTERNAL_ORIGINATOR_OVERRIDE","CODEX_MCP_NODE_PATH","CODEX_MCP_PARENT_BINDING","CODEX_MCP_PARENT_PID",
                "CODEX_PERMISSION_PROFILE","CODEX_SAGE_BACKFILL_TRACKER_TAB_REUSE","CODEX_SESSION_ID","CODEX_SHELL",
                "CODEX_TASK_WORKSPACE_VERIFYING_IDENTITY","CODEX_TECTONIC_PATH","CODEX_THREAD_ID","CODEX_TOOL_CALL_ID",
                "CODEX_VERSION","CODEX_WINDOWS_REGISTERED_CORE","CODEX_WINDOWS_SANDBOX_PACKAGE_FAMILY"}){
                string original=Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.User)
                    ??Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.Machine);
                if(original==null)info.EnvironmentVariables.Remove(key);
                else info.EnvironmentVariables[key]=original;
            }
        }
        public string SandboxStatus{get;private set;}
        public Transport(Action<Map> onEvent) {
            events=onEvent;
            var info=new ProcessStartInfo{FileName=FindBinary(),Arguments="app-server --stdio",WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)};
            Standalone(info);
            child=new Process{StartInfo=info};
            child.ErrorDataReceived+=delegate{};
            if(!child.Start())throw new IOException("Codex 引擎启动失败");
            try{
                child.BeginErrorReadLine();
                writer=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true,NewLine="\n"};
                new Thread(Receive){Name="SessionDesk.LocalTransport",IsBackground=true}.Start();
                Call("initialize",new{clientInfo=new{name="session_desk",title="会话台",version="2.0.0"},
                    capabilities=new{experimentalApi=true,requestAttestation=false}},22000);
                Write(new{method="initialized",@params=new{}});
                try{SandboxStatus=U.Val(Call("windowsSandbox/readiness",new{},5500),"status");}
                catch{SandboxStatus="unknown";}
            }catch{Dispose();throw;}
        }
        void Receive(){
            try {
                while(!closed){
                    string line=child.StandardOutput.ReadLine();if(line==null)break;
                    var data=U.Parse(line);
                    if(data.Count==0)continue;
                    if(data.ContainsKey("method")){
                        try{events(data);}catch{if(data.ContainsKey("id"))Error(data["id"],"Request unavailable");}
                        continue;
                    }
                    int rid;TaskCompletionSource<Map> waiting;
                    if(int.TryParse(U.Val(data,"id"),out rid)&&pending.TryRemove(rid,out waiting))waiting.TrySetResult(data);
                }
            }catch(IOException){}catch(ObjectDisposedException){}catch(Exception){}
            finally {
                closed=true;
                foreach(var p in pending)p.Value.TrySetResult(null);
            }
        }
        void Write(object request){
            if(closed)throw new IOException("引擎连接已关闭");
            string line=U.Json().Serialize(request);
            lock(writing){writer.WriteLine(line);}
        }
        public Map Call(string method,object args,int ms=15000) {
            int req=Interlocked.Increment(ref id);
            var slot=new TaskCompletionSource<Map>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[req]=slot;
            try{
                Write(new{id=req,method=method,@params=args});
                if(!slot.Task.Wait(ms))throw new TimeoutException("Codex 请求超时 · "+method);
                Map answer=slot.Task.Result;
                if(answer==null)throw new IOException("Codex 已断开连接，等待重新连接");
                var e=U.Obj(answer,"error");
                if(e!=null)throw new RpcFailure((int)U.Num(U.Val(e,"code")),U.Line(U.Val(e,"message"),300));
                return U.Obj(answer,"result")??new Map();
            }finally{TaskCompletionSource<Map> ignore;pending.TryRemove(req,out ignore);}
        }
        public void Answer(object req,object data){Write(new{id=req,result=data});}
        public void Error(object req,string message){Write(new{id=req,error=new{code=-32601,message=message}});}
        public void Dispose(){
            closed=true;
            try{if(writer!=null)writer.Close();}catch{}
            try{child.StandardInput.BaseStream.Close();}catch{}
            try{if(!child.WaitForExit(4500)){child.Kill();child.WaitForExit(2000);}}catch{}
            try{child.Dispose();}catch{}
        }
    }
}
