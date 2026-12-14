using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using Microsoft.Win32;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace SessionDesk {
    sealed partial class Desk {
        CodexLink engine{get{return monitor.codex;}}
        readonly Dictionary<string,List<Choice>> choices=new Dictionary<string,List<Choice>>();
        readonly Dictionary<string,Session> provisional=new Dictionary<string,Session>();
        readonly HashSet<string> dispatching=new HashSet<string>();
        readonly Dictionary<string,string> deliveryErrors=new Dictionary<string,string>();
        readonly DispatcherTimer alerts=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(440)};
        readonly DispatcherTimer stream=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(240)};
        Session newDraft;
        string focusKey;
        bool picking;
        int eventPending;
        void WireV2(){
            Btn("New").Click+=delegate{NewTask();};
            Btn("Steer").Click+=delegate{SendCodex(true);};
            Btn("Attach").Click+=delegate{Attach();};
            Btn("Plugins").Click+=delegate{Pick("mention");};
            Btn("Skills").Click+=delegate{Pick("skill");};
            Btn("QueueView").Click+=delegate{ManageQueue();};
            Btn("Stop").Click+=delegate{StopTurn();};
            Btn("PendingAction").Click+=delegate{ProcessRequest();};
            Btn("FeedbackAction").Click+=delegate{
                if(current==null)return;
                if(deliveryErrors.Remove(current.Key)){DraftState();return;}
                ManageQueue();
            };
            engine.Changed+=delegate{System.Threading.Interlocked.Exchange(ref eventPending,1);};
            alerts.Tick+=delegate{
                if(!closing&&!scanning&&System.Threading.Interlocked.Exchange(ref eventPending,0)==1)Refresh();
            };
            stream.Tick+=delegate{
                if(current==null||!current.Owned||current.IsNew||closing)return;
                var state=engine.Get(current.Id);var value=state==null?"":state.Delta;
                var text=Txt("LiveText");
                if(text.Text==value)return;
                text.Text=value;V("LivePanel",value.Length>0);
                if(following)End();
            };
            Window.Loaded+=delegate{alerts.Start();stream.Start();};
            input.AllowDrop=true;
            input.PreviewDragOver+=delegate(object o,DragEventArgs e){
                if(e.Data.GetDataPresent(DataFormats.FileDrop)){e.Handled=true;e.Effects=CanPick()?DragDropEffects.Copy:DragDropEffects.None;}
            };
            input.PreviewDrop+=delegate(object o,DragEventArgs e){
                if(e.Data.GetDataPresent(DataFormats.FileDrop)){
                    e.Handled=true;
                    if(CanPick())AddFiles((string[])e.Data.GetData(DataFormats.FileDrop));
                }
            };
        }
        public void Shutdown(){alerts.Stop();stream.Stop();engine.Dispose();}
        bool HasDraft(string key){return drafts.ContainsKey(key)||choices.ContainsKey(key)&&choices[key].Count>0;}
        List<Choice> Extras(string key){
            List<Choice> list;
            if(!choices.TryGetValue(key,out list))choices[key]=list=new List<Choice>();
            return list;
        }
        void ClearDraft(string key){
            drafts.Remove(key);choices.Remove(key);parked.Remove(key);failures.Remove(key);deliveryErrors.Remove(key);
            if(current!=null&&current.Key==key){settingInput=true;input.Clear();settingInput=false;RedrawChips();DraftState();}
        }
        void RedrawChips(){
            var panel=F<WrapPanel>("Chips");panel.Children.Clear();
            if(current==null){V("ChipView",false);return;}
            var target=current;
            foreach(var tag in Extras(target.Key)){
                var item=tag;string shade=item.Kind=="skill"?"#F1EDFF":item.Kind=="mention"?"#E6F6F2":"#ECF1FF";
                var chip=new Button{Content=U.Cut(item.Title,28)+"   ×",ToolTip=item.Path+"\n单击移除",
                    Margin=new Thickness(2,0,4,4),Padding=new Thickness(8,3,8,4),FontSize=12,Foreground=B(item.Kind=="skill"?"#6B4CAE":item.Kind=="mention"?"#13725B":"#3656B6"),
                    IsEnabled=!dispatching.Contains(target.Key),Background=B(shade)};
                chip.Click+=delegate{
                    if(current==null||current.Key!=target.Key||dispatching.Contains(target.Key))return;
                    Extras(target.Key).Remove(item);RedrawChips();DraftState();
                };
                panel.Children.Add(chip);
            }
            V("ChipView",panel.Children.Count>0);
        }
        void DraftState(){
            var s=current;
            if(s==null)return;
            bool cx=s.Provider==Source.Codex,owned=s.Owned,active=owned&&s.IsActive&&!s.IsNew;
            bool waiting=sending.ContainsKey(s.Key)||dispatching.Contains(s.Key);
            bool has=!string.IsNullOrWhiteSpace(input.Text);
            bool queue=cx&&!s.IsNew&&(!owned||s.IsActive||s.Queued>0);
            bool usable=engine.Connected&&!s.Parked&&!s.Busy&&!closing;
            var run=cx&&owned?engine.Get(s.Id):null;
            var block=cx?"":Send.Check(s);
            bool mayGuide=active&&!s.Pending&&run!=null&&run.Live&&s.Turn!=""&&run.Turn==s.Turn&&!s.Startup;
            V("InputHint",input.Text.Length==0);
            V("QueueView",cx&&!s.IsNew);V("Stop",active&&run!=null&&run.Live&&s.Turn!="");V("PendingAction",cx&&s.Pending);
            V("Tools",cx);V("Steer",mayGuide);
            Btn("Steer").IsEnabled=has&&usable&&!waiting;
            Btn("Stop").IsEnabled=!waiting;Btn("PendingAction").Content=s.Approval?"查看审批":"回答问题";
            Btn("Jump").IsEnabled=!waiting&&(!owned||(!active&&s.Queued==0)||s.IsNew);
            Btn("More").IsEnabled=!waiting;
            if(owned&&active)Btn("Jump").ToolTip="本轮结束后可移交到桌面端";
            Btn("QueueView").IsEnabled=engine.Connected&&engine.SupportsQueue&&!waiting;
            int n=cx&&!s.IsNew?engine.Queue(s.Id).Count:0;
            Txt("QueueCount").Text="队列 "+n;
            Btn("QueueView").Background=B(n>0?"#E9F0FF":"#FCFDFF");Btn("QueueView").Foreground=B(n>0?"#2857BF":"#485975");
            F<StackPanel>("Tools").IsEnabled=!waiting&&!picking&&usable;
            Btn("CopyDraft").IsEnabled=has;
            input.IsReadOnly=waiting;
            conversation.IsEnabled=!s.IsNew||!waiting;
            primary.IsEnabled=!waiting&&has&&(!queue||engine.SupportsQueue)&&(!cx||usable)&&!picking&&(!s.IsNew||ValidProject(s.Cwd));
            primary.Content=waiting?(cx?"提交中…":"等待回复…"):s.IsNew?"开始任务":cx?(queue?"排队发送":"发送"):block==""?"发送":"复制草稿";
            primary.ToolTip=waiting?"正在处理，请勿重复提交":s.IsNew?"在所选目录启动新任务":cx?(queue?"加入当前对话的队列，等待上一轮结束后处理":"在当前对话开始新一轮"):"操作当前反重力会话";
            Txt("InputHint").Text=s.IsNew?"描述你的任务，可添加文件、插件和技能…":cx?(s.Pending?"需要回复请求时，点上方的“查看审批”或“回答问题”…":mayGuide?"直接引导本轮，或把新要求加入队列…":queue?"给这条对话追加消息，原会话会按顺序处理…":"在这里继续对话…"):block==""?"回复反重力 CLI…":"在这里写草稿，可复制到反重力…";
            string access=s.Sandbox=="workspace-write"?"项目内编辑":"只读";
            Txt("Method").Text=cx?(!usable?"连接待确认":s.IsNew||owned?access:""):(waiting?"正在等待回复":block==""?"反重力 CLI · 沙箱":block);
            if(cx&&picking)Txt("Method").Text="正在读取选项…";
            Txt("Method").ToolTip=Txt("Method").Text;
            string foot=s.IsNew?"新任务由会话台管理，可在执行中即时引导。":!cx?(block!=""?"反重力桌面会话仅支持查看与复制。":"反重力 CLI 使用本机沙箱。"):
                s.Parked?"这条会话已离开列表，草稿仍在。请核对原会话。":!engine.Connected?"Codex 未连接，正在重试。":s.Pending?"审批和问题请使用上方按钮处理，普通消息会加入队列。":
                mayGuide?"即时引导会补充本轮要求，排队发送会等到下一轮。":
                queue?(owned?"队列会在当前任务结束后继续处理。":s.Status==Stage.Waiting?"需要回答或审批时请打开原对话，排队消息会等本轮结束。":"排队消息由原会话接收，如需审批请打开原对话。"):"会话台管理 · "+access+" · 可以继续提问。";
            if(cx&&Extras(s.Key).Any(x=>x.IsFile))foot="图片将作为模型输入，其他文件仅引用本地路径。";
            Txt("Foot").Text=queue&&!engine.SupportsQueue?"当前 Codex 不支持队列，请打开原对话继续。":foot+"    Ctrl + Enter "+(queue?"排队":"提交");
            Txt("Foot").ToolTip=Txt("Foot").Text;
            var receipt=cx?engine.Sent(s.Id):null;
            bool err=deliveryErrors.ContainsKey(s.Key);
            bool show=err||n>0||receipt!=null&&U.Now-receipt.Time<25;
            V("Feedback",show);
            if(show){
                string label;
                if(err)label=deliveryErrors[s.Key];
                else if(n>0){
                    var q=engine.Queue(s.Id).FirstOrDefault();
                    label="已排队 "+n+" 条  ·  "+(q==null?"":q.Text);
                }else label=receipt.Status+"  ·  "+receipt.Message;
                Txt("FeedbackText").Text=label;
                Txt("FeedbackText").ToolTip=label;
                F<Border>("Feedback").Background=B(err?"#FFF0ED":"#EEF3FF");
                Txt("FeedbackText").Foreground=B(err?"#AA4139":"#395BA4");
                Btn("FeedbackAction").Content=err?"知道了":"查看队列";
            }
        }
        static string Friendly(Exception ex){
            string msg=ex.GetBaseException().Message;
            if(msg.Contains("active writer"))return "桌面端正管理这条对话，请用排队发送";
            if(msg.Contains("thread not found"))return "当前服务未管理这条会话，请刷新后再试";
            if(msg.Contains("not match")||msg.Contains("no active turn"))return "原轮次已结束，本次操作未应用到其他轮次";
            if(msg.Contains("unknown variant"))return "本机 Codex 版本暂不支持此接口";
            if(ex is TimeoutException)return "暂未收到确认，请先核对队列和原对话，避免重复发送";
            return U.Line(msg,220);
        }
        void Problem(string key,Exception e){
            var msg=Friendly(e);deliveryErrors[key]=msg;Toast(msg);
        }
        void Reply(){
            if(current==null||string.IsNullOrWhiteSpace(input.Text))return;
            if(current.Provider==Source.Codex)SendCodex(false);else ReplyAg();
        }
        async void SendCodex(bool steer){
            var s=current;
            if(s==null||s.Provider!=Source.Codex||dispatching.Contains(s.Key)||s.Parked||s.Busy||picking||closing||!engine.Connected)return;
            string text=input.Text;
            if(string.IsNullOrWhiteSpace(text))return;
            var tags=Extras(s.Key).ToArray();
            var dir=s.Cwd;var sandbox=s.Sandbox;var title=s.Alias!=""?s.Alias:text;var turnId=s.Turn;
            if(steer&&(!s.Owned||s.IsNew||!s.IsActive||s.Pending))return;
            bool queue=!s.IsNew&&!steer&&(!s.Owned||s.IsActive||s.Queued>0);
            dispatching.Add(s.Key);deliveryErrors.Remove(s.Key);DraftState();RedrawChips();
            Session target=s;
            try{
                var payload=CodexLink.Inputs(text,tags);
                if(s.IsNew){
                    var state=await Task.Run(()=>engine.Start(dir,sandbox=="workspace-write",title));
                    if(closing)return;
                    prefs.LastProject=dir;Save();
                    target=s.Copy();target.IsNew=false;target.Id=state.Id;target.Name=state.Title;target.Model=state.Model;target.Cwd=state.Dir;target.Sandbox=state.Mode;
                    target.Status=Stage.Waiting;target.Reason="等待开始";target.Updated=U.Now;
                    newDraft=null;provisional[target.Key]=target;
                    if(prefs.Aliases.ContainsKey(s.Key)){prefs.Aliases.Remove(s.Key);prefs.Aliases[target.Key]=state.Title;Save();}
                    dispatching.Add(target.Key);choices[target.Key]=tags.ToList();drafts[target.Key]=text;parked[target.Key]=target;
                    choices.Remove(s.Key);drafts.Remove(s.Key);parked.Remove(s.Key);
                    if(current!=null&&current.Key==s.Key)focusKey=target.Key;
                    Render();
                }
                if(steer) {
                    await Task.Run(()=>engine.Steer(s.Id,turnId,payload));
                    Toast("已追加到正在执行的这一轮");
                }else if(queue){
                    await Task.Run(()=>engine.Enqueue(s.Id,payload,text));
                    Toast("已加入队列  ·  "+U.Cut(s.Display,38));
                }else{
                    string turn=await Task.Run(()=>engine.Begin(target.Id,payload));
                    target.Turn=turn;target.Status=Stage.Running;target.Started=target.Updated=U.Now;target.Reason="";target.Activity="开始处理";
                    if(current!=null&&current.Key==target.Key&&chosen!=0&&chosen!=1)chosen=0;
                    Toast(s.IsNew?"新任务已启动":"已开始新一轮");
                }
                ClearDraft(target.Key);
                if(current!=null&&current.Key==target.Key){following=true;End();}
            }catch(Exception e){Problem(target.Key,e);}
            finally{
                dispatching.Remove(s.Key);dispatching.Remove(target.Key);
                if(!closing){RedrawChips();DraftState();Render();Refresh();}
            }
        }
        async void ReplyAg(){
            var s=current;
            if(s==null||sending.ContainsKey(s.Key))return;
            string msg=input.Text;
            if(Send.Check(s)!=""){if(Copy(msg))Toast("已复制草稿，尚未发送");return;}
            var p=prefs.Copy();sending[s.Key]=s;deliveryErrors.Remove(s.Key);Render();
            try{
                string result=await Task.Run(()=>Send.Run(s,msg,p));
                ClearDraft(s.Key);Toast(result);
            }catch(Exception e){Problem(s.Key,e);}
            finally{sending.Remove(s.Key);if(!closing){loadedSig="";DraftState();Refresh();}}
        }
        async void Jump(Session s){
            if(s==null||dispatching.Contains(s.Key))return;
            if(s.IsNew){DiscardNew();return;}
            if(s.Provider!=Source.Codex){if(Copy(s.Id))Toast("已复制反重力会话编号");return;}
            try{
                if(s.Owned){
                    if(s.IsActive||s.Queued>0){Toast("会话台正在执行此任务，本轮结束后可移交");return;}
                    if(!Confirm("移交到 Codex 桌面端","将「"+U.Cut(s.Display,60)+"」交给桌面端继续处理？移交后会话台可排队发送，无法即时引导。"))return;
                    dispatching.Add(s.Key);DraftState();
                    await Task.Run(()=>engine.Release(s.Id));
                }
                Send.Open(s);
            }catch(Exception ex){Toast(Friendly(ex));}
            finally{dispatching.Remove(s.Key);DraftState();Refresh();}
        }
        bool Confirm(string title,string content){
            return MessageBox.Show(Window,content,title,MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;
        }
        async void StopTurn(){
            var s=current;if(s==null||!s.Owned||dispatching.Contains(s.Key))return;
            if(!Confirm("停止本轮","停止「"+U.Cut(s.Display,55)+"」的本轮任务？已完成的操作不会撤销，队列中的消息可能继续执行。"))return;
            try{dispatching.Add(s.Key);DraftState();await Task.Run(()=>engine.Interrupt(s.Id,s.Turn));Toast("已请求停止本轮");}
            catch(Exception e){Problem(s.Key,e);}
            finally{dispatching.Remove(s.Key);DraftState();Refresh();}
        }
        async void Adopt(Session s){
            if(s.IsActive||s.Uncertain||s.Owned||s.Busy||s.Parked||s.Provider!=Source.Codex||dispatching.Contains(s.Key))return;
            if(!Confirm("在会话台接续","尝试用只读沙箱继续「"+U.Cut(s.Display,55)+"」。如果桌面端仍在管理该会话，将保留原状。"))return;
            try{
                dispatching.Add(s.Key);DraftState();await Task.Run(()=>engine.Resume(s));
                Toast("已由会话台管理，可发起下一轮");
            }catch(Exception e){Problem(s.Key,e);}
            finally{dispatching.Remove(s.Key);DraftState();Refresh();}
        }
    }
}
