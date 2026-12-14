using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace SessionDesk {
    sealed partial class Desk {
        async void ManageQueue(){
            var s=current;
            if(s==null||s.IsNew||s.Provider!=Source.Codex)return;
            try{
                var items=await Task.Run(()=>engine.ListQueue(s.Id));
                if(current==null||current.Key!=s.Key||closing)return;
                DraftState();
                if(items.Count==0){
                    var receipt=engine.Sent(s.Id);
                    Toast(receipt!=null&&receipt.Observed?"原会话已接收消息，队列为空":"当前没有等待中的消息");
                    return;
                }
                var dlg=Modal("消息队列",540,468);
                var pane=new DockPanel{Margin=new Thickness(20)};dlg.Content=pane;
                var head=new StackPanel{Margin=new Thickness(0,0,0,13)};DockPanel.SetDock(head,Dock.Top);pane.Children.Add(head);
                head.Children.Add(Text("等待处理  ·  "+items.Count,17,"#203858",true));
                head.Children.Add(Words(U.Cut(s.Display,50),13,"#375ABC"));
                var tip=Words(s.Owned?"正在执行的消息不在队列里。撤回只对等待中的消息生效。":"原会话按顺序处理消息。若长时间没有开始，请打开原对话检查是否暂停或需要授权。",12.5);
                tip.Margin=new Thickness(0,8,0,0);head.Children.Add(tip);
                var done=Small("关闭");done.HorizontalAlignment=HorizontalAlignment.Right;done.IsCancel=true;done.Margin=new Thickness(0,10,0,0);
                DockPanel.SetDock(done,Dock.Bottom);pane.Children.Add(done);
                var stack=new StackPanel();pane.Children.Add(new ScrollViewer{Content=stack,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
                int pos=0;
                foreach(var job in items){
                    var row=new DockPanel();var number=Text((++pos).ToString("00"),12,"#7886A0",true);
                    number.Margin=new Thickness(0,0,12,0);row.Children.Add(number);
                    var withdraw=Small("撤回");withdraw.Margin=new Thickness(9,0,0,0);withdraw.VerticalAlignment=VerticalAlignment.Center;
                    withdraw.Foreground=B("#A54347");withdraw.Background=B("#FFF0ED");DockPanel.SetDock(withdraw,Dock.Right);row.Children.Add(withdraw);
                    row.Children.Add(Words(job.Text==""?"含附件的消息":job.Text,13,"#203757"));
                    var box=new Border{Child=row,Padding=new Thickness(11),CornerRadius=new CornerRadius(8),Background=B("#F6F8FC"),Margin=new Thickness(0,1,4,6)};
                    stack.Children.Add(box);var selected=job;
                    withdraw.Click+=async delegate{
                        if(MessageBox.Show(dlg,"只撤回这条尚未开始的消息吗？\n\n"+selected.Text,"撤回排队消息",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                        withdraw.IsEnabled=false;
                        try{
                            bool deleted=await Task.Run(()=>engine.Withdraw(s.Id,selected));
                            if(dlg.IsVisible)dlg.Close();
                            Toast(deleted?"这条排队消息已撤回":"消息已离开队列，未执行撤回");
                        }catch(Exception ex){if(dlg.IsVisible)dlg.Close();Toast(Friendly(ex));}
                        finally{Refresh();}
                    };
                }
                dlg.ShowDialog();
            }catch(Exception e){Toast(Friendly(e));}
        }
        static string DescribeAction(Pending p,out bool canAccept){
            var a=p.Args;
            string reason=U.Val(a,"reason");
            canAccept=false;
            string text=reason==""?"":reason+"\n\n";
            if(p.Method=="item/commandExecution/requestApproval"){
                var decisions=U.ArrayOf(a,"availableDecisions").ToList();
                var network=U.Obj(a,"networkApprovalContext");
                string command=U.Val(a,"command");
                string dir=U.Val(a,"cwd");
                if(network!=null)text+="网络访问目标\n"+U.Json().Serialize(network)+"\n\n";
                if(command!="")text+="命令\n"+command+"\n\n";
                if(dir!="")text+="工作目录\n"+dir+"\n\n";
                var extra=U.Obj(a,"additionalPermissions");
                if(extra!=null)text+="附加权限\n"+U.Json().Serialize(extra)+"\n\n";
                canAccept=(command!=""||network!=null)&&(decisions.Count==0||decisions.OfType<string>().Contains("accept"));
            }else if(p.Method=="item/fileChange/requestApproval"){
                string root=U.Val(a,"grantRoot");
                if(root!="")text+="授权目录\n"+root+"\n\n";
                var changes=U.Rows(p.Item,"changes").ToList();
                foreach(var c in changes)text+="文件  "+U.Val(c,"path")+"\n"+U.Val(c,"diff")+"\n\n";
                canAccept=changes.Count>0&&changes.All(c=>U.Val(c,"path")!="");
            }
            if(!canAccept)text+="此请求缺少可核对的操作详情或未提供单次允许选项。会话台不授予权限。";
            return text;
        }
        void ProcessRequest(){
            var s=current;if(s==null)return;
            var p=engine.Need(s.Id);
            if(p==null){Toast("这条请求已结束");Refresh();return;}
            var dlg=Modal(p.Question?"回答问题":"审批请求",610,530);
            var pane=new DockPanel{Margin=new Thickness(20)};dlg.Content=pane;
            var head=new StackPanel{Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(head,Dock.Top);pane.Children.Add(head);
            head.Children.Add(Text(p.Question?"需要你的回答":p.Method=="item/fileChange/requestApproval"?"确认文件修改":"确认命令或网络访问",17,"#1F3450",true));
            head.Children.Add(Words(U.Cut(s.Display,54),12.5,"#4162B7"));
            var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(footer,Dock.Bottom);pane.Children.Add(footer);
            var later=Small("稍后处理");later.IsCancel=true;footer.Children.Add(later);
            var negative=Small("拒绝");negative.Margin=new Thickness(8,0,0,0);footer.Children.Add(negative);
            var allow=Small(p.Question?"提交回答":"仅本次允许",true);allow.Margin=new Thickness(8,0,0,0);footer.Children.Add(allow);
            Action<object> submit=delegate(object answer){
                try{engine.Respond(p,answer);dlg.Close();Toast("已回应请求");}
                catch(Exception ex){dlg.Close();Toast(Friendly(ex));}
                finally{Refresh();}
            };
            if(p.Question){
                negative.Visibility=Visibility.Collapsed;
                var entries=new Dictionary<string,TextBox>();
                var stack=new StackPanel();pane.Children.Add(new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
                foreach(var q in U.Rows(p.Args,"questions")){
                    string qid=U.Val(q,"id");
                    stack.Children.Add(Words(U.Val(q,"question"),14,"#1F3450"));
                    if(U.Yes(q,"isSecret")||qid==""){
                        stack.Children.Add(Words("此类敏感输入不在会话台收集。请使用原应用处理或停止当前轮次。",12,"#A45B24"));allow.IsEnabled=false;continue;
                    }
                    var answer=new TextBox{FontSize=13,MinHeight=38,MaxHeight=95,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                        Padding=new Thickness(7),Margin=new Thickness(0,6,4,15),BorderBrush=B("#BDCAE4")};
                    entries[qid]=answer;
                    foreach(var opt in U.Rows(q,"options")){
                        string label=U.Val(opt,"label"),note=U.Val(opt,"description");
                        var b=Small(label);b.ToolTip=note;b.HorizontalAlignment=HorizontalAlignment.Left;b.Margin=new Thickness(0,6,4,0);
                        b.Click+=delegate{answer.Text=label;};stack.Children.Add(b);
                        if(note!="")stack.Children.Add(Words(note,12));
                    }
                    stack.Children.Add(answer);
                }
                if(entries.Count==0)allow.IsEnabled=false;
                allow.Click+=delegate{
                    if(entries.Values.Any(x=>string.IsNullOrWhiteSpace(x.Text))){MessageBox.Show(dlg,"请先回答每个问题。");return;}
                    submit(new{answers=entries.ToDictionary(k=>k.Key,k=>new{answers=new[]{k.Value.Text}})});
                };
            }else{
                bool ok;var text=DescribeAction(p,out ok);
                var message=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(13),
                    FontSize=13,Background=B("#F7F9FC"),BorderThickness=new Thickness(0),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
                pane.Children.Add(message);allow.IsEnabled=ok;
                allow.Click+=delegate{submit(new{decision="accept"});};
                negative.Click+=delegate{
                    var permitted=U.ArrayOf(p.Args,"availableDecisions").OfType<string>().ToList();
                    submit(new{decision=permitted.Count>0&&!permitted.Contains("decline")?"cancel":"decline"});
                };
            }
            dlg.ShowDialog();
        }
    }
}
