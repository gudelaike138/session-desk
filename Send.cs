using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace SessionDesk {
    static class Send {
        static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string AgExe=Path.Combine(Local,@"agy\bin\agy.exe");
        public static string Check(Session s){
            if(s.Parked)return "草稿保留中，请先核对原会话";
            if(!U.IdOK(s.Id))return "会话编号无效";
            if(s.Provider==Source.AgDesktop)return "反重力桌面会话仅支持查看与复制";
            if(s.IsActive)return "任务仍在进行，请在原应用中处理";
            if(s.Provider==Source.Codex)return "请使用 Codex 官方接口";
            if(!File.Exists(AgExe))return "未找到反重力命令行";
            if(string.IsNullOrEmpty(s.Cwd)||s.Cwd.Length<3||s.Cwd[1]!=':'||s.Cwd[2]!='\\'||!Directory.Exists(s.Cwd))
                return "原工作目录不可用";
            return "";
        }
        public static void Open(Session s) {
            if(s.Provider!=Source.Codex||!U.IdOK(s.Id)) throw new InvalidOperationException("不支持此会话");
            Process.Start(new ProcessStartInfo("codex://threads/"+s.Id){UseShellExecute=true});
        }
        public static string Run(Session target, string text,Prefs prefs){
            if(string.IsNullOrWhiteSpace(text)||text.Length>12000)throw new InvalidOperationException("请输入 1 至 12000 个字符");
            var options=prefs.Copy();
            options.Minutes=1440;options.Hidden.Clear();
            var snap=new Snapshot();new GravitySource().Scan(options,snap);
            var s=snap.Items.FirstOrDefault(x=>x.Provider==target.Provider&&x.Id==target.Id);
            if(s==null||s.Revision!=target.Revision||s.Updated!=target.Updated||s.Cwd!=target.Cwd||s.Status!=target.Status)
                throw new InvalidOperationException("会话有更新，请核对目标后再发送");
            string reason=Check(s);
            if(reason!="") throw new InvalidOperationException(reason);

            // Text is transferred only via stdin, never interpolated into arguments.
            var info=new ProcessStartInfo{
                FileName=AgExe,
                Arguments="--sandbox --disable-slash-commands --conversation "+s.Id+" --input-format stream-json --output-format stream-json --print \"\"",
                WorkingDirectory=s.Cwd,CreateNoWindow=true,UseShellExecute=false,
                RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true,
                StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)
            };
            string input=U.Json().Serialize(new {@event="user",message=new {content=text}})+"\n";
            bool matched=false,ok=false;
            using(var p=new Process{StartInfo=info}){
                p.ErrorDataReceived+=delegate{};
                if(!p.Start())throw new IOException("无法启动会话引擎");
                p.BeginErrorReadLine();
                byte[] buf=new UTF8Encoding(false).GetBytes(input);
                p.StandardInput.BaseStream.Write(buf,0,buf.Length);
                p.StandardInput.BaseStream.Close();
                string line;
                while((line=p.StandardOutput.ReadLine())!=null){

                    var j=U.Parse(line);
                    if(U.Val(j,"event")=="result"){
                        object raw;
                        if(j.TryGetValue("result",out raw)){
                            var r=raw as Map;
                            matched=U.Val(r,"conversation_id")==s.Id;
                            ok=U.Val(r,"status")=="SUCCESS";
                        }
                    }
                }
                p.WaitForExit();
                if(!ok||!matched||p.ExitCode!=0)throw new IOException("未确认本轮完成，请先检查原对话，避免重复发送");
            }
            return "已收到原会话的回复";
        }
    }
}
