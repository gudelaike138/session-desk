using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace SessionDesk {
    interface ISessionSource {
        void Scan(Prefs prefs,Snapshot snapshot);
        List<Message> Read(Session s);
    }
    sealed class Monitor {
        public readonly CodexLink codex;
        readonly GravitySource gravity;
        public Monitor(string fixtureRoot=null){
            codex=new CodexLink();gravity=new GravitySource(fixtureRoot);
        }
        public Snapshot Scan(Prefs prefs) {
            var snap=new Snapshot();
            try {codex.Scan(prefs,snap);} catch(Exception e){snap.Alerts.Add("Codex 暂时不可用 · "+e.Message);}
            if(prefs.Antigravity) gravity.Scan(prefs,snap);
            return snap;
        }
        public List<Message> Read(Session s){return s.Provider==Source.Codex?codex.Read(s):gravity.Read(s);}
    }

    // Only decode the public-facing text fields of user and assistant steps.
    // Unrecognized payloads are ignored, never exposed as raw data.
    static class ProtoText {
        static long Number(byte[] data,ref int at) {
            long val=0;
            for(int shift=0;shift<63&&at<data.Length;shift+=7){
                int b=data[at++];val|=(long)(b&127)<<shift;
                if(b<128)return val;
            }
            throw new InvalidDataException();
        }
        static byte[] Field(byte[] b,int field){
            int i=0;
            while(b!=null && i<b.Length){
                long tag=Number(b,ref i);
                if(tag<8)return null;
                switch(tag&7) {
                    case 0:Number(b,ref i);break;
                    case 1:i+=8;break;
                    case 5:i+=4;break;
                    case 2:
                        long n=Number(b,ref i);
                        if(n<0||n>b.Length-i)return null;
                        if((tag>>3)==field){
                            byte[] slice=new byte[(int)n];Buffer.BlockCopy(b,i,slice,0,(int)n);return slice;
                        }
                        i+=(int)n;break;
                    default:return null;
                }
            }
            return null;
        }
        public static Message Decode(int kind,byte[] payload){
            if(kind!=14&&kind!=15)return null;
            try {
                bool user=kind==14;
                var item=Field(payload,user?19:20);
                var b=user?Field(item,2):Field(item,8)??Field(item,1);
                if(b==null||b.Length==0)return null;
                var text=U.Clean(new UTF8Encoding(false,true).GetString(b));
                if(text.Length==0||text.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t')) return null;
                long when=0;
                var date=Field(Field(payload,5),1);
                if(date!=null && date.Length>1 && date[0]==8){
                    int at=1;var secs=Number(date,ref at);if(secs>1451606400&&secs<U.Now+86400)when=secs;
                }
                return new Message(user,text,when);
            }catch{return null;}
        }
    }
    sealed class GravitySource : ISessionSource {
        readonly string fixture;
        public GravitySource(string basePath=null){fixture=basePath;}
        string Base(bool cli){return fixture==null?U.Ag(cli):Path.Combine(fixture,cli?"antigravity-cli":"antigravity");}
        string FileOf(Session s){return Path.Combine(Base(s.Provider==Source.AgCli),"conversations",s.Id+".db");}
        public List<Message> Read(Session s){return ReadSteps(s,false);}
        List<Message> ReadSteps(Session s,bool tail) {
            var rows=new List<Message>();
            var path=FileOf(s);
            if(!File.Exists(path))return rows;
            using(var db=new ReadDb(path)){
                db.Steps("SELECT step_type,step_payload FROM steps WHERE step_type IN (14,15) AND step_format=0 ORDER BY idx "+(tail?"DESC LIMIT 10":"ASC"),delegate(int kind,byte[] blob){
                    var m=ProtoText.Decode(kind,blob);
                    if(m!=null)rows.Add(m);
                });
            }
            if(tail)rows.Reverse();
            return rows;
        }
        public void Scan(Prefs prefs,Snapshot snap){
            var seen=new HashSet<string>();
            long now=U.Now;
            foreach(bool cli in new[]{true,false}) {
                string db=Path.Combine(Base(cli),"conversation_summaries.db");
                if(!File.Exists(db))continue;
                try {
                    using(var summary=new ReadDb(db)){
                        var all=summary.Rows(@"SELECT conversation_id,title,preview,last_modified_time,workspace_uris,status,
                            not_fully_idle,killed,source,step_count,last_user_input_time
                            FROM conversation_summaries WHERE nesting_depth=0 AND coalesce(parent_conversation_id,'')=''
                            ORDER BY last_modified_time DESC");
                        foreach(var r in all){
                            if(!U.IdOK(r[0]) || seen.Contains(r[0]))continue;
                            if(!cli&&r[8].EndsWith("_CLI"))continue;
                            seen.Add(r[0]);
                            if(cli&&!prefs.IncludeCLI)continue;
                            if(!prefs.ShowHelpers&&r[4].IndexOf("/mcp-agents-",StringComparison.OrdinalIgnoreCase)>=0)continue;
                            DateTimeOffset dt;
                            if(!DateTimeOffset.TryParse(r[3],CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out dt))continue;
                            long u=dt.ToUnixTimeSeconds();
                            var s=new Session{Id=r[0],Name=U.Line(r[1],100),Provider=cli?Source.AgCli:Source.AgDesktop,Updated=u,
                                Revision=r[9]+"/"+r[3]+"/"+r[5],IsCli=cli};
                            if(DateTimeOffset.TryParse(r[10],CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out dt)&&dt.Year>2000)
                                s.Started=dt.ToUnixTimeSeconds();
                            try{
                                var paths=U.Json().Deserialize<string[]>(r[4]);
                                if(paths!=null&&paths.Length>0){
                                    var uri=new Uri(paths[0]); if(uri.IsFile&&!uri.IsUnc)s.Cwd=uri.LocalPath;
                                }
                            } catch {}
                            string status=r[5].ToUpperInvariant();
                            if(r[7]=="1"||status.Contains("FAILED")||status.Contains("ERROR")){
                                s.Status=Stage.Problem;s.Reason=r[7]=="1"?"会话已中断":"任务出现错误";
                            }else if(status.Contains("WAITING")||status.Contains("APPROVAL")){
                                s.Status=Stage.Waiting;s.Reason="请在原应用处理请求";
                            }else if(status.Contains("RUNNING")||status.Contains("PENDING")||r[6]=="1"){
                                if(u<now-86400) continue;
                                s.Status=Stage.Running;s.Activity="处理任务";
                            }else if(status.EndsWith("_IDLE")&&U.Num(r[9])>0){
                                s.Status=Stage.Done;s.Ended=u;
                            }else continue;
                            if(!U.Visible(s,prefs,now))continue;
                            List<Message> msgs;
                            try{msgs=ReadSteps(s,true);}
                            catch(IOException){snap.Alerts.Add("反重力有一条会话暂时无法读取");continue;}
                            var last=msgs.LastOrDefault();
                            if(s.Status==Stage.Done && (last==null || last.User)) continue;
                            if(s.Name=="")s.Name=U.Line(r[2],90);
                            if(s.Name=="")s.Name=cli?"反重力命令行":"反重力对话";
                            s.Preview=last==null?U.Line(r[2]):U.Line(last.Text);
                            snap.Items.Add(s);
                        }
                        snap.Ag=true;
                    }
                }catch(Exception ex){snap.Alerts.Add((cli?"反重力 CLI":"反重力")+" · "+ex.Message);}
            }
        }
    }
}
