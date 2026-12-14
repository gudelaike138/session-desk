using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.IO;
using Path=System.IO.Path;
using Timer=System.Windows.Threading.DispatcherTimer;

[assembly:AssemblyTitle("会话台 2.0")]
[assembly:AssemblyProduct("Session Desk 2")]
[assembly:AssemblyVersion("2.0.0.0")]
namespace SessionDesk {
    static class Start {
        [STAThread]
        static int Main(){
            bool first;
            using(var mutex=new Mutex(true,@"Local\SessionDesk_MainWindow_v2",out first)) {
                if(!first){
                    try {using(var ev=EventWaitHandle.OpenExisting(@"Local\SessionDesk_Restore_v2"))ev.Set();} catch{}
                    return 0;
                }
                try {
                    var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                    var desk=new Desk();
                    try {return app.Run(desk.Window);}finally{desk.Shutdown();}
                } catch(Exception ex) {
                    try {
                        Directory.CreateDirectory(Prefs.Folder);
                        File.WriteAllText(Path.Combine(Prefs.Folder,"startup-error.txt"),ex.GetType().Name+" "+ex.GetBaseException().Message+"\n"+ex.StackTrace);
                    }catch{}
                    MessageBox.Show("会话台无法启动。\n"+ex.GetBaseException().Message,"会话台",MessageBoxButton.OK,MessageBoxImage.Error);
                    return 1;
                } finally {mutex.ReleaseMutex();}
            }
        }
    }

