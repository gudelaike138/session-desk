using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace SessionDesk {
    // The Codex side only queries the app-server. No SQLite, locks or log files.
    sealed partial class CodexLink:ISessionSource {
        sealed class Cache {
            public string Rev="";public List<Message> Rows=new List<Message>();
            public string Cursor;
            public bool HasMore;
            public int Pages;
        }
        readonly ConcurrentDictionary<string,Cache> pages=new ConcurrentDictionary<string,Cache>();
        readonly Dictionary<string,Session> previous=new Dictionary<string,Session>();
        readonly Dictionary<string,long> checkAt=new Dictionary<string,long>();
        public static Message Decode(Map j,long when){

            string type=U.Val(j,"type"),body="";
            bool user=type=="userMessage";
            bool question=false;
            if(user) {
                foreach(var x in U.ArrayOf(j,"content").OfType<Map>()){
                    var kind=U.Val(x,"type");
                    if(kind=="text")body+=U.Val(x,"text")+"\n";
                    else if(kind=="image"||kind=="localImage")body+="[图片]\n";
                    else if(kind=="file")body+="[文件]\n";
                }
            } else if(type=="agentMessage"){
                body=U.Val(j,"text");
                foreach(var q in U.ArrayOf(j,"questions").OfType<Map>()){
                    question=true;
                    string title=U.Val(q,"title"); if(!body.Contains(title))body+="\n"+title;
                    var opts=U.ArrayOf(q,"options").OfType<string>().ToList();
                    if(opts.Count>0)body+="\n"+string.Join("  /  ",opts);
                }
            } else return null;
            body=U.Clean(body);
            if(body=="")return null;
            return new Message(user,body,when,!user&&U.Val(j,"phase")=="commentary",question);
        }

        static string ShortenPath(string cwd){
            if(cwd.StartsWith(@"\\?\")&&!cwd.StartsWith(@"\\?\UNC\"))return cwd.Substring(4);
            return cwd;
        }
        static Message MessageOf(Map entry){
            long when=U.Num(U.Val(entry,"startedAtMs"))/1000;
            var item=U.Obj(entry,"item");
            return item==null?null:Decode(item,when);
        }
        Map Page(string id,string cursor,int size,string turn=null){
            return Call("thread/items/list",new{threadId=id,turnId=turn,limit=size,sortDirection="desc",cursor=cursor,
                deferOutput=new{commandExecution=true,mcpToolCall=true}},30000);
        }
        public bool More(string id){Cache c;return pages.TryGetValue(id,out c)&&c.HasMore;}
        public List<Message> Earlier(Session s){
            Cache c;
            if(!pages.TryGetValue(s.Id,out c))return Read(s);
            lock(c){
                if(c.HasMore){
                    var batch=Collect(s.Id,c.Cursor,24,1);
                    c.Rows.InsertRange(0,batch.Rows);c.Pages+=batch.Pages;
                    c.Cursor=batch.Cursor;c.HasMore=batch.HasMore;
                }
                return c.Rows.ToList();
            }
        }
        Cache Collect(string id,string cursor,int want,int minPages){
            var c=new Cache{Cursor=cursor};
            do{
                var p=Page(id,c.Cursor,80);c.Pages++;
                foreach(var e in U.Rows(p)){var m=MessageOf(e);if(m!=null)c.Rows.Add(m);}
                var next=U.Val(p,"nextCursor");
                c.HasMore=!string.IsNullOrEmpty(next)&&next!=c.Cursor;
                c.Cursor=next;
            }while(c.HasMore&&(c.Pages<minPages||(c.Rows.Count<want&&c.Pages<6)));
            c.Rows.Reverse();
            return c;
        }
        public List<Message> Read(Session s){
            CheckId(s.Id);
            var cached=pages.GetOrAdd(s.Id,k=>new Cache());
            lock(cached){
                if(cached.Rev!=s.Revision||cached.Rows.Count==0){
                    Cache fresh=Collect(s.Id,null,30,Math.Max(1,cached.Pages));
                    cached.Cursor=fresh.Cursor;cached.HasMore=fresh.HasMore;
                    cached.Rows=fresh.Rows;cached.Pages=fresh.Pages;cached.Rev=s.Revision;
                }
                return cached.Rows.ToList();
            }
        }
        public static Session Describe(Map tr,Map turn,RunState live,long now){
            string id=U.Val(tr,"id"),name=U.Val(tr,"name");
            var src=U.Val(tr,"source");
            bool cli=(src=="cli"||src=="exec")&&U.Val(tr,"originator")!="Codex Desktop";
            if(name=="")name=U.Val(tr,"preview");
            if(live!=null&&live.Title!="")name=live.Title;
            name=U.Line(name,105);
            var s=new Session{Provider=Source.Codex,Id=id,Model=U.Val(tr,"model"),Name=name==""?"未命名对话":name,IsCli=cli,
                Cwd=ShortenPath(U.Val(tr,"cwd")),Updated=U.Num(U.Val(tr,"updatedAt")),Started=U.Num(U.Val(turn,"startedAt")),
                Ended=U.Num(U.Val(turn,"completedAt")),Turn=U.Val(turn,"id"),Owned=live!=null};
            var status=U.Val(turn,"status");
            var state=U.Obj(tr,"status");string runtime=U.Val(state,"type");
            s.Flags=FormatFlags(state);
            if(live!=null){
                s.Sandbox=live.Mode;s.Flags=live.Flags;s.Live=live.Delta;
                s.Model=live.Model;s.Updated=Math.Max(s.Updated,live.Updated);s.Cwd=live.Dir;
                if(live.Live) {
                    s.Ended=0;s.Started=live.Started;runtime="active";
                    if(live.Turn!="")s.Turn=live.Turn;
                }
                if(live.Issue!="")s.Reason=live.Issue;
                if(live.Activity!="")s.Activity=live.Activity;
            }
            if(s.Turn==""&&runtime!="active"&&live==null)return null;
            if(runtime=="active"||status=="inProgress")s.Status=Stage.Running;
            else if(status=="completed"){s.Status=Stage.Done;if(s.Ended>0)s.Updated=s.Ended;}
            else if(status=="failed"||runtime=="systemError"){
                s.Status=Stage.Problem;string reason=U.Line(U.Val(U.Obj(turn,"error"),"message"),280);
                s.Reason=reason==""?"本轮执行失败，请查看对话":reason;
            }else if(status=="interrupted"&&s.Ended==0&&live==null){
                // External, unjoined Windows turns may be projected as interrupted without a terminal timestamp.
                // This is an inference only. Never send a steer or take ownership based on it.
                s.Inferred=true;s.Uncertain=true;
                if(now-s.Updated<=420)s.Status=Stage.Running;
                else{s.Status=Stage.Problem;s.Reason="暂时没有新进展，原窗口状态待确认";}
            }else if(turn==null&&live!=null){
                s.Status=Stage.Waiting;s.Reason="已创建，等待第一条消息";
            }else{
                s.Status=Stage.Problem;s.Reason="本轮已中断";
            }
            if(s.Flags.Contains("waitingOnApproval")){s.Status=Stage.Waiting;s.Approval=true;s.Reason="等待审批";}
            if(s.Flags.Contains("waitingOnUserInput")){s.Status=Stage.Waiting;s.Reason="等待你的回答";}
            var recent=U.Rows(turn,"items").Reverse().Select(x=>Decode(x,0)).Where(x=>x!=null).ToList();
            if(recent.Count>0)s.Preview=U.Line(recent[0].Text,240);
            if(live!=null&&live.Live&&live.LastText!="")s.Preview=U.Line(live.LastText,240);
            if(s.Activity=="")s.Activity="处理任务";
            s.Revision=s.Turn+"."+s.Updated+"."+status+"."+(live==null?0:live.Changes);
            return s;
        }
        void InspectLatest(Session s,Receipt receipt){
            var rows=U.Rows(Page(s.Id,null,24,s.Turn==""?null:s.Turn)).ToList();
            bool preview=false,answered=false,activity=false;
            foreach(var row in rows){
                var item=U.Obj(row,"item");string type=U.Val(item,"type");
                string key=U.Val(item,"id");
                if(!activity&&type!="reasoning"){
                    s.Revision+="."+key;activity=true;
                    if(!s.Owned)s.Activity=Activity(type);
                }
                if(type=="userMessage"){
                    answered=true;
                    if(receipt!=null&&U.Val(item,"clientId")==receipt.Client){
                        receipt.Observed=true;receipt.Status="原会话已接收";
                    }
                }
                if(type!="agentMessage"&&type!="userMessage")continue;
                var msg=MessageOf(row);if(msg==null)continue;
                if(!preview){s.Preview=U.Line(msg.Text,240);preview=true;}
                if(msg.Question&&!answered&&s.Status==Stage.Running){
                    s.Status=Stage.Waiting;s.Reason=U.Line(msg.Text,190);
                }
            }
        }
        public Session Inspect(Map tr,long now){
            string id=U.Val(tr,"id");CheckId(id);
            var live=Get(id);var receipt=Sent(id);
            Session before;long checkedTime;
            previous.TryGetValue(id,out before);checkAt.TryGetValue(id,out checkedTime);
            if(live==null&&receipt==null&&before!=null&&!before.IsActive&&!before.Uncertain&&before.Queued==0&&
                before.Updated==U.Num(U.Val(tr,"updatedAt"))&&now-checkedTime<16)return before.Copy();
            Map turn=U.Rows(Call("thread/turns/list",new{threadId=id,limit=1,itemsView="summary"})).FirstOrDefault();
            var s=Describe(tr,turn,live,now);
            if(s==null)return null;
            if((s.IsActive||s.Preview==""||receipt!=null)&&s.Turn!="")InspectLatest(s,receipt);
            if(s.Preview==""&&before!=null&&s.Turn==before.Turn)s.Preview=before.Preview;
            var need=Need(id);
            if(need!=null){
                s.Status=Stage.Waiting;s.Pending=true;s.Approval=!need.Question;
                s.Reason=need.Question?U.Line(U.Val(U.Rows(need.Args,"questions").FirstOrDefault(),"question")):"需要你确认这项操作";
            }
            var q=ReadQueueForView(id);
            s.Queued=q.Count;
            if(q.Count>0){
                if(!s.IsActive){s.Status=Stage.Running;s.Startup=true;s.Reason="已排队，等待原会话开始处理";}
                s.QueueNote=q[0].Text;
            }
            if(receipt!=null){
                if(!receipt.Observed&&q.All(item=>item.Id!=receipt.Id)){
                    foreach(var row in U.Rows(turn,"items"))if(U.Val(row,"clientId")==receipt.Client)receipt.Observed=true;
                    receipt.Status=receipt.Observed?"原会话已接收":"已离开队列，等待原会话确认";
                }
                if(now-receipt.Time>180&&s.Queued==0){Receipt gone;receipts.TryRemove(id,out gone);}
            }
            previous[id]=s.Copy();checkAt[id]=now;
            return s;
        }
        public void Scan(Prefs prefs,Snapshot snap){
            Connect();long now=U.Now;
            var found=new HashSet<string>();
            var data=new List<Map>();string cursor=null;
            for(int i=0;i<6;i++){
                var res=Call("thread/list",new{limit=64,currentAccountOnly=true,archived=false,sortKey="updated_at",sortDirection="desc",
                    cursor=cursor,useStateDbOnly=true,sourceKinds=new[]{"vscode","cli","exec","appServer"}});
                var rows=U.Rows(res).ToList();
                foreach(var r in rows){
                    string id=U.Val(r,"id");
                    if(!U.IdOK(id)||!found.Add(id))continue;
                    if(U.Val(r,"parentThreadId")!=""||U.Val(r,"agentRole")!="")continue;
                    if(U.Num(U.Val(r,"updatedAt"))<now-Math.Max(2100,60*prefs.Minutes+10)&&Get(id)==null&&Sent(id)==null&&Queue(id).Count==0)continue;
                    data.Add(r);
                }
                cursor=U.Val(res,"nextCursor");
                if(cursor==""||rows.Count==0||U.Num(U.Val(rows.Last(),"updatedAt"))<now-Math.Max(2100,prefs.Minutes*60+10))break;
            }
            foreach(var own in Mine()){
                if(!data.Any(t=>U.Val(t,"id")==own.Id))data.Add(new Map{{"id",own.Id},{"updatedAt",own.Updated},{"cwd",own.Dir}});
            }
            foreach(var r in data){
                string id=U.Val(r,"id");
                string source=U.Val(r,"source");
                if(!prefs.IncludeCLI&&(source=="exec"||source=="cli")&&U.Val(r,"originator")!="Codex Desktop"&&Get(id)==null)continue;
                try{
                    var s=Inspect(r,now);
                    if(s==null)continue;
                    if(U.Visible(s,prefs,now)||s.Queued>0||s.Pending||s.Owned&&s.IsActive)snap.Items.Add(s);
                }catch(RpcFailure e){
                    if(e.Message.IndexOf("not found",StringComparison.OrdinalIgnoreCase)>=0&&Get(id)==null)continue;
                    snap.Alerts.Add("一条会话未更新 · "+U.Cut(e.Message,125));
                }
            }
            foreach(string key in pages.Keys.Where(k=>!snap.Items.Any(s=>s.Id==k)).ToList()){
                Cache c;pages.TryRemove(key,out c);
            }
            foreach(string key in previous.Keys.Where(k=>!data.Any(m=>U.Val(m,"id")==k)).ToList()){
                previous.Remove(key);checkAt.Remove(key);List<Queued> q;queues.TryRemove(key,out q);
            }
            if(!SupportsQueue)snap.Alerts.Add("本机 Codex 版本不支持队列，仍可查看对话。请更新 Codex 后重新启动会话台。");
            snap.Codex=true;
        }
    }
}
