using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading.Tasks;
namespace SessionDesk {
    sealed partial class Desk {
        int shownCount=30;
        async void Select(Session s){
            bool changed=current==null||s==null||current.Key!=s.Key;
            if(changed&&input.IsKeyboardFocusWithin)Keyboard.ClearFocus();
            current=s;
            V("Details",s!=null);V("Blank",s==null);
            if(s==null){
                request++;loadedSig=readingSig="";conversation.Children.Clear();messages.Clear();return;
            }
            if(changed){
                shownCount=30;following=true;messages.Clear();conversation.Children.Clear();
                settingInput=true;
                string st;input.Text=drafts.TryGetValue(s.Key,out st)?st:"";input.CaretIndex=input.Text.Length;
                settingInput=false;
                loadedSig=readingSig="";request++;RedrawChips();Txt("LiveText").Text="";V("LivePanel",false);
            }
            if(s.IsNew){RenderNew(s);return;}
            conversation.IsEnabled=true;
            V("ProgressToggle",true);
            Txt("Heading").Text=s.Display;Txt("Heading").ToolTip=s.Name+"\n"+s.Cwd;
            Txt("Origin").Text=s.Label;
            Txt("Origin").Foreground=B(s.Provider==Source.Codex?"#355AD7":"#8050BA");
            Txt("Meta").Text=(s.Model!=""?"   ·   "+s.Model:"")+(s.Started>0?"   ·   "+U.Stamp(s.Started)+" 开始":"");
            Txt("Meta").ToolTip=s.Cwd;
            bool cx=s.Provider==Source.Codex;
            Txt("JumpLabel").Text=cx?(s.Owned?"移交桌面端":"打开原对话"):"复制会话 ID";
            Btn("Jump").ToolTip=cx?(s.Owned?"本轮结束后可将会话移交至 Codex 桌面端":"按会话编号跳转到 Codex   Ctrl + O"):"反重力暂无已验证的桌面直达方式";
            F<Border>("Notice").Background=B(tints[(int)s.Status]);
            F<System.Windows.Shapes.Ellipse>("NoticeDot").Fill=Txt("Situation").Foreground=B(colors[(int)s.Status]);
            string status=s.StatusText;
            if(s.Reason!="")status+="  ·  "+s.Reason;
            else if(s.Status==Stage.Running) {
                status+=s.Started>0?"  "+U.Duration(U.Now-s.Started):"";
                status+="   ·   最近活动  "+s.Activity+"   ·   "+U.Relative(s.Updated);
            }else if(s.Status==Stage.Done){
                status+="  ·  "+U.Relative(s.Updated);
                if(s.Ended>s.Started&&s.Started>0)status+="   ·   用时 "+U.Duration(s.Ended-s.Started);
            }
            Txt("Situation").Text=status;Txt("Situation").ToolTip=s.Inferred?"桌面端会话未共享实时状态，依据最近活动推断。"+U.Cut(status,180):U.Cut(status,180);
            Txt("Situation").Cursor=s.Status==Stage.Problem?Cursors.Hand:Cursors.Arrow;
            DraftState();
            string sig=s.Signature;
            if(sig==loadedSig||sig==readingSig)return;
            int req=++request;
            readingSig=sig;
            try {
                var rows=await Task.Run(()=>monitor.Read(s));
                if(closing||req!=request||current==null||current.Key!=s.Key)return;
                loadedSig=sig;
                if(!changed&&rows.Count>messages.Count&&messages.Count>0&&(!minimal||messages.Any(q=>!q.Interim))&&
                   messages.Select((m,i)=>m.Text==rows[i].Text&&m.User==rows[i].User&&m.Question==rows[i].Question&&m.Interim==rows[i].Interim).All(ok=>ok)){
                    foreach(var next in rows.Skip(messages.Count)){
                        if(minimal&&next.Interim&&!next.Question)continue;
                        conversation.Children.Add(MessageView(next));shownCount++;
                    }
                    messages=rows;if(following)End();
                } else if(changed||rows.Count!=messages.Count||conversation.Children.Count==0||rows.Where((m,i)=>i>=messages.Count||
                    m.Text!=messages[i].Text||m.User!=messages[i].User||m.Interim!=messages[i].Interim).Any()){
                    var more=Math.Max(0,rows.Count-messages.Count);
                    if(!changed)shownCount+=more;
                    messages=rows;DrawMessages(changed||following);
                }
            }catch(Exception ex){
                if(req==request&&!closing){
                    if(conversation.Children.Count==0)conversation.Children.Add(Text("暂时无法读取内容，正在重试…",13,"#7D899C"));
                    Txt("Situation").Text="暂时无法读取消息，正在重试";Txt("Situation").ToolTip=ex.Message;
                }
            }finally{if(req==request)readingSig="";}
        }
        void End(){
            following=true;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{if(following)viewer.ScrollToEnd();}));
        }
        void DrawMessages(bool bottom){
            double old=viewer.VerticalOffset;
            conversation.Children.Clear();
            if(current==null)return;
            var visible=messages.Where(m=>!minimal||!m.Interim||m.Question).ToList();
            int skip=Math.Max(0,visible.Count-shownCount);
            if(skip>0||current.Provider==Source.Codex&&engine.More(current.Id)){
                var b=new Button{Content=skip>0?"查看更早的消息  ·  还有 "+skip+" 条":"加载更早的消息",HorizontalAlignment=HorizontalAlignment.Center,
                    Margin=new Thickness(0,2,0,15),Foreground=B("#355AD7"),Background=B("#F4F7FE"),FontSize=12};
                b.Click+=async delegate{
                    double before=viewer.ExtentHeight, offset=viewer.VerticalOffset;
                    if(skip==0){
                        var target=current;b.IsEnabled=false;b.Content="正在加载…";
                        try{
                            var older=await Task.Run(()=>engine.Earlier(target));
                            if(current==null||current.Id!=target.Id||closing)return;
                            messages=older;
                        }catch(Exception exc){b.IsEnabled=true;b.Content="重新加载";Toast(exc.Message);return;}
                    }
                    shownCount+=30;following=false;DrawMessages(false);
                    await Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
                        viewer.ScrollToVerticalOffset(Math.Max(0,viewer.ExtentHeight-before+offset));
                    }));
                };
                conversation.Children.Add(b);
            }
            if(visible.Count==0)conversation.Children.Add(Text(minimal?"暂无正式回复，可切换到“显示进展”。":"等待可显示的消息…",13,"#7888A1"));
            foreach(var m in visible.Skip(skip))conversation.Children.Add(MessageView(m));
            if(bottom)End();else {
                following=false;viewer.ScrollToVerticalOffset(old);
            }
        }
        FrameworkElement MessageView(Message m){
            bool right=m.User;
            var box=new StackPanel{Margin=new Thickness(right?36:0,0,right?0:10,17)};
            var top=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=right?HorizontalAlignment.Right:HorizontalAlignment.Left,
                Margin=new Thickness(0,0,0,5)};
            var name=Text(right?"你":current.Label,12.5,right?"#536886":current.Provider==Source.Codex?"#3258BE":"#8050BA",true);
            var time=Text(U.Stamp(m.When),11.5,"#8390A4");
            if(!right){
                top.Children.Add(name);
                if(m.Interim||m.Question){
                    var b=Badge(Text(m.Question?"待回复":"进展",11,m.Question?"#AB6307":"#667793"),m.Question?"#FFF4D9":"#EFF3F8",4);
                    b.Padding=new Thickness(5,1,5,1);b.Margin=new Thickness(8,0,0,0);top.Children.Add(b);
                }
            }
            time.Margin=new Thickness(right?0:10,0,right?9:0,0);top.Children.Add(time);
            if(right)top.Children.Add(name);
            var duplicate=new Button{Content="\uE8C8",ToolTip="复制消息",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Padding=new Thickness(4,2,4,2),Margin=new Thickness(6,0,0,0),FontSize=11,Foreground=B("#7386A4"),Opacity=0};
            duplicate.Click+=delegate{if(Copy(m.Text))Toast("消息已复制");};
            top.Children.Add(duplicate);
            box.MouseEnter+=delegate{duplicate.Opacity=1;};box.MouseLeave+=delegate{duplicate.Opacity=0;};
            box.Children.Add(top);
            var content=new Border{CornerRadius=new CornerRadius(right?11:7),Background=B(right?"#EDF2FF":"#FFFFFF"),
                HorizontalAlignment=right?HorizontalAlignment.Right:HorizontalAlignment.Stretch,
                Padding=right?new Thickness(10,6,10,7):new Thickness(0)};
            var body=new StackPanel();
            int lim=4600;
            var field=Rich(m.Text.Length>lim?U.Cut(m.Text,lim):m.Text,right);
            body.Children.Add(field);
            if(m.Text.Length>lim){
                var expand=new Button{Content="展开完整消息",Foreground=B("#355AD7"),FontSize=12,HorizontalAlignment=HorizontalAlignment.Left};
                expand.Click+=delegate{body.Children.Clear();body.Children.Add(Rich(m.Text,right));};
                body.Children.Add(expand);
            }
            content.Child=body;
            if(m.Interim&&!right){
                content.BorderThickness=new Thickness(3,0,0,0);content.BorderBrush=B("#DDE6F7");content.Padding=new Thickness(9,0,0,0);
            }
            box.Children.Add(content);
            return box;
        }
        RichTextBox Rich(string text,bool user){
            var doc=new FlowDocument{PagePadding=new Thickness(0),TextAlignment=TextAlignment.Left,
                FontSize=14,FontFamily=Window.FontFamily,Foreground=B("#263951"),LineHeight=24};
            bool code=false;
            foreach(string line in text.Split('\n')){
                string piece=line;
                if(piece.StartsWith("\x60\x60\x60")){code=!code;continue;}
                var para=new Paragraph{Margin=new Thickness(0),Padding=new Thickness(0)};
                if(piece.Length==0){para.LineHeight=8;para.FontSize=6;para.Inlines.Add(new Run(" "));}
                else if(code){
                    para.FontFamily=new FontFamily("Consolas, Microsoft YaHei UI");para.FontSize=13;
                    para.Background=B("#F4F6FA");para.Inlines.Add(new Run(piece));
                }else{
                    if(Regex.IsMatch(piece,@"^#{1,5} ")){
                        piece=piece.TrimStart('#',' ');para.FontWeight=FontWeights.Bold;para.FontSize=15;para.Margin=new Thickness(0,4,0,3);
                    }
                    if(piece.StartsWith("- ")||piece.StartsWith("* "))piece="•  "+piece.Substring(2);
                    foreach(string part in Regex.Split(piece,@"(\*\*[^*]+\*\*|\x60[^\x60]+\x60)")){
                        if(part.Length>4&&part.StartsWith("**")&&part.EndsWith("**"))
                            para.Inlines.Add(new Bold(new Run(part.Substring(2,part.Length-4))));
                        else if(part.Length>2&&part[0]=='\x60'&&part[part.Length-1]=='\x60')
                            para.Inlines.Add(new Run(part.Trim('\x60')){FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),Background=B("#EAF0FB")});
                        else para.Inlines.Add(new Run(part));
                    }
                }
                doc.Blocks.Add(para);
            }
            var field=new RichTextBox(doc){IsReadOnly=true,IsUndoEnabled=false,IsDocumentEnabled=false,Background=Brushes.Transparent,
                BorderThickness=new Thickness(0),HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,
                IsTabStop=false,Padding=new Thickness(0),Margin=new Thickness(-3,0,0,0),SelectionBrush=B("#8DA9F7")};
            field.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e){
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset-e.Delta*.88);e.Handled=true;
            };
            return field;
        }
        bool Copy(string text){
            if(string.IsNullOrWhiteSpace(text))return false;
            try{Clipboard.SetDataObject(text,true);return true;}
            catch{Toast("剪贴板暂时不可用，请稍后重试");return false;}
        }
    }
}
