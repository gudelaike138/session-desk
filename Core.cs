using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using ObjectMap = System.Collections.Generic.Dictionary<string,object>;

namespace SessionDesk {
    // Windows' built-in SQLite library. Connections always use SQLITE_OPEN_READONLY.
    internal sealed class ReadDb : IDisposable {
        private IntPtr db;
        const string Lib = "winsqlite3.dll";
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] name,out IntPtr p,int flags,IntPtr vfs);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr p,int ms);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close_v2(IntPtr p);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare16_v2(IntPtr p,[MarshalAs(UnmanagedType.LPWStr)]string sql,int n,out IntPtr stmt,IntPtr tail);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_bind_text16(IntPtr stmt,int i,[MarshalAs(UnmanagedType.LPWStr)] string value,int n,IntPtr f);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_column_count(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_blob(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_column_bytes(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg16(IntPtr p);
        public ReadDb(string path) {
            if(!File.Exists(path)) throw new FileNotFoundException("找不到 " + Path.GetFileName(path));
            if(sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,1,IntPtr.Zero)!=0) {
                Dispose(); throw new IOException("无法读取 "+Path.GetFileName(path));
            }
            sqlite3_busy_timeout(db,340);
        }
        void Check(int code) {
            if (code!=0) throw new IOException("SQLite "+code+" · "+Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
        }
        public List<string[]> Rows(string sql,params string[] args) {
            var rows=new List<string[]>();
            Query(sql,args,delegate(IntPtr s){
                var r=new string[sqlite3_column_count(s)];
                for(int i=0;i<r.Length;i++) r[i]=Marshal.PtrToStringUni(sqlite3_column_text16(s,i))??"";
                rows.Add(r);
            });
            return rows;
        }
        public void Steps(string sql,Action<int,byte[]> fn) {
            Query(sql,new string[0],delegate(IntPtr s){
                var len=sqlite3_column_bytes(s,1);
                if(len<1 || len>8*1024*1024) return;
                var b=new byte[len];
                Marshal.Copy(sqlite3_column_blob(s,1),b,0,len);
                fn(int.Parse(Marshal.PtrToStringUni(sqlite3_column_text16(s,0))),b);
            });
        }
        void Query(string sql,string[] args,Action<IntPtr> fn) {
            IntPtr stmt;
            Check(sqlite3_prepare16_v2(db,sql,-1,out stmt,IntPtr.Zero));
            try {
                for(int i=0;i<args.Length;i++) Check(sqlite3_bind_text16(stmt,i+1,args[i],-1,new IntPtr(-1)));
                int rc;
                while((rc=sqlite3_step(stmt))==100) fn(stmt);
                if(rc!=101) Check(rc);
            } finally { sqlite3_finalize(stmt); }
        }
        public void Dispose(){if(db!=IntPtr.Zero){sqlite3_close_v2(db); db=IntPtr.Zero;}}
    }

    enum Stage { Running, Waiting, Problem, Done }
    enum Source { Codex, AgDesktop, AgCli }
    sealed class Message {
        public string Text;
        public bool User;
        public long When;
        public bool Interim, Question;
        public Message(bool user,string text,long when=0,bool interim=false,bool question=false) {
            User=user;Text=text;When=when;Interim=interim;Question=question;
        }
    }
    sealed class Session {
        public string Alias="";
        public string Display {get{return string.IsNullOrWhiteSpace(Alias)?Name:Alias;}}
        public string Id, Name, Cwd, Model="", Preview="", Activity="", Reason="", Revision="", Turn="";
        public Source Provider;
        public Stage Status;
        public long Updated, Started, Ended;
        public bool Busy, IsCli, Parked, Owned, Uncertain, Inferred, IsNew, Approval, Pending, Startup;
        public int Queued;
        public string QueueNote="", Live="", Sandbox="", Flags="";
        public string OwnerLabel {get{return Owned?"会话台":IsCli?"命令行":"桌面端";}}
        public string Label {get{return Provider==Source.Codex ? (Owned?"Codex · 本台":IsCli?"Codex CLI":"Codex") : (Provider==Source.AgCli?"反重力 CLI":"反重力");}}
        public string Key {get{return (Provider==Source.Codex?"c":"a")+Id;}}
        public string StatusText {get{return IsNew?"新任务":Approval?"待审批":Status==Stage.Waiting?"待回复":Status==Stage.Problem?"需关注":Status==Stage.Running?(Startup?"已排队":Inferred?"运行中*":"运行中"):"已完成";}}
        public bool IsActive {get{return Status==Stage.Waiting || Status==Stage.Running;}}
        public string Summary {get{return !string.IsNullOrEmpty(Reason)?Reason:(!string.IsNullOrEmpty(Preview)?Preview:Activity);}}
        public string Signature {get{return Key+"|"+Revision+"|"+Status+"|"+Updated+"|"+Busy+"|"+Owned+"|"+Queued+"|"+Model+"|"+Name;}}
        public Session Copy(){return (Session)MemberwiseClone();}
    }
    sealed class Snapshot {
        public readonly List<Session> Items=new List<Session>();
        public readonly List<string> Alerts=new List<string>();
        public bool Codex, Ag;
    }
    public sealed class Prefs {
        public int Minutes=15;
        public bool Antigravity=true, IncludeCLI=true, ShowHelpers=false, Topmost=false, Beep=false;
        public double Width=1190, Height=800;
        public string LastProject="";
        public Dictionary<string,string> Aliases=new Dictionary<string,string>();
        public Dictionary<string,long> Hidden=new Dictionary<string,long>();
        public static string Folder {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SessionDesk");}}
        public static string FileName {get{return Path.Combine(Folder,"preferences-v2.json");}}
        public static Prefs Load() {
            try {
                bool migrate=!File.Exists(FileName);
                var p=U.Json().Deserialize<Prefs>(File.ReadAllText(migrate?Path.Combine(Folder,"preferences.json"):FileName));
                if(migrate){p.Width=1190;p.Height=800;}
                if(p.Aliases==null)p.Aliases=new Dictionary<string,string>();
                if(p.Hidden==null) p.Hidden=new Dictionary<string,long>();
                if(!new[]{0,5,15,30,60,180,1440}.Contains(p.Minutes)) p.Minutes=15;
                return p;
            } catch {return new Prefs();}
        }
        public Prefs Copy(){
            var p=(Prefs)MemberwiseClone();
            p.Aliases=new Dictionary<string,string>(Aliases);
            p.Hidden=new Dictionary<string,long>(Hidden);
            return p;
        }
        public bool Save(){
            try {
                Directory.CreateDirectory(Folder);
                string temp=FileName+".new";
                File.WriteAllText(temp,U.Json().Serialize(this),new UTF8Encoding(false));
                if(File.Exists(FileName)) File.Replace(temp,FileName,null);else File.Move(temp,FileName);
                return true;
            } catch {return false;}
        }
    }
    static class U {
        public static readonly string Home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string Ag(bool cli){return Path.Combine(Home,".gemini",cli?"antigravity-cli":"antigravity");}
        public static long Now {get{return DateTimeOffset.UtcNow.ToUnixTimeSeconds();}}
        public static long Num(string v){long n;return long.TryParse(v,out n)?n:0;}
        public static string Stamp(long t){return t==0?"":DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime.ToString("HH:mm");}
        public static string Relative(long t){
            long dt=Math.Max(0,Now-t);
            if(t<=0) return "";
            if(dt<60) return "刚刚";
            if(dt<3600)return (dt/60)+" 分钟前";
            if(dt<86400)return (dt/3600)+" 小时前";
            return (dt/86400)+" 天前";
        }
        public static string Duration(long n){
            n=Math.Max(0,n);
            return n>=3600?n/3600+" 小时 "+n%3600/60+" 分钟":n>=60?n/60+" 分钟":n+" 秒";
        }
        public static string Cut(string s,int cap) {
            s=s??"";
            if(s.Length<=cap)return s;
            return s.Substring(0,char.IsHighSurrogate(s[cap-1])?cap-1:cap).TrimEnd()+"…";
        }
        public static string Line(string s,int cap=200) {
            string q=Regex.Replace(Cut(s,cap*4),@"\s+"," ").Replace("**","").Replace("\x60","").Trim(' ','#');
            return Cut(q,cap);
        }
        public static string Clean(string s){
            s=Regex.Replace(s??"",@"<oai-mem-citation>[\s\S]*?(?:</oai-mem-citation>|$)","").Trim();
            return s.Replace("\0","").Replace("\r\n","\n");
        }
        public static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=67108864,RecursionLimit=80};}
        public static ObjectMap Parse(string s){
            try{return Json().DeserializeObject(s) as ObjectMap??new ObjectMap();}catch{return new ObjectMap();}
        }
        public static ObjectMap Obj(ObjectMap j,string k){
            object v;return j!=null&&j.TryGetValue(k,out v)?v as ObjectMap:null;
        }
        public static bool Yes(ObjectMap j,string k){return string.Equals(Val(j,k),"true",StringComparison.OrdinalIgnoreCase);}
        public static IEnumerable<ObjectMap> Rows(ObjectMap j,string k="data"){return ArrayOf(j,k).OfType<ObjectMap>();}
        public static string Val(ObjectMap j,string k){
            object v;return j!=null&&j.TryGetValue(k,out v)&&v!=null?v.ToString():"";
        }
        public static IEnumerable<object> ArrayOf(ObjectMap j,string k){
            object v;
            return j!=null&&j.TryGetValue(k,out v)&&v is object[]?(object[])v:new object[0];
        }
        public static bool IdOK(string id){Guid g;return Guid.TryParseExact(id,"D",out g)&&id.Length==36;}
        public static string FolderName(string path){try{return Path.GetFileName(path.TrimEnd('\\','/'));}catch{return "";}}
        public static bool Recent(Session s,Prefs p,long now){
            if(s.IsActive||s.Queued>0||s.IsNew) return true;
            if(s.Status==Stage.Problem)return s.Updated>=now-Math.Max(1800,p.Minutes*60);
            return p.Minutes>0&&s.Updated>=now-p.Minutes*60;
        }
        public static bool Visible(Session s,Prefs p,long now) {
            long hidden;
            return Recent(s,p,now)&&(!p.Hidden.TryGetValue(s.Key,out hidden)||s.Updated>hidden);
        }
    }
}
