using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace SessionDesk {
    sealed class Choice {
        public string Kind,Name,Path,Info,Slug;
        public bool IsFile {get{return Kind=="localImage"||Kind=="file";}}
        public string Identity {get{return Kind+"\n"+Path;}}
        public string Title {get{return Kind=="skill"?"$"+Name:Kind=="mention"?"@"+Name:Name;}}
        public Choice(string kind,string name,string path,string info=""){
            Kind=kind;Name=name;Path=path;Info=info;
            Slug=kind=="mention"?Regex.Replace(name.ToLowerInvariant(),@"[^a-z0-9]+","-").Trim('-'):name;
        }
    }
    sealed class Queued {
        public string Id,Client,Text;
        public static Queued From(Map e){
            var content=U.Rows(e,"input");
            return new Queued{Id=U.Val(e,"id"),Client=U.Val(e,"clientUserMessageId"),
                Text=U.Line(string.Join(" ",content.Where(x=>U.Val(x,"type")=="text").Select(x=>U.Val(x,"text"))),260)};
        }
    }
    sealed class Pending {
        public object Id;
        public string Method,Thread,Turn;
        public Map Args,Item;
        public bool Question{get{return Method=="item/tool/requestUserInput";}}
    }
    sealed class RunState {
        public string Id,Title,Dir,Mode,Turn="",Status="idle",Activity="",Issue="",Model="",Delta="",LastText="",Flags="";
        public long Started,Updated;
        public int Changes;
        public bool Live {get{return Status=="active";}}
        public RunState Copy(){return (RunState)MemberwiseClone();}
    }
    sealed class Receipt {
        public string Id,Client,Status,Target,Message;
        public long Time=U.Now;
        public bool Observed;
    }
    sealed partial class CodexLink:IDisposable {
        readonly object connection=new object(),states=new object();
        readonly Dictionary<string,RunState> owned=new Dictionary<string,RunState>();
        readonly Dictionary<string,Map> proposals=new Dictionary<string,Map>();
        readonly Dictionary<string,Pending> requests=new Dictionary<string,Pending>();
        readonly ConcurrentDictionary<string,Receipt> receipts=new ConcurrentDictionary<string,Receipt>();
        readonly ConcurrentDictionary<string,List<Queued>> queues=new ConcurrentDictionary<string,List<Queued>>();
        volatile Transport transport;
        volatile bool stopped;
        volatile bool hasQueues=true;
        public bool SupportsQueue{get{return hasQueues;}}
        public event Action Changed;
        public bool Connected{get{var t=transport;return !stopped&&t!=null&&t.Alive;}}
        public string SandboxNotice{get{
            var t=transport;if(t==null||!t.Alive||t.SandboxStatus=="ready")return "";
            return t.SandboxStatus=="unknown"?"尚未确认 Windows 沙箱状态，部分本机操作可能不可用。":
                "Windows 沙箱还未就绪，本地命令可能失败。请在 Codex 中检查沙箱设置。";
        }}
        public int ActiveCount{get{lock(states)return owned.Values.Count(s=>s.Live);}}
        public List<RunState> Mine(){lock(states)return owned.Values.Select(x=>x.Copy()).ToList();}
        public RunState Get(string id){lock(states){RunState s;return owned.TryGetValue(id,out s)?s.Copy():null;}}
        public Pending Need(string id){lock(states)return requests.Values.FirstOrDefault(q=>q.Thread==id);}
        public Receipt Sent(string id){Receipt s;return receipts.TryGetValue(id,out s)?s:null;}
        public List<Queued> Queue(string id){List<Queued> list;return queues.TryGetValue(id,out list)?list.ToList():new List<Queued>();}
        void Invalidate(){var handle=Changed;if(handle!=null&&!stopped)handle();}
        public void Connect(){
            lock(connection){
                if(stopped)throw new ObjectDisposedException("SessionDesk");
                if(Connected)return;
                if(transport!=null){
                    transport.Dispose();
                    lock(states){owned.Clear();requests.Clear();proposals.Clear();}
                }
                transport=new Transport(Events);hasQueues=true;
            }
        }
        public Map Call(string method,object args,int ms=18000){
            if(stopped)throw new ObjectDisposedException("SessionDesk");
            var t=transport;
            if(t==null||!t.Alive)throw new IOException("Codex 暂时未连接，请刷新后重试");
            return t.Call(method,args,ms);
        }
        public void Dispose(){
            stopped=true;
            lock(connection)if(transport!=null)transport.Dispose();
        }
        static string FormatFlags(Map status){return string.Join(",",U.ArrayOf(status,"activeFlags").OfType<string>());}
        void Events(Map e){
            string m=U.Val(e,"method");var p=U.Obj(e,"params");
            string id=U.Val(p,"threadId");
            var thread=U.Obj(p,"thread");
            if(id=="")id=U.Val(thread,"id");
            object reqId;
            bool reload=false;
            if(e.TryGetValue("id",out reqId)){
                var rpc=transport;
                if(rpc==null)return;
                if((m=="item/commandExecution/requestApproval"||m=="item/fileChange/requestApproval"||m=="item/tool/requestUserInput")&&U.IdOK(id)){
                    lock(states){
                        Map item;proposals.TryGetValue(U.Val(p,"itemId"),out item);
                        requests[reqId.ToString()]=new Pending{Id=reqId,Thread=id,Turn=U.Val(p,"turnId"),Args=p,Item=item,Method=m};
                    }
                }else {
                    // Never automatically grant additional privileges or submit forms.
                    if(m=="item/permissions/requestApproval")rpc.Answer(reqId,new{permissions=new{},scope="turn"});
                    else if(m=="mcpServer/elicitation/request")rpc.Answer(reqId,new{action="decline",content=(object)null,_meta=(object)null});
                    else rpc.Error(reqId,"Unsupported request. No permission was granted.");
                    lock(states){
                        RunState s;if(owned.TryGetValue(id,out s))s.Issue="当前请求需要原应用支持，会话台未授权";
                    }
                }
                Invalidate();return;
            }
            if(m=="serverRequest/resolved"){
                lock(states)requests.Remove(U.Val(p,"requestId"));Invalidate();return;
            }
            if(m=="thread/queue/changed"){Invalidate();return;}
            if(id=="")return;
            lock(states){
                RunState s;
                if(!owned.TryGetValue(id,out s))return;
                var turn=U.Obj(p,"turn");string tid=U.Val(turn,"id");
                if(m=="turn/started"){
                    s.Status="active";s.Turn=tid;s.Started=U.Num(U.Val(turn,"startedAt"));
                    if(s.Started==0)s.Started=U.Now;
                    s.Issue=s.Delta=s.Flags=s.LastText="";s.Activity="开始处理";reload=true;
                }else if(m=="turn/completed"){
                    if(s.Turn!=""&&s.Turn!=tid)return;
                    s.Status="idle";s.Flags="";s.Activity="";s.Delta="";
                    if(U.Val(turn,"status")=="failed")s.Issue=U.Line(U.Val(U.Obj(turn,"error"),"message"));
                    foreach(var r in requests.Where(x=>x.Value.Thread==id&&x.Value.Turn==tid).Select(x=>x.Key).ToList())requests.Remove(r);
                    reload=true;
                }else if(m=="thread/status/changed"){
                    var status=U.Obj(p,"status");s.Flags=FormatFlags(status);s.Status=U.Val(status,"type");reload=true;
                }else if(m=="item/started"||m=="item/completed"){
                    var item=U.Obj(p,"item");var kind=U.Val(item,"type");
                    if(m=="item/started"){
                        if(kind=="fileChange")proposals[U.Val(item,"id")]=item;
                        if(kind=="agentMessage")s.Delta="";
                        s.Activity=Activity(kind);
                    }else {
                        proposals.Remove(U.Val(item,"id"));
                        if(kind=="agentMessage"){
                            s.LastText=U.Clean(U.Val(item,"text"));s.Delta="";reload=true;
                        }
                        if(kind=="userMessage")reload=true;
                    }
                }else if(m=="item/agentMessage/delta"){
                    string delta=U.Val(p,"delta");
                    if(s.Delta.Length<16000)s.Delta+=delta;
                    s.Updated=U.Now;return;
                }else if(m=="thread/name/updated"){
                    var title=U.Val(p,"threadName");if(title!="")s.Title=title;
                }else if(m=="thread/closed"){
                    owned.Remove(id);reload=true;
                }else return;
                s.Updated=U.Now;s.Changes++;
            }
            if(reload)Invalidate();
        }
        public void Respond(Pending req,object result){
            lock(states){
                Pending live;
                if(!requests.TryGetValue(req.Id.ToString(),out live)||!object.ReferenceEquals(live,req))throw new IOException("原请求已结束");
                transport.Answer(req.Id,result);requests.Remove(req.Id.ToString());
            }
            Invalidate();
        }
        public static string Activity(string k) {
            switch(k){
                case "webSearch":return "检索资料";
                case "commandExecution":return "执行命令";
                case "fileChange":return "修改文件";
                case "imageGeneration":return "生成图片";
                case "imageView":return "查看图片";
                case "mcpToolCall":case "functionCallOutput":return "调用工具";
                case "collabAgentToolCall":case "subAgentActivity":return "协作处理";
                case "contextCompaction":return "整理上下文";
                case "sleep":return "等待下一次检查";
                case "agentMessage":return "更新进展";
                default:return "处理任务";
            }
        }
        public List<Choice> Tools(string kind,string cwd,string id){
            var choices=new List<Choice>();
            if(kind=="skill"){
                var s=Call("skills/list",new{cwds=new[]{cwd}},35000);
                foreach(var group in U.Rows(s))foreach(var row in U.Rows(group,"skills")){
                    var name=U.Val(row,"name");var path=U.Val(row,"path");
                    if(!U.Yes(row,"enabled")||name==""||path=="")continue;
                    var hint=U.Val(row,"shortDescription");if(hint=="")hint=U.Val(row,"description");
                    choices.Add(new Choice("skill",name,path,U.Line(hint,250)));
                }
            }else{
                var apps=Call("app/installed",Get(id)==null?(object)new{}:new{threadId=id},30000);
                foreach(var a in U.Rows(apps,"apps")){
                    string name=U.Val(a,"runtimeName"),key=U.Val(a,"id");
                    if(!U.Yes(a,"enabled")||!U.Yes(a,"callable")||key==""||name=="")continue;
                    choices.Add(new Choice("mention",name,"app://"+key,"已启用的应用 · 将由目标会话根据权限调用"));
                }
            }
            return choices.GroupBy(x=>x.Identity).Select(g=>g.First()).OrderBy(x=>x.Name).ToList();
        }
        public static object[] Inputs(string message,IList<Choice> selected){
            if(string.IsNullOrWhiteSpace(message)||message.Length>24000||message.Contains("\0"))throw new InvalidOperationException("请输入 1 至 24000 个字符");
            if(selected.Count>12)throw new InvalidOperationException("最多选择 12 项附件、插件和技能");
            var data=new List<object>();var pre=new List<string>();var files=new List<string>();
            foreach(var c in selected){
                if(c.IsFile&&(string.IsNullOrWhiteSpace(c.Path)||c.Path.Length<3||c.Path[1]!=':'||c.Path[2]!='\\'||!File.Exists(c.Path)))
                    throw new IOException("请选择仍在本机的文件 · "+c.Name);
                if(c.Kind=="localImage"){
                    var image=new FileInfo(c.Path);
                    if(image.Length==0||image.Length>15*1024*1024)throw new IOException("图片无效或超过 15 MB · "+c.Name);
                    data.Add(new{type="localImage",path=c.Path});continue;
                }
                if(c.Kind=="file"){
                    files.Add("- "+c.Path);continue;
                }
                if(c.Kind!="skill"&&c.Kind!="mention")throw new InvalidOperationException("不支持的附件类型");
                if(c.Kind=="mention"&&(!c.Path.StartsWith("app://",StringComparison.Ordinal)||c.Path.Length<=6))throw new InvalidOperationException("应用标识不正确");
                if(c.Slug!=""&&!message.Contains("$"+c.Slug))pre.Add("$"+c.Slug);
                data.Add(new{type=c.Kind,name=c.Name,path=c.Path});
            }
            string text=(pre.Count>0?string.Join(" ",pre)+"\n":"")+message;
            if(files.Count>0)text+="\n\n引用的本地文件（仅在本任务需要且有权限时读取）\n"+string.Join("\n",files);
            data.Insert(0,new{type="text",text=text,text_elements=new object[0]});
            return data.ToArray();
        }
        void CheckId(string tid){if(!U.IdOK(tid))throw new InvalidOperationException("会话编号无效");}
        internal static string ConfirmScope(Map response,string cwd,bool write) {
            var box=U.Obj(response,"sandbox");
            var actual=U.Val(box,"type");
            var expected=write?"workspaceWrite":"readOnly";
            if(actual!=expected||U.Val(response,"approvalPolicy")!="on-request")
                throw new IOException("引擎返回的沙箱或审批策略与所选设置不符，未发送任务");
            string returned=ShortenPath(U.Val(response,"cwd"));
            if(string.IsNullOrWhiteSpace(returned)||string.IsNullOrWhiteSpace(cwd)||
                !string.Equals(Path.GetFullPath(returned).TrimEnd('\\'),Path.GetFullPath(cwd).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                throw new IOException("引擎返回的工作目录有变，未发送任务，请核对后重试");
            return write?"workspace-write":"read-only";
        }
        void VerifyScope(Map response,string id,string cwd,bool write) {
            try{ConfirmScope(response,cwd,write);}
            catch{
                try{Call("thread/unsubscribe",new{threadId=id},10000);}catch{}
                throw;
            }
        }
        public RunState Start(string cwd,bool write,string title){
            if(!Directory.Exists(cwd)||cwd.Length<3||cwd[1]!=':'||cwd[2]!='\\')throw new IOException("请选择可用的本地工作目录");
            var mode=write?"workspace-write":"read-only";
            var r=Call("thread/start",new{cwd=cwd,sandbox=mode,approvalPolicy="on-request",ephemeral=false},65000);
            var tr=U.Obj(r,"thread");string id=U.Val(tr,"id");CheckId(id);
            VerifyScope(r,id,cwd,write);
            var state=new RunState{Id=id,Title=U.Cut(U.Line(title),65),Dir=cwd,Mode=mode,Model=U.Val(r,"model"),Updated=U.Now};
            if(state.Title=="")state.Title="新任务";
            lock(states)owned[id]=state;
            return state.Copy();
        }
        public RunState Resume(Session s){
            CheckId(s.Id);
            if(s.IsActive||s.Uncertain||s.Busy||s.Parked||s.Queued>0||s.Owned)throw new IOException("本轮状态未确认，不能在会话台接续");
            if(!U.Rows(Call("thread/list",VisibleIds(new[]{s.Id}))).Any(row=>U.Val(row,"id")==s.Id))
                throw new IOException("当前账户无法访问原会话，未接续");
            var last=U.Rows(Call("thread/turns/list",new{threadId=s.Id,limit=1,itemsView="summary"})).FirstOrDefault();
            if(last==null||U.Val(last,"id")!=s.Turn||U.Val(last,"status")=="inProgress"||ListQueue(s.Id).Count!=0)
                throw new IOException("会话有更新，请先查看最新进度");
            var resp=Call("thread/resume",new{threadId=s.Id,excludeTurns=true,approvalPolicy="on-request",sandbox="read-only"},55000);
            var tr=U.Obj(resp,"thread");
            if(U.Val(tr,"id")!=s.Id)throw new IOException("接续目标不匹配");
            VerifyScope(resp,s.Id,s.Cwd,false);
            var state=new RunState{Id=s.Id,Title=s.Name,Dir=s.Cwd,Mode="read-only",Model=U.Val(resp,"model"),Updated=U.Now,
                Status=U.Val(U.Obj(tr,"status"),"type")};
            lock(states)owned[s.Id]=state;Invalidate();return state.Copy();
        }
        public void Release(string id) {
            CheckId(id);
            RunState own=Get(id);
            if(own==null)return;
            if(own.Live||ReadQueueForView(id).Count>0)throw new IOException("本轮或排队消息尚未完成，暂时不能移交");
            var result=Call("thread/unsubscribe",new{threadId=id});
            if(!new[]{"unsubscribed","notLoaded","notSubscribed"}.Contains(U.Val(result,"status")))throw new IOException("未确认会话已释放");
            lock(states)owned.Remove(id);
            Invalidate();
        }
        public string Begin(string id,object[] input){
            CheckId(id);var state=Get(id);
            if(state==null||state.Live)throw new IOException("当前无法开始新一轮，请先刷新");
            if(ReadQueueForView(id).Count>0)throw new IOException("已有消息在排队，请使用排队发送");
            string clientId=Guid.NewGuid().ToString();
            var result=Call("turn/start",new{threadId=id,clientUserMessageId=clientId,input=input},50000);
            var started=U.Obj(result,"turn");string tid=U.Val(started,"id");
            if(tid=="")throw new IOException("未确认本轮编号，请查看消息记录");
            lock(states){
                RunState live;
                if(owned.TryGetValue(id,out live)&&live.Turn==state.Turn&&live.Turn!=tid){
                    live.Turn=tid;live.Started=U.Now;live.Status="active";live.Updated=U.Now;
                }
            }
            Invalidate();return tid;
        }
        public void Steer(string id,string tid,object[] input){
            CheckId(id);var owner=Get(id);
            if(owner==null||!owner.Live||owner.Turn!=tid||string.IsNullOrWhiteSpace(tid))throw new IOException("原轮次已结束，未发送引导");
            var result=Call("turn/steer",new{threadId=id,expectedTurnId=tid,input=input},20000);
            if(U.Val(result,"turnId")!=tid)throw new IOException("未确认追加到原轮次，请核对对话");
        }
        public void Interrupt(string id,string tid){
            CheckId(id);
            // A newly accepted turn can briefly lack a command handler. Only retry
            // an explicit "no active turn" response for the exact same live turn.
            for(int attempt=0;attempt<4;attempt++){
                var owner=Get(id);
                if(owner==null||!owner.Live||owner.Turn!=tid||string.IsNullOrWhiteSpace(tid))throw new IOException("原轮次不再运行");
                try{Call("turn/interrupt",new{threadId=id,turnId=tid});return;}
                catch(RpcFailure ex){
                    if(attempt==3||U.Now-owner.Started>4||ex.Message.IndexOf("no active turn",StringComparison.OrdinalIgnoreCase)<0)throw;
                    Thread.Sleep(200*(attempt+1));
                }
            }
        }
        static object VisibleIds(string[] ids){
            return new{currentAccountOnly=true,includedThreadIds=ids,archived=false,sourceKinds=new[]{"vscode","cli","exec","appServer"},limit=100,useStateDbOnly=true};
        }
        public Receipt Enqueue(string id,object[] input,string display) {
            CheckId(id);
            if(!hasQueues)throw new IOException("本机 Codex 暂不支持消息队列");
            if(Get(id)==null&&!U.Rows(Call("thread/list",VisibleIds(new[]{id}))).Any(row=>U.Val(row,"id")==id))
                throw new IOException("当前账户无法访问目标会话，未提交");
            var client=Guid.NewGuid().ToString();
            var response=Call("thread/queue/add",new{threadId=id,input=input,clientUserMessageId=client},25000);
            var queued=Queued.From(U.Obj(response,"queuedSubmission"));
            if(queued.Id==""||queued.Client!=client)throw new IOException("未确认消息编号，先检查队列以免重复发送");
            var receipt=new Receipt{Id=queued.Id,Client=client,Target=id,Status="已排队",Message=U.Line(display,120)};
            receipts[id]=receipt;
            var list=Queue(id);if(!list.Any(x=>x.Id==queued.Id))list.Add(queued);
            queues[id]=list;Invalidate();return receipt;
        }
        List<Queued> ReadQueueForView(string id){
            if(!hasQueues)return Queue(id);
            try{return ListQueue(id);}
            catch(RpcFailure ex){
                if(ex.Code!=-32601&&ex.Message.IndexOf("unknown variant",StringComparison.OrdinalIgnoreCase)<0)throw;
                hasQueues=false;
                return Queue(id);
            }
        }
        public List<Queued> ListQueue(string id){
            CheckId(id);string next=null;var list=new List<Queued>();
            for(int i=0;i<5;i++){
                var res=Call("thread/queue/list",new{threadId=id,limit=40,cursor=next});
                list.AddRange(U.Rows(res).Select(Queued.From));next=U.Val(res,"nextCursor");if(next=="")break;
            }
            queues[id]=list;
            return list;
        }
        public bool Withdraw(string tid,Queued item){
            CheckId(tid);
            var res=Call("thread/queue/delete",new{threadId=tid,queuedSubmissionId=item.Id});
            if(!U.Yes(res,"deleted"))return false;
            Receipt r;
            if(receipts.TryGetValue(tid,out r)&&r.Id==item.Id)receipts.TryRemove(tid,out r);
            queues[tid]=Queue(tid).Where(x=>x.Id!=item.Id).ToList();
            Invalidate();return true;
        }
    }
}