    sealed partial class Desk {
        public Window Window;
        readonly Monitor monitor;
        readonly Prefs prefs;
        readonly bool persist;
        readonly Timer timer=new Timer{Interval=TimeSpan.FromSeconds(2.5)};
        readonly Timer toastTimer=new Timer{Interval=TimeSpan.FromSeconds(4)};
        readonly EventWaitHandle restore=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\SessionDesk_Restore_v2");
        RegisteredWaitHandle restoreWait;
        Snapshot latest=new Snapshot();
        Session current;
        List<Message> messages=new List<Message>();
        readonly Dictionary<string,string> drafts=new Dictionary<string,string>();
        readonly Dictionary<string,Session> parked=new Dictionary<string,Session>();
        readonly Dictionary<string,Session> sending=new Dictionary<string,Session>();
        readonly Dictionary<string,string> failures=new Dictionary<string,string>();
        string loadedSig="",readingSig="",visibleOrder="",lastFilter="";
        int chosen=0,request=0,source=0,revision=0;
        bool filtering,scanning,again,settingInput,minimal,closing,following=true,laidOut;
        ListBox cards;
        TextBox search,input;
        ScrollViewer viewer;
        StackPanel conversation;
        Button primary;
        static readonly string[] colors={"#0B896B","#B66A0A","#C64A54","#4368BD"};
        static readonly string[] tints={"#E6F7F1","#FFF4DC","#FFF0F0","#EBF1FF"};
        static readonly string[] labels={"全部","运行中","待回复","需关注","已完成"};
        readonly Button[] filters=new Button[5];
        readonly TextBlock[] numbers=new TextBlock[5];
        readonly Dictionary<string,Card> cache=new Dictionary<string,Card>();
        static readonly Dictionary<string,SolidColorBrush> brushes=new Dictionary<string,SolidColorBrush>();
        static SolidColorBrush B(string value){
            SolidColorBrush b;
            if(!brushes.TryGetValue(value,out b)){
                b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));b.Freeze();brushes[value]=b;
            }return b;
        }
        T F<T>(string key) where T:FrameworkElement {return (T)Window.FindName(key);}
        Button Btn(string name){return F<Button>(name);}
        TextBlock Txt(string name){return F<TextBlock>(name);}
        void V(string name,bool yes){F<FrameworkElement>(name).Visibility=yes?Visibility.Visible:Visibility.Collapsed;}
        static TextBlock Text(string words,double size,string color,bool strong=false){
            return new TextBlock{Text=words,FontSize=size,Foreground=B(color),FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
                TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        }
        static Border Badge(UIElement child,string color,int r=6){
            return new Border{Background=B(color),CornerRadius=new CornerRadius(r),Child=child,Padding=new Thickness(7,3,7,3),VerticalAlignment=VerticalAlignment.Center};
        }
        void Toast(string msg){
            Txt("ToastText").Text=msg;V("Toast",true);toastTimer.Stop();toastTimer.Start();
        }
        void Save(){
            if(persist&&!prefs.Save())Toast("偏好未能保存，本次窗口仍会使用新设置");
        }
        public Desk(string fixtureRoot=null){
            persist=fixtureRoot==null;monitor=new Monitor(fixtureRoot);prefs=persist?Prefs.Load():new Prefs();
            Assembly asm=Assembly.GetExecutingAssembly();
            using(var file=asm.GetManifestResourceStream("Main.xaml"))Window=(Window)XamlReader.Load(file);
            using(var icon=asm.GetManifestResourceStream("desk.ico")){
                var dec=new IconBitmapDecoder(icon,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Window.Icon=dec.Frames.Last();
                F<Image>("Brand").Source=dec.Frames.Last();
            }
            var area=SystemParameters.WorkArea;
            Window.MinWidth=Math.Min(area.Width,Window.MinWidth);Window.MinHeight=Math.Min(area.Height,Window.MinHeight);
            Window.Width=Math.Min(Math.Max(prefs.Width,Window.MinWidth),area.Width*.96);
            Window.Height=Math.Min(Math.Max(prefs.Height,Window.MinHeight),area.Height*.95);
            cards=F<ListBox>("Cards");search=F<TextBox>("Search");input=F<TextBox>("Input");
            viewer=F<ScrollViewer>("Viewer");conversation=F<StackPanel>("Conversation");primary=Btn("Primary");
            CreateFilters();ApplyPin();WireV2();
            Txt("Sync").MouseLeftButtonUp+=delegate{if(latest.Alerts.Count>0)MessageBox.Show(Window,string.Join("\n",latest.Alerts),"数据源",MessageBoxButton.OK,MessageBoxImage.Information);};
            Txt("Situation").MouseLeftButtonUp+=delegate{if(current!=null&&current.Status==Stage.Problem)MessageBox.Show(Window,current.Reason,"会话状态");};
            timer.Tick+=delegate{Refresh();};
            toastTimer.Tick+=delegate{V("Toast",false);toastTimer.Stop();};
            Window.Loaded+=delegate{
                restoreWait=ThreadPool.RegisterWaitForSingleObject(restore,delegate{
                    Window.Dispatcher.BeginInvoke(new Action(delegate{
                        if(Window.WindowState==WindowState.Minimized)Window.WindowState=WindowState.Normal;
                        Window.Show();Window.Activate();
                    }));
                },null,-1,false);
                Size();Refresh();timer.Start();
            };
            Window.SizeChanged+=delegate{Size();};
            Window.PreviewKeyDown+=OnKey;
            Window.Closing+=delegate(object o,System.ComponentModel.CancelEventArgs e){
                if((engine.ActiveCount>0||latest.Items.Any(x=>x.Owned&&x.Queued>0)||sending.Count>0||dispatching.Count>0) && MessageBox.Show(Window,"还有会话正在处理。关闭窗口会中断会话台管理的任务，已经提交给桌面端的任务可能仍会继续。确定退出吗？","会话台",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes){
                    e.Cancel=true;return;
                }
                if((drafts.Values.Any(x=>!string.IsNullOrWhiteSpace(x))||choices.Values.Any(a=>a.Count!=0))&&MessageBox.Show(Window,"关闭会丢弃本窗口里的未发送草稿，是否继续？","会话台",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){e.Cancel=true;return;}
                closing=true;timer.Stop();toastTimer.Stop();
                if(restoreWait!=null)restoreWait.Unregister(null);
                restore.Dispose();
                if(Window.WindowState==WindowState.Normal){prefs.Width=Window.ActualWidth;prefs.Height=Window.ActualHeight;}
                if(persist)prefs.Save();
            };
            FocusBorder(search,"SearchBar");FocusBorder(input,"ComposeFrame");
            cards.SelectionChanged+=delegate{
                if(filtering)return;
                var row=cards.SelectedItem as ListBoxItem;
                if(row!=null)Select((Session)row.Tag);
            };
            search.TextChanged+=delegate{V("SearchHint",search.Text=="");V("ClearQ",search.Text!="");Render();};
            Btn("ClearQ").Click+=delegate{search.Clear();search.Focus();};
            Btn("Refresh").Click+=delegate{Refresh();Toast("正在刷新本机会话");};
            Btn("Pin").Click+=delegate{prefs.Topmost=!prefs.Topmost;ApplyPin();Save();};
            Btn("Settings").Click+=delegate{Options(Btn("Settings"));};
            Btn("Keep").Click+=delegate{KeepMenu(Btn("Keep"));};
            Btn("ShowRecent").Click+=delegate{SetMinutes(60);chosen=0;source=0;search.Clear();Render();};
            Btn("More").Click+=delegate{if(current!=null)More(Btn("More"),current);};
            Btn("ProgressToggle").Click+=delegate{
                minimal=!minimal;Btn("ProgressToggle").Content=minimal?"显示进展":"只看问答";DrawMessages(true);
            };
            Btn("Bottom").Click+=delegate{End();};
            viewer.ScrollChanged+=delegate(object sender,ScrollChangedEventArgs e){
                if(e.OriginalSource!=viewer)return;
                if(e.ExtentHeightChange==0&&e.ViewportHeightChange==0)following=e.VerticalOffset+e.ViewportHeight>=e.ExtentHeight-35;
                V("Bottom",e.VerticalOffset+e.ViewportHeight<e.ExtentHeight-80);
            };
            Btn("Jump").Click+=delegate{Jump(current);};
            Btn("CopyDraft").Click+=delegate{if(Copy(input.Text))Toast("草稿已复制");};
            input.TextChanged+=delegate{
                if(!settingInput&&current!=null){
                    if(input.Text.Length==0){drafts.Remove(current.Key);if(!HasDraft(current.Key))parked.Remove(current.Key);}
                    else {drafts[current.Key]=input.Text;parked[current.Key]=current;}
                }
                DraftState();
            };
            primary.Click+=delegate{Reply();};
        }
        void FocusBorder(TextBox box,string name) {
            var b=F<Border>(name);var old=b.BorderBrush;
            box.GotKeyboardFocus+=delegate{b.BorderBrush=B("#6F91EF");};
            box.LostKeyboardFocus+=delegate{b.BorderBrush=old;};
        }
        void Size(){
            var width=Window.ActualWidth;
            if(width<1)return;
            ((ColumnDefinition)Window.FindName("LeftCol")).Width=new GridLength(Math.Max(257,Math.Min(375,width*.29)));
            foreach(var f in filters) if(f!=null)f.Padding=new Thickness(width<1090?6:10,7,width<1090?6:10,7);
        }
        void ApplyPin(){
            Window.Topmost=prefs.Topmost;
            Btn("Pin").Background=B(prefs.Topmost?"#E8EFFF":"#FFFFFF");
            Btn("Pin").Foreground=B(prefs.Topmost?"#355AD7":"#485975");
            Btn("Pin").ToolTip=prefs.Topmost?"取消窗口置顶":"窗口置顶";
        }
        void OnKey(object o,KeyEventArgs e){
            bool ctrl=Keyboard.Modifiers==ModifierKeys.Control;
            if(ctrl&&e.Key==Key.N){NewTask();e.Handled=true;}
            else if(e.Key==Key.F2&&current!=null){Rename(current);e.Handled=true;}
            else if(ctrl&&e.Key==Key.K){search.Focus();search.SelectAll();e.Handled=true;}
            else if(e.Key==Key.F5){Refresh();e.Handled=true;}
            else if(e.Key==Key.Escape&&search.Text!=""){search.Clear();e.Handled=true;}
            else if(ctrl&&e.Key==Key.Enter&&input.IsKeyboardFocusWithin){if(primary.IsEnabled)Reply();e.Handled=true;}
            else if(ctrl&&e.Key==Key.O&&current!=null){Jump(current);e.Handled=true;}
        }
        void CreateFilters(){
            var bar=F<StackPanel>("Filters");
            for(int i=0;i<5;i++){
                var stack=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                if(i>0)stack.Children.Add(new Ellipse{Width=7,Height=7,Fill=B(colors[i-1]),Margin=new Thickness(0,0,6,0)});
                var words=new TextBlock{Text=labels[i],VerticalAlignment=VerticalAlignment.Center};
                stack.Children.Add(words);
                var n=numbers[i]=Text("0",12,"#475D83",true);
                n.FontFamily=new FontFamily("Segoe UI");n.TextAlignment=TextAlignment.Center;
                var badge=Badge(n,"#EFF2F7",6);badge.Padding=new Thickness(6,1,6,2);badge.Margin=new Thickness(7,0,0,0);stack.Children.Add(badge);
                var button=filters[i]=new Button{Content=stack,Tag=i,Margin=new Thickness(0,0,2,0)};
                button.Click+=delegate(object sender,RoutedEventArgs e){chosen=(int)((Button)sender).Tag;Render();};
                bar.Children.Add(button);
            }
        }
        async void Refresh(){
            if(closing)return;
            if(scanning){again=true;return;}
            scanning=true;var p=prefs.Copy();int version=revision;
            try {
                var snap=await Task.Run(()=>monitor.Scan(p));
                if(closing || version!=revision)return;
                if(prefs.Beep&&laidOut&&snap.Items.Any(s=>(s.Status==Stage.Problem||s.Status==Stage.Waiting)&&!latest.Items.Any(old=>old.Key==s.Key&&old.Status==s.Status)))
                    System.Media.SystemSounds.Asterisk.Play();
                if(snap.Alerts.Count>0) {
                    foreach(var s in latest.Items) {
                        if(s.Provider==Source.Codex&&snap.Codex)continue;
                        if(s.Provider!=Source.Codex&&(!prefs.Antigravity||snap.Ag))continue;
                        if(!snap.Items.Any(x=>x.Key==s.Key)) {
                            var cached=s.Copy();cached.Status=Stage.Problem;cached.Reason="连接暂时中断，显示上次记录";cached.Busy=true;
                            snap.Items.Add(cached);
                        }
                    }
                }
                latest=snap;laidOut=true;Render();
            } catch(Exception e) {Txt("Sync").Text="刷新失败，稍后重试";Txt("Sync").ToolTip=e.Message;F<Ellipse>("SyncDot").Fill=B("#D88426");}
            finally {scanning=false;if(again&&!closing){again=false;Refresh();}}
        }
        static int Rank(Session s){
            if(s.IsNew)return -1;
            if(s.Status==Stage.Waiting)return 0;
            if(s.Status==Stage.Problem)return 1;
            if(s.Status==Stage.Running)return 2;
            return 3;
        }
        void Render(){
            if(!laidOut)return;
            var query=search.Text.Trim();
            var rows=latest.Items.ToDictionary(x=>x.Key,x=>x);
            if(newDraft!=null)rows[newDraft.Key]=newDraft;
            foreach(var temp in provisional.Values.ToList()){
                if(rows.ContainsKey(temp.Key)||U.Now-temp.Updated>45)provisional.Remove(temp.Key);
                else rows[temp.Key]=temp;
            }
            foreach(var x in sending.Values) {
                var s=x.Copy();s.Status=Stage.Running;s.Started=0;s.Reason="正在等待回复";s.Busy=true;rows[x.Key]=s;
            }
            foreach(var key in failures.Keys.Where(k=>!rows.ContainsKey(k)&&!drafts.ContainsKey(k)).ToList())failures.Remove(key);
            foreach(var fail in failures){
                Session failed;
                if(rows.TryGetValue(fail.Key,out failed)){
                    var clone=failed.Copy();clone.Reason=fail.Value;clone.Status=Stage.Problem;rows[fail.Key]=clone;
                }
            }
            foreach(var pair in parked){
                if(!HasDraft(pair.Key)||rows.ContainsKey(pair.Key))continue;
                var pending=pair.Value.Copy();pending.Reason="保留草稿，原会话已不在当前列表";
                pending.Status=Stage.Problem;pending.Busy=true;pending.Parked=true;rows[pair.Key]=pending;
            }
            foreach(var s in rows.Values){
                string alias;
                s.Alias=prefs.Aliases.TryGetValue(s.Key,out alias)?alias:"";
            }
            var items=rows.Values.Where(s=>source==0||(source==1)==(s.Provider==Source.Codex))
                .Where(s=>query==""||(s.Display+" "+s.Name+" "+s.Cwd+" "+s.Label+" "+s.Summary).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            for(int i=0;i<5;i++){
                int n=i==0?items.Count:items.Count(s=>!s.IsNew&&(int)s.Status==i-1);
                bool active=chosen==i;
                numbers[i].Text=n.ToString();
                numbers[i].Foreground=B(active?"#FFFFFF":"#516383");
                ((Border)numbers[i].Parent).Background=B(active?"#355AD7":"#EFF2F8");
                filters[i].Foreground=B(active?"#284FC2":"#45536B");
                filters[i].Background=B(active?"#EDF2FF":"#FFFFFF");filters[i].FontWeight=active?FontWeights.Bold:FontWeights.Normal;
            }
            Txt("SourceLabel").Text=source==0?"当前会话":source==1?"Codex":"反重力";
            Btn("Keep").Content=prefs.Minutes==0?"隐藏已完成  ▾":"完成后显示 "+TimeLabel(prefs.Minutes)+"  ▾";
            var list=items.Where(s=>chosen==0||!s.IsNew&&(int)s.Status==chosen-1)
                .OrderBy(Rank).ThenByDescending(s=>s.IsActive?s.Started:s.Updated).ThenBy(s=>s.Id).ToList();
            string order=string.Join(",",list.Select(s=>s.Key));
            string filter=chosen+"/"+source+"/"+query;
            bool changed=order!=visibleOrder;
            filtering=true;
            var prev=focusKey??(current==null?null:current.Key);focusKey=null;
            if(changed) {
                cards.Items.Clear();
                foreach(string k in cache.Keys.Where(k=>!rows.ContainsKey(k)).ToList())cache.Remove(k);
                visibleOrder=order;
            }
            foreach(var s in list){
                Card c;if(!cache.TryGetValue(s.Key,out c))cache[s.Key]=c=MakeCard();
                c.Update(s,HasDraft(s.Key));
                if(changed)cards.Items.Add(c.Row);
            }
            var next=list.FirstOrDefault(s=>s.Key==prev)??list.FirstOrDefault();
            if(next!=null) {
                cards.SelectedItem=cache[next.Key].Row;
                if(lastFilter!=filter||prev!=next.Key||changed&&HasDraft(next.Key))cards.ScrollIntoView(cards.SelectedItem);
            }
            lastFilter=filter;filtering=false;
            V("NoCards",list.Count==0);
            bool error=latest.Alerts.Count>0;
            Txt("NoCards").Text=query!=""?"没有匹配的会话":error?"部分数据源无法连接":chosen==0?"暂时没有新任务":"这组暂时没有会话";
            Txt("Sync").Text=error?"部分数据未更新，点击查看":"Codex 已连接  ·  "+DateTime.Now.ToString("HH:mm:ss");
            Txt("Sync").ToolTip=error?string.Join("\n",latest.Alerts):"Codex App Server · 每 2.5 秒刷新，查看列表不消耗模型额度";
            Txt("Sync").Cursor=error?Cursors.Hand:Cursors.Arrow;
            F<Ellipse>("SyncDot").Fill=B(error?"#D88426":"#1AA07B");
            if(next==null) {
                Txt("BlankTitle").Text=query!=""?"没有匹配的会话":error?"检查数据源":chosen==0?"当前没有新任务":"暂无“"+labels[chosen]+"”会话";
                Txt("BlankNote").Text=query!=""?"换一个关键词，或按 Esc 清空搜索。":error?string.Join("\n",latest.Alerts):"新任务会自动出现。你也可以调整已完成会话的保留时间。";
                V("ShowRecent",prefs.Minutes<60&&!error&&query=="");
            }
            Select(next);
        }
        sealed class Card {
            public ListBoxItem Row;public TextBlock Title,Tag,State,Time,Summary;public Border Chip;
            public void Update(Session s,bool draft){
                Row.Tag=s;Title.Text=s.Display;Title.ToolTip=s.Name+"\n"+s.Cwd;
                Tag.Text=s.Label+(draft?"  ·  草稿":"");Tag.Foreground=B(s.Provider==Source.Codex?"#375CC4":"#8253BA");
                State.Text=s.StatusText+(s.Queued>0&&!s.Startup?" · 队列 "+s.Queued:"");State.ToolTip=s.Inferred?"参考最近的活动推断，桌面端没有共享实时状态":s.StatusText;State.Foreground=B(colors[(int)s.Status]);Chip.Background=B(tints[(int)s.Status]);
                Time.Text=U.Relative(s.Updated);Summary.Text=U.Line(s.Summary,140);
                Summary.ToolTip=U.Cut(s.Summary,100);Row.ToolTip=null;
            }
        }
        Card MakeCard(){
            var c=new Card();
            var stack=new StackPanel();
            var meta=new DockPanel();
            c.Time=Text("",11.5,"#728098");DockPanel.SetDock(c.Time,Dock.Right);meta.Children.Add(c.Time);
            c.Tag=Text("",12,"#4163BD",true);DockPanel.SetDock(c.Tag,Dock.Left);meta.Children.Add(c.Tag);
            c.State=Text("",11,"#167B65",true);c.Chip=Badge(c.State,"#DCF3ED");c.Chip.Padding=new Thickness(6,1,6,2);c.Chip.HorizontalAlignment=HorizontalAlignment.Left;
            c.Chip.Margin=new Thickness(9,0,0,0);meta.Children.Add(c.Chip);
            stack.Children.Add(meta);c.Title=Text("",14,"#1C2D47",true);
            c.Title.Margin=new Thickness(0,7,0,5);stack.Children.Add(c.Title);
            c.Summary=Text("",12.5,"#566883");
            c.Summary.TextWrapping=TextWrapping.Wrap;c.Summary.MaxHeight=39;
            c.Summary.LineHeight=19;c.Summary.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            stack.Children.Add(c.Summary);
            c.Row=new ListBoxItem{Content=stack};
            c.Row.MouseDoubleClick+=delegate{Jump(c.Row.Tag as Session);};
            c.Row.PreviewMouseRightButtonUp+=delegate(object sender,MouseButtonEventArgs e){
                cards.SelectedItem=c.Row;More(c.Row,(Session)c.Row.Tag);e.Handled=true;
            };
            return c;
        }
    }
}
