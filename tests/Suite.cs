using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace SessionDesk {
    // The offline runner injects only synthetic app-server notifications.
    sealed partial class CodexLink {
        public void Seed(RunState run){owned[run.Id]=run;}
        public void Feed(string method,object parameters){
            Events(U.Parse(U.Json().Serialize(new{method=method,@params=parameters})));
        }
    }
    sealed partial class Desk {
        static int passed=0;
        static void Expect(bool b,string note){
            if(!b)throw new Exception("FAIL "+note);
            Console.WriteLine("PASS "+note);passed++;
        }
        static void Reject(Action act,string name){
            bool refused=false;try{act();}catch(IOException){refused=true;}catch(InvalidOperationException){refused=true;}
            Expect(refused,name);
        }
        static string TestKey(int n){return "00000000-0000-0000-0000-"+n.ToString("x12");}
        static Session Get(Snapshot snap,int n){return snap.Items.SingleOrDefault(s=>s.Id==TestKey(n));}
        static Map JsonOf(object any){return U.Parse(U.Json().Serialize(any));}
        static Session Fake(int n,string status,long now,long age=5,string flag=""){
            var tr=JsonOf(new{id=TestKey(n),model="test",source="vscode",cwd=@"\\?\C:\Example",updatedAt=now-age,name="Demo "+n,
                status=new{type="notLoaded",activeFlags=flag==""?new string[0]:new[]{flag}}});
            var turn=JsonOf(new{id=TestKey(1000+n),status=status,startedAt=now-age-5,completedAt=status=="inProgress"||status=="interrupted"?(long?)null:now-age,
                items=new[]{new{type="agentMessage",text="Hello "+n}},error=new{message="Simulated failure"}});
            return CodexLink.Describe(tr,turn,null,now);
        }
        static void Pump(Desk w){
            var deadline=DateTime.Now.AddSeconds(4);
            while(w.readingSig!=""&&DateTime.Now<deadline){
                var frame=new DispatcherFrame();
                w.Window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate{frame.Continue=false;}));
                Dispatcher.PushFrame(frame);
            }
        }
        [STAThread]
        public static int Main(string[] args){
            try{
                var prefs=new Prefs();var snap=new Snapshot();
                string root=Path.GetFullPath(args[0]);
                long now=U.Now;
                var a=new GravitySource(root);a.Scan(prefs,snap);
                Expect(snap.Ag&&snap.Alerts.Count==0,"Antigravity fixture");
                Expect(Get(snap,101).Provider==Source.AgCli,"Antigravity deduplication");
                Expect(Get(snap,102)==null&&Get(snap,107)==null,"no helpers or empty conversations");
                Expect(Get(snap,103).Status==Stage.Running&&Get(snap,105).Status==Stage.Waiting&&Get(snap,106).Status==Stage.Problem,"Antigravity states");
                Expect(Get(snap,104).Provider==Source.AgDesktop&&Send.Check(Get(snap,104))!="","Antigravity desktop view only");
                var msgs=a.Read(Get(snap,104));
                Expect(msgs.Count==2&&msgs[0].User&&msgs[0].Text=="你好"&&msgs[1].Text=="收到","UTF-8 step messages");
                Expect(ProtoText.Decode(15,new byte[]{0xff,0xff,0x7f})==null,"malformed step ignored");
                Expect(!U.IdOK("x --flag")&&U.IdOK(TestKey(1)),"id validation");
                var live=Fake(1,"inProgress",now);var done=Fake(2,"completed",now);
                var ext=Fake(3,"interrupted",now);var failed=Fake(4,"failed",now);
                var waiting=Fake(5,"inProgress",now,10,"waitingOnApproval");
                Expect(live.Status==Stage.Running&&live.Cwd==@"C:\Example"&&!live.Inferred,"actual active turn and normalized path");
                Expect(ext.Status==Stage.Running&&ext.Inferred&&ext.Uncertain,"separate active writer inference");
                Expect(Fake(6,"interrupted",now,500).Status==Stage.Problem,"stale inference flagged");
                Expect(failed.Status==Stage.Problem&&failed.Reason=="Simulated failure","server failure explanation");
                Expect(waiting.Status==Stage.Waiting&&waiting.Approval,"approval indicator");
                Expect(Fake(7,"inProgress",now,2,"waitingOnUserInput").Status==Stage.Waiting,"waiting for input flag");
                Expect(done.Status==Stage.Done&&U.Visible(done,prefs,now)&&!U.Visible(Fake(8,"completed",now,901),prefs,now),"default recent window");
                prefs.Hidden[done.Key]=done.Updated;Expect(!U.Visible(done,prefs,now),"hide by timestamp");
                var newer=done.Copy();newer.Updated++;Expect(U.Visible(newer,prefs,now),"reappear on update");
                prefs.Minutes=0;
                Expect(!U.Recent(done,prefs,now)&&U.Recent(live,prefs,now)&&U.Recent(failed,prefs,now),"hide finished, keep active and problems");
                newer.Queued=1;Expect(U.Recent(newer,prefs,now),"queue stays visible");
                var msg=CodexLink.Decode(JsonOf(new{type="agentMessage",phase="commentary",text="progress",questions=new[]{new{title="Choose",options=new[]{"One","Two"}}}}),now);
                Expect(msg.Question&&msg.Interim&&msg.Text.Contains("Two"),"interactive progress");
                Expect(CodexLink.Decode(JsonOf(new{type="reasoning",content="PRIVATE"}),now)==null&&CodexLink.Decode(JsonOf(new{type="commandExecution",aggregatedOutput="PRIVATE"}),now)==null,"private fields never rendered");
                Expect(CodexLink.Decode(JsonOf(new{type="agentMessage",text="yes<oai-mem-citation>internal</oai-mem-citation>"}),now).Text=="yes","internal references stripped");
                var text=Path.Combine(root,"a file.txt");File.WriteAllText(text,"LOCAL_DATA_SHOULD_NOT_BE_IN_PAYLOAD");
                var img=Path.Combine(root,"img.png");File.WriteAllBytes(img,new byte[]{1,2});
                var tags=new[]{new Choice("file","a file.txt",text),new Choice("localImage","img.png",img),new Choice("mention","GitHub","app://demo"),new Choice("skill","openai-docs",Path.Combine(root,"SKILL.md"))};
                var pack=CodexLink.Inputs("请检查\nline 2",tags);var data=JsonOf(new{input=pack,clientUserMessageId="client-id",id="entry-id"});
                var parts=U.Rows(data,"input").ToList();string body=U.Val(parts[0],"text");
                Expect(parts.Count==4&&body.StartsWith("$github $openai-docs\n请检查\nline 2"),"UTF-8 input and explicit tool selectors");
                Expect(body.Contains(text)&&!body.Contains("LOCAL_DATA_SHOULD_NOT_BE_IN_PAYLOAD"),"files referenced by path");
                Expect(U.Val(parts[1],"type")=="localImage"&&U.Val(parts[1],"path")==img,"real image input format");
                Expect(U.Val(parts[2],"type")=="mention"&&U.Val(parts[2],"path")=="app://demo"&&U.Val(parts[3],"type")=="skill","typed plugin and skill");
                var entry=Queued.From(data);
                Expect(entry.Id=="entry-id"&&entry.Client=="client-id"&&entry.Text.Contains("请检查"),"queue ids and preview");
                Reject(()=>CodexLink.Inputs(" ",tags),"empty text refused");
                Reject(()=>CodexLink.Inputs("t",new[]{new Choice("file","missing",img+"-missing")}),"missing local reference refused");
                Reject(()=>CodexLink.Inputs("t",new[]{new Choice("mention","GitHub","http://invalid")}),"invalid mention refused");
                Reject(()=>CodexLink.Inputs("t",Enumerable.Repeat(tags[0],13).ToArray()),"attachment limit");
                var ro=JsonOf(new{approvalPolicy="on-request",cwd=root,sandbox=new{type="readOnly"}});
                Expect(CodexLink.ConfirmScope(ro,root,false)=="read-only","initial read-only scope");
                Reject(()=>CodexLink.ConfirmScope(ro,root,true),"sandbox mismatch blocked");
                Reject(()=>CodexLink.ConfirmScope(ro,root+"-other",false),"working folder mismatch blocked");
                ro["approvalPolicy"]="never";Reject(()=>CodexLink.ConfirmScope(ro,root,false),"unexpected policy blocked");
                bool accept;var req=new Pending{Method="item/commandExecution/requestApproval",Args=JsonOf(new{command="Get-Location",cwd=root,availableDecisions=new[]{"accept","decline"}})};
                var summary=DescribeAction(req,out accept);
                Expect(accept&&summary.Contains(root)&&summary.Contains("Get-Location"),"review exact command and directory");
                req.Args["availableDecisions"]=new object[]{"acceptForSession","decline"};DescribeAction(req,out accept);
                Expect(!accept,"no session-wide permission grants");
                req.Method="item/fileChange/requestApproval";req.Args=new Map();DescribeAction(req,out accept);
                Expect(!accept,"file approval blocked without details");
                req.Item=JsonOf(new{changes=new[]{new{path=text,diff="+demo"}}});summary=DescribeAction(req,out accept);
                Expect(accept&&summary.Contains("+demo")&&summary.Contains(text),"file change visible before decision");
                using(var engine=new CodexLink()){
                    engine.Seed(new RunState{Id=live.Id,Mode="read-only",Dir=root,Title="demo"});
                    engine.Feed("turn/started",new{threadId=live.Id,turn=new{id="t",startedAt=now}});
                    engine.Feed("item/agentMessage/delta",new{threadId=live.Id,delta="first "});
                    engine.Feed("item/agentMessage/delta",new{threadId=live.Id,delta="second"});
                    Expect(engine.Get(live.Id).Live&&engine.Get(live.Id).Delta=="first second","live stream");
                    engine.Feed("turn/completed",new{threadId=live.Id,turn=new{id="old",status="completed"}});
                    Expect(engine.Get(live.Id).Live,"stale completion ignored");
                    engine.Feed("turn/completed",new{threadId=live.Id,turn=new{id="t",status="completed"}});
                    Expect(!engine.Get(live.Id).Live&&engine.Get(live.Id).Delta=="","current completion clears stream");
                    Reject(()=>engine.Steer(live.Id,"t",pack),"stale steer rejected");
                    Reject(()=>engine.Interrupt(live.Id,"t"),"stale stop rejected");
                    Reject(()=>engine.Resume(ext),"no takeover of inferred active task");
                    Reject(()=>engine.Enqueue("wrong id",pack,"label"),"queue target validation");
                }
                var app=new Application();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                var w=new Desk(root);snap.Items.AddRange(new[]{live,done,ext,failed,waiting});
                w.latest=snap;w.laidOut=true;w.Render();
                Expect(w.cards.Items.Count==snap.Items.Count,"XAML list rendered");
                w.Select(live);w.input.Text="draft 1";w.AddFiles(new[]{text,text,img});
                Expect(w.Extras(live.Key).Count==2&&w.F<WrapPanel>("Chips").Children.Count==2,"attachment deduplication and chips");
                Expect(w.primary.Content.ToString()=="排队发送"&&w.Btn("Steer").Visibility==Visibility.Collapsed,"external thread queue only");
                w.Select(done);Expect(w.input.Text.Length==0&&w.Extras(done.Key).Count==0,"isolated drafts");
                w.input.Text="draft 2";w.Select(live);
                Expect(w.input.Text=="draft 1"&&w.Extras(live.Key).Count==2,"restored draft with attachments");
                w.prefs.Aliases[live.Key]="local name";w.Render();
                Expect(w.current.Display=="local name"&&live.Name=="Demo 1","alias preserves original");
                w.search.Text="local name";Expect(w.cards.Items.Count==1&&w.current.Id==live.Id,"alias search");
                w.search.Clear();w.chosen=2;w.Render();Expect(w.cards.Items.Count==2,"waiting filter");
                w.search.Text="zzzz-unknown";Expect(w.current==null&&w.cards.Items.Count==0,"empty search");
                w.search.Clear();w.chosen=0;w.Render();w.Select(live);
                snap.Items.Remove(live);w.Render();
                Expect(w.current.Key==live.Key&&w.current.Parked&&!w.primary.IsEnabled&&w.input.Text=="draft 1","removed target never reroutes pending input");
                w.ClearDraft(live.Key);w.ClearDraft(done.Key);w.Render();
                Expect(!w.HasDraft(live.Key)&&!w.HasDraft(done.Key)&&w.cards.Items.Count==snap.Items.Count,"clear parked drafts");
                w.newDraft=new Session{Owned=true,IsNew=true,Id="draft",Provider=Source.Codex,Name="New",Status=Stage.Waiting,Cwd=root,Sandbox="read-only",Updated=now};
                w.focusKey=w.newDraft.Key;w.Render();
                Expect(w.current.IsNew&&w.conversation.Children.Count==1&&w.primary.Content.ToString()=="开始任务","new task panel");
                Expect(w.numbers[2].Text=="2","draft never classified as unanswered request");
                w.input.Text="draft";w.AddFiles(new[]{text});w.Select(done);w.Select(w.newDraft);
                Expect(w.current.Sandbox=="read-only"&&w.input.Text=="draft"&&w.Extras(w.current.Key).Count==1,"preserve unsent task and workspace across selection");
                w.ClearDraft(w.current.Key);w.DiscardNew();
                Expect(w.newDraft==null,"cancel local task without creating a thread");
                w.Select(Get(snap,104));Pump(w);
                Expect(w.messages.Count==2&&w.conversation.Children.Count>0,"async transcript render");
                w.messages.Add(new Message(false,"progress",now,true));
                w.messages.Add(new Message(false,"question",now,true,true));
                w.minimal=true;w.DrawMessages(true);
                Expect(w.conversation.Children.Count==3,"hide interim messages, retain questions");
                w.input.Text="draft";Expect(w.primary.Content.ToString()=="复制草稿","no send to Antigravity desktop");
                w.input.Clear();w.closing=true;w.Shutdown();app.Shutdown();
                Console.WriteLine("Checks passed: "+passed);return 0;
            }catch(Exception ex){Console.WriteLine(ex.ToString());return 1;}
        }
    }
}
